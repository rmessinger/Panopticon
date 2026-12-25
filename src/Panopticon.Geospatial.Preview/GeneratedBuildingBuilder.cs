using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NetTopologySuite.Geometries;
using NetTopologySuite.Triangulate.Polygon;
using Panopticon.Content.Importing.Maps;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Generation;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Payload.Models;
using GeneratedFeature = Panopticon.Geospatial.Features.GeneratedFeature;
using WallEdge = Panopticon.Geospatial.Preview.BuildingPartPartition.WallEdge;

namespace Panopticon.Geospatial.Preview;

// Builds the generated-building layer from the ORIGINAL payload emissions (the same list
// BuildVectorLayers consumes, before provenance dedupe): one building per (SourceId,
// FeatureId), one part per source part stable id, heights with counted median fallbacks,
// conservative-skirt terrain seating, flat roofs triangulated with the NTS PolygonTriangulator,
// and gabled roofs split where the ridge line crosses the footprint, with vertical gable ends.
// Every grouping and emission order is sorted explicitly so identical inputs produce
// identical BuildingLayerSet instances and therefore byte-identical packages.
public static class GeneratedBuildingBuilder
{
    private const string CleabsAttribute = "cleabs";
    private const string HeightAttribute = "hauteur";
    private const string UsageAttribute = "usage_1";

    private const string HeightSourceAttribute = "SourceAttribute";
    private const string HeightSourceUsageMedian = "UsageMedian";
    private const string HeightSourceGlobalMedian = "GlobalMedian";

    private const string FlatRoofRule = "Flat";
    private const string GabledRoofRule = "Gabled";

    private const string SeatMethod = "ConservativeSkirtCellRange";

    private const double SinkGameUnits = 1d;
    private const double GableSlopeRadians = 35d * Math.PI / 180d;
    private const double MinimumGableAreaGameUnits = 1d;
    private const int MinimumGableUniqueVertices = 4;
    private const double SampleSpacing = ChunkLayout.SampleSpacingGameUnits;
    private const int IntervalsPerChunk = ChunkLayout.IntervalsPerChunk;
    private const int ChunkSpanGameUnits = ChunkLayout.ChunkSpanGameUnits;
    private const int CorePointsPerChunkAxis = ChunkLayout.PointsPerChunkAxis;
    private const int SegmentVertexLimit = 65535;
    private const int TrianglesPerSegmentLimit = SegmentVertexLimit / 3;
    private const int RoofVariantOffset = 4;

    internal static (BuildingLayerSet? Layer, IReadOnlyList<GeneratedMapPackageNotice> Diagnostics, IReadOnlyList<GeneratedMapPackageNotice> Conflicts, GeneratedBuildingKitPlacementSummary? Kit, IReadOnlyList<BuildingLatticeCell> OmittedClaims) Build(
        IReadOnlyList<GeneratedFeature> features,
        PayloadGridDefinition grid,
        IReadOnlyList<Chunk> chunks,
        bool buildingKit = false,
        bool structures = true)
    {
        var conflicts = new List<GeneratedMapPackageNotice>();
        var collectedParts = CollectParts(features, conflicts);

        if (conflicts.Count > 0)
        {
            return (null, [], conflicts, null, []);
        }

        // Omitted buildings leave before grouping so their heights never feed the height medians.
        // Retained clipped buildings stay, so their heights do feed the medians.
        var omissions = new List<GeneratedMapPackageNotice>();
        var retentions = new List<GeneratedMapPackageNotice>();
        var parts = WithoutEdgeCutBuildings(collectedParts, omissions, retentions);
        var omittedPartCount = collectedParts.Count - parts.Count;
        var keptKeys = parts.Select(part => (part.SourceId, part.FeatureId)).ToHashSet();
        var omittedClaims = collectedParts
            .Where(part => !keptKeys.Contains((part.SourceId, part.FeatureId)))
            .SelectMany(part => FootprintClaims(new BuildingSource(part.SourceId, part.FeatureId, part.Attributes)
            {
                Parts = { part },
            }, grid.LatticeWidth, grid.LatticeHeight))
            .Distinct()
            .OrderBy(cell => cell.Y)
            .ThenBy(cell => cell.X)
            .ToArray();

        var buildings = GroupPartsIntoBuildings(parts, conflicts);

        if (conflicts.Count > 0)
        {
            return (null, [], conflicts, null, []);
        }

        if (buildings.Count == 0 && omissions.Count == 0)
        {
            return (null, [], conflicts, null, []);
        }

        ResolveHeights(buildings, conflicts, out var sourceHeights, out var usageFallbacks, out var globalFallbacks);

        if (conflicts.Count > 0)
        {
            return (null, [], conflicts, null, []);
        }

        var transform = grid.Transform;
        var latticeWidth = grid.LatticeWidth;
        var latticeHeight = grid.LatticeHeight;
        var chunkLookup = chunks.ToDictionary(chunk => (chunk.Key.Cx, chunk.Key.Cy));

        var pendingBuildings = new List<PendingBuilding>(buildings.Count);
        var chunkTriangles = new Dictionary<(int ChunkX, int ChunkY), Dictionary<int, List<MeshTriangle>>>();
        var gabledCount = 0;
        var flatCount = 0;
        var kitTotals = buildingKit ? new BuildingKitTotals() : null;

        foreach (var building in buildings)
        {
            building.HeightGameUnits = building.HeightMeters / transform.MetersPerGameUnit * transform.VerticalExaggeration;
            building.MaterialVariant = MaterialVariantOf(building.SourceId, building.FeatureId);

            var localParts = building.Parts
                .OrderBy(part => part.StableId, StringComparer.Ordinal)
                .Select(part => new LocalPart(part.StableId, part.Geometry, LocalPolygons(part.Geometry)))
                .ToArray();

            SeatBuilding(building, localParts, latticeWidth, latticeHeight, grid.ChunksX, grid.ChunksY, chunkLookup, conflicts);

            if (conflicts.Count > 0)
            {
                return (null, [], conflicts, null, []);
            }

            var failureReasons = localParts.Select(RoofFailureReason).ToArray();
            var failingPart = Array.FindIndex(failureReasons, reason => reason is not null);
            var gabled = failingPart < 0;
            building.RoofRule = gabled ? GabledRoofRule : FlatRoofRule;
            building.RoofFallbackReason = gabled ? null : failureReasons[failingPart];

            if (gabled)
            {
                gabledCount++;
            }
            else
            {
                flatCount++;
            }

            var baseZ = building.SupportMinZ - SinkGameUnits;
            var eaveZ = building.SupportMaxZ + building.HeightGameUnits;
            var layout = new BuildingStoreyLayout(baseZ, eaveZ, transform.MetersPerGameUnit, transform.VerticalExaggeration);
            BuildingKitDetails? kit = null;

            if (kitTotals is not null)
            {
                kit = PlaceBuildingKit(
                    building,
                    localParts,
                    gabled,
                    eaveZ,
                    transform.MetersPerGameUnit,
                    transform.VerticalExaggeration,
                    latticeWidth,
                    latticeHeight,
                    grid.ChunksX,
                    grid.ChunksY,
                    chunkLookup,
                    conflicts,
                    kitTotals);

                if (conflicts.Count > 0)
                {
                    return (null, [], conflicts, null, []);
                }
            }

            var partitions = structures ? new BuildingPartPartition[localParts.Length] : null;
            var pendingParts = new List<PendingPart>(localParts.Length);

            for (var partIndex = 0; partIndex < localParts.Length; partIndex++)
            {
                var localPart = localParts[partIndex];
                if (GeneratedMapPackageConverter.ConvertVectorGeometry(localPart.Geometry, conflicts) is not { } footprint)
                {
                    conflicts.Add(new GeneratedMapPackageNotice(
                        GeneratedMapPackageDiagnosticCodes.BuildingConflict,
                        $"Building '{building.SourceId}/{building.FeatureId}' part '{localPart.StableId}' carries an unsupported footprint geometry.",
                        [localPart.StableId]));
                    return (null, [], conflicts, null, []);
                }

                var (centroidX, centroidY) = FirstPolygonCentroid(localPart.Polygons);
                var chunkX = ClampIndex(Math.Floor(centroidX / ChunkSpanGameUnits), grid.ChunksX - 1);
                var chunkY = ClampIndex(Math.Floor(centroidY / ChunkSpanGameUnits), grid.ChunksY - 1);
                var triangles = new Dictionary<int, List<MeshTriangle>>();

                try
                {
                    if (partitions is not null)
                    {
                        partitions[partIndex] = new BuildingPartPartition(layout, FootprintGeometry(localPart.Polygons));
                    }

                    AppendPartTriangles(triangles, building, localPart, gabled, baseZ, eaveZ, transform.MetersPerGameUnit, partitions?[partIndex]);
                }
                catch (Exception ex)
                {
                    conflicts.Add(new GeneratedMapPackageNotice(
                        GeneratedMapPackageDiagnosticCodes.BuildingConflict,
                        $"Building '{building.SourceId}/{building.FeatureId}' part '{localPart.StableId}' geometry generation failed: {ex.Message}",
                        [localPart.StableId]));
                    return (null, [], conflicts, null, []);
                }

                if (kit is not null)
                {
                    AppendPartKitTriangles(triangles, partIndex, kit, partitions?[partIndex]);
                }

                pendingParts.Add(AppendPartRuns(chunkTriangles, chunkX, chunkY, localPart.StableId, footprint, partitions?[partIndex], triangles));
            }

            PendingStructure? pendingStructure = null;

            if (partitions is not null)
            {
                var (materialClass, materialRule) = GeneratedBuildingMaterialClassifier.Classify(building.Attributes, ParseHeight(building.Attributes) ?? building.HeightMeters);
                var elements = BuildingStructureDerivation.Derive(
                    localParts.Select((part, index) => (part.StableId, partitions[index]!)).ToArray(),
                    layout,
                    materialClass);
                pendingStructure = new PendingStructure(layout.StoreyCount, layout.StoreyHeight, BuildingStoreyLayout.CellSizeGameUnits, materialClass, materialRule, elements);
            }

            pendingBuildings.Add(new PendingBuilding(building, baseZ, eaveZ, pendingParts, pendingStructure, FootprintClaims(building, latticeWidth, latticeHeight)));
        }

        var meshChunks = new List<BuildingMeshChunk>(chunkTriangles.Count);
        var segmentBases = new Dictionary<(int ChunkX, int ChunkY), Dictionary<int, int>>(chunkTriangles.Count);
        var triangleCount = 0;

        foreach (var chunkKey in chunkTriangles.Keys.OrderBy(key => key.ChunkX).ThenBy(key => key.ChunkY))
        {
            var buckets = chunkTriangles[chunkKey];
            var segments = new List<BuildingMeshSegment>(buckets.Count);
            var bases = new Dictionary<int, int>(buckets.Count);

            foreach (var variant in buckets.Keys.OrderBy(variant => variant))
            {
                bases.Add(variant, segments.Count);
                var triangles = buckets[variant];
                triangleCount += triangles.Count;

                for (var offset = 0; offset < triangles.Count; offset += TrianglesPerSegmentLimit)
                {
                    segments.Add(BuildSegment(variant, triangles, offset, Math.Min(TrianglesPerSegmentLimit, triangles.Count - offset), shareVertices: structures));
                }
            }

            segmentBases.Add(chunkKey, bases);
            meshChunks.Add(new BuildingMeshChunk(chunkKey.ChunkX, chunkKey.ChunkY, segments));
        }

        var layerBuildings = pendingBuildings.Select(pending => ToGeneratedBuilding(pending, segmentBases)).ToArray();

        var omittedClause = omissions.Count > 0
            ? $"; omitted: {omissions.Count} edge-cut building(s) from {omittedPartCount} source parts"
            : string.Empty;
        var retainedClause = retentions.Count > 0
            ? $"; retained clipped: {retentions.Count} building(s)"
            : string.Empty;
        var summary = string.Create(
            CultureInfo.InvariantCulture,
            $"Generated {layerBuildings.Length} buildings from {parts.Count} source parts ({sourceHeights} source heights, {usageFallbacks} usage-median fallbacks, {globalFallbacks} global-median fallbacks; roofs: {gabledCount} gabled, {flatCount} flat; triangles: {triangleCount}; mesh chunks: {meshChunks.Count}{omittedClause}{retainedClause}).");

        var diagnostics = new List<GeneratedMapPackageNotice> { new(GeneratedMapPackageDiagnosticCodes.BuildingGenerated, summary) };
        diagnostics.AddRange(omissions);
        diagnostics.AddRange(retentions);

        var layer = layerBuildings.Length == 0 ? null : new BuildingLayerSet(layerBuildings, meshChunks);

        return (layer, diagnostics, conflicts, kitTotals?.Summary(), omittedClaims);
    }

    private static PendingPart AppendPartRuns(
        Dictionary<(int ChunkX, int ChunkY), Dictionary<int, List<MeshTriangle>>> chunkTriangles,
        int chunkX,
        int chunkY,
        string stableId,
        VectorGeometry footprint,
        BuildingPartPartition? partition,
        Dictionary<int, List<MeshTriangle>> triangles)
    {
        if (!chunkTriangles.TryGetValue((chunkX, chunkY), out var buckets))
        {
            buckets = [];
            chunkTriangles.Add((chunkX, chunkY), buckets);
        }

        var partRuns = new List<TriangleRun>();
        var sectionRuns = new List<TriangleRun>[partition?.Sections.Count ?? 0];

        for (var index = 0; index < sectionRuns.Length; index++)
        {
            sectionRuns[index] = [];
        }

        // A part's triangles are appended in section order, so each variant run and each section run is contiguous.
        foreach (var variant in triangles.Keys.OrderBy(variant => variant))
        {
            var ordered = triangles[variant].OrderBy(triangle => triangle.Section).ToArray();

            if (ordered.Length == 0)
            {
                continue;
            }

            var target = Bucket(buckets, variant);
            var start = target.Count;
            target.AddRange(ordered);
            partRuns.Add(new TriangleRun(variant, start, ordered.Length));

            if (partition is null)
            {
                continue;
            }

            for (var offset = 0; offset < ordered.Length;)
            {
                var section = ordered[offset].Section;
                var end = offset + 1;

                while (end < ordered.Length && ordered[end].Section == section)
                {
                    end++;
                }

                sectionRuns[section].Add(new TriangleRun(variant, start + offset, end - offset));
                offset = end;
            }
        }

        var sections = partition is null
            ? []
            : partition.Sections.Select((section, index) => new PendingSection(
                BuildingStructureDerivation.SectionId(stableId, section.CellX, section.CellY, section.Storey),
                section.Kind,
                section.CellX,
                section.CellY,
                section.Storey,
                section.MaskCells,
                sectionRuns[index])).ToArray();

        return new PendingPart(stableId, footprint, chunkX, chunkY, partRuns, sections);
    }

    private static GeneratedBuilding ToGeneratedBuilding(PendingBuilding pending, Dictionary<(int ChunkX, int ChunkY), Dictionary<int, int>> segmentBases)
    {
        var building = pending.Building;
        var parts = pending.Parts
            .Select(part => new BuildingPart(
                part.StableId,
                part.Footprint,
                part.ChunkX,
                part.ChunkY,
                MeshRangesOf(part.Runs, part.ChunkX, part.ChunkY, segmentBases)))
            .ToArray();
        var structure = pending.Structure is null
            ? null
            : new BuildingStructure(
                pending.Structure.StoreyCount,
                pending.Structure.StoreyHeight,
                pending.Structure.CellSize,
                pending.Structure.MaterialClass,
                pending.Structure.MaterialRule,
                pending.Parts
                    .SelectMany(part => part.Sections.Select(section => new BuildingSection(
                        section.Id,
                        section.Kind,
                        section.CellX,
                        section.CellY,
                        section.Storey,
                        MeshRangesOf(section.Runs, part.ChunkX, part.ChunkY, segmentBases),
                        section.MaskCells)))
                    .ToArray(),
                pending.Structure.Elements);

        return new GeneratedBuilding(
            building.SourceId,
            building.FeatureId,
            building.Attributes,
            building.HeightMeters,
            building.HeightSource,
            building.HeightGameUnits,
            building.RoofRule,
            building.RoofFallbackReason,
            building.MaterialVariant,
            SeatMethod,
            building.SupportMinZ,
            building.SupportMaxZ,
            SinkGameUnits,
            pending.BaseZ,
            pending.EaveZ,
            parts,
            structure,
            pending.Claims);
    }

    // Lattice cells whose mask sample lies inside one of the building's footprints: the cells the building's
    // passability and buildability features stamp. Uses the mask stage's containment rule, so the set matches the bits.
    private static IReadOnlyList<BuildingLatticeCell> FootprintClaims(BuildingSource building, int latticeWidth, int latticeHeight)
    {
        var cells = new SortedSet<(int X, int Y)>();
        foreach (var part in building.Parts)
        {
            foreach (var polygon in PolygonsOf(part.Geometry))
            {
                foreach (var (x, y) in TerrainMaskGenerator.FootprintSampleCells(polygon, latticeWidth, latticeHeight))
                {
                    cells.Add((x, y));
                }
            }
        }

        return cells.Select(cell => new BuildingLatticeCell(cell.X, cell.Y)).ToArray();
    }

    private static IEnumerable<GeoPolygon> PolygonsOf(GeoGeometry geometry)
    {
        switch (geometry)
        {
            case GeoPolygon polygon:
                yield return polygon;
                break;

            case GeoMultiGeometry multi:
                foreach (var child in multi.Geometries)
                {
                    foreach (var polygon in PolygonsOf(child))
                    {
                        yield return polygon;
                    }
                }

                break;

            default:
                throw new InvalidDataException($"Building footprint geometry '{geometry.GetType().Name}' has no polygon rings.");
        }
    }

    // Triangle t of a variant lives in segment (segment base + t / TrianglesPerSegmentLimit) at index 3 * (t % limit).
    private static IReadOnlyList<BuildingMeshRange> MeshRangesOf(
        IReadOnlyList<TriangleRun> runs,
        int chunkX,
        int chunkY,
        Dictionary<(int ChunkX, int ChunkY), Dictionary<int, int>> segmentBases)
    {
        var ranges = new List<BuildingMeshRange>();

        foreach (var run in runs)
        {
            var segmentBase = segmentBases[(chunkX, chunkY)][run.Variant];
            var end = run.Start + run.Count;

            for (var triangle = run.Start; triangle < end;)
            {
                var local = triangle % TrianglesPerSegmentLimit;
                var count = Math.Min(TrianglesPerSegmentLimit - local, end - triangle);
                ranges.Add(new BuildingMeshRange(segmentBase + (triangle / TrianglesPerSegmentLimit), local * 3, count * 3));
                triangle += count;
            }
        }

        return ranges.OrderBy(range => range.SegmentIndex).ThenBy(range => range.FirstIndex).ToArray();
    }

    // Footprint polygons as one NTS geometry; used only for section cell and mask tests.
    private static Geometry FootprintGeometry(IReadOnlyList<LocalPolygon> polygons)
    {
        var factory = GeometryFactory.Default;
        var shapes = polygons
            .Select(polygon => factory.CreatePolygon(
                factory.CreateLinearRing(ClosedCoordinates(polygon.Outer.Points, counterClockwise: true)),
                polygon.Inners.Select(ring => factory.CreateLinearRing(ClosedCoordinates(ring.Points, counterClockwise: false))).ToArray()))
            .ToArray();
        return shapes.Length == 1 ? shapes[0] : factory.CreateMultiPolygon(shapes);
    }

    // With shareVertices, identical vertices within one segment reuse one entry; positions, normals, and UVs are unchanged.
    private static BuildingMeshSegment BuildSegment(int variant, List<MeshTriangle> triangles, int offset, int count, bool shareVertices)
    {
        var vertices = new List<BuildingVertex>(count * 3);
        var indices = new List<uint>(count * 3);
        var shared = shareVertices ? new Dictionary<BuildingVertex, uint>() : null;
        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;
        double maxZ = double.NegativeInfinity;

        for (var triangle = offset; triangle < offset + count; triangle++)
        {
            AppendVertex(vertices, indices, shared, triangles[triangle].A, ref minX, ref minY, ref minZ, ref maxX, ref maxY, ref maxZ);
            AppendVertex(vertices, indices, shared, triangles[triangle].B, ref minX, ref minY, ref minZ, ref maxX, ref maxY, ref maxZ);
            AppendVertex(vertices, indices, shared, triangles[triangle].C, ref minX, ref minY, ref minZ, ref maxX, ref maxY, ref maxZ);
        }

        return new BuildingMeshSegment(variant, vertices, indices, minX, minY, minZ, maxX, maxY, maxZ);
    }

    private static void AppendVertex(
        List<BuildingVertex> vertices,
        List<uint> indices,
        Dictionary<BuildingVertex, uint>? shared,
        BuildingVertex vertex,
        ref double minX,
        ref double minY,
        ref double minZ,
        ref double maxX,
        ref double maxY,
        ref double maxZ)
    {
        minX = Math.Min(minX, vertex.X);
        minY = Math.Min(minY, vertex.Y);
        minZ = Math.Min(minZ, vertex.Z);
        maxX = Math.Max(maxX, vertex.X);
        maxY = Math.Max(maxY, vertex.Y);
        maxZ = Math.Max(maxZ, vertex.Z);
        if (shared is not null && shared.TryGetValue(vertex, out var existing))
        {
            indices.Add(existing);
            return;
        }

        var index = (uint)vertices.Count;
        indices.Add(index);
        vertices.Add(vertex);
        shared?.Add(vertex, index);
    }

    private static List<BuildingPartSource> CollectParts(IReadOnlyList<GeneratedFeature> features, List<GeneratedMapPackageNotice> conflicts)
    {
        var parts = new Dictionary<string, BuildingPartSource>(StringComparer.Ordinal);

        foreach (var feature in features)
        {
            if (!IsBuildingCandidate(feature))
            {
                continue;
            }

            var stableId = GeneratedMapPackageConverter.StableIdOf(feature);
            var geometryText = GeneratedMapPackageConverter.VectorGeometryText(feature.Geometry);

            if (parts.TryGetValue(stableId, out var first))
            {
                if (!string.Equals(first.GeometryText, geometryText, StringComparison.Ordinal)
                    || !GeneratedMapPackageConverter.SameAttributes(first.Attributes, feature.Attributes))
                {
                    conflicts.Add(new GeneratedMapPackageNotice(
                        GeneratedMapPackageDiagnosticCodes.BuildingConflict,
                        $"Building part '{stableId}' is emitted again with different source geometry or attributes; the conflicting building emissions cannot be merged.",
                        [stableId]));
                }

                continue;
            }

            parts.Add(stableId, new BuildingPartSource(stableId, feature.SourceId, feature.FeatureId, feature.Attributes, feature.Geometry, geometryText, feature.EdgeCut, feature.RetainClipped));
        }

        return parts.Values.ToList();
    }

    /// <summary>
    /// Omits every building with an edge-cut part as a whole, one notice per omitted building in
    /// (SourceId, FeatureId) order. A building with a part marked for clipped retention is kept whole
    /// and gets a retention notice instead. Returns the kept parts in their input order.
    /// </summary>
    private static List<BuildingPartSource> WithoutEdgeCutBuildings(
        List<BuildingPartSource> parts,
        List<GeneratedMapPackageNotice> omissions,
        List<GeneratedMapPackageNotice> retentions)
    {
        var groups = new Dictionary<(string SourceId, string FeatureId), List<BuildingPartSource>>();

        foreach (var part in parts)
        {
            var key = (part.SourceId, part.FeatureId);
            if (!groups.TryGetValue(key, out var group))
            {
                group = [];
                groups.Add(key, group);
            }

            group.Add(part);
        }

        var omittedKeys = new HashSet<(string SourceId, string FeatureId)>();
        var orderedKeys = groups.Keys
            .OrderBy(key => key.SourceId, StringComparer.Ordinal)
            .ThenBy(key => key.FeatureId, StringComparer.Ordinal);

        foreach (var key in orderedKeys)
        {
            var group = groups[key];
            var cutCount = group.Count(part => part.EdgeCut);
            if (cutCount == 0)
            {
                continue;
            }

            var stableIds = group.Select(part => part.StableId).OrderBy(id => id, StringComparer.Ordinal).ToArray();
            if (group.Any(part => part.RetainClipped))
            {
                retentions.Add(new GeneratedMapPackageNotice(
                    GeneratedMapPackageDiagnosticCodes.BuildingRetainedClipped,
                    $"Retained clipped building '{key.SourceId}/{key.FeatureId}': {cutCount.ToString(CultureInfo.InvariantCulture)} of {group.Count.ToString(CultureInfo.InvariantCulture)} part(s) cross the map edge; the import edge-extension decision retains this building clipped, so it is drawn.",
                    stableIds));
                continue;
            }

            omittedKeys.Add(key);
            omissions.Add(new GeneratedMapPackageNotice(
                GeneratedMapPackageDiagnosticCodes.BuildingEdgeCutOmitted,
                $"Omitted building '{key.SourceId}/{key.FeatureId}': {cutCount.ToString(CultureInfo.InvariantCulture)} of {group.Count.ToString(CultureInfo.InvariantCulture)} part(s) cross the map edge; structures cut by the map edge are not drawn.",
                stableIds));
        }

        return parts.Where(part => !omittedKeys.Contains((part.SourceId, part.FeatureId))).ToList();
    }

    private static bool IsBuildingCandidate(GeneratedFeature feature) =>
        feature.Geometry is GeoPolygon or GeoMultiGeometry
        && feature.Attributes.TryGetValue(CleabsAttribute, out var cleabs)
        && !string.IsNullOrEmpty(cleabs);

    private static List<BuildingSource> GroupPartsIntoBuildings(List<BuildingPartSource> parts, List<GeneratedMapPackageNotice> conflicts)
    {
        var groups = new Dictionary<(string SourceId, string FeatureId), BuildingSource>();

        foreach (var part in parts)
        {
            var key = (part.SourceId, part.FeatureId);

            if (!groups.TryGetValue(key, out var group))
            {
                group = new BuildingSource(part.SourceId, part.FeatureId, part.Attributes);
                groups.Add(key, group);
            }
            else if (!GeneratedMapPackageConverter.SameAttributes(group.Attributes, part.Attributes))
            {
                conflicts.Add(new GeneratedMapPackageNotice(
                    GeneratedMapPackageDiagnosticCodes.BuildingConflict,
                    $"Building '{part.SourceId}/{part.FeatureId}' carries parts with differing attributes; the conflicting building parts cannot be merged."));
            }

            group.Parts.Add(part);
        }

        return groups.Values
            .OrderBy(group => group.SourceId, StringComparer.Ordinal)
            .ThenBy(group => group.FeatureId, StringComparer.Ordinal)
            .ToList();
    }

    private static void ResolveHeights(
        List<BuildingSource> buildings,
        List<GeneratedMapPackageNotice> conflicts,
        out int sourceHeights,
        out int usageFallbacks,
        out int globalFallbacks)
    {
        var usageHeights = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        var globalHeights = new List<double>();
        var parsed = new double?[buildings.Count];

        for (var index = 0; index < buildings.Count; index++)
        {
            var attributes = buildings[index].Attributes;
            parsed[index] = ParseHeight(attributes);

            if (parsed[index] is { } height)
            {
                var usage = attributes.TryGetValue(UsageAttribute, out var usageValue) ? usageValue : string.Empty;

                if (!usageHeights.TryGetValue(usage, out var bucket))
                {
                    bucket = [];
                    usageHeights.Add(usage, bucket);
                }

                bucket.Add(height);
                globalHeights.Add(height);
            }
        }

        sourceHeights = 0;
        usageFallbacks = 0;
        globalFallbacks = 0;

        for (var index = 0; index < buildings.Count; index++)
        {
            var building = buildings[index];

            if (parsed[index] is { } height)
            {
                building.HeightMeters = height;
                building.HeightSource = HeightSourceAttribute;
                sourceHeights++;
                continue;
            }

            var usageKey = building.Attributes.TryGetValue(UsageAttribute, out var usageValue) ? usageValue : string.Empty;

            if (usageHeights.TryGetValue(usageKey, out var usageBucket) && usageBucket.Count > 0)
            {
                building.HeightMeters = Median(usageBucket);
                building.HeightSource = HeightSourceUsageMedian;
                usageFallbacks++;
                continue;
            }

            if (globalHeights.Count > 0)
            {
                building.HeightMeters = Median(globalHeights);
                building.HeightSource = HeightSourceGlobalMedian;
                globalFallbacks++;
                continue;
            }

            conflicts.Add(new GeneratedMapPackageNotice(
                GeneratedMapPackageDiagnosticCodes.BuildingHeightUnresolved,
                $"Building '{building.SourceId}/{building.FeatureId}' has no valid '{HeightAttribute}' attribute and no usage or global median is available; its height cannot be resolved."));
        }
    }

    private static double? ParseHeight(IReadOnlyDictionary<string, string> attributes)
    {
        if (!attributes.TryGetValue(HeightAttribute, out var text)
            || !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var height)
            || !double.IsFinite(height)
            || height <= 0d)
        {
            return null;
        }

        return height;
    }

    private static double Median(List<double> values)
    {
        var sorted = values.ToArray();
        Array.Sort(sorted);
        var middle = sorted.Length / 2;

        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2d;
    }

    private static void SeatBuilding(
        BuildingSource building,
        LocalPart[] parts,
        int latticeWidth,
        int latticeHeight,
        int chunksX,
        int chunksY,
        Dictionary<(int Cx, int Cy), Chunk> chunkLookup,
        List<GeneratedMapPackageNotice> conflicts)
    {
        var minX = double.PositiveInfinity;
        var minY = double.PositiveInfinity;
        var maxX = double.NegativeInfinity;
        var maxY = double.NegativeInfinity;

        foreach (var part in parts)
        {
            foreach (var polygon in part.Polygons)
            {
                foreach (var point in polygon.Outer.Points)
                {
                    minX = Math.Min(minX, point.X);
                    minY = Math.Min(minY, point.Y);
                    maxX = Math.Max(maxX, point.X);
                    maxY = Math.Max(maxY, point.Y);
                }
            }
        }

        if (double.IsPositiveInfinity(minX))
        {
            building.SupportMinZ = 0d;
            building.SupportMaxZ = 0d;
            return;
        }

        var gxMin = ClampIndex(Math.Ceiling((minX - SampleSpacing) / SampleSpacing), latticeWidth - 1);
        var gxMax = ClampIndex(Math.Floor((maxX + SampleSpacing) / SampleSpacing), latticeWidth - 1);
        var gyMin = ClampIndex(Math.Ceiling((minY - SampleSpacing) / SampleSpacing), latticeHeight - 1);
        var gyMax = ClampIndex(Math.Floor((maxY + SampleSpacing) / SampleSpacing), latticeHeight - 1);
        var supportMin = double.PositiveInfinity;
        var supportMax = double.NegativeInfinity;

        for (var gy = gyMin; gy <= gyMax; gy++)
        {
            for (var gx = gxMin; gx <= gxMax; gx++)
            {
                if (!TryReadTerrainSample(gx, gy, latticeWidth, latticeHeight, chunksX, chunksY, chunkLookup, conflicts, out var value))
                {
                    return;
                }

                supportMin = Math.Min(supportMin, value);
                supportMax = Math.Max(supportMax, value);
            }
        }

        building.SupportMinZ = supportMin;
        building.SupportMaxZ = supportMax;
    }

    private static bool TryReadTerrainSample(
        int gx,
        int gy,
        int latticeWidth,
        int latticeHeight,
        int chunksX,
        int chunksY,
        Dictionary<(int Cx, int Cy), Chunk> chunkLookup,
        List<GeneratedMapPackageNotice> conflicts,
        out double value)
    {
        value = 0d;
        var chunkX = Math.Min(gx / IntervalsPerChunk, chunksX - 1);
        var chunkY = Math.Min(gy / IntervalsPerChunk, chunksY - 1);
        var coreWidth = Math.Min(CorePointsPerChunkAxis, latticeWidth - (chunkX * IntervalsPerChunk));
        var coreHeight = Math.Min(CorePointsPerChunkAxis, latticeHeight - (chunkY * IntervalsPerChunk));
        var storedWidth = coreWidth + 2;
        var expectedSamples = storedWidth * (coreHeight + 2);
        var chunk = chunkLookup[(chunkX, chunkY)];
        var samples = chunk.Heights.Samples;

        if (samples.Count != expectedSamples)
        {
            conflicts.Add(new GeneratedMapPackageNotice(
                GeneratedMapPackageDiagnosticCodes.BuildingConflict,
                $"Chunk ({chunkX}, {chunkY}) stores {samples.Count} terrain height samples; conservative-skirt seating expects {expectedSamples}."));
            return false;
        }

        var sample = samples[(((gy - (chunkY * IntervalsPerChunk)) + 1) * storedWidth) + ((gx - (chunkX * IntervalsPerChunk)) + 1)];

        if (!float.IsFinite(sample))
        {
            conflicts.Add(new GeneratedMapPackageNotice(
                GeneratedMapPackageDiagnosticCodes.BuildingConflict,
                $"Chunk ({chunkX}, {chunkY}) terrain height sample at lattice point ({gx}, {gy}) is not finite."));
            return false;
        }

        value = sample;
        return true;
    }

    private static double TerrainHeightAt(
        double x,
        double y,
        int latticeWidth,
        int latticeHeight,
        int chunksX,
        int chunksY,
        Dictionary<(int Cx, int Cy), Chunk> chunkLookup,
        List<GeneratedMapPackageNotice> conflicts)
    {
        var fx = x / SampleSpacing;
        var fy = y / SampleSpacing;
        var cellX = Math.Floor(fx);
        var cellY = Math.Floor(fy);
        var tx = fx - cellX;
        var ty = fy - cellY;
        var gx0 = ClampIndex(cellX, latticeWidth - 1);
        var gy0 = ClampIndex(cellY, latticeHeight - 1);
        var gx1 = Math.Min(gx0 + 1, latticeWidth - 1);
        var gy1 = Math.Min(gy0 + 1, latticeHeight - 1);

        if (!TryReadTerrainSample(gx0, gy0, latticeWidth, latticeHeight, chunksX, chunksY, chunkLookup, conflicts, out var h00)
            || !TryReadTerrainSample(gx1, gy0, latticeWidth, latticeHeight, chunksX, chunksY, chunkLookup, conflicts, out var h10)
            || !TryReadTerrainSample(gx0, gy1, latticeWidth, latticeHeight, chunksX, chunksY, chunkLookup, conflicts, out var h01)
            || !TryReadTerrainSample(gx1, gy1, latticeWidth, latticeHeight, chunksX, chunksY, chunkLookup, conflicts, out var h11))
        {
            return double.NaN;
        }

        var low = h00 + ((h10 - h00) * tx);
        var high = h01 + ((h11 - h01) * tx);
        return low + ((high - low) * ty);
    }

    // Feature geometry is already in game units; no origin or scale applies.
    private static IReadOnlyList<LocalPolygon> LocalPolygons(GeoGeometry geometry)
    {
        var polygons = new List<LocalPolygon>();
        CollectPolygons(geometry, polygons);
        return polygons;
    }

    private static void CollectPolygons(GeoGeometry geometry, List<LocalPolygon> polygons)
    {
        switch (geometry)
        {
            case GeoPolygon polygon:
                polygons.Add(ToLocalPolygon(polygon));
                break;
            case GeoMultiGeometry multi:
                foreach (var child in multi.Geometries)
                {
                    CollectPolygons(child, polygons);
                }

                break;
        }
    }

    private static LocalPolygon ToLocalPolygon(GeoPolygon polygon) =>
        new(
            ToLocalRing(polygon.OuterRing),
            polygon.InnerRings.Select(ToLocalRing).ToArray());

    private static LocalRing ToLocalRing(GeoRing ring)
    {
        var points = new List<LocalPoint>(ring.Positions.Count);

        foreach (var position in ring.Positions)
        {
            var point = new LocalPoint(position.Coordinate.X, position.Coordinate.Y);

            if (points.Count > 0 && Same(points[^1], point))
            {
                continue;
            }

            points.Add(point);
        }

        if (points.Count > 1 && Same(points[0], points[^1]))
        {
            points.RemoveAt(points.Count - 1);
        }

        return new LocalRing(points.ToArray());
    }

    private static string? RoofFailureReason(LocalPart part)
    {
        if (part.Geometry is not GeoPolygon)
        {
            return "multi-polygon";
        }

        var polygon = part.Polygons.Single();

        if (polygon.Inners.Count > 0)
        {
            return "holes";
        }

        var unique = UniqueRingVertices(polygon.Outer.Points);

        if (unique.Length < MinimumGableUniqueVertices)
        {
            return "too-few-vertices";
        }

        var hull = StripCollinear(unique);

        if (hull.Length < 3 || !AllCrossProductsSameSign(hull))
        {
            return "concave";
        }

        if (Math.Abs(SignedArea(hull)) < MinimumGableAreaGameUnits)
        {
            return "tiny-area";
        }

        return null;
    }

    private static void AppendPartTriangles(
        Dictionary<int, List<MeshTriangle>> buckets,
        BuildingSource building,
        LocalPart part,
        bool gabled,
        double baseZ,
        double eaveZ,
        double metersPerGameUnit,
        BuildingPartPartition? partition)
    {
        var wallVariant = building.MaterialVariant;
        var roofVariant = wallVariant + RoofVariantOffset;
        var wallTextureScale = metersPerGameUnit / GeneratedBuildingMaterialVariants.TextureTileMeters(wallVariant);
        var roofTextureScale = metersPerGameUnit / GeneratedBuildingMaterialVariants.TextureTileMeters(roofVariant);

        for (var polygonIndex = 0; polygonIndex < part.Polygons.Count; polygonIndex++)
        {
            var polygon = part.Polygons[polygonIndex];
            AppendWallRings(Bucket(buckets, wallVariant), polygon.Outer, outerRing: true, polygonIndex, ringIndex: 0, baseZ, eaveZ, wallTextureScale, partition);

            for (var innerIndex = 0; innerIndex < polygon.Inners.Count; innerIndex++)
            {
                AppendWallRings(Bucket(buckets, wallVariant), polygon.Inners[innerIndex], outerRing: false, polygonIndex, innerIndex + 1, baseZ, eaveZ, wallTextureScale, partition);
            }

            if (gabled)
            {
                AppendGableRoof(Bucket(buckets, roofVariant), Bucket(buckets, wallVariant), polygon, eaveZ, roofTextureScale, wallTextureScale, partition);
            }
            else
            {
                AppendFlatRoof(Bucket(buckets, roofVariant), polygon, eaveZ, roofTextureScale, partition);
            }
        }
    }

    private static List<MeshTriangle> Bucket(Dictionary<int, List<MeshTriangle>> buckets, int variant)
    {
        if (!buckets.TryGetValue(variant, out var triangles))
        {
            triangles = [];
            buckets.Add(variant, triangles);
        }

        return triangles;
    }

    private static BuildingKitDetails PlaceBuildingKit(
        BuildingSource building,
        LocalPart[] parts,
        bool gabled,
        double eaveZ,
        double metersPerGameUnit,
        double verticalExaggeration,
        int latticeWidth,
        int latticeHeight,
        int chunksX,
        int chunksY,
        Dictionary<(int Cx, int Cy), Chunk> chunkLookup,
        List<GeneratedMapPackageNotice> conflicts,
        BuildingKitTotals totals)
    {
        var mainPartIndex = 0;
        var mainPartArea = OuterRingArea(parts[0]);

        for (var index = 1; index < parts.Length; index++)
        {
            var area = OuterRingArea(parts[index]);

            if (area > mainPartArea)
            {
                mainPartArea = area;
                mainPartIndex = index;
            }
        }

        var mainPart = parts[mainPartIndex];
        var doorPolygonIndex = 0;
        var doorPolygonArea = mainPart.Polygons.Count > 0 ? Math.Abs(SignedArea(mainPart.Polygons[0].Outer.Points)) : 0d;

        for (var index = 1; index < mainPart.Polygons.Count; index++)
        {
            var area = Math.Abs(SignedArea(mainPart.Polygons[index].Outer.Points));

            if (area > doorPolygonArea)
            {
                doorPolygonArea = area;
                doorPolygonIndex = index;
            }
        }

        Func<double, double, double> ground = (x, y) => TerrainHeightAt(x, y, latticeWidth, latticeHeight, chunksX, chunksY, chunkLookup, conflicts);
        var doorPolygon = mainPart.Polygons.Count > 0 ? mainPart.Polygons[doorPolygonIndex] : null;
        var door = GeneratedBuildingKit.PlaceDoor(
            doorPolygon is { } polygon ? KitRing(polygon.Outer.Points) : [],
            metersPerGameUnit,
            verticalExaggeration,
            eaveZ,
            ground);

        if (door.SkipReason is { } doorSkip)
        {
            CountSkip(totals.DoorSkips, doorSkip);
        }
        else
        {
            totals.Doors++;
            totals.Triangles += 2;
        }

        GeneratedBuildingKitChimney chimney;

        if (!gabled || doorPolygon is null)
        {
            chimney = new GeneratedBuildingKitChimney([], GeneratedBuildingKit.SkipRoofNotGabled);
        }
        else
        {
            var hull = StripCollinear(UniqueRingVertices(doorPolygon.Outer.Points));
            chimney = TryCreateRoofFrame(hull, eaveZ, out var frame)
                ? GeneratedBuildingKit.PlaceChimney(frame, KitRing(hull), metersPerGameUnit, verticalExaggeration)
                : new GeneratedBuildingKitChimney([], GeneratedBuildingKit.SkipRoofNotGabled);
        }

        if (chimney.SkipReason is { } chimneySkip)
        {
            CountSkip(totals.ChimneySkips, chimneySkip);
        }
        else
        {
            totals.Chimneys++;
            totals.Triangles += 2 * chimney.Faces.Count;
        }

        var windowQuadsByPart = new List<GeneratedBuildingKitQuad>[parts.Length];

        for (var partIndex = 0; partIndex < parts.Length; partIndex++)
        {
            var quads = new List<GeneratedBuildingKitQuad>();

            for (var polygonIndex = 0; polygonIndex < parts[partIndex].Polygons.Count; polygonIndex++)
            {
                var withDoor = partIndex == mainPartIndex && polygonIndex == doorPolygonIndex ? door : null;
                var windows = GeneratedBuildingKit.PlaceWindows(
                    KitRing(parts[partIndex].Polygons[polygonIndex].Outer.Points),
                    building.HeightMeters,
                    metersPerGameUnit,
                    verticalExaggeration,
                    building.SupportMaxZ,
                    withDoor);
                quads.AddRange(windows.Quads);

                foreach (var (reason, count) in windows.Skips)
                {
                    CountSkip(totals.WindowSkips, reason, count);
                }
            }

            windowQuadsByPart[partIndex] = quads;
            totals.Windows += quads.Count;
            totals.Triangles += 2 * quads.Count;
        }

        return new BuildingKitDetails
        {
            MainPartIndex = mainPartIndex,
            WindowQuadsByPart = windowQuadsByPart,
            DoorQuad = door.Quad,
            ChimneyFaces = chimney.Faces,
        };
    }

    private static void AppendPartKitTriangles(
        Dictionary<int, List<MeshTriangle>> buckets,
        int partIndex,
        BuildingKitDetails kit,
        BuildingPartPartition? partition)
    {
        AppendKitQuads(Bucket(buckets, GeneratedBuildingMaterialVariants.KitWindowVariant), kit.WindowQuadsByPart[partIndex], partition);

        if (partIndex != kit.MainPartIndex)
        {
            return;
        }

        if (kit.DoorQuad is { } doorQuad)
        {
            AppendKitQuads(Bucket(buckets, GeneratedBuildingMaterialVariants.KitDoorVariant), [doorQuad], partition);
        }

        AppendKitQuads(Bucket(buckets, GeneratedBuildingMaterialVariants.KitChimneyVariant), kit.ChimneyFaces, partition);
    }

    // A quad's triangles belong to the section holding the mean of its six triangle vertices; quads are never clipped.
    private static void AppendKitQuads(List<MeshTriangle> triangles, IReadOnlyList<GeneratedBuildingKitQuad> quads, BuildingPartPartition? partition)
    {
        foreach (var quad in quads)
        {
            var pieces = quad.Triangles();
            var section = 0;

            if (partition is not null)
            {
                var sumX = 0d;
                var sumY = 0d;
                var sumZ = 0d;

                foreach (var (a, b, c) in pieces)
                {
                    sumX += a.X + b.X + c.X;
                    sumY += a.Y + b.Y + c.Y;
                    sumZ += a.Z + b.Z + c.Z;
                }

                section = partition.SectionForPoint(sumX / 6d, sumY / 6d, sumZ / 6d);
            }

            foreach (var (a, b, c) in pieces)
            {
                triangles.Add(new MeshTriangle(a, b, c, section));
            }
        }
    }

    private static double OuterRingArea(LocalPart part) =>
        part.Polygons.Sum(polygon => Math.Abs(SignedArea(polygon.Outer.Points)));

    private static GeneratedBuildingKitPoint[] KitRing(LocalPoint[] points) =>
        points.Select(point => new GeneratedBuildingKitPoint(point.X, point.Y)).ToArray();

    private static void CountSkip(SortedDictionary<string, int> skips, string reason, int count = 1) =>
        skips[reason] = skips.GetValueOrDefault(reason) + count;

    private static void AppendWallRings(
        List<MeshTriangle> triangles,
        LocalRing ring,
        bool outerRing,
        int polygonIndex,
        int ringIndex,
        double baseZ,
        double eaveZ,
        double textureScale,
        BuildingPartPartition? partition)
    {
        var points = OrientRing(ring.Points, counterClockwise: outerRing);
        var count = points.Length;

        if (count < 2)
        {
            return;
        }

        var arcLength = 0d;
        for (var index = 0; index < count; index++)
        {
            var start = points[index];
            var end = points[(index + 1) % count];

            if (Same(start, end))
            {
                continue;
            }

            var dx = end.X - start.X;
            var dy = end.Y - start.Y;
            var edgeLength = Math.Sqrt((dx * dx) + (dy * dy));
            var scale = 1d / edgeLength;
            var normalX = dy * scale;
            var normalY = -dx * scale;

            if (partition is null)
            {
                var startU = arcLength * textureScale;
                var endU = (arcLength + edgeLength) * textureScale;
                var topV = (eaveZ - baseZ) * textureScale;
                var baseVertex = new BuildingVertex(start.X, start.Y, baseZ, normalX, normalY, 0d, startU, 0d);
                var startTop = new BuildingVertex(start.X, start.Y, eaveZ, normalX, normalY, 0d, startU, topV);
                var endTop = new BuildingVertex(end.X, end.Y, eaveZ, normalX, normalY, 0d, endU, topV);
                var endBase = new BuildingVertex(end.X, end.Y, baseZ, normalX, normalY, 0d, endU, 0d);
                triangles.Add(new MeshTriangle(baseVertex, endTop, startTop));
                triangles.Add(new MeshTriangle(baseVertex, endBase, endTop));
            }
            else
            {
                partition.AppendWallEdge(triangles, new WallEdge(polygonIndex, ringIndex, index), start.X, start.Y, end.X, end.Y, normalX, normalY, arcLength, edgeLength, textureScale);
            }

            arcLength += edgeLength;
        }
    }

    private static void AppendFlatRoof(List<MeshTriangle> triangles, LocalPolygon polygon, double eaveZ, double textureScale, BuildingPartPartition? partition)
    {
        var factory = GeometryFactory.Default;
        var shell = factory.CreateLinearRing(ClosedCoordinates(polygon.Outer.Points, counterClockwise: true));
        var holes = polygon.Inners
            .Select(ring => factory.CreateLinearRing(ClosedCoordinates(ring.Points, counterClockwise: false)))
            .ToArray();
        var triangulation = PolygonTriangulator.Triangulate(factory.CreatePolygon(shell, holes));

        if (triangulation is not GeometryCollection trianglesGeometry)
        {
            return;
        }

        foreach (var triangle in trianglesGeometry.Geometries.OfType<Polygon>())
        {
            var coordinates = triangle.Coordinates;

            if (coordinates.Length < 4)
            {
                continue;
            }

            AppendFlatRoofTriangle(
                triangles,
                coordinates[0].X,
                coordinates[0].Y,
                coordinates[1].X,
                coordinates[1].Y,
                coordinates[2].X,
                coordinates[2].Y,
                eaveZ,
                textureScale,
                partition);
        }
    }

    private static void AppendFlatRoofTriangle(
        List<MeshTriangle> triangles,
        double ax,
        double ay,
        double bx,
        double by,
        double cx,
        double cy,
        double z,
        double textureScale,
        BuildingPartPartition? partition)
    {
        var crossZ = ((bx - ax) * (cy - ay)) - ((by - ay) * (cx - ax));

        if (crossZ == 0d)
        {
            return;
        }

        if (crossZ < 0d)
        {
            (bx, cx) = (cx, bx);
            (by, cy) = (cy, by);
        }

        EmitRoofTriangle(
            triangles,
            partition,
            new BuildingVertex(ax, ay, z, 0d, 0d, 1d, ax * textureScale, ay * textureScale),
            new BuildingVertex(bx, by, z, 0d, 0d, 1d, bx * textureScale, by * textureScale),
            new BuildingVertex(cx, cy, z, 0d, 0d, 1d, cx * textureScale, cy * textureScale));
    }

    // Unpartitioned meshes keep one triangle per emitted face; partitioned meshes clip the face to its section cells.
    private static void EmitRoofTriangle(List<MeshTriangle> triangles, BuildingPartPartition? partition, BuildingVertex a, BuildingVertex b, BuildingVertex c)
    {
        if (partition is null)
        {
            triangles.Add(new MeshTriangle(a, b, c));
            return;
        }

        partition.AppendRoofTriangle(triangles, a, b, c);
    }

    private static Coordinate[] ClosedCoordinates(LocalPoint[] points, bool counterClockwise)
    {
        var ordered = OrientRing(points, counterClockwise);
        var coordinates = new Coordinate[ordered.Length + 1];

        for (var index = 0; index < ordered.Length; index++)
        {
            coordinates[index] = new Coordinate(ordered[index].X, ordered[index].Y);
        }

        coordinates[ordered.Length] = new Coordinate(ordered[0].X, ordered[0].Y);
        return coordinates;
    }

    private static void AppendGableRoof(
        List<MeshTriangle> roofTriangles,
        List<MeshTriangle> wallTriangles,
        LocalPolygon polygon,
        double eaveZ,
        double roofTextureScale,
        double wallTextureScale,
        BuildingPartPartition? partition)
    {
        var hull = StripCollinear(UniqueRingVertices(polygon.Outer.Points));

        if (hull.Length < 3)
        {
            return;
        }

        var centroid = AreaCentroid(hull);
        var axis = LongerMinimumRectangleAxis(hull);
        var perpendicular = new LocalPoint(-axis.Y, axis.X);
        var across = new double[hull.Length];
        var maxPerpendicular = 0d;

        for (var index = 0; index < hull.Length; index++)
        {
            var dx = hull[index].X - centroid.X;
            var dy = hull[index].Y - centroid.Y;
            across[index] = (dx * perpendicular.X) + (dy * perpendicular.Y);
            maxPerpendicular = Math.Max(maxPerpendicular, Math.Abs(across[index]));
        }

        var ridgeZ = eaveZ + (Math.Tan(GableSlopeRadians) * maxPerpendicular);
        var (nodes, gableEnds) = BuildRoofNodes(hull, across, eaveZ, ridgeZ);

        var ridgeIndices = new List<int>(2);

        for (var index = 0; index < nodes.Count; index++)
        {
            if (nodes[index].Z == ridgeZ)
            {
                ridgeIndices.Add(index);
            }
        }

        // A convex footprint crosses the ridge line exactly twice; anything else is kept closed as a flat roof.
        if (ridgeIndices.Count != 2)
        {
            AppendFlatRoof(roofTriangles, polygon, eaveZ, roofTextureScale, partition);
            return;
        }

        var first = ridgeIndices[0];
        var second = ridgeIndices[1];
        var chainA = nodes.GetRange(first, second - first + 1);
        var chainB = nodes.GetRange(second, nodes.Count - second);
        chainB.AddRange(nodes.GetRange(0, first + 1));

        if (ChainEdgeKey(chainB, eaveZ) < ChainEdgeKey(chainA, eaveZ))
        {
            (chainA, chainB) = (chainB, chainA);
        }

        AppendChainRoof(roofTriangles, chainA, eaveZ, ridgeZ, roofTextureScale, partition);
        AppendChainRoof(roofTriangles, chainB, eaveZ, ridgeZ, roofTextureScale, partition);
        var hullOrientation = SignedArea(hull) >= 0d ? 1d : -1d;

        var orderedGableEnds = gableEnds
            .OrderBy(gable => ((gable.Apex.X - centroid.X) * axis.X) + ((gable.Apex.Y - centroid.Y) * axis.Y))
            .ThenBy(gable => gable.EdgeIndex);

        foreach (var gable in orderedGableEnds)
        {
            var edge = gable.EdgeIndex;
            var p = hull[edge];
            var q = hull[(edge + 1) % hull.Length];
            var closingEdge = edge == hull.Length - 1;
            var edgeLength = Math.Sqrt(((q.X - p.X) * (q.X - p.X)) + ((q.Y - p.Y) * (q.Y - p.Y)));
            var outwardX = hullOrientation * (q.Y - p.Y) / edgeLength;
            var outwardY = -hullOrientation * (q.X - p.X) / edgeLength;
            AppendGableEndTriangle(
                wallTriangles,
                closingEdge ? q : p,
                gable.Apex,
                closingEdge ? p : q,
                eaveZ,
                ridgeZ,
                centroid,
                wallTextureScale,
                partition,
                outwardX,
                outwardY);
        }
    }

    private static (List<RoofNode> Nodes, List<GableEnd> GableEnds) BuildRoofNodes(LocalPoint[] hull, double[] across, double eaveZ, double ridgeZ)
    {
        var nodes = new List<RoofNode>(hull.Length + 2);
        var gableEnds = new List<GableEnd>(4);

        for (var index = 0; index < hull.Length; index++)
        {
            var next = (index + 1) % hull.Length;
            var here = across[index];
            var there = across[next];

            if (here == 0d)
            {
                nodes.Add(new RoofNode(hull[index], ridgeZ, index));
                gableEnds.Add(new GableEnd((index - 1 + hull.Length) % hull.Length, hull[index]));
                gableEnds.Add(new GableEnd(index, hull[index]));
            }
            else
            {
                nodes.Add(new RoofNode(hull[index], eaveZ, index));
            }

            if (here == 0d || there == 0d || (here > 0d) == (there > 0d))
            {
                continue;
            }

            var fraction = here / (here - there);
            var crossing = new LocalPoint(
                hull[index].X + ((hull[next].X - hull[index].X) * fraction),
                hull[index].Y + ((hull[next].Y - hull[index].Y) * fraction));
            nodes.Add(new RoofNode(crossing, ridgeZ, -1));
            gableEnds.Add(new GableEnd(index, crossing));
        }

        return (nodes, gableEnds);
    }

    private static bool TryCreateRoofFrame(LocalPoint[] hull, double eaveZ, out GeneratedBuildingKitRoofFrame frame)
    {
        frame = new GeneratedBuildingKitRoofFrame(default, default, default, 0d, 0d, 0d, 0d, 0d);

        if (hull.Length < 3)
        {
            return false;
        }

        var origin = AreaCentroid(hull);
        var axis = LongerMinimumRectangleAxis(hull);
        var perpendicular = new LocalPoint(-axis.Y, axis.X);
        var across = new double[hull.Length];
        var tMax = 0d;

        for (var index = 0; index < hull.Length; index++)
        {
            var dx = hull[index].X - origin.X;
            var dy = hull[index].Y - origin.Y;
            across[index] = (dx * perpendicular.X) + (dy * perpendicular.Y);
            tMax = Math.Max(tMax, Math.Abs(across[index]));
        }

        var ridgeZ = eaveZ + (Math.Tan(GableSlopeRadians) * tMax);
        var (nodes, _) = BuildRoofNodes(hull, across, eaveZ, ridgeZ);
        var ridgeCount = 0;
        double ridgeUMin = 0d;
        double ridgeUMax = 0d;

        for (var index = 0; index < nodes.Count; index++)
        {
            if (nodes[index].Z != ridgeZ)
            {
                continue;
            }

            var u = ((nodes[index].Point.X - origin.X) * axis.X) + ((nodes[index].Point.Y - origin.Y) * axis.Y);
            ridgeCount++;
            ridgeUMin = ridgeCount == 1 ? u : Math.Min(ridgeUMin, u);
            ridgeUMax = ridgeCount == 1 ? u : Math.Max(ridgeUMax, u);
        }

        if (ridgeCount != 2)
        {
            return false;
        }

        frame = new GeneratedBuildingKitRoofFrame(
            new GeneratedBuildingKitPoint(origin.X, origin.Y),
            new GeneratedBuildingKitPoint(axis.X, axis.Y),
            new GeneratedBuildingKitPoint(perpendicular.X, perpendicular.Y),
            ridgeUMin,
            ridgeUMax,
            tMax,
            ridgeZ,
            Math.Tan(GableSlopeRadians));
        return true;
    }

    private static int ChainEdgeKey(List<RoofNode> chain, double eaveZ)
    {
        for (var index = 0; index + 1 < chain.Count; index++)
        {
            if (chain[index].Z == eaveZ && chain[index + 1].Z == eaveZ)
            {
                return chain[index].HullIndex;
            }
        }

        return int.MaxValue;
    }

    // Chain is [ridge, eave..., ridge]; the eave run is fanned from the far ridge node.
    private static void AppendChainRoof(List<MeshTriangle> triangles, List<RoofNode> chain, double eaveZ, double ridgeZ, double textureScale, BuildingPartPartition? partition)
    {
        var start = chain[0];
        var end = chain[^1];
        var eaveSteps = chain.Count - 2;

        if (eaveSteps <= 0)
        {
            return;
        }

        for (var index = eaveSteps - 1; index >= 1; index--)
        {
            AppendUpwardTriangle(triangles, At(chain[index].Point, eaveZ, textureScale), At(chain[index + 1].Point, eaveZ, textureScale), At(end.Point, ridgeZ, textureScale), partition);
        }

        AppendUpwardTriangle(triangles, At(chain[1].Point, eaveZ, textureScale), At(end.Point, ridgeZ, textureScale), At(start.Point, ridgeZ, textureScale), partition);
    }

    private static void AppendGableEndTriangle(
        List<MeshTriangle> triangles,
        LocalPoint start,
        LocalPoint apex,
        LocalPoint end,
        double eaveZ,
        double ridgeZ,
        LocalPoint centroid,
        double textureScale,
        BuildingPartPartition? partition,
        double outwardX,
        double outwardY)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var edgeLength = Math.Sqrt((dx * dx) + (dy * dy));
        var dirX = dx / edgeLength;
        var dirY = dy / edgeLength;
        BuildingVertex Vertex(LocalPoint point, double z) => new(point.X, point.Y, z, 0d, 0d, 0d, (((point.X - start.X) * dirX) + ((point.Y - start.Y) * dirY)) * textureScale, (z - eaveZ) * textureScale);
        var a = Vertex(start, eaveZ);
        var b = Vertex(apex, ridgeZ);
        var c = Vertex(end, eaveZ);
        var cross = Cross3(a, b, c);
        var lengthSquared = (cross.X * cross.X) + (cross.Y * cross.Y) + (cross.Z * cross.Z);

        if (lengthSquared <= 0d)
        {
            return;
        }

        // Facing is judged against the footprint centroid, so every hull edge and either winding gets an outward end.
        var awayX = ((a.X + c.X) / 2d) - centroid.X;
        var awayY = ((a.Y + c.Y) / 2d) - centroid.Y;

        if ((cross.X * awayX) + (cross.Y * awayY) < 0d)
        {
            (b, c) = (c, b);
            cross = (-cross.X, -cross.Y, -cross.Z);
        }

        var scale = 1d / Math.Sqrt(lengthSquared);
        var v0 = WithNormal(a, cross.X * scale, cross.Y * scale, cross.Z * scale);
        var v1 = WithNormal(b, cross.X * scale, cross.Y * scale, cross.Z * scale);
        var v2 = WithNormal(c, cross.X * scale, cross.Y * scale, cross.Z * scale);

        if (partition is null)
        {
            triangles.Add(new MeshTriangle(v0, v1, v2));
            return;
        }

        partition.AppendGableEndTriangle(triangles, v0, v1, v2, start.X, start.Y, end.X, end.Y, outwardX, outwardY);
    }

    private static void AppendUpwardTriangle(List<MeshTriangle> triangles, BuildingVertex a, BuildingVertex b, BuildingVertex c, BuildingPartPartition? partition)
    {
        var cross = Cross3(a, b, c);
        var lengthSquared = (cross.X * cross.X) + (cross.Y * cross.Y) + (cross.Z * cross.Z);

        if (lengthSquared <= 0d)
        {
            return;
        }

        if (cross.Z < 0d)
        {
            (b, c) = (c, b);
            cross = (-cross.X, -cross.Y, -cross.Z);
        }

        var scale = 1d / Math.Sqrt(lengthSquared);
        EmitRoofTriangle(
            triangles,
            partition,
            WithNormal(a, cross.X * scale, cross.Y * scale, cross.Z * scale),
            WithNormal(b, cross.X * scale, cross.Y * scale, cross.Z * scale),
            WithNormal(c, cross.X * scale, cross.Y * scale, cross.Z * scale));
    }

    private static BuildingVertex At(LocalPoint point, double z, double textureScale) => new(point.X, point.Y, z, 0d, 0d, 0d, point.X * textureScale, point.Y * textureScale);

    private static BuildingVertex WithNormal(BuildingVertex vertex, double normalX, double normalY, double normalZ) =>
        new(vertex.X, vertex.Y, vertex.Z, normalX, normalY, normalZ, vertex.U, vertex.V);

    private static (double X, double Y, double Z) Cross3(BuildingVertex a, BuildingVertex b, BuildingVertex c)
    {
        var ux = b.X - a.X;
        var uy = b.Y - a.Y;
        var uz = b.Z - a.Z;
        var vx = c.X - a.X;
        var vy = c.Y - a.Y;
        var vz = c.Z - a.Z;

        return ((uy * vz) - (uz * vy), (uz * vx) - (ux * vz), (ux * vy) - (uy * vx));
    }

    private static LocalPoint[] UniqueRingVertices(LocalPoint[] points)
    {
        var kept = new List<LocalPoint>(points.Length);

        foreach (var point in points)
        {
            if (kept.Count > 0 && Same(kept[^1], point))
            {
                continue;
            }

            kept.Add(point);
        }

        if (kept.Count > 1 && Same(kept[0], kept[^1]))
        {
            kept.RemoveAt(kept.Count - 1);
        }

        return [.. kept];
    }

    private static LocalPoint[] StripCollinear(LocalPoint[] ring)
    {
        var current = ring;

        while (current.Length >= 3)
        {
            var kept = new List<LocalPoint>(current.Length);
            var changed = false;

            for (var index = 0; index < current.Length; index++)
            {
                var before = current[(index - 1 + current.Length) % current.Length];
                var after = current[(index + 1) % current.Length];

                if (Cross2(before, current[index], after) == 0d)
                {
                    changed = true;
                    continue;
                }

                kept.Add(current[index]);
            }

            if (kept.Count < 3)
            {
                return [];
            }

            var next = kept.ToArray();

            if (!changed)
            {
                return next;
            }

            current = next;
        }

        return current;
    }

    private static bool AllCrossProductsSameSign(LocalPoint[] ring)
    {
        var count = ring.Length;
        var sign = 0;

        for (var index = 0; index < count; index++)
        {
            var cross = Cross2(ring[(index - 1 + count) % count], ring[index], ring[(index + 1) % count]);

            if (cross > 0d)
            {
                if (sign < 0)
                {
                    return false;
                }

                sign = 1;
            }
            else if (cross < 0d)
            {
                if (sign > 0)
                {
                    return false;
                }

                sign = -1;
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    private static LocalPoint LongerMinimumRectangleAxis(LocalPoint[] hull)
    {
        var bestArea = double.PositiveInfinity;
        var bestU = new LocalPoint(1d, 0d);
        var bestWidthU = 0d;
        var bestWidthV = 0d;

        for (var index = 0; index < hull.Length; index++)
        {
            var edgeEnd = hull[(index + 1) % hull.Length];
            var dx = edgeEnd.X - hull[index].X;
            var dy = edgeEnd.Y - hull[index].Y;
            var length = Math.Sqrt((dx * dx) + (dy * dy));

            if (length <= 0d)
            {
                continue;
            }

            var u = new LocalPoint(dx / length, dy / length);
            var v = new LocalPoint(-u.Y, u.X);
            double minU = double.PositiveInfinity;
            double maxU = double.NegativeInfinity;
            double minV = double.PositiveInfinity;
            double maxV = double.NegativeInfinity;

            foreach (var point in hull)
            {
                var pu = (point.X * u.X) + (point.Y * u.Y);
                var pv = (point.X * v.X) + (point.Y * v.Y);
                minU = Math.Min(minU, pu);
                maxU = Math.Max(maxU, pu);
                minV = Math.Min(minV, pv);
                maxV = Math.Max(maxV, pv);
            }

            var area = (maxU - minU) * (maxV - minV);

            if (area < bestArea)
            {
                bestArea = area;
                bestU = u;
                bestWidthU = maxU - minU;
                bestWidthV = maxV - minV;
            }
        }

        var axis = bestWidthU >= bestWidthV ? bestU : new LocalPoint(-bestU.Y, bestU.X);

        if (axis.X < 0d || (axis.X == 0d && axis.Y < 0d))
        {
            axis = new LocalPoint(-axis.X, -axis.Y);
        }

        return axis;
    }

    private static LocalPoint AreaCentroid(LocalPoint[] points)
    {
        var areaTwice = 0d;
        var centroidX = 0d;
        var centroidY = 0d;
        var count = points.Length;

        for (var index = 0; index < count; index++)
        {
            var p = points[index];
            var q = points[(index + 1) % count];
            var cross = (p.X * q.Y) - (q.X * p.Y);
            areaTwice += cross;
            centroidX += (p.X + q.X) * cross;
            centroidY += (p.Y + q.Y) * cross;
        }

        if (areaTwice == 0d)
        {
            var sumX = 0d;
            var sumY = 0d;

            foreach (var point in points)
            {
                sumX += point.X;
                sumY += point.Y;
            }

            return new LocalPoint(sumX / points.Length, sumY / points.Length);
        }

        return new LocalPoint(centroidX / (3d * areaTwice), centroidY / (3d * areaTwice));
    }

    private static (double X, double Y) FirstPolygonCentroid(IReadOnlyList<LocalPolygon> polygons)
    {
        if (polygons.Count == 0)
        {
            return (0d, 0d);
        }

        var points = polygons[0].Outer.Points;

        if (points.Length == 0)
        {
            return (0d, 0d);
        }

        var areaTwice = 0d;
        var centroidX = 0d;
        var centroidY = 0d;

        for (var index = 0; index < points.Length; index++)
        {
            var p = points[index];
            var q = points[(index + 1) % points.Length];
            var cross = (p.X * q.Y) - (q.X * p.Y);
            areaTwice += cross;
            centroidX += (p.X + q.X) * cross;
            centroidY += (p.Y + q.Y) * cross;
        }

        if (areaTwice == 0d)
        {
            var sumX = 0d;
            var sumY = 0d;

            foreach (var point in points)
            {
                sumX += point.X;
                sumY += point.Y;
            }

            return (sumX / points.Length, sumY / points.Length);
        }

        return (centroidX / (3d * areaTwice), centroidY / (3d * areaTwice));
    }

    private static LocalPoint[] OrientRing(LocalPoint[] points, bool counterClockwise)
    {
        var area = SignedArea(points);
        var flip = counterClockwise ? area < 0d : area > 0d;
        return flip ? points.Reverse().ToArray() : points;
    }

    private static double SignedArea(LocalPoint[] points)
    {
        var sum = 0d;
        var count = points.Length;

        for (var index = 0; index < count; index++)
        {
            var p = points[index];
            var q = points[(index + 1) % count];
            sum += (p.X * q.Y) - (q.X * p.Y);
        }

        return sum / 2d;
    }

    private static double Cross2(LocalPoint before, LocalPoint current, LocalPoint after)
    {
        var dx1 = current.X - before.X;
        var dy1 = current.Y - before.Y;
        var dx2 = after.X - current.X;
        var dy2 = after.Y - current.Y;

        return (dx1 * dy2) - (dy1 * dx2);
    }

    private static bool Same(LocalPoint left, LocalPoint right) => left.X == right.X && left.Y == right.Y;

    private static int ClampIndex(double value, int max) => (int)Math.Clamp(value, 0d, (double)max);

    private static int MaterialVariantOf(string sourceId, string featureId)
    {
        const uint OffsetBasis = 2166136261u;
        const uint Prime = 16777619u;
        var hash = OffsetBasis;

        foreach (var octet in Encoding.UTF8.GetBytes($"{sourceId}/{featureId}"))
        {
            unchecked
            {
                hash = (hash ^ octet) * Prime;
            }
        }

        return (int)(hash % 4);
    }

    private readonly record struct LocalPoint(double X, double Y);

    private readonly record struct RoofNode(LocalPoint Point, double Z, int HullIndex);

    private readonly record struct GableEnd(int EdgeIndex, LocalPoint Apex);

    private readonly record struct LocalRing(LocalPoint[] Points);

    private sealed record LocalPolygon(LocalRing Outer, IReadOnlyList<LocalRing> Inners);

    private sealed record LocalPart(string StableId, GeoGeometry Geometry, IReadOnlyList<LocalPolygon> Polygons);

    private readonly record struct TriangleRun(int Variant, int Start, int Count);

    private sealed record PendingSection(
        string Id,
        BuildingSectionKind Kind,
        int CellX,
        int CellY,
        int Storey,
        IReadOnlyList<BuildingLatticeCell> MaskCells,
        IReadOnlyList<TriangleRun> Runs);

    private sealed record PendingPart(
        string StableId,
        VectorGeometry Footprint,
        int ChunkX,
        int ChunkY,
        IReadOnlyList<TriangleRun> Runs,
        IReadOnlyList<PendingSection> Sections);

    private sealed record PendingStructure(
        int StoreyCount,
        double StoreyHeight,
        double CellSize,
        BuildingMaterialClass MaterialClass,
        string MaterialRule,
        IReadOnlyList<BuildingStructureElement> Elements);

    private sealed record PendingBuilding(BuildingSource Building, double BaseZ, double EaveZ, IReadOnlyList<PendingPart> Parts, PendingStructure? Structure, IReadOnlyList<BuildingLatticeCell> Claims);

    private sealed class BuildingKitDetails
    {
        public int MainPartIndex { get; init; }

        public List<GeneratedBuildingKitQuad>[] WindowQuadsByPart { get; init; } = [];

        public GeneratedBuildingKitQuad? DoorQuad { get; init; }

        public IReadOnlyList<GeneratedBuildingKitQuad> ChimneyFaces { get; init; } = [];
    }

    private sealed class BuildingKitTotals
    {
        public int Doors { get; set; }

        public int Windows { get; set; }

        public int Chimneys { get; set; }

        public int Triangles { get; set; }

        public SortedDictionary<string, int> DoorSkips { get; } = new(StringComparer.Ordinal);

        public SortedDictionary<string, int> WindowSkips { get; } = new(StringComparer.Ordinal);

        public SortedDictionary<string, int> ChimneySkips { get; } = new(StringComparer.Ordinal);

        public GeneratedBuildingKitPlacementSummary Summary() =>
            new(Doors, Windows, Chimneys, Triangles, DoorSkips, WindowSkips, ChimneySkips);
    }

    private sealed record BuildingPartSource(
        string StableId,
        string SourceId,
        string FeatureId,
        IReadOnlyDictionary<string, string> Attributes,
        GeoGeometry Geometry,
        string GeometryText,
        bool EdgeCut,
        bool RetainClipped);

    private sealed class BuildingSource(string sourceId, string featureId, IReadOnlyDictionary<string, string> attributes)
    {
        public string SourceId { get; } = sourceId;

        public string FeatureId { get; } = featureId;

        public IReadOnlyDictionary<string, string> Attributes { get; } = attributes;

        public List<BuildingPartSource> Parts { get; } = [];

        public double HeightMeters { get; set; }

        public string HeightSource { get; set; } = string.Empty;

        public double HeightGameUnits { get; set; }

        public double SupportMinZ { get; set; }

        public double SupportMaxZ { get; set; }

        public string RoofRule { get; set; } = FlatRoofRule;

        public string? RoofFallbackReason { get; set; }

        public int MaterialVariant { get; set; }
    }
}
