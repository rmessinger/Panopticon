using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Generation;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Manifest;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Payload.Models;
using Panopticon.Mods.Generals;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.PixelFormats;
using GeneratedFeature = Panopticon.Geospatial.Features.GeneratedFeature;
using MapGeneratedFeature = Panopticon.Content.Importing.Maps.GeneratedFeature;

namespace Panopticon.Geospatial.Preview;

public static class GeneratedMapPackageConverter
{
    private const string MinimapFileExtension = ".tga";

    private const string TerrainAssetScope = "terrain";
    private const string LegacyAssetScope = "legacy";
    private const byte FinalMaskBits = (byte)(TerrainMaskFlags.Impassable | TerrainMaskFlags.Unbuildable);
    private const string ControlPointCategory = "control-point";
    private const int HeightSectionVersion = 5;
    private const string HeightQuantizationLimitation =
        "Terrain heights are quantized to the resident height grid (0.0390625 game height units per step, round half to even); stored heights differ from the payload by at most half a step where the payload is off-grid.";

    private const string BridgeVisualOnlyLimitation =
        "Bridges are placed visually from two-point bridge lines; the engine traversal layers are stubbed, so bridges carry no passability or pathfinding.";

    private const string BridgeLandingGradingLimitation =
        "Bridge landings are graded: terrain within the landing ramp bands ramps to each bridge deck, so landing heights differ from the payload.";

    private const string WaterCarveLimitation =
        "Terrain under selected water polygons is carved below the water plane; masks and slope flags are still computed from the uncarved terrain at import time.";

    private const double HeightQuantizationStep = 0.0390625d;

    private const double HeightQuantizationLowestQuotient = -0.5d;

    private const double HeightQuantizationHighestRejectedQuotient = 65535.5d;

    private static readonly DecoderOptions DecodeOptions = new() { SkipMetadata = true };

    private static readonly IReadOnlyList<string> Limitations =
    [
        "Palette textures are material names in the terrain asset scope; gameplay texture binding is not performed.",
        "Imagery keeps payload PNG row order (north row first).",
        "Line and polygon features are stored in the package vector layer; provenance keeps one entry per source part.",
        "Conversion holds chunk data in memory; streaming is not supported.",
        "The import report is an import result, not package content; a reloaded package carries an empty import-report placeholder by design.",
    ];

    public static GeneratedMapPackageResult Convert(
        IGeneratedMapPayloadReader reader,
        string mapName,
        string targetPackageRoot,
        PreviewTextureMap? textureMap = null,
        IReadOnlyList<GeneratedMapSkirmishSlot>? skirmishSlots = null,
        IReadOnlyList<BridgeRule>? bridgeRules = null,
        CancellationToken cancellationToken = default,
        IReadOnlyList<string>? selectedWaterSourceIds = null,
        IReadOnlyList<RoadRule>? roadRules = null,
        string? buildingTexturesDirectory = null,
        bool buildingKit = false,
        IReadOnlyList<TerrainOverlayRule>? terrainOverlayRules = null,
        bool buildingStructures = true)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrWhiteSpace(mapName);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPackageRoot);

        if (buildingKit && buildingTexturesDirectory is null)
        {
            return Failed([Notice(
                GeneratedMapPackageDiagnosticCodes.BuildingKitInvalid,
                "The building kit needs --building-textures <dir> for the kit textures; no package was written.")]);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var metadata = reader.Metadata;
        // grid and sourceFeatures are re-referenced in place when the water opt-in shifts the
        // vertical origin; everything downstream of that step reads these, not metadata.
        var grid = metadata.Grid;
        var sourceFeatures = metadata.Features;
        var payloadReport = reader.Report;
        var sampling = payloadReport.Terrain.Sampling;

        if (grid.TotalChunkCount > int.MaxValue)
        {
            return Failed([Notice(
                GeneratedMapPackageDiagnosticCodes.ChunkCountOverflow,
                $"The grid declares {grid.TotalChunkCount} chunks; at most {int.MaxValue} fit in memory.")]);
        }

        if (sampling.OutsideFillCount > int.MaxValue || sampling.NoDataFillCount > int.MaxValue)
        {
            return Failed([Notice(
                GeneratedMapPackageDiagnosticCodes.FillCountOverflow,
                $"The fill counts ({sampling.OutsideFillCount} outside, {sampling.NoDataFillCount} no-data) exceed the report's integer range.")]);
        }

        var latticeWidth = grid.LatticeWidth;
        var latticeHeight = grid.LatticeHeight;
        var mapArea = (long)latticeWidth * latticeHeight;

        if (mapArea > uint.MaxValue)
        {
            return Failed([Notice(
                GeneratedMapPackageDiagnosticCodes.LatticeAreaOverflow,
                $"The {latticeWidth} x {latticeHeight} lattice exceeds the map area limit of {uint.MaxValue} points.")]);
        }

        var diagnostics = new List<GeneratedMapPackageNotice>();
        var waterTriggers = new List<MapPolygonTriggerRecord>();
        var waterPlans = new List<GeneratedWaterAreaBuilder.WaterPlan>();
        var waterDiagnostics = new List<GeneratedMapPackageNotice>();

        var chunks = new List<Chunk>();
        var heightQuantizer = new HeightQuantizer();

        for (var chunkY = 0; chunkY < grid.ChunksY; chunkY++)
        {
            for (var chunkX = 0; chunkX < grid.ChunksX; chunkX++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var chunk = ReadChunk(reader, grid.ImageryPixelsPerSample is not null, chunkX, chunkY, heightQuantizer, diagnostics);

                if (chunk is null)
                {
                    return Failed(diagnostics);
                }

                chunks.Add(chunk);
            }
        }

        if (heightQuantizer.RejectedCount > 0)
        {
            return Failed([Notice(
                GeneratedMapPackageDiagnosticCodes.HeightQuantization,
                $"{heightQuantizer.RejectedCount} of {heightQuantizer.SampleCount} terrain samples are non-finite or outside the range the resident height grid represents; no package was written.")]);
        }

        // The payload stores fixed full-size chunks; the interchange and package layers are
        // partial-core sized on the east and north edge chunks, so trim those layers to the
        // layout's core sizes before any consumer indexes them. Full-size chunks stay
        // untouched, byte for byte.
        TrimPartialEdgeLayers(chunks, latticeWidth, latticeHeight);

        cancellationToken.ThrowIfCancellationRequested();

        // The water opt-in runs after every chunk is read and the height check passes. It may
        // re-reference the vertical origin so channel beds stay at or above zero stored height,
        // then carves the terrain. Everything below reads the shifted grid, features and chunks.
        // Without the opt-in this block is skipped and nothing is re-referenced.
        if (selectedWaterSourceIds is { Count: > 0 })
        {
            if (!GeneratedWaterAreaBuilder.TryPlan(sourceFeatures, grid, selectedWaterSourceIds, waterPlans, waterDiagnostics))
            {
                return Failed(waterDiagnostics);
            }

            // The payload transform is captured before any re-reference; stored z is defined once
            // against it, then shifted by the integer shift inside Emit.
            var payloadTransform = grid.Transform;
            var shiftUnits = WaterOriginShiftUnits(waterPlans);

            if (shiftUnits > 0)
            {
                grid = ShiftVerticalOrigin(grid, shiftUnits);
                ShiftChunkHeights(chunks, shiftUnits);
                sourceFeatures = ShiftFeaturePositions(sourceFeatures, shiftUnits);
                waterDiagnostics.Add(Notice(
                    GeneratedMapPackageDiagnosticCodes.WaterOriginShifted,
                    $"Re-referenced the vertical origin from {CoordinateText(payloadTransform.VerticalOriginMeters)} m to {CoordinateText(grid.Transform.VerticalOriginMeters)} m so water channel beds stay at or above zero stored height: stored heights shifted by {shiftUnits.ToString(CultureInfo.InvariantCulture)} game units ({CoordinateText(shiftUnits * grid.Transform.MetersPerGameUnit / grid.Transform.VerticalExaggeration)} m); world heights are unchanged; only stored values are re-referenced."));
            }

            var waterZs = new List<int>(waterPlans.Count);
            if (!GeneratedWaterAreaBuilder.Emit(waterPlans, payloadTransform, shiftUnits, waterTriggers, waterZs, waterDiagnostics)
                || !TryCarveWater(waterPlans, waterZs, chunks, latticeWidth, latticeHeight, waterDiagnostics))
            {
                return Failed(waterDiagnostics);
            }
        }

        var (vectorLayers, vectorConflicts, vectorDiagnostics) = BuildVectorLayers(sourceFeatures);

        if (vectorConflicts.Count > 0)
        {
            return Failed(vectorConflicts);
        }

        // Buildings consume the same original emissions as BuildVectorLayers, before
        // provenance dedupe, so one source part mapped into several mask features still
        // yields one building part.
        var (buildings, buildingDiagnostics, buildingConflicts, kitSummary, omittedBuildingClaims) = GeneratedBuildingBuilder.Build(sourceFeatures, grid, chunks, buildingKit, buildingStructures);

        if (buildingConflicts.Count > 0)
        {
            return Failed(buildingConflicts);
        }

        if (omittedBuildingClaims.Count > 0)
        {
            RestoreOmittedBuildingMasks(chunks, buildings, omittedBuildingClaims, latticeWidth, latticeHeight);
        }

        // The building-texture opt-in is absent by default: no texture set is built and the package stays byte-for-byte the one the pre-texture converter produced.
        if (buildingTexturesDirectory is not null)
        {
            if (buildings is null)
            {
                return Failed([Notice(buildingKit ? GeneratedMapPackageDiagnosticCodes.BuildingKitInvalid : GeneratedMapPackageDiagnosticCodes.BuildingTexturesInvalid, "The payload has no generated buildings to texture; no package was written.")]);
            }

            BuildingTextureSet? textures;
            string? textureError;
            if (buildingKit)
            {
                if (!GeneratedBuildingTextures.TryLoadKit(buildingTexturesDirectory, kitSummary!, out textures, out textureError))
                {
                    return Failed([Notice(GeneratedMapPackageDiagnosticCodes.BuildingKitInvalid, $"{textureError}; no package was written.")]);
                }
            }
            else if (!GeneratedBuildingTextures.TryLoad(buildingTexturesDirectory, out textures, out textureError))
            {
                return Failed([Notice(GeneratedMapPackageDiagnosticCodes.BuildingTexturesInvalid, $"{textureError}; no package was written.")]);
            }

            buildings = new BuildingLayerSet(buildings.Buildings, buildings.MeshChunks, textures);
            buildingDiagnostics = [.. buildingDiagnostics, Notice(
                GeneratedMapPackageDiagnosticCodes.BuildingTexturesApplied,
                buildingKit
                    ? $"Carried {textures.Files.Count} texture files, 4 base-colour maps, 3 kit cells, and {textures.Bindings.Count} material bindings."
                    : $"Carried {textures.Files.Count} texture files, {textures.Files.Count - 1} base-colour maps, and {textures.Bindings.Count} material bindings.")];

            if (buildingKit)
            {
                buildingDiagnostics = [.. buildingDiagnostics, Notice(
                    GeneratedMapPackageDiagnosticCodes.BuildingKitApplied,
                    $"Placed {kitSummary!.Doors} doors, {kitSummary.Windows} windows and {kitSummary.Chimneys} chimneys ({kitSummary.Triangles} triangles); skipped: doors {SkipList(kitSummary.DoorSkips)}; windows {SkipList(kitSummary.WindowSkips)}; chimneys {SkipList(kitSummary.ChimneySkips)}.")];
            }
        }

        var (features, provenanceFeatures, dedupeDiagnostics, sourceConflicts) = DedupeFeatures(sourceFeatures);

        if (sourceConflicts.Count > 0)
        {
            return Failed(sourceConflicts);
        }

        var blendDiagnostics = new List<GeneratedMapPackageNotice>();
        var blendTileData = BuildBlendTileData(metadata, chunks, textureMap, latticeWidth, latticeHeight, blendDiagnostics);

        if (blendTileData is null)
        {
            return Failed(blendDiagnostics);
        }

        // The skirmish opt-in is absent by default: no synthesis, no extra waypoints, and the
        // written package stays byte-for-byte the one the pre-skirmish converter produced.
        var skirmishWaypoints = new List<PlacedObject>();
        var retainedSections = new List<RetainedSection>();
        var skirmishDiagnostics = new List<GeneratedMapPackageNotice>();

        if (skirmishSlots is { Count: > 0 })
        {
            var factions = new List<string>(skirmishSlots.Count);

            if (!TryBuildSkirmishStarts(skirmishSlots, chunks, latticeWidth, latticeHeight, skirmishWaypoints, factions, skirmishDiagnostics))
            {
                return Failed(skirmishDiagnostics);
            }

            retainedSections.Add(LegacyMapPackageImporter.CreateSkirmishSidesSection(factions));
            skirmishDiagnostics.Add(Notice(
                GeneratedMapPackageDiagnosticCodes.SkirmishSynthesized,
                $"Synthesized the retained SidesList section with the factions {string.Join(", ", factions)} and the player start waypoints {StartListText(skirmishWaypoints)}."));
        }

        // The bridge opt-in is absent by default: no bridge pairs are emitted, no landing
        // grading runs, and the written package stays byte-for-byte the one the pre-bridge
        // converter produced.
        var bridgeObjects = new List<PlacedObject>();
        var bridgeDiagnostics = new List<GeneratedMapPackageNotice>();
        var emittedBridges = false;
        var gradedLandingCells = 0;

        if (bridgeRules is { Count: > 0 })
        {
            var landingGradingCells = GradeBridgeLandings(chunks, latticeWidth, latticeHeight, sourceFeatures, bridgeRules, bridgeDiagnostics);

            if (!TryBuildBridgePairs(sourceFeatures, bridgeRules, chunks, latticeWidth, latticeHeight, bridgeObjects, bridgeDiagnostics))
            {
                return Failed(bridgeDiagnostics);
            }

            emittedBridges = bridgeObjects.Count > 0;
            gradedLandingCells = landingGradingCells;
        }

        // The road opt-in is absent by default: no road segments are emitted and the package
        // stays byte-for-byte the one the pre-road converter produced.
        var roadObjects = new List<PlacedObject>();

        if (roadRules is { Count: > 0 } && !TryBuildRoadSegments(sourceFeatures, roadRules, roadObjects, bridgeDiagnostics))
        {
            return Failed(bridgeDiagnostics);
        }

        // The terrain overlay opt-in is absent by default: nothing is planned, no layer is written
        // and the package stays byte-for-byte the one the pre-overlay converter produced.
        var terrainOverlays = new List<TerrainOverlay>();
        var terrainOverlayDiagnostics = new List<GeneratedMapPackageNotice>();

        if (terrainOverlayRules is { Count: > 0 }
            && !GeneratedTerrainOverlayBuilder.TryPlan(sourceFeatures, grid, metadata.Palette.Names, textureMap, terrainOverlayRules, terrainOverlays, terrainOverlayDiagnostics))
        {
            return Failed(terrainOverlayDiagnostics);
        }

        var interchange = new MapInterchange(
            MapInterchange.CurrentSchemaVersion,
            new MapIdentity(mapName, MapSourceKind.Generated, null),
            BuildLayout(grid, chunks, latticeWidth, latticeHeight, (uint)mapArea),
            BuildBlend(metadata),
            BuildObjects(features, [.. bridgeObjects, .. roadObjects], skirmishWaypoints),
            BuildWaypoints(features),
            BuildProvenance(metadata, provenanceFeatures),
            BuildImportReport(payloadReport),
            retainedSections,
            blendTileData: blendTileData,
            globalLighting: BuildGeneratedLighting(),
            waypointPaths: new MapWaypointPathsRecord(0, []),
            vectorLayers: vectorLayers,
            buildings: buildings,
            polygonTriggers: waterTriggers.Count == 0 ? null : new MapPolygonTriggersRecord(4, waterTriggers),
            terrainOverlays: terrainOverlays.Count == 0 ? null : new TerrainOverlayLayerSet(terrainOverlays));

        cancellationToken.ThrowIfCancellationRequested();

        var validation = MapInterchangeValidator.Validate(interchange);

        if (validation.Count > 0)
        {
            return Failed(validation.Select(diagnostic => Notice(diagnostic.Code, diagnostic.Message)).ToArray());
        }

        var write = LegacyMapPackageImporter.Write(interchange, targetPackageRoot);

        if (!write.Success)
        {
            return Failed(write.Diagnostics.Select(diagnostic => Notice(diagnostic.Code, diagnostic.Message)).ToArray());
        }

        // The runtime minimap lookup probes "<package>.tga" beside the package root, so the sibling is
        // built from the same final chunks the package was written from.
        File.WriteAllBytes(
            targetPackageRoot + MinimapFileExtension,
            GeneratedMapMinimapWriter.Build(latticeWidth, latticeHeight, grid.ChunksX, grid.ChunksY, chunks));

        var heightDiagnostics = new List<GeneratedMapPackageNotice>();
        var limitations = Limitations;

        if (emittedBridges)
        {
            limitations = [.. limitations, BridgeVisualOnlyLimitation];
        }

        if (gradedLandingCells > 0)
        {
            limitations = [.. limitations, BridgeLandingGradingLimitation];
        }

        if (waterPlans.Count > 0)
        {
            limitations = [.. limitations, WaterCarveLimitation];
        }

        if (buildingTexturesDirectory is not null)
        {
            limitations = [.. limitations, "Building textures carry base colour only; normal and roughness maps are not shipped."];
        }

        if (buildingKit)
        {
            limitations = [.. limitations, "Building kit details are decorative facade quads and chimney boxes; they have no collision and no gameplay effect."];
        }

        if (heightQuantizer.ChangedCount > 0)
        {
            var maxError = heightQuantizer.MaxError.ToString("R", CultureInfo.InvariantCulture);
            heightDiagnostics.Add(Notice(
                GeneratedMapPackageDiagnosticCodes.HeightQuantizationSummary,
                $"Quantized {heightQuantizer.ChangedCount} of {heightQuantizer.SampleCount} terrain samples to the resident height grid (step 0.0390625 game height units); max error {maxError} game height units, bound 0.01953125."));
            limitations = [.. limitations, HeightQuantizationLimitation];
        }

        // The success result is built from the concatenated notices, so Diagnostics and
        // Notices stay index-aligned and every stable ID travels structurally beside its text.
        var notices = dedupeDiagnostics
            .Concat(vectorDiagnostics)
            .Concat(buildingDiagnostics)
            .Concat(skirmishDiagnostics)
            .Concat(bridgeDiagnostics)
            .Concat(waterDiagnostics)
            .Concat(terrainOverlayDiagnostics)
            .Concat(heightDiagnostics)
            .ToArray();

        return new GeneratedMapPackageResult(
            true,
            notices.Select(NoticeText).ToArray(),
            interchange,
            targetPackageRoot,
            chunks.Count,
            limitations,
            notices);
    }

    private static void RestoreOmittedBuildingMasks(
        List<Chunk> chunks,
        BuildingLayerSet? buildings,
        IReadOnlyList<BuildingLatticeCell> omittedClaims,
        int latticeWidth,
        int latticeHeight)
    {
        var drawnClaims = buildings?.Buildings
            .SelectMany(building => building.ClaimedCells ?? [])
            .Select(cell => ((long)cell.Y * latticeWidth) + cell.X)
            .ToHashSet() ?? [];
        var omitted = omittedClaims
            .Where(cell => !drawnClaims.Contains(((long)cell.Y * latticeWidth) + cell.X))
            .ToDictionary(cell => ((long)cell.Y * latticeWidth) + cell.X);
        if (omitted.Count == 0)
        {
            return;
        }

        foreach (var chunkIndex in Enumerable.Range(0, chunks.Count))
        {
            var chunk = chunks[chunkIndex];
            var masks = chunk.Masks!.Flags.ToArray();
            var baseline = chunk.BaselineMasks!.Flags;
            var originX = chunk.Key.Cx * ChunkLayout.IntervalsPerChunk;
            var originY = chunk.Key.Cy * ChunkLayout.IntervalsPerChunk;
            var coreWidth = Math.Min(ChunkLayout.PointsPerChunkAxis, latticeWidth - originX);
            var coreHeight = Math.Min(ChunkLayout.PointsPerChunkAxis, latticeHeight - originY);
            var changed = false;
            for (var y = 0; y < coreHeight; y++)
            {
                for (var x = 0; x < coreWidth; x++)
                {
                    var global = ((long)(originY + y) * latticeWidth) + originX + x;
                    if (!omitted.ContainsKey(global))
                    {
                        continue;
                    }

                    var index = (y * coreWidth) + x;
                    masks[index] = baseline[index];
                    changed = true;
                }
            }

            if (changed)
            {
                chunks[chunkIndex] = chunk with { Masks = new MaskLayer(masks) };
            }
        }
    }

    private sealed class HeightQuantizer
    {
        public long SampleCount { get; private set; }

        public long RejectedCount { get; private set; }

        public long ChangedCount { get; private set; }

        public double MaxError { get; private set; }

        public float[] Quantize(ReadOnlySpan<float> source)
        {
            var quantized = new float[source.Length];

            for (var index = 0; index < source.Length; index++)
            {
                var value = source[index];
                var quotient = (double)value / HeightQuantizationStep;
                SampleCount++;

                if (!double.IsFinite(quotient) || quotient < HeightQuantizationLowestQuotient || quotient >= HeightQuantizationHighestRejectedQuotient)
                {
                    RejectedCount++;
                    quantized[index] = value;
                    continue;
                }

                var elevation = (ushort)Math.Round(quotient, MidpointRounding.ToEven);
                var result = (float)(elevation * HeightQuantizationStep);
                quantized[index] = result;

                if (result != value)
                {
                    ChangedCount++;
                    MaxError = Math.Max(MaxError, Math.Abs((double)result - value));
                }
            }

            return quantized;
        }
    }

    private static Chunk? ReadChunk(
        IGeneratedMapPayloadReader reader,
        bool hasImagery,
        int chunkX,
        int chunkY,
        HeightQuantizer heightQuantizer,
        List<GeneratedMapPackageNotice> diagnostics)
    {
        var terrain = ReadLayer(bag => reader.ReadTerrain(chunkX, chunkY, bag), "terrain", chunkX, chunkY, diagnostics);

        if (terrain is null)
        {
            return null;
        }

        var materials = ReadLayer(bag => reader.ReadMaterial(chunkX, chunkY, bag), "material", chunkX, chunkY, diagnostics);

        if (materials is null)
        {
            return null;
        }

        var masks = ReadLayer(bag => reader.ReadMask(chunkX, chunkY, bag), "mask", chunkX, chunkY, diagnostics);

        if (masks is null)
        {
            return null;
        }

        ImageryLayer? imagery = null;

        if (hasImagery)
        {
            var imageryChunk = ReadLayer(bag => reader.ReadImagery(chunkX, chunkY, bag), "imagery", chunkX, chunkY, diagnostics);

            if (imageryChunk is null)
            {
                return null;
            }

            imagery = DecodeImagery(imageryChunk, chunkX, chunkY, diagnostics);

            if (imagery is null)
            {
                return null;
            }
        }

        // Payload masks carry the final bits in 0 and 1 and the non-building baseline in 2 and 3.
        var combinedFlags = masks.Flags.ToArray();
        var finalFlags = new byte[combinedFlags.Length];
        var baselineFlags = new byte[combinedFlags.Length];
        for (var i = 0; i < combinedFlags.Length; i++)
        {
            finalFlags[i] = (byte)(combinedFlags[i] & FinalMaskBits);
            baselineFlags[i] = (byte)((combinedFlags[i] >> 2) & FinalMaskBits);
        }

        return new Chunk(
            new ChunkKey(chunkX, chunkY),
            new HeightLayer(heightQuantizer.Quantize(terrain.Heights.Span)),
            new MaterialLayer(materials.Indices.ToArray()),
            new MaskLayer(finalFlags),
            imagery,
            new MaskLayer(baselineFlags));
    }

    private static TLayer? ReadLayer<TLayer>(
        Func<GeoDiagnosticBag, TLayer?> read,
        string layerName,
        int chunkX,
        int chunkY,
        List<GeneratedMapPackageNotice> diagnostics)
        where TLayer : class
    {
        var bag = new GeoDiagnosticBag();
        var layer = read(bag);
        var errors = bag.Items.Where(diagnostic => diagnostic.Severity == GeoSeverity.Error).ToArray();

        if (errors.Length > 0)
        {
            diagnostics.AddRange(errors.Select(diagnostic => Notice(diagnostic.Code, diagnostic.Message)));
            return null;
        }

        if (layer is null)
        {
            diagnostics.Add(Notice(
                GeneratedMapPackageDiagnosticCodes.ChunkReadFailed,
                $"Chunk ({chunkX}, {chunkY}): the reader returned no {layerName} layer."));
            return null;
        }

        return layer;
    }

    private static ImageryLayer? DecodeImagery(ImageryChunk imagery, int chunkX, int chunkY, List<GeneratedMapPackageNotice> diagnostics)
    {
        var pixelsPerAxis = imagery.PixelsPerAxis;
        var rgbaBytes = (long)pixelsPerAxis * pixelsPerAxis * 4;

        if (rgbaBytes > int.MaxValue)
        {
            diagnostics.Add(Notice(
                GeneratedMapPackageDiagnosticCodes.ImageryOversized,
                $"Chunk ({chunkX}, {chunkY}): {pixelsPerAxis} x {pixelsPerAxis} imagery exceeds the largest allocatable RGBA buffer."));
            return null;
        }

        Image<Rgba32> image;

        try
        {
            image = Image.Load<Rgba32>(DecodeOptions, imagery.Png.Span);
        }
        catch (Exception ex) when (ex is ImageFormatException or InvalidImageContentException or InvalidDataException)
        {
            diagnostics.Add(Notice(
                GeneratedMapPackageDiagnosticCodes.ImageryDecodeFailed,
                $"Chunk ({chunkX}, {chunkY}): the PNG imagery failed to decode: {ex.Message}"));
            return null;
        }

        using (image)
        {
            if (image.Frames.Count != 1)
            {
                diagnostics.Add(Notice(
                    GeneratedMapPackageDiagnosticCodes.ImageryDecodeFailed,
                    $"Chunk ({chunkX}, {chunkY}): the PNG carries {image.Frames.Count} frames; exactly one still image is required."));
                return null;
            }

            if (image.Width != pixelsPerAxis || image.Height != pixelsPerAxis)
            {
                diagnostics.Add(Notice(
                    GeneratedMapPackageDiagnosticCodes.ImageryDimensionsMismatch,
                    $"Chunk ({chunkX}, {chunkY}): the decoded imagery is {image.Width} x {image.Height} pixels but {pixelsPerAxis} x {pixelsPerAxis} were expected."));
                return null;
            }

            var rgba = new byte[rgbaBytes];
            image.ProcessPixelRows(accessor => CopyRows(accessor, rgba, pixelsPerAxis));

            return new ImageryLayer(pixelsPerAxis, pixelsPerAxis, rgba);
        }
    }

    private static void CopyRows(PixelAccessor<Rgba32> accessor, byte[] rgba, int pixelsPerAxis)
    {
        for (var y = 0; y < pixelsPerAxis; y++)
        {
            var row = MemoryMarshal.AsBytes(accessor.GetRowSpan(y));
            row.CopyTo(rgba.AsSpan(y * pixelsPerAxis * 4));
        }
    }

    private static TerrainLayout BuildLayout(
        PayloadGridDefinition grid,
        IReadOnlyList<Chunk> chunks,
        int latticeWidth,
        int latticeHeight,
        uint mapArea)
    {
        var transform = grid.Transform;

        return new TerrainLayout(
            new MapQuantity(ChunkLayout.SampleSpacingGameUnits, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalXy),
            latticeWidth,
            latticeHeight,
            grid.ChunksX,
            grid.ChunksY,
            0,
            new GeospatialTransform(
                transform.ProjectedCoordinateSystem.ToString(),
                new MapQuantity(transform.OriginEastingNorthing.X, MapQuantityUnit.Meters, MapQuantityFrame.SourceCrs),
                new MapQuantity(transform.OriginEastingNorthing.Y, MapQuantityUnit.Meters, MapQuantityFrame.SourceCrs),
                transform.MetersPerGameUnit,
                transform.VerticalDatum,
                new MapQuantity(transform.VerticalOriginMeters, MapQuantityUnit.Meters, MapQuantityFrame.SourceVertical),
                transform.VerticalExaggeration),
            MapNodataPolicy.Fail,
            HeightSectionVersion,
            mapArea,
            [new MapTerrainBorder(0, 0, (uint)(latticeWidth - 1), (uint)(latticeHeight - 1))],
            chunks);
    }

    private static BlendModel BuildBlend(GeneratedMapPayloadMetadata metadata) =>
        new(metadata.Palette.Names
            .Select((name, index) => new MaterialPaletteEntry((byte)index, name, new AssetReference(TerrainAssetScope, name)))
            .ToArray());

    // Copies GlobalLighting.CreateForGeneratedMap (Simulation Data/Map/GlobalLighting.cs:59), which is internal to Simulation.
    private static MapGlobalLightingRecord BuildGeneratedLighting()
    {
        var sun = new MapGlobalLightRecord(
            new System.Numerics.Vector3(0.38f, 0.38f, 0.38f),
            new System.Numerics.Vector3(0.52f, 0.51f, 0.49f),
            System.Numerics.Vector3.Normalize(new System.Numerics.Vector3(0.50f, 0.35f, -0.79f)));
        var fill = new MapGlobalLightRecord(
            new System.Numerics.Vector3(0.04f, 0.04f, 0.04f),
            new System.Numerics.Vector3(0.08f, 0.08f, 0.08f),
            System.Numerics.Vector3.Normalize(new System.Numerics.Vector3(-0.55f, -0.40f, -0.73f)));
        var configuration = new MapLightingConfigurationRecord(sun, fill, null, sun, fill, null, null, null, null);

        // The engine TimeOfDay is 1-based and the typed Time carries that raw value, as LegacyMapReader does.
        return new MapGlobalLightingRecord(
            6,
            (MapTimeOfDay)(uint)Panopticon.Data.Map.TimeOfDay.Morning,
            new Dictionary<MapTimeOfDay, MapLightingConfigurationRecord>
            {
                [MapTimeOfDay.Morning] = configuration,
                [MapTimeOfDay.Afternoon] = configuration,
                [MapTimeOfDay.Evening] = configuration,
                [MapTimeOfDay.Night] = configuration,
            },
            0);
    }

    private static MapBlendTileData? BuildBlendTileData(
        GeneratedMapPayloadMetadata metadata,
        IReadOnlyList<Chunk> chunks,
        PreviewTextureMap? textureMap,
        int latticeWidth,
        int latticeHeight,
        List<GeneratedMapPackageNotice> diagnostics)
    {
        var palette = metadata.Palette;

        if (palette.Count == 0)
        {
            diagnostics.Add(Notice(
                GeneratedMapPackageDiagnosticCodes.BlendTextureUnresolved,
                "The payload palette is empty; no terrain texture can be materialized; no package was written."));
            return null;
        }

        var canonicalByIndex = new string[palette.Count];
        var unresolved = new List<string>();

        for (var index = 0; index < palette.Count; index++)
        {
            var name = palette.Names[index];
            string? canonical = null;
            var resolution = textureMap is null
                ? PreviewTextureResolution.MissingBinding
                : textureMap.TryResolve(name, out canonical);

            if (resolution == PreviewTextureResolution.Resolved)
            {
                canonicalByIndex[index] = canonical!;
            }
            else
            {
                unresolved.Add(name);
            }
        }

        if (unresolved.Count > 0)
        {
            diagnostics.Add(Notice(
                GeneratedMapPackageDiagnosticCodes.BlendTextureUnresolved,
                $"Palette entries without a resolvable texture binding: {string.Join(", ", unresolved)}; no package was written."));
            return null;
        }

        var table = GeneratedPaletteBlend.FromCanonicalNames(canonicalByIndex);
        var materialIndices = new byte[latticeWidth, latticeHeight];
        var maskFlags = new TerrainMaskFlags[latticeWidth, latticeHeight];

        foreach (var chunk in chunks)
        {
            var originX = chunk.Key.Cx * ChunkLayout.IntervalsPerChunk;
            var originY = chunk.Key.Cy * ChunkLayout.IntervalsPerChunk;
            var coreWidth = Math.Min(ChunkLayout.PointsPerChunkAxis, latticeWidth - originX);
            var coreHeight = Math.Min(ChunkLayout.PointsPerChunkAxis, latticeHeight - originY);
            var materials = chunk.Materials!.Indices;
            var masks = chunk.Masks!.Flags;

            for (var y = 0; y < coreHeight; y++)
            {
                for (var x = 0; x < coreWidth; x++)
                {
                    materialIndices[originX + x, originY + y] = materials[(y * coreWidth) + x];
                    maskFlags[originX + x, originY + y] = (TerrainMaskFlags)masks[(y * coreWidth) + x];
                }
            }
        }

        var tiles = new ushort[latticeWidth, latticeHeight];
        var impassability = new bool[latticeWidth, latticeHeight];

        GeneratedPaletteBlend.PaintTiles(
            tiles,
            impassability,
            table,
            materialIndices,
            maskFlags,
            0,
            latticeWidth,
            latticeHeight,
            out _,
            out _);

        return new MapBlendTileData(
            Version: 8,
            NumTiles: (uint)((long)latticeWidth * latticeHeight),
            Tiles: tiles,
            Blends: new uint[latticeWidth, latticeHeight],
            ThreeWayBlends: new uint[latticeWidth, latticeHeight],
            CliffTextures: new uint[latticeWidth, latticeHeight],
            Impassability: impassability,
            TextureCellCount: 16,
            Textures: table.Textures.Select(name => new MapBlendTextureRecord(name, 0, 16, 4, 0)).ToArray(),
            MagicValue1: 0,
            MagicValue2: 0,
            BlendDescriptions: [],
            ParsedCliffTextureMappingsCount: 0,
            CliffTextureMappings: []);
    }

    // One source feature can be staged twice by overlapping mappings, and one source part can
    // be mapped into several mask features (for example passability plus buildability); the
    // interchange validator rejects every repeated stable id. Exact duplicates collapse to one
    // feature, same-part provenance projections collapse to one entry when their source
    // geometry and source attributes are identical, and conflicts that touch placed objects or
    // waypoints still fail validation unchanged. Keep-first is the explicit input-order policy
    // (mapper rules are ordered); permutation invariance is not claimed.
    private static (IReadOnlyList<GeneratedFeature> Features, IReadOnlyList<GeneratedFeature> ProvenanceFeatures, IReadOnlyList<GeneratedMapPackageNotice> Diagnostics, IReadOnlyList<GeneratedMapPackageNotice> SourceConflicts) DedupeFeatures(
        IReadOnlyList<GeneratedFeature> features)
    {
        var kept = new List<GeneratedFeature>(features.Count);
        var seen = new Dictionary<EmissionKey, GeneratedFeature>();
        var identicalDrops = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var feature in features)
        {
            var key = EmissionKeyOf(feature);

            if (key is { } emissionKey)
            {
                if (seen.TryGetValue(emissionKey, out var first) && SameAttributes(first.Attributes, feature.Attributes))
                {
                    identicalDrops[StableIdOf(feature)] = identicalDrops.TryGetValue(StableIdOf(feature), out var count) ? count + 1 : 1;
                    continue;
                }

                seen.TryAdd(emissionKey, feature);
            }

            kept.Add(feature);
        }

        var provenanceGroups = new Dictionary<string, List<GeneratedFeature>>(StringComparer.Ordinal);

        foreach (var feature in kept)
        {
            var stableId = StableIdOf(feature);

            if (!provenanceGroups.TryGetValue(stableId, out var group))
            {
                group = new List<GeneratedFeature>();
                provenanceGroups.Add(stableId, group);
            }

            group.Add(feature);
        }

        var samePartDrops = new Dictionary<string, int>(StringComparer.Ordinal);
        var sourceConflicts = new List<GeneratedMapPackageNotice>();
        var skippedProvenance = new HashSet<GeneratedFeature>();

        foreach (var group in provenanceGroups.Values)
        {
            if (group.Count <= 1 || group.Count(EmitsPlacedFeature) > 1)
            {
                // Groups with two or more placed emitters keep today's behavior: validation
                // rejects the repeated stable id and the conversion fails.
                continue;
            }

            // A provenance-only group merges only when every member is a projection of the
            // same source part with identical source geometry and source attributes; a group
            // that fails that proof must not silently lose a differing member.
            var conflicts = false;

            for (var index = 1; index < group.Count; index++)
            {
                if (!string.Equals(GeometryText(group[0].Geometry), GeometryText(group[index].Geometry), StringComparison.Ordinal)
                    || !SameAttributes(group[0].Attributes, group[index].Attributes))
                {
                    conflicts = true;
                    break;
                }
            }

            if (conflicts)
            {
                var stableId = StableIdOf(group[0]);
                sourceConflicts.Add(new GeneratedMapPackageNotice(
                    GeneratedMapPackageDiagnosticCodes.StableIdSourceConflict,
                    $"StableId '{stableId}' is shared by {group.Count} features of one source part whose source geometry or source attributes differ; the duplicates cannot be merged.",
                    [stableId]));
                continue;
            }

            for (var index = 1; index < group.Count; index++)
            {
                skippedProvenance.Add(group[index]);
            }

            samePartDrops[StableIdOf(group[0])] = group.Count - 1;
        }

        var provenanceFeatures = new List<GeneratedFeature>(kept.Count);

        foreach (var feature in kept)
        {
            if (!skippedProvenance.Contains(feature))
            {
                provenanceFeatures.Add(feature);
            }
        }

        var diagnostics = new List<GeneratedMapPackageNotice>(identicalDrops.Count + samePartDrops.Count);

        foreach (var pair in identicalDrops)
        {
            diagnostics.Add(new GeneratedMapPackageNotice(
                GeneratedMapPackageDiagnosticCodes.StableIdDeduplicated,
                $"StableId '{pair.Key}' was emitted by {pair.Value + 1} identical duplicate features; the duplicates were dropped.",
                [pair.Key]));
        }

        foreach (var pair in samePartDrops)
        {
            diagnostics.Add(new GeneratedMapPackageNotice(
                GeneratedMapPackageDiagnosticCodes.StableIdDeduplicated,
                $"StableId '{pair.Key}' was emitted by {pair.Value + 1} further features of the same source part; only the first provenance entry was kept.",
                [pair.Key]));
        }

        return (kept, provenanceFeatures, diagnostics, sourceConflicts);
    }

    internal static string StableIdOf(GeneratedFeature feature) => $"{feature.FeatureId}/{feature.PartId}";

    private static bool EmitsPlacedFeature(GeneratedFeature feature) =>
        (feature.Kind == GeneratedFeatureKind.ObjectCandidate && feature.Position is not null && feature.ObjectPlacement is not null)
        || (feature.Kind == GeneratedFeatureKind.Waypoint && feature.Position is not null);

    private static EmissionKey? EmissionKeyOf(GeneratedFeature feature)
    {
        var geometry = feature.Geometry switch
        {
            GeoPointGeometry or GeoLineString or GeoPolygon => GeometryText(feature.Geometry),
            _ => null,
        };

        if (geometry is null)
        {
            return null;
        }

        return new EmissionKey(
            StableIdOf(feature),
            feature.Kind,
            feature.RuleIndex,
            feature.SourceId,
            geometry,
            feature.Position,
            feature.ObjectPlacement,
            feature.Passable,
            feature.Buildable,
            feature.Coverage);
    }

    internal static bool SameAttributes(IReadOnlyDictionary<string, string> left, IReadOnlyDictionary<string, string> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (var pair in left)
        {
            if (!right.TryGetValue(pair.Key, out var value) || value != pair.Value)
            {
                return false;
            }
        }

        return true;
    }

    // Vector layers project every emission from the original payload feature list before
    // provenance dedupe: one source part may legitimately emit several vector features (for
    // example passability plus buildability of one building). Emission identity is the tuple
    // (SourceStableId, Kind, RuleIndex), the same identity the interchange validator checks
    // for duplicates. Exact duplicates collapse to the first emission; any other same-tuple
    // difference is a conflict that fails the conversion, as does a geometry type the vector
    // format cannot represent. Point features are skipped because waypoints and objects
    // already carry them; a point child inside a multi geometry is still converted.
    private static (VectorLayerSet? Layers, IReadOnlyList<GeneratedMapPackageNotice> Conflicts, IReadOnlyList<GeneratedMapPackageNotice> Diagnostics) BuildVectorLayers(
        IReadOnlyList<GeneratedFeature> features)
    {
        var vectorFeatures = new List<VectorFeature>(features.Count);
        var seen = new Dictionary<VectorEmissionKey, VectorEmission>();
        var collapsed = new Dictionary<VectorEmissionKey, int>();
        var conflicts = new List<GeneratedMapPackageNotice>();

        foreach (var feature in features)
        {
            if (feature.Geometry is GeoPointGeometry)
            {
                continue;
            }

            if (ConvertVectorGeometry(feature.Geometry, conflicts) is not { } geometry)
            {
                return (null, conflicts, []);
            }

            var stableId = StableIdOf(feature);
            var key = new VectorEmissionKey(stableId, feature.Kind.ToString(), feature.RuleIndex);

            if (seen.TryGetValue(key, out var first))
            {
                if (string.Equals(first.SourceId, feature.SourceId, StringComparison.Ordinal)
                    && string.Equals(first.GeometryText, VectorGeometryText(feature.Geometry), StringComparison.Ordinal)
                    && SameAttributes(first.Attributes, feature.Attributes)
                    && first.Passable == feature.Passable
                    && first.Buildable == feature.Buildable
                    && first.Coverage == feature.Coverage)
                {
                    collapsed[key] = collapsed.TryGetValue(key, out var count) ? count + 1 : 1;
                    continue;
                }

                conflicts.Add(new GeneratedMapPackageNotice(
                    GeneratedMapPackageDiagnosticCodes.VectorFeatureConflict,
                    $"Vector emission '{stableId}' (kind '{key.Kind}', rule index {key.RuleIndex}) is emitted again with a different SourceId, geometry, attributes, or flags; the conflicting vector emissions cannot be merged.",
                    [stableId]));
                return (null, conflicts, []);
            }

            seen.Add(key, new VectorEmission(
                feature.SourceId,
                VectorGeometryText(feature.Geometry),
                feature.Attributes,
                feature.Passable,
                feature.Buildable,
                feature.Coverage));
            vectorFeatures.Add(new VectorFeature(
                stableId,
                feature.SourceId,
                key.Kind,
                feature.RuleIndex,
                feature.Attributes,
                feature.Passable,
                feature.Buildable,
                feature.Coverage?.ToString(),
                geometry));
        }

        if (vectorFeatures.Count == 0)
        {
            return (null, conflicts, []);
        }

        var diagnostics = new List<GeneratedMapPackageNotice>(collapsed.Count);

        foreach (var pair in collapsed)
        {
            diagnostics.Add(new GeneratedMapPackageNotice(
                GeneratedMapPackageDiagnosticCodes.StableIdDeduplicated,
                $"Vector emission '{pair.Key.SourceStableId}' (kind '{pair.Key.Kind}', rule index {pair.Key.RuleIndex}) was emitted by {pair.Value + 1} identical duplicate features; the identical duplicate vector emissions were collapsed.",
                [pair.Key.SourceStableId]));
        }

        return (new VectorLayerSet(vectorFeatures), conflicts, diagnostics);
    }

    internal static VectorGeometry? ConvertVectorGeometry(GeoGeometry geometry, List<GeneratedMapPackageNotice> conflicts)
    {
        switch (geometry)
        {
            case GeoPointGeometry point:
                return new VectorPointGeometry(ConvertVectorPosition(point.Position));
            case GeoLineString line:
                return new VectorLineStringGeometry(line.Positions.Select(ConvertVectorPosition).ToArray());
            case GeoPolygon polygon:
                return new VectorPolygonGeometry(
                    ConvertVectorRing(polygon.OuterRing),
                    polygon.InnerRings.Select(ConvertVectorRing).ToArray());
            case GeoMultiGeometry multi:
                return ConvertVectorMulti(multi, conflicts);
            default:
                conflicts.Add(new GeneratedMapPackageNotice(
                    GeneratedMapPackageDiagnosticCodes.VectorFeatureConflict,
                    $"Feature geometry type '{geometry.GetType().Name}' is not a supported vector geometry; the conversion cannot represent it."));
                return null;
        }
    }

    private static VectorMultiGeometry? ConvertVectorMulti(GeoMultiGeometry multi, List<GeneratedMapPackageNotice> conflicts)
    {
        var children = new List<VectorGeometry>(multi.Geometries.Count);

        foreach (var child in multi.Geometries)
        {
            if (ConvertVectorGeometry(child, conflicts) is not { } converted)
            {
                return null;
            }

            children.Add(converted);
        }

        return new VectorMultiGeometry(children);
    }

    private static VectorRing ConvertVectorRing(GeoRing ring) =>
        new(ring.Positions.Select(ConvertVectorPosition).ToArray());

    private static VectorPosition ConvertVectorPosition(GeoPosition position) =>
        new(position.Coordinate.X, position.Coordinate.Y, position.AltitudeMeters);

    // Vector identity comparison text. GeometryText renders a multi geometry as the bare
    // type name, which would make distinct same-tuple multis look identical and collapse
    // instead of conflicting, so multis render their children recursively. Line, polygon,
    // and point texts stay identical to GeometryText.
    internal static string VectorGeometryText(GeoGeometry geometry) => geometry switch
    {
        GeoMultiGeometry multi => "Multi(" + string.Join(", ", multi.Geometries.Select(VectorGeometryText)) + ")",
        _ => GeometryText(geometry),
    };

    private static PlacedObjectSet? BuildObjects(
        IReadOnlyList<GeneratedFeature> features,
        IReadOnlyList<PlacedObject> bridgeObjects,
        IReadOnlyList<PlacedObject> skirmishWaypoints)
    {
        var objects = new List<PlacedObject>();

        foreach (var feature in features)
        {
            if (feature.Kind != GeneratedFeatureKind.ObjectCandidate
                || feature.Position is not { } position
                || feature.ObjectPlacement is not { } placement)
            {
                continue;
            }

            // The resident map format stores object positions and angles as float32, and
            // the import gate rejects any value that would not survive that storage. Map object Z is
            // a height above the terrain (the engine adds the ground height at load), so a draped
            // candidate is written at zero rather than at its absolute terrain height.
            objects.Add(new PlacedObject(
                feature.FeatureId,
                GameXy((float)position.X),
                GameXy((float)position.Y),
                GameZ(0d),
                (float)(placement.OrientationDegrees * Math.PI / 180d),
                new AssetReference(LegacyAssetScope, placement.ObjectDefinition),
                0u,
                new Dictionary<string, MapPropertyValue>()));
        }

        objects.AddRange(bridgeObjects);
        objects.AddRange(skirmishWaypoints);

        return objects.Count == 0 ? null : new PlacedObjectSet(objects);
    }

    // The shift is zero when every channel bed is already at or above the height origin. Otherwise it
    // is the smallest multiple of 5 game units that lifts the lowest bed to zero or above. 5 game units
    // is 128 resident height quanta (5 = 128 * 0.0390625), so every shifted sample stays on the grid.
    private const int WaterOriginShiftGranularityUnits = 5;

    private static int WaterOriginShiftUnits(IReadOnlyList<GeneratedWaterAreaBuilder.WaterPlan> plans)
    {
        if (plans.Count == 0)
        {
            return 0;
        }

        var lowestBed = double.PositiveInfinity;

        for (var index = 0; index < plans.Count; index++)
        {
            lowestBed = Math.Min(lowestBed, plans[index].PayloadZ - plans[index].DepthGameUnits);
        }

        if (lowestBed >= 0d)
        {
            return 0;
        }

        return checked((int)(WaterOriginShiftGranularityUnits * Math.Ceiling(-lowestBed / WaterOriginShiftGranularityUnits)));
    }

    // Lowers the stored origin by shiftUnits game units while keeping the world height of every
    // stored value unchanged: origin' = origin - shift * metersPerGameUnit / exaggeration.
    private static PayloadGridDefinition ShiftVerticalOrigin(PayloadGridDefinition grid, int shiftUnits)
    {
        var transform = grid.Transform;
        var shifted = new GeospatialMapTransform(
            transform.SourceCoordinateSystems,
            transform.ProjectedCoordinateSystem,
            transform.OriginEastingNorthing,
            transform.MetersPerGameUnit,
            transform.VerticalDatum,
            transform.VerticalOriginMeters - (shiftUnits * transform.MetersPerGameUnit / transform.VerticalExaggeration),
            transform.VerticalExaggeration);

        return new PayloadGridDefinition(
            grid.ChunksX,
            grid.ChunksY,
            shifted,
            grid.PlayableArea,
            grid.ImageryPixelsPerSample,
            grid.SlopeThresholds,
            grid.LatticeWidth,
            grid.LatticeHeight);
    }

    // The payload keeps every chunk fixed full-size (131 stored height points and 129 core
    // points per axis); the interchange and package validators expect the east and north
    // edge chunks partial-core sized from Layout.LatticeWidth/Height. Trimming copies the
    // leading (core + 2) stored height block, whose apron columns still come from the
    // payload's own apron samples, and the leading core block of materials and masks.
    private static void TrimPartialEdgeLayers(List<Chunk> chunks, int latticeWidth, int latticeHeight)
    {
        for (var index = 0; index < chunks.Count; index++)
        {
            var chunk = chunks[index];
            var coreWidth = Math.Min(ChunkLayout.PointsPerChunkAxis, latticeWidth - (chunk.Key.Cx * ChunkLayout.IntervalsPerChunk));
            var coreHeight = Math.Min(ChunkLayout.PointsPerChunkAxis, latticeHeight - (chunk.Key.Cy * ChunkLayout.IntervalsPerChunk));

            if (coreWidth == ChunkLayout.PointsPerChunkAxis && coreHeight == ChunkLayout.PointsPerChunkAxis)
            {
                continue;
            }

            var storedWidth = coreWidth + 2;
            var storedHeight = coreHeight + 2;
            var sourceHeights = chunk.Heights.Samples;
            var heights = new float[storedWidth * storedHeight];

            for (var row = 0; row < storedHeight; row++)
            {
                for (var column = 0; column < storedWidth; column++)
                {
                    heights[(row * storedWidth) + column] = sourceHeights[(row * ChunkLayout.StoredPointsPerChunkAxis) + column];
                }
            }

            chunks[index] = chunk with
            {
                Heights = new HeightLayer(heights),
                Materials = new MaterialLayer(TrimCore(chunk.Materials!.Indices, coreWidth, coreHeight)),
                Masks = new MaskLayer(TrimCore(chunk.Masks!.Flags, coreWidth, coreHeight)),
                BaselineMasks = new MaskLayer(TrimCore(chunk.BaselineMasks!.Flags, coreWidth, coreHeight)),
            };
        }
    }

    private static byte[] TrimCore(IReadOnlyList<byte> source, int coreWidth, int coreHeight)
    {
        var trimmed = new byte[coreWidth * coreHeight];

        for (var row = 0; row < coreHeight; row++)
        {
            for (var column = 0; column < coreWidth; column++)
            {
                trimmed[(row * coreWidth) + column] = source[(row * ChunkLayout.PointsPerChunkAxis) + column];
            }
        }

        return trimmed;
    }

    private static void ShiftChunkHeights(List<Chunk> chunks, int shiftUnits)
    {
        for (var chunkIndex = 0; chunkIndex < chunks.Count; chunkIndex++)
        {
            var source = chunks[chunkIndex].Heights.Samples;
            var shifted = new float[source.Count];

            for (var sample = 0; sample < source.Count; sample++)
            {
                var value = (double)source[sample] + shiftUnits;
                var quotient = value / HeightQuantizationStep;

                if (quotient != Math.Round(quotient, MidpointRounding.ToEven) || (float)value != value)
                {
                    throw new InvalidOperationException($"Shifted terrain sample {value.ToString("R", CultureInfo.InvariantCulture)} is not exactly representable on the resident height grid.");
                }

                shifted[sample] = (float)value;
            }

            chunks[chunkIndex] = chunks[chunkIndex] with { Heights = new HeightLayer(shifted) };
        }
    }

    // Features with a game-unit position move with the terrain so objects and mapped waypoints keep
    // their world height. Skirmish starts are not features and stay at terrain-relative Z zero.
    private static IReadOnlyList<GeneratedFeature> ShiftFeaturePositions(IReadOnlyList<GeneratedFeature> features, int shiftUnits)
    {
        var shifted = new List<GeneratedFeature>(features.Count);

        foreach (var feature in features)
        {
            if (feature.Position is not { } position)
            {
                shifted.Add(feature);
                continue;
            }

            shifted.Add(new GeneratedFeature(
                feature.Kind,
                feature.Geometry,
                feature.SourceId,
                feature.FeatureId,
                feature.PartId,
                feature.RuleIndex,
                feature.Attributes,
                new GamePosition(position.X, position.Y, position.Z + shiftUnits),
                feature.ObjectPlacement,
                feature.Passable,
                feature.Buildable,
                feature.Coverage,
                feature.EdgeCut,
                feature.RetainClipped));
        }

        return shifted;
    }

    private static bool TryCarveWater(
        IReadOnlyList<GeneratedWaterAreaBuilder.WaterPlan> plans,
        IReadOnlyList<int> zs,
        List<Chunk> chunks,
        int latticeWidth,
        int latticeHeight,
        List<GeneratedMapPackageNotice> diagnostics)
    {
        var entries = new List<WaterTerrainCarver.CarveSample>();

        for (var index = 0; index < plans.Count; index++)
        {
            var plan = plans[index];
            var plane = zs[index];
            var bed = plane - plan.DepthGameUnits;

            // Guard only: the origin re-reference makes every bed nonnegative for valid input.
            if (bed < 0d)
            {
                diagnostics.Add(Notice(
                    GeneratedMapPackageDiagnosticCodes.WaterBedBelowOrigin,
                    $"Water trigger '{plan.TriggerIdentity}' channel bed {CoordinateText(bed)} game units lies below the height origin at plane {plane}; lower verticalPolicy.originMeters in the manifest. No package was written."));
                return false;
            }

            var carve = WaterTerrainCarver.Plan(
                plan.Piece,
                plane,
                plan.DepthGameUnits,
                latticeWidth,
                latticeHeight,
                (x, y) => SampleCarveSource(chunks, latticeWidth, latticeHeight, x, y));

            if (carve.BelowOriginCount > 0)
            {
                diagnostics.Add(Notice(
                    GeneratedMapPackageDiagnosticCodes.WaterBedBelowOrigin,
                    $"Water trigger '{plan.TriggerIdentity}' lowers {carve.BelowOriginCount} lattice sample(s) below the height origin at plane {plane}; lower verticalPolicy.originMeters in the manifest. No package was written."));
                return false;
            }

            entries.AddRange(carve.Samples);
            diagnostics.Add(Notice(
                GeneratedMapPackageDiagnosticCodes.WaterTerrainCarved,
                $"Carved water '{plan.TriggerIdentity}' under plane {plane} game units: {carve.CarvedCount} lattice sample(s) lowered, {carve.FullDepthCount} at full depth; channel depth {CoordinateText(plan.DepthGameUnits)} game units ({plan.DepthSource}); realised depth below the plane, min {DepthText(carve.MinRealisedDepth)}, median {DepthText(carve.MedianRealisedDepth)} game units; lattice samples outside the polygon, inside holes, and in unselected sources are unchanged."));
        }

        WaterTerrainCarver.Apply(chunks, latticeWidth, latticeHeight, entries);
        return true;
    }

    private static string DepthText(double value) => double.IsNaN(value) ? "none" : CoordinateText(value);

    // The last lattice column (latticeWidth - 1) is core in the final chunk, not in a chunk past the
    // grid, so the owner index clamps to the last chunk. Reads the stored value from the owner copy.
    private static double SampleCarveSource(IReadOnlyList<Chunk> chunks, int latticeWidth, int latticeHeight, int latticeX, int latticeY)
    {
        var lastChunkX = (latticeWidth - 2) / ChunkLayout.IntervalsPerChunk;
        var lastChunkY = (latticeHeight - 2) / ChunkLayout.IntervalsPerChunk;
        var cx = Math.Min(latticeX / ChunkLayout.IntervalsPerChunk, lastChunkX);
        var cy = Math.Min(latticeY / ChunkLayout.IntervalsPerChunk, lastChunkY);
        var chunk = chunks.Single(candidate => candidate.Key.Cx == cx && candidate.Key.Cy == cy);
        var originX = cx * ChunkLayout.IntervalsPerChunk;
        var originY = cy * ChunkLayout.IntervalsPerChunk;
        var coreWidth = Math.Min(ChunkLayout.PointsPerChunkAxis, latticeWidth - originX);
        var column = latticeX - originX + 1;
        var row = latticeY - originY + 1;

        return chunk.Heights.Samples[(row * (coreWidth + 2)) + column];
    }

    // Landing grading (WP1029): the engine bridge deck rides the terrain height at the line
    // endpoints, so generated maps need the terrain to ramp to the deck at each landing;
    // otherwise ground vehicles drive off an abrupt step into the gorge. The band rule is
    // the shared Panopticon.Terrain.BridgeLandingBand: this pass collects the matched
    // bridge lines (rules on the runtime path plan excluded), applies the planned targets
    // in order, and counts the cells whose written height changed; the last write per
    // cell wins. The supported bridge template's approach corridor is planned at runtime
    // from pristine heights, so bridge lines matching that template skip grading entirely.
    private static int GradeBridgeLandings(
        List<Chunk> chunks,
        int latticeWidth,
        int latticeHeight,
        IReadOnlyList<GeneratedFeature> features,
        IReadOnlyList<BridgeRule> rules,
        List<GeneratedMapPackageNotice> diagnostics)
    {
        var lines = new List<(double StartX, double StartY, double EndX, double EndY)>();

        foreach (var feature in features)
        {
            // An edge-cut line is omitted from the bridge pass, so it gets no landing ramp either.
            if (MatchBridgeRule(rules, feature) is not { } rule
                || UsesRuntimePathPlan(rule)
                || feature.EdgeCut
                || feature.Geometry is not GeoLineString line
                || line.Positions.Count != 2)
            {
                continue;
            }

            var start = line.Positions[0].Coordinate;
            var end = line.Positions[1].Coordinate;

            if (start.X == end.X && start.Y == end.Y)
            {
                // Degenerate lines fail conversion in the pair pass; leave terrain untouched.
                continue;
            }

            lines.Add((start.X, start.Y, end.X, end.Y));
        }

        var targets = Panopticon.Terrain.BridgeLandingBand.Plan(
            (x, y) => SampleLatticeHeight(chunks, latticeWidth, latticeHeight, x, y),
            latticeWidth,
            latticeHeight,
            ChunkLayout.SampleSpacingGameUnits,
            lines);

        var changed = ApplyBridgeLandingTargets(chunks, latticeWidth, latticeHeight, targets);

        if (changed > 0)
        {
            diagnostics.Add(new GeneratedMapPackageNotice(
                GeneratedMapPackageDiagnosticCodes.BridgeLandingGrading,
                $"Graded {changed} lattice cell(s) at bridge landings toward the bridge decks (ramp {Panopticon.Terrain.BridgeLandingBand.RampDistance.ToString(CultureInfo.InvariantCulture)} game units, cross-width ±{Panopticon.Terrain.BridgeLandingBand.CrossWidth.ToString(CultureInfo.InvariantCulture)}, deck offset {Panopticon.Terrain.BridgeLandingBand.ApproachDeckOffset.ToString(CultureInfo.InvariantCulture)})."));
        }

        return changed;
    }

    private static int ApplyBridgeLandingTargets(
        List<Chunk> chunks,
        int latticeWidth,
        int latticeHeight,
        IReadOnlyList<Panopticon.Terrain.BridgeLandingBand.Target> targets)
    {
        if (targets.Count == 0)
        {
            return 0;
        }

        // Copy each affected chunk's height array at most once and commit only dirty chunks
        // so batched writes preserve per-target change semantics without per-target copies.
        var workingCopies = new float[]?[chunks.Count];
        var dirty = new bool[chunks.Count];
        var changed = 0;

        foreach (var target in targets)
        {
            var elevation = Panopticon.Terrain.BridgeLandingBand.ToElevation(target.Height);

            // Off-grid-range targets keep the original height instead of poisoning conversion.
            if (elevation is null)
            {
                continue;
            }

            var quantized = (float)(elevation.Value * Panopticon.Terrain.BridgeLandingBand.ElevationStep);
            var targetChanged = false;

            // Core copies and the neighbouring chunks' apron copies all carry this lattice point.
            for (var chunkIndex = 0; chunkIndex < chunks.Count; chunkIndex++)
            {
                var chunk = chunks[chunkIndex];
                var originX = chunk.Key.Cx * ChunkLayout.IntervalsPerChunk;
                var originY = chunk.Key.Cy * ChunkLayout.IntervalsPerChunk;
                var coreWidth = Math.Min(ChunkLayout.PointsPerChunkAxis, latticeWidth - originX);
                var coreHeight = Math.Min(ChunkLayout.PointsPerChunkAxis, latticeHeight - originY);
                var column = target.X - originX + 1;
                var row = target.Y - originY + 1;

                if (column < 0 || column > coreWidth + 1 || row < 0 || row > coreHeight + 1)
                {
                    continue;
                }

                var index = (row * (coreWidth + 2)) + column;
                var samples = workingCopies[chunkIndex] ??= chunk.Heights.Samples.ToArray();

                if (samples[index] == quantized)
                {
                    continue;
                }

                samples[index] = quantized;
                dirty[chunkIndex] = true;
                targetChanged = true;
            }

            if (targetChanged)
            {
                changed++;
            }
        }

        for (var chunkIndex = 0; chunkIndex < chunks.Count; chunkIndex++)
        {
            if (!dirty[chunkIndex])
            {
                continue;
            }

            chunks[chunkIndex] = chunks[chunkIndex] with { Heights = new HeightLayer(workingCopies[chunkIndex]!) };
        }

        return changed;
    }

    // Bridge emission keeps the Scene3D pairing contract (Scene3D.LoadObjects pairs the
    // BridgeStart object at index i with the BridgeEnd object at index i+1): every pair is
    // appended adjacently and pairs are emitted contiguously, so no feature or skirmish
    // object can split one. Matched features without straight two-point line geometry are
    // skipped with a diagnostic; a degenerate zero-length line fails the conversion.
    private static bool TryBuildBridgePairs(
        IReadOnlyList<GeneratedFeature> features,
        IReadOnlyList<BridgeRule> rules,
        IReadOnlyList<Chunk> chunks,
        int latticeWidth,
        int latticeHeight,
        List<PlacedObject> objects,
        List<GeneratedMapPackageNotice> diagnostics)
    {
        var pairs = 0;
        var pathPlanPairs = 0;
        var skipped = new List<(string StableId, string Text)>();
        var duplicates = new List<string>();
        var omitted = new List<string>();
        // Default tuple equality is ordinal per string member: exactly the identity
        // comparison this dedupe needs.
        var seen = new HashSet<(string SourceId, string StableId)>();

        foreach (var feature in features)
        {
            if (MatchBridgeRule(rules, feature) is not { } rule)
            {
                continue;
            }

            // One source part can reach this pass more than once (overlapping feature
            // mappings, or a payload author staging the same part twice); only the first
            // emission per (SourceId, stable identity) may place a bridge, so one line
            // never stacks duplicate Scene3D bridges at identical coordinates.
            if (!seen.Add((feature.SourceId, StableIdOf(feature))))
            {
                duplicates.Add(StableIdOf(feature));
                continue;
            }

            if (feature.Geometry is not GeoLineString line)
            {
                skipped.Add((StableIdOf(feature), $"{StableIdOf(feature)} ({feature.Geometry.GetType().Name} geometry)"));
                continue;
            }

            if (line.Positions.Count != 2)
            {
                skipped.Add((StableIdOf(feature), $"{StableIdOf(feature)} ({line.Positions.Count}-point line)"));
                continue;
            }

            // A span that crosses the map edge is omitted whole, not clipped into a shorter bridge.
            if (feature.EdgeCut)
            {
                omitted.Add(StableIdOf(feature));
                continue;
            }

            // Endpoints snap to float32: the resident map format stores object positions as
            // float32 and the import gate rejects any position that would not survive it.
            var startX = (double)(float)line.Positions[0].Coordinate.X;
            var startY = (double)(float)line.Positions[0].Coordinate.Y;
            var endX = (double)(float)line.Positions[1].Coordinate.X;
            var endY = (double)(float)line.Positions[1].Coordinate.Y;

            if (startX == endX && startY == endY)
            {
                diagnostics.Add(new GeneratedMapPackageNotice(
                    GeneratedMapPackageDiagnosticCodes.BridgeLineDegenerate,
                    $"Bridge feature '{StableIdOf(feature)}' is a zero-length line; no bridge can be placed; no package was written.",
                    [StableIdOf(feature)]));
                return false;
            }

            // The bridge template renders between the two endpoint positions; the object
            // angle carries the planar bearing from start to end stored exactly as the
            // float32 angle the resident format keeps, and Z comes from the quantized chunk
            // heights this converter writes.
            var orientation = (double)(float)Math.Atan2(endY - startY, endX - startX);
            var pairIndex = pairs + 1;

            // The generated-provenance property is the runtime marker that scopes bridge
            // roadway surfaces to generated bridges: RuntimeBridge copies LegacyProperties
            // onto the MapObject, and Scene3D registers surfaces only for marked bridges.
            // The marker constants live on Panopticon.Terrain.Bridge, which this project
            // references (Preview → Simulation).
            var provenance = new Dictionary<string, MapPropertyValue>
            {
                [Panopticon.Terrain.Bridge.GeneratedProvenanceKey] =
                    new MapPropertyValue.AsciiStringValue(Panopticon.Terrain.Bridge.GeneratedProvenanceValue),
            };

            // The runtime plans the supported template's approach corridor from pristine
            // heights, so the pair is marked as a path-plan handoff instead of relying on
            // graded landing terrain.
            if (UsesRuntimePathPlan(rule))
            {
                provenance[Panopticon.Terrain.GeneratedBridgePathHandoff.Key] =
                    new MapPropertyValue.IntegerValue(Panopticon.Terrain.GeneratedBridgePathHandoff.Version);
                pathPlanPairs++;
            }

            objects.Add(new PlacedObject(
                $"Bridge_{pairIndex}_Start",
                GameXy(startX),
                GameXy(startY),
                GameZ(SampleLatticeHeight(chunks, latticeWidth, latticeHeight, startX, startY)),
                orientation,
                new AssetReference(LegacyAssetScope, rule.BridgeTemplate),
                (uint)Panopticon.Data.Map.RoadType.BridgeStart,
                provenance));
            objects.Add(new PlacedObject(
                $"Bridge_{pairIndex}_End",
                GameXy(endX),
                GameXy(endY),
                GameZ(SampleLatticeHeight(chunks, latticeWidth, latticeHeight, endX, endY)),
                orientation,
                new AssetReference(LegacyAssetScope, rule.BridgeTemplate),
                (uint)Panopticon.Data.Map.RoadType.BridgeEnd,
                provenance));
            pairs++;
        }

        if (pairs > 0 || omitted.Count > 0)
        {
            var omittedClause = omitted.Count > 0
                ? $"; omitted {omitted.Count.ToString(CultureInfo.InvariantCulture)} edge-cut bridge line(s)"
                : string.Empty;
            diagnostics.Add(new GeneratedMapPackageNotice(
                GeneratedMapPackageDiagnosticCodes.BridgePairsEmitted,
                $"Emitted {pairs} bridge pair(s) ({pairs * 2} placed objects) from the bridge rules{omittedClause}."));
        }

        if (pathPlanPairs > 0)
        {
            diagnostics.Add(new GeneratedMapPackageNotice(
                GeneratedMapPackageDiagnosticCodes.BridgePathPlanHandoff,
                $"Left {pathPlanPairs} bridge pair(s) ({pathPlanPairs * 2} placed objects) at their original landing heights for the runtime approach plan."));
        }

        if (skipped.Count > 0)
        {
            diagnostics.Add(new GeneratedMapPackageNotice(
                GeneratedMapPackageDiagnosticCodes.BridgeFeaturesSkipped,
                $"Skipped {skipped.Count} bridge-matched feature(s) without straight two-point line geometry: {string.Join(", ", skipped.Select(entry => entry.Text))}.",
                [.. skipped.Select(entry => entry.StableId)]));
        }

        if (duplicates.Count > 0)
        {
            // The message lists each identity once; the notice carries the same
            // deduplicated identities in message order.
            var distinctDuplicates = duplicates.Distinct(StringComparer.Ordinal).ToArray();
            diagnostics.Add(new GeneratedMapPackageNotice(
                GeneratedMapPackageDiagnosticCodes.BridgeDuplicatesIgnored,
                $"Ignored {duplicates.Count} duplicate bridge emission(s) for source parts already bridged: {string.Join(", ", distinctDuplicates)}.",
                distinctDuplicates));
        }

        foreach (var stableId in omitted)
        {
            diagnostics.Add(new GeneratedMapPackageNotice(
                GeneratedMapPackageDiagnosticCodes.BridgeEdgeCutOmitted,
                $"Omitted bridge '{stableId}': its source line crosses the map edge; structures cut by the map edge are not drawn.",
                [stableId]));
        }

        return true;
    }

    // Road emission keeps the Scene3D pairing contract (Scene3D.LoadObjects pairs the
    // RoadStart object at index i with the RoadEnd object at index i+1), one pair per line
    // segment. Shared vertices snap to the same float32 position, so the engine topology
    // joins the segments of one line and the lines that meet at a junction.
    private static bool TryBuildRoadSegments(
        IReadOnlyList<GeneratedFeature> features,
        IReadOnlyList<RoadRule> rules,
        List<PlacedObject> objects,
        List<GeneratedMapPackageNotice> diagnostics)
    {
        foreach (var rule in rules)
        {
            if (!RoadRule.VerifiedGeneralsTemplateNames.Contains(rule.RoadTemplate, StringComparer.Ordinal))
            {
                diagnostics.Add(Notice(
                    GeneratedMapPackageDiagnosticCodes.RoadTemplateInvalid,
                    $"Road rule for source '{rule.SourceId}' names the unverified road template '{rule.RoadTemplate}'; no package was written."));
                return false;
            }
        }

        var segmentsPerTemplate = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var skipped = new List<string>();
        var seen = new HashSet<(string SourceId, string StableId)>();

        foreach (var feature in features)
        {
            var rule = rules.FirstOrDefault(candidate => string.Equals(candidate.SourceId, feature.SourceId, StringComparison.Ordinal));

            if (rule is null || !seen.Add((feature.SourceId, StableIdOf(feature))))
            {
                continue;
            }

            var template = rule.RoadTemplate;

            if (rule.TemplateAttribute is { } attribute && feature.Attributes.TryGetValue(attribute, out var named))
            {
                if (!RoadRule.VerifiedGeneralsTemplateNames.Contains(named, StringComparer.Ordinal))
                {
                    diagnostics.Add(new GeneratedMapPackageNotice(
                        GeneratedMapPackageDiagnosticCodes.RoadTemplateInvalid,
                        $"Road feature '{StableIdOf(feature)}' names the unverified road template '{named}' in attribute '{attribute}'; no package was written.",
                        [StableIdOf(feature)]));
                    return false;
                }

                template = named;
            }

            float? widthScale = null;

            if (rule.WidthScaleAttribute is { } scaleAttribute && feature.Attributes.TryGetValue(scaleAttribute, out var scaleText))
            {
                if (!double.TryParse(scaleText, NumberStyles.Float, CultureInfo.InvariantCulture, out var scale)
                    || !double.IsFinite(scale)
                    || scale < RoadRule.MinimumWidthScale
                    || scale > RoadRule.MaximumWidthScale)
                {
                    diagnostics.Add(new GeneratedMapPackageNotice(
                        GeneratedMapPackageDiagnosticCodes.RoadWidthScaleInvalid,
                        $"Road feature '{StableIdOf(feature)}' has width scale '{scaleText}' in attribute '{scaleAttribute}'; expected a number from {RoadRule.MinimumWidthScale.ToString(CultureInfo.InvariantCulture)} to {RoadRule.MaximumWidthScale.ToString(CultureInfo.InvariantCulture)}; no package was written.",
                        [StableIdOf(feature)]));
                    return false;
                }

                widthScale = (float)scale;
            }

            if (feature.Geometry is not GeoLineString line)
            {
                skipped.Add($"{StableIdOf(feature)} ({feature.Geometry.GetType().Name} geometry)");
                continue;
            }

            var points = new List<(float X, float Y)>(line.Positions.Count);

            foreach (var position in line.Positions)
            {
                var point = ((float)position.Coordinate.X, (float)position.Coordinate.Y);

                if (points.Count == 0 || points[^1] != point)
                {
                    points.Add(point);
                }
            }

            if (points.Count < 2)
            {
                skipped.Add($"{StableIdOf(feature)} ({points.Count} distinct point(s))");
                continue;
            }

            for (var index = 1; index < points.Count; index++)
            {
                var (startX, startY) = points[index - 1];
                var (endX, endY) = points[index];
                var orientation = MathF.Atan2(endY - startY, endX - startX);
                var name = $"Road_{StableIdOf(feature)}_{index.ToString(CultureInfo.InvariantCulture)}";

                objects.Add(new PlacedObject(
                    $"{name}_Start",
                    GameXy(startX),
                    GameXy(startY),
                    GameZ(0d),
                    orientation,
                    new AssetReference(LegacyAssetScope, template),
                    (uint)Panopticon.Data.Map.RoadType.Start,
                    RoadProperties(widthScale)));
                objects.Add(new PlacedObject(
                    $"{name}_End",
                    GameXy(endX),
                    GameXy(endY),
                    GameZ(0d),
                    orientation,
                    new AssetReference(LegacyAssetScope, template),
                    (uint)Panopticon.Data.Map.RoadType.End,
                    RoadProperties(widthScale)));
            }

            var countKey = widthScale is { } keyScale
                ? $"{template} x{keyScale.ToString("R", CultureInfo.InvariantCulture)}"
                : template;
            segmentsPerTemplate[countKey] = segmentsPerTemplate.GetValueOrDefault(countKey) + points.Count - 1;
        }

        if (segmentsPerTemplate.Count > 0)
        {
            var counts = string.Join(", ", segmentsPerTemplate.Select(entry => $"{entry.Key} {entry.Value.ToString(CultureInfo.InvariantCulture)}"));
            diagnostics.Add(Notice(
                GeneratedMapPackageDiagnosticCodes.RoadSegmentsEmitted,
                $"Emitted {segmentsPerTemplate.Values.Sum().ToString(CultureInfo.InvariantCulture)} road segment(s) ({counts})."));
        }

        if (skipped.Count > 0)
        {
            diagnostics.Add(Notice(
                GeneratedMapPackageDiagnosticCodes.RoadFeaturesSkipped,
                $"Skipped {skipped.Count.ToString(CultureInfo.InvariantCulture)} road feature(s): {string.Join(", ", skipped)}."));
        }

        return true;
    }

    // Absent scale keeps the empty property set, so packages without the opt-in stay byte-identical.
    private static Dictionary<string, MapPropertyValue> RoadProperties(float? widthScale)
    {
        var properties = new Dictionary<string, MapPropertyValue>();

        if (widthScale is { } scale)
        {
            properties[Panopticon.Terrain.Roads.RoadTemplate.GeneratedWidthScaleKey] = new MapPropertyValue.RealValue(scale);
        }

        return properties;
    }

    // First matching rule in declaration order wins; a rule matches when the source id is
    // equal and the optional attribute predicate holds (attribute present, and when the rule
    // declares a value, that exact value).
    private static BridgeRule? MatchBridgeRule(IReadOnlyList<BridgeRule> rules, GeneratedFeature feature)
    {
        foreach (var rule in rules)
        {
            if (!string.Equals(rule.SourceId, feature.SourceId, StringComparison.Ordinal))
            {
                continue;
            }

            if (rule.FeatureAttribute is { } attribute
                && (!feature.Attributes.TryGetValue(attribute, out var value)
                    || (rule.FeatureValue is { } expected && value != expected)))
            {
                continue;
            }

            return rule;
        }

        return null;
    }

    // The supported template's approach corridor is planned at runtime from pristine
    // heights, so the landing band must not grade the terrain under it.
    private static bool UsesRuntimePathPlan(BridgeRule rule)
    {
        return string.Equals(rule.BridgeTemplate, Panopticon.Terrain.BridgeSurface.SupportedTemplateName, StringComparison.OrdinalIgnoreCase);
    }

    // The engine's player starts are MapObjects with the starred waypoint type name whose
    // waypointID/waypointName properties the runtime waypoint scanner reads (Waypoint.CreateWaypointMapObject,
    // Scripting/Waypoints.cs); Scene3D resolves Player_{N}_Start 1-based. Player starts are terrain-relative with Z zero because
    // Scene3D.CreateSkirmishPlayerStartingBuilding adds the terrain height once, the same contract as new-map starts;
    // mapped waypoints keep absolute elevation.
    private static bool TryBuildSkirmishStarts(
        IReadOnlyList<GeneratedMapSkirmishSlot> slots,
        IReadOnlyList<Chunk> chunks,
        int latticeWidth,
        int latticeHeight,
        List<PlacedObject> waypoints,
        List<string> factions,
        List<GeneratedMapPackageNotice> diagnostics)
    {
        var extentX = (double)(latticeWidth - 1) * ChunkLayout.SampleSpacingGameUnits;
        var extentY = (double)(latticeHeight - 1) * ChunkLayout.SampleSpacingGameUnits;
        var seen = new HashSet<(double X, double Y)>();

        for (var index = 0; index < slots.Count; index++)
        {
            var slot = slots[index];
            var faction = slot.FactionTemplateName;

            if (!GeneralsGeneratedMapSkirmishConfiguration.GeneralsFactionTemplateNames.Contains(faction))
            {
                diagnostics.Add(Notice(
                    GeneratedMapPackageDiagnosticCodes.SkirmishConfiguration,
                    $"Skirmish slot {index + 1} declares faction '{faction}', which is not a known player template; known factions: {string.Join(", ", GeneralsGeneratedMapSkirmishConfiguration.GeneralsFactionTemplateNames)}; no package was written."));
                return false;
            }

            if (!double.IsFinite(slot.X) || !double.IsFinite(slot.Y) || slot.X < 0 || slot.Y < 0 || slot.X > extentX || slot.Y > extentY)
            {
                diagnostics.Add(Notice(
                    GeneratedMapPackageDiagnosticCodes.SkirmishConfiguration,
                    $"Skirmish slot {index + 1} declares the start position ({CoordinateText(slot.X)}, {CoordinateText(slot.Y)}), which is outside the map extent 0..{CoordinateText(extentX)} x 0..{CoordinateText(extentY)} game units; no package was written."));
                return false;
            }

            if (!seen.Add((slot.X, slot.Y)))
            {
                diagnostics.Add(Notice(
                    GeneratedMapPackageDiagnosticCodes.SkirmishConfiguration,
                    $"Skirmish slot {index + 1} repeats the start position ({CoordinateText(slot.X)}, {CoordinateText(slot.Y)}) of an earlier slot; every slot needs its own start position; no package was written."));
                return false;
            }

            var name = $"Player_{index + 1}_Start";
            waypoints.Add(new PlacedObject(
                name,
                GameXy(slot.X),
                GameXy(slot.Y),
                GameZ(0d),
                0d,
                new AssetReference(LegacyAssetScope, Panopticon.Scripting.Waypoint.ObjectTypeName),
                0u,
                new Dictionary<string, MapPropertyValue>
                {
                    ["waypointID"] = new MapPropertyValue.IntegerValue(index + 1),
                    ["waypointName"] = new MapPropertyValue.AsciiStringValue(name),
                }));
            factions.Add(faction);
        }

        return true;
    }

    private static float SampleLatticeHeight(IReadOnlyList<Chunk> chunks, int latticeWidth, int latticeHeight, double x, double y)
    {
        var latticeX = Math.Clamp((int)Math.Round(x / ChunkLayout.SampleSpacingGameUnits), 0, latticeWidth - 1);
        var latticeY = Math.Clamp((int)Math.Round(y / ChunkLayout.SampleSpacingGameUnits), 0, latticeHeight - 1);

        return SampleLatticeHeight(chunks, latticeWidth, latticeHeight, latticeX, latticeY);
    }

    private static float SampleLatticeHeight(IReadOnlyList<Chunk> chunks, int latticeWidth, int latticeHeight, int latticeX, int latticeY)
    {
        var cx = latticeX / ChunkLayout.IntervalsPerChunk;
        var cy = latticeY / ChunkLayout.IntervalsPerChunk;
        var chunk = chunks.Single(candidate => candidate.Key.Cx == cx && candidate.Key.Cy == cy);
        var originX = cx * ChunkLayout.IntervalsPerChunk;
        var originY = cy * ChunkLayout.IntervalsPerChunk;
        var coreWidth = Math.Min(ChunkLayout.PointsPerChunkAxis, latticeWidth - originX);
        var column = latticeX - originX + 1;
        var row = latticeY - originY + 1;

        return chunk.Heights.Samples[(row * (coreWidth + 2)) + column];
    }

    private static string StartListText(IReadOnlyList<PlacedObject> waypoints) =>
        string.Join(", ", waypoints.Select(waypoint => $"{waypoint.StableId} ({CoordinateText(waypoint.X.Value)}, {CoordinateText(waypoint.Y.Value)})"));

    private static string CoordinateText(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static WaypointSet? BuildWaypoints(IReadOnlyList<GeneratedFeature> features)
    {
        var waypoints = new List<Waypoint>();

        foreach (var feature in features)
        {
            if (feature.Kind != GeneratedFeatureKind.Waypoint || feature.Position is not { } position)
            {
                continue;
            }

            waypoints.Add(new Waypoint(
                feature.FeatureId,
                WaypointName(feature.Attributes, feature.FeatureId),
                GameXy(position.X),
                GameXy(position.Y),
                GameZ(position.Z)));
        }

        return waypoints.Count == 0 ? null : new WaypointSet(waypoints);
    }

    private static string WaypointName(IReadOnlyDictionary<string, string> attributes, string featureId) =>
        attributes.TryGetValue("name", out var name) && !string.IsNullOrWhiteSpace(name) ? name : featureId;

    private static Provenance BuildProvenance(GeneratedMapPayloadMetadata metadata, IReadOnlyList<GeneratedFeature> emittedFeatures)
    {
        var sources = metadata.Provenance
            .Select(source => new SourceRecord(source.Kind.ToString(), [source.Sha256Hex], null, null))
            .ToArray();

        var features = new List<MapGeneratedFeature>(emittedFeatures.Count);

        foreach (var feature in emittedFeatures)
        {
            var attributes = new Dictionary<string, string>(feature.Attributes, StringComparer.Ordinal)
            {
                ["sourceId"] = feature.SourceId,
                ["ruleIndex"] = feature.RuleIndex.ToString(CultureInfo.InvariantCulture),
                ["kind"] = feature.Kind.ToString(),
                ["geometry"] = GeometryText(feature.Geometry),
            };

            features.Add(new MapGeneratedFeature(
                $"{feature.FeatureId}/{feature.PartId}",
                feature.Kind.ToString(),
                attributes));
        }

        return new Provenance(metadata.SchemaVersion.ToString(CultureInfo.InvariantCulture), sources, features);
    }

    private static ImportReport BuildImportReport(GeneratedMapPayloadReport report)
    {
        var sampling = report.Terrain.Sampling;

        return new ImportReport(
            report.Diagnostics.Select(diagnostic => $"{diagnostic.Code} {diagnostic.Severity}: {diagnostic.Message}").ToArray(),
            GsdRatioTexts(sampling),
            (int)sampling.OutsideFillCount,
            (int)sampling.NoDataFillCount,
            report.ValidationChecks
                .Where(check => check.Category == ControlPointCategory)
                .Select(FormatCheck)
                .ToArray());
    }

    private static IReadOnlyList<string> GsdRatioTexts(PayloadSamplingSummary sampling)
    {
        var texts = new List<string>();
        var ranges = sampling.ObservedRanges;

        if (ranges?.GsdRatioX is { } ratioX)
        {
            texts.Add(RangeText("GsdRatioX", ratioX));
        }

        if (ranges?.GsdRatioY is { } ratioY)
        {
            texts.Add(RangeText("GsdRatioY", ratioY));
        }

        return texts;
    }

    private static string RangeText(string name, PayloadObservedRange range) =>
        string.Create(CultureInfo.InvariantCulture, $"{name} [{range.Min}, {range.Max}]");

    private static string FormatCheck(PayloadValidationCheck check) =>
        $"{check.Name}: {check.Status}" + (check.Message is null ? string.Empty : $": {check.Message}");

    internal static string GeometryText(GeoGeometry geometry) => geometry switch
    {
        GeoPointGeometry point => $"Point({PositionText(point.Position)})",
        GeoLineString line => "LineString(" + string.Join(", ", line.Positions.Select(PositionText)) + ")",
        GeoPolygon polygon => "Polygon(" + string.Join(", ", new[] { polygon.OuterRing }.Concat(polygon.InnerRings).Select(RingText)) + ")",
        _ => geometry.GetType().Name,
    };

    internal static string RingText(GeoRing ring) => "(" + string.Join(", ", ring.Positions.Select(PositionText)) + ")";

    internal static string PositionText(GeoPosition position)
    {
        var coordinate = position.Coordinate;

        return position.AltitudeMeters is { } altitude
            ? string.Create(CultureInfo.InvariantCulture, $"{coordinate.X} {coordinate.Y} {altitude}")
            : string.Create(CultureInfo.InvariantCulture, $"{coordinate.X} {coordinate.Y}");
    }

    private static MapQuantity GameXy(double value) => new(value, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalXy);

    private static MapQuantity GameZ(double value) => new(value, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalZ);

    // Everything the converter projects into the interchange except the attribute text, which
    // is compared separately because dictionaries have no structural equality. Geometries with
    // no exact emitted text (composite geometries emit only the type name) return null so
    // those features never group as duplicates.
    private readonly record struct EmissionKey(
        string StableId,
        GeneratedFeatureKind Kind,
        int RuleIndex,
        string SourceId,
        string Geometry,
        GamePosition? Position,
        GeneratedObjectPlacement? Placement,
        bool? Passable,
        bool? Buildable,
        ManifestMaskCoverage? Coverage);

    // Vector emission identity; the interchange validator checks the same tuple for duplicates.
    private readonly record struct VectorEmissionKey(string SourceStableId, string Kind, int RuleIndex);

    // First emission for a vector key; geometry is compared as emitted text and attributes
    // separately because dictionaries have no structural equality.
    private readonly record struct VectorEmission(
        string SourceId,
        string GeometryText,
        IReadOnlyDictionary<string, string> Attributes,
        bool? Passable,
        bool? Buildable,
        ManifestMaskCoverage? Coverage);

    private static GeneratedMapPackageNotice Notice(string code, string message) => new(code, message, []);

    private static string SkipList(IReadOnlyDictionary<string, int> skips) =>
        skips.Count == 0 ? "none" : string.Join(", ", skips.Select(pair => $"{pair.Key} {pair.Value}"));

    private static string NoticeText(GeneratedMapPackageNotice notice) => $"{notice.Code}: {notice.Message}";

    private static GeneratedMapPackageResult Failed(IReadOnlyList<GeneratedMapPackageNotice> notices) =>
        new(false, notices.Select(NoticeText).ToArray(), null, null, 0, [], notices);
}

/// <summary>
/// One operator-declared skirmish slot: the faction name of a Generals PlayerTemplate (for example
/// <c>FactionAmerica</c>) and the map-local start position in game units. The slot record is generic;
/// <see cref="GeneralsGeneratedMapSkirmishConfiguration"/> parses and validates the Generals names.
/// </summary>
public sealed record GeneratedMapSkirmishSlot(string FactionTemplateName, double X, double Y);

/// <summary>
/// Parser for the package verb's Generals skirmish opt-in (<c>"FactionAmerica:100,100;FactionGLA:300,300"</c>).
/// Slots are 1-based by declaration order: slot N becomes the player start waypoint
/// <c>Player_{N}_Start</c> for the Nth listed faction. Syntax, faction names, coordinate
/// signs, and duplicate start positions fail here with one actionable message; the
/// beyond-map bound is enforced by the converter, which owns the terrain extent.
/// </summary>
public static class GeneralsGeneratedMapSkirmishConfiguration
{
    /// <summary>
    /// The Generals PlayerTemplate names accepted for skirmish slots, from
    /// <see cref="GeneralsMapDefaults.SupportedSkirmishFactionTemplateNames"/>; skirmish players are looked up by these names.
    /// </summary>
    public static readonly IReadOnlyList<string> GeneralsFactionTemplateNames = GeneralsMapDefaults.SupportedSkirmishFactionTemplateNames;

    public static bool TryParse(string? text, out IReadOnlyList<GeneratedMapSkirmishSlot> slots, [NotNullWhen(false)] out string? error)
    {
        slots = [];
        error = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = EmptyMessage;
            return false;
        }

        var parsed = new List<GeneratedMapSkirmishSlot>();
        var seen = new HashSet<(double X, double Y)>();

        foreach (var rawSlot in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = rawSlot.IndexOf(':');

            if (separator <= 0)
            {
                error = $"the skirmish slot '{rawSlot}' is not faction:x,y; declare slots as faction:x,y separated by semicolons (for example {Example})";
                return false;
            }

            var faction = rawSlot[..separator].Trim();

            if (!GeneralsFactionTemplateNames.Contains(faction))
            {
                error = $"the skirmish slot '{rawSlot}' declares faction '{faction}', which is not a known player template; known factions: {string.Join(", ", GeneralsFactionTemplateNames)}";
                return false;
            }

            var coordinates = rawSlot[(separator + 1)..].Split(',');

            if (coordinates.Length != 2
                || !double.TryParse(coordinates[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                || !double.TryParse(coordinates[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
            {
                error = $"the skirmish slot '{rawSlot}' does not carry two finite invariant-culture game-unit coordinates; declare slots as faction:x,y (for example {Example})";
                return false;
            }

            if (x < 0 || y < 0)
            {
                error = $"the skirmish slot '{rawSlot}' declares a negative coordinate ({FormatValue(x)}, {FormatValue(y)}); start positions are non-negative game units";
                return false;
            }

            if (!seen.Add((x, y)))
            {
                error = $"the skirmish slot '{rawSlot}' repeats the start position ({FormatValue(x)}, {FormatValue(y)}) of an earlier slot; every slot needs its own start position";
                return false;
            }

            parsed.Add(new GeneratedMapSkirmishSlot(faction, x, y));
        }

        if (parsed.Count == 0)
        {
            error = EmptyMessage;
            return false;
        }

        slots = parsed;
        return true;
    }

    private const string Example = "FactionAmerica:100,100;FactionGLA:300,300";

    private const string EmptyMessage = "the skirmish configuration is empty; declare at least one slot as faction:x,y (for example " + Example + ")";

    private static string FormatValue(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
