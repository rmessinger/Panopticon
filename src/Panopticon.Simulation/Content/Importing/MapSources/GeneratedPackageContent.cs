#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Data.Map;
using Panopticon.Logic.Map;

namespace Panopticon.Content.Importing.MapSources;

/// <summary>
/// Package-only members retained with a document so SavePackage can re-emit them: chunk
/// materials, masks, and imagery, geospatial transform, nodata policy, blend, vector layers,
/// buildings, terrain overlays, and the mapped waypoints the editor does not materialize. Every package open
/// captures the members the package carries; a package without such members captures null and
/// opens and saves exactly as before.
/// </summary>
public sealed class GeneratedPackageContent
{
    private const double LatticeSpacingGameUnits = 10;

    private const string WaypointNameProperty = "waypointName";

    private const string Remedy = "Undo the conflicting edit or re-import; Save As Package is refused so retained generated layers are neither dropped nor written stale.";

    private GeneratedPackageContent(
        int latticeWidth,
        int latticeHeight,
        int border,
        IReadOnlyDictionary<ChunkKey, Chunk> chunks,
        GeospatialTransform? geospatialTransform,
        MapNodataPolicy nodataPolicy,
        BlendModel blend,
        VectorLayerSet? vectorLayers,
        BuildingLayerSet? buildings,
        TerrainOverlayLayerSet? terrainOverlays,
        WaypointSet? waypoints,
        ushort[,]? tilesAtOpen,
        bool[,]? impassabilityAtOpen,
        ushort[,] elevationsAtOpen,
        RetainedSection? sidesListAtOpen,
        byte[]? sidesListBaselineAtOpen,
        bool sidesListNamesAuthoritative)
    {
        LatticeWidth = latticeWidth;
        LatticeHeight = latticeHeight;
        Border = border;
        Chunks = chunks;
        GeospatialTransform = geospatialTransform;
        NodataPolicy = nodataPolicy;
        Blend = blend;
        VectorLayers = vectorLayers;
        Buildings = buildings;
        TerrainOverlays = terrainOverlays;
        Waypoints = waypoints;
        TilesAtOpen = tilesAtOpen;
        ImpassabilityAtOpen = impassabilityAtOpen;
        ElevationsAtOpen = elevationsAtOpen;
        SidesListAtOpen = sidesListAtOpen;
        SidesListBaselineAtOpen = sidesListBaselineAtOpen;
        SidesListNamesAuthoritative = sidesListNamesAuthoritative;
    }

    public int LatticeWidth { get; }

    public int LatticeHeight { get; }

    public int Border { get; }

    /// <summary>Defensive copy keyed by chunk grid position; each entry carries the captured Materials, Masks, and Imagery layers. Heights are never re-emitted.</summary>
    public IReadOnlyDictionary<ChunkKey, Chunk> Chunks { get; }

    public GeospatialTransform? GeospatialTransform { get; }

    public MapNodataPolicy NodataPolicy { get; }

    public BlendModel Blend { get; }

    public VectorLayerSet? VectorLayers { get; }

    public BuildingLayerSet? Buildings { get; }

    /// <summary>Polygon terrain overlays the package carries, re-emitted by a retained save.</summary>
    public TerrainOverlayLayerSet? TerrainOverlays { get; }

    /// <summary>Mapped waypoints the package carries that the editor does not materialize, re-emitted by a retained save.</summary>
    public WaypointSet? Waypoints { get; }

    /// <summary>Editor texture tiles at capture; null when the document carried none.</summary>
    public ushort[,]? TilesAtOpen { get; }

    /// <summary>Editor impassability at capture; null when the document carried none.</summary>
    public bool[,]? ImpassabilityAtOpen { get; }

    /// <summary>Editor elevations at capture; retained buildings are seated on these.</summary>
    public ushort[,] ElevationsAtOpen { get; }

    /// <summary>The SidesList section as the package carried it at open; null when the package carries none.</summary>
    public RetainedSection? SidesListAtOpen { get; }

    /// <summary>
    /// The SidesList section serialized from the model at open, with its name table. An unedited resave must reproduce
    /// these bytes exactly; a name-only change (the same payload under other names) is an edit.
    /// </summary>
    public byte[]? SidesListBaselineAtOpen { get; }

    /// <summary>
    /// Whether the names a SidesList save writes are authoritative: the opened section carries a name-table trailer, or
    /// the package carries no SidesList section. Only then does a save append the trailer.
    /// </summary>
    public bool SidesListNamesAuthoritative { get; }

    /// <summary>
    /// Captures the package-only members of an interchange and the editor's tile, impassability,
    /// and elevation state so a later save can detect conflicting edits; null when the package
    /// carries no package-only data (no chunk materials, masks, or imagery; no geospatial
    /// transform; the legacy default nodata policy; an empty blend palette; no vector features;
    /// no buildings or mesh chunks; no terrain overlays; and no manifest waypoint that an editor waypoint object
    /// does not re-emit).
    /// </summary>
    public static GeneratedPackageContent? Capture(MapInterchange interchange, MapFile mapFile)
    {
        ArgumentNullException.ThrowIfNull(interchange);
        ArgumentNullException.ThrowIfNull(mapFile);

        var heights = mapFile.HeightMapData;
        var blendTileData = mapFile.BlendTileData;
        var chunks = interchange.Layout.Chunks.ToDictionary(
            chunk => chunk.Key,
            chunk => new Chunk(chunk.Key, chunk.Heights, chunk.Materials, chunk.Masks, chunk.Imagery));
        var waypoints = PackageOnlyWaypoints(interchange.Waypoints, ObjectDerivedWaypoints.FromMapFile(mapFile));

        if (!CarriesPackageOnlyData(interchange, chunks, waypoints))
        {
            return null;
        }

        var sidesListAtOpen = interchange.RetainedSections.FirstOrDefault(section => section.SectionName == SidesList.AssetName);
        var sidesListNamesAuthoritative = sidesListAtOpen is null || RetainedSidesListNames.HasTrailer(sidesListAtOpen.Bytes.ToArray());

        return new GeneratedPackageContent(
            (int)heights.Width,
            (int)heights.Height,
            (int)heights.BorderWidth,
            new Dictionary<ChunkKey, Chunk>(chunks),
            interchange.Layout.GeospatialTransform,
            interchange.Layout.NodataPolicy,
            interchange.Blend,
            interchange.VectorLayers,
            interchange.Buildings,
            interchange.TerrainOverlays,
            waypoints,
            CopyOrNull(blendTileData?.Tiles),
            CopyOrNull(blendTileData?.Impassability),
            Copy(heights.Elevations),
            sidesListAtOpen,
            mapFile.SidesList is { } sidesList ? SidesListWithNames(sidesList, mapFile.AssetList is not null) : null,
            sidesListNamesAuthoritative);
    }

    /// <summary>The SidesList section bytes a save writes for the model: the payload and its name-table trailer.</summary>
    private static byte[] SidesListWithNames(SidesList sidesList, bool mapHasAssetList)
    {
        var names = new AssetNameCollection();
        using var stream = new MemoryStream();

        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            sidesList.WriteTo(writer, names, mapHasAssetList);
        }

        return RetainedSidesListNames.Append(stream.ToArray(), names);
    }

    /// <summary>
    /// Whether the interchange carries any package-only member the editor model cannot re-derive.
    /// </summary>
    private static bool CarriesPackageOnlyData(
        MapInterchange interchange,
        IReadOnlyDictionary<ChunkKey, Chunk> chunks,
        WaypointSet? waypoints)
    {
        if (waypoints is not null
            || interchange.Layout.GeospatialTransform is not null
            || interchange.Layout.NodataPolicy != MapNodataPolicy.Fail
            || interchange.Blend.Palette.Count > 0
            || (interchange.VectorLayers is { } vectorLayers && vectorLayers.Features.Count > 0)
            || (interchange.Buildings is { } buildings
                && (buildings.Buildings.Count > 0 || buildings.MeshChunks.Count > 0))
            || (interchange.TerrainOverlays is { Overlays.Count: > 0 }))
        {
            return true;
        }

        return chunks.Values.Any(chunk => chunk.Materials is not null || chunk.Masks is not null || chunk.Imagery is not null);
    }

    /// <summary>
    /// The manifest waypoints that no editor waypoint object re-emits, in manifest order; null
    /// when none remain. A manifest waypoint is object-derived when it equals one on stable ID,
    /// name, and engine XY and Z positions.
    /// </summary>
    private static WaypointSet? PackageOnlyWaypoints(
        WaypointSet? manifestWaypoints,
        IReadOnlyList<Waypoint> objectDerivedWaypoints)
    {
        if (manifestWaypoints is null || manifestWaypoints.Waypoints.Count == 0)
        {
            return null;
        }

        var retained = manifestWaypoints.Waypoints
            .Where(waypoint => !objectDerivedWaypoints.Any(derived =>
                derived.StableId == waypoint.StableId
                && derived.Name == waypoint.Name
                && derived.X.Value == waypoint.X.Value
                && derived.Y.Value == waypoint.Y.Value
                && derived.Z.Value == waypoint.Z.Value))
            .ToList();

        return retained.Count > 0 ? new WaypointSet(retained) : null;
    }

    /// <summary>
    /// Returns every conflict between the current document and the captured state; empty when the
    /// save can re-emit the retained generated layers without writing them stale.
    /// </summary>
    public IReadOnlyList<MapInterchangeDiagnostic> ValidateSave(MapFile mapFile)
    {
        ArgumentNullException.ThrowIfNull(mapFile);

        var diagnostics = new List<MapInterchangeDiagnostic>();
        var heights = mapFile.HeightMapData;
        var latticeWidth = (int)heights.Width;
        var latticeHeight = (int)heights.Height;
        var border = (int)heights.BorderWidth;
        var chunksX = ChunksFor(latticeWidth);
        var chunksY = ChunksFor(latticeHeight);
        var expectedChunkCount = chunksX * chunksY;

        if (latticeWidth != LatticeWidth || latticeHeight != LatticeHeight || border != Border)
        {
            diagnostics.Add(new MapInterchangeDiagnostic(
                MapPackageDiagnostic.RetainedLatticeMismatch,
                $"Retained generated layers were captured for a {LatticeWidth} x {LatticeHeight} lattice with border {Border}, but the document now carries {latticeWidth} x {latticeHeight} points with border {border}. {Remedy}"));
        }

        var missingChunkKeys = 0;
        ChunkKey firstMissingChunkKey = default;

        for (var cy = 0; cy < chunksY; cy++)
        {
            for (var cx = 0; cx < chunksX; cx++)
            {
                var key = new ChunkKey(cx, cy);

                if (!Chunks.ContainsKey(key))
                {
                    missingChunkKeys++;

                    if (missingChunkKeys == 1)
                    {
                        firstMissingChunkKey = key;
                    }
                }
            }
        }

        if (missingChunkKeys > 0)
        {
            diagnostics.Add(new MapInterchangeDiagnostic(
                MapPackageDiagnostic.RetainedChunkInventory,
                $"Retained generated chunks are missing {missingChunkKeys} of the {expectedChunkCount} rebuilt lattice chunks, first at ({firstMissingChunkKey.Cx}, {firstMissingChunkKey.Cy}). {Remedy}"));
        }
        else if (Chunks.Count > expectedChunkCount)
        {
            diagnostics.Add(new MapInterchangeDiagnostic(
                MapPackageDiagnostic.RetainedChunkInventory,
                $"Retained generated chunks hold {Chunks.Count} entries where the rebuilt lattice has {expectedChunkCount}; {Chunks.Count - expectedChunkCount} would never be re-emitted. {Remedy}"));
        }

        var tiles = mapFile.BlendTileData?.Tiles;

        if (Differ(tiles, TilesAtOpen, out var differingTiles, out var firstDifferingTile))
        {
            diagnostics.Add(new MapInterchangeDiagnostic(
                MapPackageDiagnostic.RetainedMaterialsConflict,
                $"Retained chunk materials correspond to the editor's texture tiles; {differingTiles} tile cell(s) differ from the captured state (first at ({firstDifferingTile.I}, {firstDifferingTile.J})). {Remedy}"));
        }

        var impassability = mapFile.BlendTileData?.Impassability;

        if (Differ(impassability, ImpassabilityAtOpen, out var differingImpassability, out var firstDifferingImpassability))
        {
            diagnostics.Add(new MapInterchangeDiagnostic(
                MapPackageDiagnostic.RetainedMasksConflict,
                $"Retained chunk masks carry the captured impassability; {differingImpassability} impassability cell(s) differ from the captured state (first at ({firstDifferingImpassability.I}, {firstDifferingImpassability.J})). {Remedy}"));
        }

        // Editor waypoint names come from ObjectsList exactly the way LegacyMapReader.BuildWaypoints
        // reads them; a name collision would make a retained save re-emit two different waypoints
        // under one name.
        if (Waypoints is { } retainedWaypoints)
        {
            foreach (var mapObject in mapFile.ObjectsList?.Objects ?? [])
            {
                if (mapObject.TypeName != Panopticon.Scripting.Waypoint.ObjectTypeName ||
                    mapObject.Properties.GetPropOrNull(WaypointNameProperty)?.Value is not string waypointName)
                {
                    continue;
                }

                if (retainedWaypoints.Waypoints.Any(waypoint => waypoint.Name == waypointName))
                {
                    diagnostics.Add(new MapInterchangeDiagnostic(
                        MapPackageDiagnostic.RetainedWaypointsConflict,
                        $"The document carries an editor waypoint object named '{waypointName}', which collides with a retained mapped waypoint of the imported package. {Remedy}"));

                    break;
                }
            }
        }

        if (Buildings is { } buildings)
        {
            ValidateBuildingSeating(mapFile, buildings, diagnostics);
        }

        return diagnostics;
    }

    /// <summary>
    /// Restores the retained generated layers onto a rebuilt interchange; call only after
    /// ValidateSave returned empty. Rebuilt heights are kept.
    /// </summary>
    public MapInterchange ApplyTo(MapInterchange rebuilt)
    {
        ArgumentNullException.ThrowIfNull(rebuilt);

        var restoredChunks = new List<Chunk>(rebuilt.Layout.Chunks.Count);

        foreach (var chunk in rebuilt.Layout.Chunks)
        {
            var retained = Chunks[chunk.Key];
            restoredChunks.Add(chunk with { Materials = retained.Materials, Masks = retained.Masks, Imagery = retained.Imagery });
        }

        return rebuilt with
        {
            Layout = rebuilt.Layout with
            {
                GeospatialTransform = GeospatialTransform!,
                NodataPolicy = NodataPolicy,
                Chunks = restoredChunks,
            },
            Blend = Blend,
            VectorLayers = VectorLayers,
            Buildings = Buildings,
            TerrainOverlays = TerrainOverlays,
            Waypoints = MergeWaypoints(rebuilt.Waypoints, Waypoints),
            RetainedSections = ResolveSidesListSection(rebuilt.RetainedSections),
        };
    }

    /// <summary>
    /// Chooses the SidesList section a save writes. An unedited model reproduces the open-time bytes (payload and names),
    /// so the section the package carried is written back. An edit keeps the rebuilt section when its names are
    /// authoritative; otherwise the rebuilt payload is written in the legacy form, without a trailer.
    /// </summary>
    private IReadOnlyList<RetainedSection> ResolveSidesListSection(IReadOnlyList<RetainedSection> rebuiltSections)
    {
        var index = -1;

        for (var candidate = 0; candidate < rebuiltSections.Count; candidate++)
        {
            if (rebuiltSections[candidate].SectionName == SidesList.AssetName)
            {
                index = candidate;
                break;
            }
        }

        if (index < 0)
        {
            return rebuiltSections;
        }

        var rebuilt = rebuiltSections[index];
        var rebuiltBytes = rebuilt.Bytes.ToArray();
        var resolved = new List<RetainedSection>(rebuiltSections);

        if (SidesListAtOpen is not null && SidesListBaselineAtOpen is not null && rebuiltBytes.AsSpan().SequenceEqual(SidesListBaselineAtOpen))
        {
            resolved[index] = SidesListAtOpen;
        }
        else if (!SidesListNamesAuthoritative)
        {
            var payload = RetainedSidesListNames.PayloadOf(rebuiltBytes);
            resolved[index] = new RetainedSection(rebuilt.SectionName, rebuilt.SectionVersion, payload, Convert.ToHexStringLower(SHA256.HashData(payload)));
        }

        return resolved;
    }

    /// <summary>
    /// Rebuilt editor-authored waypoints keep their order and positional IDs first, then every
    /// retained mapped waypoint; null when neither side carries waypoints.
    /// </summary>
    private static WaypointSet? MergeWaypoints(WaypointSet? rebuilt, WaypointSet? retained)
    {
        if (retained is null)
        {
            return rebuilt;
        }

        if (rebuilt is null)
        {
            return retained;
        }

        var waypoints = new List<Waypoint>(rebuilt.Waypoints.Count + retained.Waypoints.Count);
        waypoints.AddRange(rebuilt.Waypoints);
        waypoints.AddRange(retained.Waypoints);
        return new WaypointSet(waypoints);
    }

    private void ValidateBuildingSeating(MapFile mapFile, BuildingLayerSet buildings, List<MapInterchangeDiagnostic> diagnostics)
    {
        var elevations = mapFile.HeightMapData.Elevations;
        var latticeWidth = (int)mapFile.HeightMapData.Width;
        var latticeHeight = (int)mapFile.HeightMapData.Height;
        var border = (int)mapFile.HeightMapData.BorderWidth;

        foreach (var building in buildings.Buildings)
        {
            foreach (var part in building.Parts)
            {
                if (part.Footprint is not VectorPolygonGeometry polygon || polygon.OuterRing.Positions.Count == 0)
                {
                    diagnostics.Add(new MapInterchangeDiagnostic(
                        MapPackageDiagnostic.RetainedBuildingsHeightConflict,
                        $"Building '{building.FeatureId}' part '{part.PartStableId}' carries a footprint that is not a polygon with at least one ring. {Remedy}"));

                    continue;
                }

                var minX = double.PositiveInfinity;
                var minY = double.PositiveInfinity;
                var maxX = double.NegativeInfinity;
                var maxY = double.NegativeInfinity;

                foreach (var position in polygon.OuterRing.Positions)
                {
                    minX = Math.Min(minX, position.X);
                    minY = Math.Min(minY, position.Y);
                    maxX = Math.Max(maxX, position.X);
                    maxY = Math.Max(maxY, position.Y);
                }

                var iMin = Math.Clamp((int)Math.Floor(minX / LatticeSpacingGameUnits) + border - 1, 0, latticeWidth - 1);
                var iMax = Math.Clamp((int)Math.Ceiling(maxX / LatticeSpacingGameUnits) + border + 1, 0, latticeWidth - 1);
                var jMin = Math.Clamp((int)Math.Floor(minY / LatticeSpacingGameUnits) + border - 1, 0, latticeHeight - 1);
                var jMax = Math.Clamp((int)Math.Ceiling(maxY / LatticeSpacingGameUnits) + border + 1, 0, latticeHeight - 1);

                // The snapshot can be smaller when a lattice-resize conflict already fired; cells
                // outside the snapshot are new and not comparable, so the box clamps to both.
                var iLimit = Math.Min(iMax, ElevationsAtOpen.GetLength(0) - 1);
                var jLimit = Math.Min(jMax, ElevationsAtOpen.GetLength(1) - 1);
                var differingCells = 0;
                (int I, int J)? firstDiffering = null;

                for (var j = jMin; j <= jLimit; j++)
                {
                    for (var i = iMin; i <= iLimit; i++)
                    {
                        if (elevations[i, j] != ElevationsAtOpen[i, j])
                        {
                            differingCells++;
                            firstDiffering ??= (i, j);
                        }
                    }
                }

                if (firstDiffering is { } firstIndex)
                {
                    diagnostics.Add(new MapInterchangeDiagnostic(
                        MapPackageDiagnostic.RetainedBuildingsHeightConflict,
                        $"Building '{building.FeatureId}' part '{part.PartStableId}' sits on {differingCells} edited lattice cell(s), first at ({firstIndex.I}, {firstIndex.J}); buildings are seated on the heights present at import. {Remedy}"));
                }
            }
        }
    }

    private static int ChunksFor(int latticePoints) => (latticePoints - 1 + MapChunkGeometry.IntervalsPerChunkAxis - 1) / MapChunkGeometry.IntervalsPerChunkAxis;

    private static bool Differ<T>(T[,]? current, T[,]? snapshot, out int differingCells, out (int I, int J) firstDiffering)
    {
        differingCells = 0;
        firstDiffering = (0, 0);

        if (current is null || snapshot is null)
        {
            if (current is null && snapshot is null)
            {
                return false;
            }

            differingCells = (current ?? snapshot)!.Length;
            return true;
        }

        if (current.GetLength(0) != snapshot.GetLength(0) || current.GetLength(1) != snapshot.GetLength(1))
        {
            differingCells = current.Length + snapshot.Length;
            return true;
        }

        var width = current.GetLength(0);
        var height = current.GetLength(1);

        for (var j = 0; j < height; j++)
        {
            for (var i = 0; i < width; i++)
            {
                if (!EqualityComparer<T>.Default.Equals(current[i, j], snapshot[i, j]))
                {
                    differingCells++;

                    if (differingCells == 1)
                    {
                        firstDiffering = (i, j);
                    }
                }
            }
        }

        return differingCells > 0;
    }

    private static ushort[,] Copy(ushort[,] source) => (ushort[,])source.Clone();

    private static ushort[,]? CopyOrNull(ushort[,]? source) => source is null ? null : (ushort[,])source.Clone();

    private static bool[,]? CopyOrNull(bool[,]? source) => source is null ? null : (bool[,])source.Clone();
}
