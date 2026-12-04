using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Payload.Models;
using Panopticon.Geospatial.Pipeline;
using Panopticon.Geospatial.Preview;
using Panopticon.Geospatial.Projection;
using Panopticon.Mathematics;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>Vertical transform of the package: restored metres = origin + game Z * metres per game unit / exaggeration.</summary>
internal sealed record SedanSkirmishTransform(double MetersPerGameUnit, double VerticalOriginMeters, double VerticalExaggeration, double OriginEastingMeters, double OriginNorthingMeters);

internal sealed record SedanSkirmishImageryPlacement(string Name, double GameX, double GameY);

/// <summary>Member counts of the saved package: chunk materials, masks, and imagery, against the chunk count.</summary>
internal sealed record SedanSkirmishPackageMemberCounts(int Materials, int Masks, int Imagery, int ChunkCount);

/// <summary>One SidesList player read back from the reopened package.</summary>
internal sealed record SedanSkirmishPackagePlayer(string Name, string Faction);

/// <summary>A player start waypoint read back from the reopened package; X and Y are null when the waypoint is absent.</summary>
internal sealed record SedanSkirmishStartWaypoint(string Name, double? X, double? Y, bool Matches, string? Carrier);

/// <summary>One terrain point on the reopened document: its game position, cell, passability, and restored metres.</summary>
internal sealed record SedanSkirmishTerrainPoint(string Name, double GameX, double GameY, int CellX, int CellY, bool Passable, double RestoredMeters);

/// <summary>A point with its 5 x 5 cell block check.</summary>
internal sealed record SedanSkirmishStartTerrain(string Name, SedanSkirmishTerrainPoint Point, bool Block5x5Passable);

/// <summary>Feasibility of the starts and the move path: every slot start, the move target, and the straight line sampled every 10 game units.</summary>
internal sealed record SedanSkirmishTerrainFeasibility(
    IReadOnlyList<SedanSkirmishStartTerrain> Starts,
    int MoveSlot,
    SedanSkirmishStartTerrain MoveTarget,
    IReadOnlyList<SedanSkirmishTerrainPoint> MoveLine,
    bool MoveLineAllPassable);

/// <summary>Everything one skirmish package proof observed. Violated expectations are listed in <see cref="FailedChecks"/>, not thrown.</summary>
internal sealed record SedanSkirmishPackageProofResult
{
    public required string Scope { get; init; }

    public required string PackageDirectory { get; init; }

    public required SedanSkirmishTransform Transform { get; init; }

    public required IReadOnlyList<SedanPackageProofReceipt.ProofCheck> ImportReportChecks { get; init; }

    public required SedanSkirmishPackageMemberCounts MemberCounts { get; init; }

    public required bool RetentionEngaged { get; init; }

    public required IReadOnlyList<SedanSkirmishPackagePlayer> Players { get; init; }

    public required IReadOnlyList<SedanSkirmishStartWaypoint> StartWaypoints { get; init; }

    public required SedanSkirmishTerrainFeasibility Terrain { get; init; }

    public required IReadOnlyList<SedanPackageProofGridSample> Samples { get; init; }

    public required IReadOnlyList<SedanPackageProofBudgetA> BudgetA { get; init; }

    public required IReadOnlyList<ImagerySample> Imagery { get; init; }

    public required IReadOnlyList<SedanSkirmishImageryPlacement> ImageryPlacements { get; init; }

    /// <summary>Passability and restored metres over the reopened document, for the play runtime.</summary>
    public required Func<double, double, (bool Passable, double RestoredMeters)> TerrainAt { get; init; }

    public required List<string> FailedChecks { get; init; }

    public required bool AllPassed { get; init; }
}

/// <summary>
/// Skirmish package flow: the WorldBuilder import with explicit skirmish slots, a save, an ordinary reopen with retention,
/// the read-back of players and start waypoints, the terrain feasibility of the starts and the move path, and the Budget A
/// and imagery controls on the reopened package. Reuses the Sedan grid, package, and budget mathematics.
/// </summary>
internal static class SedanSkirmishProofFlow
{
    private const string SidesListSection = "SidesList";

    private const string ControlPointCategory = "control-point";

    private const string AbsoluteVerticalSuffix = "absolute-vertical";

    private const string ControlPointsProperty = "controlPoints";

    private const string MaterialsPrefix = "layers/materials_";

    private const string MasksPrefix = "layers/masks_";

    private const string ImageryPrefix = "layers/imagery_";

    private const string PackageDirectoryName = "package";

    private const string PayloadDirectoryName = "payload";

    private const string MoveTargetName = "move target";

    private const double PositionToleranceGameUnits = 1e-3d;

    private const int BlockRadiusCells = 2;

    private static readonly string[] ImageryChannels = ["red", "green", "blue"];

    /// <summary>Runs the flow. Only an import, a payload reader, or a reopen that will not open throws; every other violation is a failed check.</summary>
    public static SedanSkirmishPackageProofResult Run(SedanSkirmishProofInputs inputs, string scratchRoot)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentException.ThrowIfNullOrWhiteSpace(scratchRoot);
        ArgumentOutOfRangeException.ThrowIfLessThan(inputs.Slots.Count, 2);

        var failed = new List<string>();
        var payloadDiagnostics = new GeoDiagnosticBag();

        // The vertical transform and grid geometry come from the standalone payload, as the G2 flow reads them.
        var payloadImport = GeospatialImporter.Run(inputs.ManifestPath, Path.Combine(scratchRoot, PayloadDirectoryName));

        if (!payloadImport.Success || payloadImport.PayloadPath is null)
        {
            throw new InvalidOperationException($"The standalone payload import failed: {Describe(payloadImport.Diagnostics.Select(diagnostic => diagnostic.Message))}");
        }

        using var reader = GeneratedMapPayloadReader.Open(payloadImport.PayloadPath, payloadDiagnostics)
            ?? throw new InvalidOperationException($"The payload reader would not open {payloadImport.PayloadPath}: {Describe(payloadDiagnostics.Items.Select(diagnostic => diagnostic.Message))}");

        var grid = reader.Metadata.Grid;
        var transform = grid.Transform;
        var declaredTransform = new SedanSkirmishTransform(transform.MetersPerGameUnit, transform.VerticalOriginMeters, transform.VerticalExaggeration, transform.OriginEastingNorthing.X, transform.OriginEastingNorthing.Y);
        var chunkCount = grid.ChunksX * grid.ChunksY;

        // Step 1: the WorldBuilder import with the declared skirmish slots, and the control-point checks it reports.
        var slots = inputs.Slots
            .Select(slot => new GeneratedMapSkirmishSlot(slot.FactionTemplateName, slot.GameX, slot.GameY))
            .ToArray();
        var import = WorldBuilderGeospatialImporter.Run(new WorldBuilderGeospatialImportOptions(inputs.ManifestPath, inputs.MapName, inputs.TextureMap, slots));

        if (!import.Success || import.Document is null)
        {
            throw new InvalidOperationException($"The WorldBuilder import failed: {Describe(import.Diagnostics.Select(diagnostic => diagnostic.Message))}");
        }

        if (!import.TempDirectoriesRemoved)
        {
            failed.Add("the WorldBuilder import left its temporary directories behind");
        }

        var controlChecks = (import.Report?.ValidationChecks ?? Array.Empty<PayloadValidationCheck>())
            .Where(check => check.Category == ControlPointCategory)
            .ToList();

        foreach (var check in controlChecks.Where(check => check.Status == PayloadValidationStatus.Failed))
        {
            failed.Add($"control-point check {check.Name} failed");
        }

        foreach (var control in inputs.ImageryControls)
        {
            foreach (var channel in ImageryChannels)
            {
                RequirePassed(controlChecks, $"{control.Name}/{channel}", failed);
            }
        }

        var manifestDeclaresControlPoints = ManifestDeclaresControlPoints(inputs.ManifestPath);

        if (manifestDeclaresControlPoints)
        {
            foreach (var site in inputs.Sites.Where(site => site.TruthMeters is not null))
            {
                RequirePassed(controlChecks, $"{site.Id}/{AbsoluteVerticalSuffix}", failed);
            }
        }

        var reportChecks = controlChecks
            .Select(check => new SedanPackageProofReceipt.ProofCheck(
                check.Name,
                check.Status.ToString(),
                Text(check.Expected),
                Text(check.Actual),
                Text(check.Tolerance),
                check.Units))
            .ToList();

        // Step 2: save the imported document and count the generated members of the package.
        var document = import.Document;
        var packageRoot = Path.Combine(scratchRoot, PackageDirectoryName);
        document.SaveAsPackage(packageRoot);
        var inventory = SedanPackageProofPackage.HashMembers(packageRoot);
        var materialCount = SedanPackageProofPackage.KeysWithPrefix(inventory, MaterialsPrefix).Count;
        var maskCount = SedanPackageProofPackage.KeysWithPrefix(inventory, MasksPrefix).Count;
        var imageryCount = SedanPackageProofPackage.KeysWithPrefix(inventory, ImageryPrefix).Count;
        var memberCounts = new SedanSkirmishPackageMemberCounts(materialCount, maskCount, imageryCount, chunkCount);

        RequireCount(materialCount, chunkCount, "material", failed);
        RequireCount(maskCount, chunkCount, "mask", failed);
        RequireCount(imageryCount, inputs.ImageryControls.Count > 0 ? chunkCount : 0, "imagery", failed);

        // Step 3: ordinary reopen; retention must be engaged.
        var reopened = EditorMap.OpenPackage(packageRoot);
        var retentionEngaged = reopened.PackageContext?.Generated is not null;

        if (!retentionEngaged)
        {
            failed.Add("the ordinary reopen did not engage retained-content retention");
        }

        // Step 4: read the reopened package back: SidesList players, then the player start waypoints.
        var interchange = new PackageReader(packageRoot).Read();
        var players = new List<SedanSkirmishPackagePlayer>();
        var sidesSection = interchange.RetainedSections.SingleOrDefault(section => section.SectionName == SidesListSection);

        if (sidesSection is null)
        {
            failed.Add("the package carries no SidesList section");
        }
        else
        {
            var sides = MapBackendReaders.ReadSidesList(sidesSection, mapHasAssetList: false);
            players.AddRange(sides.Players.Select(player => new SedanSkirmishPackagePlayer(player.Name ?? string.Empty, player.Faction ?? string.Empty)));
        }

        foreach (var slot in inputs.Slots)
        {
            if (!players.Any(player => player.Faction == slot.FactionTemplateName))
            {
                failed.Add($"slot {slot.Slot} faction {slot.FactionTemplateName} is absent from the SidesList");
            }
        }

        var objects = interchange.Objects?.Objects;
        var startWaypoints = new List<SedanSkirmishStartWaypoint>(inputs.Slots.Count);

        foreach (var slot in inputs.Slots)
        {
            var name = StartName(slot.Slot);
            var waypoint = interchange.Waypoints?.Waypoints.FirstOrDefault(candidate => candidate.Name == name);
            var placedStart = waypoint is null ? objects?.FirstOrDefault(candidate => candidate.StableId == name) : null;
            var x = waypoint?.X.Value ?? placedStart?.X.Value;
            var y = waypoint?.Y.Value ?? placedStart?.Y.Value;
            var matches = x is { } gameX && y is { } gameY
                && Math.Abs(gameX - slot.GameX) <= PositionToleranceGameUnits
                && Math.Abs(gameY - slot.GameY) <= PositionToleranceGameUnits;
            var carrier = waypoint is not null ? "waypoints" : placedStart is not null ? "objects" : null;

            startWaypoints.Add(new SedanSkirmishStartWaypoint(name, x, y, matches, carrier));

            if (!matches)
            {
                failed.Add($"{name} is absent or not at the declared start ({slot.GameX}, {slot.GameY})");
            }
        }

        // Step 5: terrain feasibility from the reopened document. Passable means not Impassability; cells are game / 10 plus the border.
        var elevations = reopened.MapFile.HeightMapData.Elevations;
        var impassability = reopened.MapFile.BlendTileData.Impassability;
        var border = (int)reopened.MapFile.HeightMapData.BorderWidth;

        if (impassability.GetLength(0) != elevations.GetLength(0) || impassability.GetLength(1) != elevations.GetLength(1))
        {
            failed.Add($"the impassability lattice is {impassability.GetLength(0)} by {impassability.GetLength(1)}, the height lattice is {elevations.GetLength(0)} by {elevations.GetLength(1)}");
        }

        var starts = inputs.Slots
            .Select(slot => StartTerrain(StartName(slot.Slot), slot.GameX, slot.GameY, elevations, impassability, border, declaredTransform))
            .ToList();

        foreach (var start in starts.Where(start => !start.Point.Passable || !start.Block5x5Passable))
        {
            failed.Add($"{start.Name} is not passable with its 5 x 5 block");
        }

        var moveSlot = inputs.MoveOrder.Slot;
        var source = inputs.Slots.FirstOrDefault(slot => slot.Slot == moveSlot);
        var moveTarget = StartTerrain(MoveTargetName, inputs.MoveOrder.TargetGameX, inputs.MoveOrder.TargetGameY, elevations, impassability, border, declaredTransform);

        if (!moveTarget.Point.Passable || !moveTarget.Block5x5Passable)
        {
            failed.Add("the move target is not passable with its 5 x 5 block");
        }

        var moveLine = source is null
            ? Array.Empty<SedanSkirmishTerrainPoint>()
            : SampleLine(source.GameX, source.GameY, inputs.MoveOrder.TargetGameX, inputs.MoveOrder.TargetGameY, elevations, impassability, border, declaredTransform);

        if (source is null)
        {
            failed.Add($"the move order names slot {moveSlot}, which is not declared");
        }

        foreach (var point in moveLine.Where(point => !point.Passable))
        {
            failed.Add($"the move path sample at ({point.GameX}, {point.GameY}) is impassable");
        }

        var feasibility = new SedanSkirmishTerrainFeasibility(starts, moveSlot, moveTarget, moveLine, moveLine.All(point => point.Passable));

        Func<double, double, (bool Passable, double RestoredMeters)> terrainAt = (gameX, gameY) =>
        {
            var point = SamplePoint("terrain", gameX, gameY, elevations, impassability, border, declaredTransform);

            return (point.Passable, point.RestoredMeters);
        };

        // Step 6: Budget A for each site with frozen truth, on the reopened grid.
        var samples = new List<SedanPackageProofGridSample>(inputs.Sites.Count);
        var budgets = new List<SedanPackageProofBudgetA>();

        foreach (var site in inputs.Sites)
        {
            var sample = SedanPackageProofGrid.SampleBilinear(elevations, border, site.Id, site.GameX, site.GameY);
            samples.Add(sample);

            if (site.TruthMeters is { } truth)
            {
                var budget = SedanPackageProofGrid.BudgetA(site.Id, truth, sample.GameZ, transform.VerticalOriginMeters, transform.MetersPerGameUnit, transform.VerticalExaggeration);
                var limited = budget with { Passed = budget.ResidualMeters <= inputs.SiteBudgetALimitMeters };
                budgets.Add(limited);

                if (!limited.Passed)
                {
                    failed.Add($"Budget A failed at {site.Id} ({limited.ResidualMeters} m residual, limit {inputs.SiteBudgetALimitMeters} m)");
                }
            }
        }

        // Step 7: imagery controls on the reopened package's chunk layers.
        var (imagery, imageryPlacements) = SampleImageryControls(inputs.ImageryControls, grid.ImageryPixelsPerSample, grid.ChunksX, grid.ChunksY, BuildImageryLookup(interchange), transform, failed);

        return new SedanSkirmishPackageProofResult
        {
            Scope = inputs.Scope,
            PackageDirectory = packageRoot,
            Transform = declaredTransform,
            ImportReportChecks = reportChecks,
            MemberCounts = memberCounts,
            RetentionEngaged = retentionEngaged,
            Players = players,
            StartWaypoints = startWaypoints,
            Terrain = feasibility,
            Samples = samples,
            BudgetA = budgets,
            Imagery = imagery,
            ImageryPlacements = imageryPlacements,
            TerrainAt = terrainAt,
            FailedChecks = failed,
            AllPassed = failed.Count == 0,
        };
    }

    private static string StartName(int slot)
    {
        return $"Player_{slot}_Start";
    }

    private static SedanSkirmishStartTerrain StartTerrain(string name, double gameX, double gameY, ushort[,] elevations, bool[,] impassability, int border, SedanSkirmishTransform transform)
    {
        var point = SamplePoint(name, gameX, gameY, elevations, impassability, border, transform);
        var centre = SedanPackageProofGrid.CellOf(gameX, gameY, border);

        return new SedanSkirmishStartTerrain(name, point, BlockPassable(impassability, centre));
    }

    /// <summary>Samples the straight line from source to target every <see cref="SedanPackageProofGrid.NodeSpacingGameUnits"/> game units, both ends included.</summary>
    private static IReadOnlyList<SedanSkirmishTerrainPoint> SampleLine(double sourceX, double sourceY, double targetX, double targetY, ushort[,] elevations, bool[,] impassability, int border, SedanSkirmishTransform transform)
    {
        var deltaX = targetX - sourceX;
        var deltaY = targetY - sourceY;
        var length = Math.Sqrt((deltaX * deltaX) + (deltaY * deltaY));
        var steps = Math.Max(1, (int)Math.Ceiling(length / SedanPackageProofGrid.NodeSpacingGameUnits));
        var points = new List<SedanSkirmishTerrainPoint>(steps + 1);

        for (var step = 0; step <= steps; step++)
        {
            var fraction = (double)step / steps;
            points.Add(SamplePoint($"move line {step}", sourceX + (deltaX * fraction), sourceY + (deltaY * fraction), elevations, impassability, border, transform));
        }

        return points;
    }

    private static SedanSkirmishTerrainPoint SamplePoint(string name, double gameX, double gameY, ushort[,] elevations, bool[,] impassability, int border, SedanSkirmishTransform transform)
    {
        var cell = SedanPackageProofGrid.CellOf(gameX, gameY, border);
        var sample = SedanPackageProofGrid.SampleBilinear(elevations, border, name, gameX, gameY);
        var restored = SedanProofBudgets.RestoredEngineMeters(transform.VerticalOriginMeters, sample.GameZ, 0d, transform.MetersPerGameUnit, transform.VerticalExaggeration);

        return new SedanSkirmishTerrainPoint(name, gameX, gameY, cell.I, cell.J, IsPassable(impassability, cell), restored);
    }

    private static bool BlockPassable(bool[,] impassability, SedanPackageProofCell centre)
    {
        for (var i = centre.I - BlockRadiusCells; i <= centre.I + BlockRadiusCells; i++)
        {
            for (var j = centre.J - BlockRadiusCells; j <= centre.J + BlockRadiusCells; j++)
            {
                if (!IsPassable(impassability, new SedanPackageProofCell(i, j)))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsPassable(bool[,] impassability, SedanPackageProofCell cell)
    {
        if (cell.I < 0 || cell.J < 0 || cell.I >= impassability.GetLength(0) || cell.J >= impassability.GetLength(1))
        {
            return false;
        }

        return !impassability[cell.I, cell.J];
    }

    private static (List<ImagerySample> Samples, List<SedanSkirmishImageryPlacement> Placements) SampleImageryControls(
        IReadOnlyList<SedanSkirmishImageryInput> controls,
        int? pixelsPerSample,
        int chunksX,
        int chunksY,
        SedanPackageProofImageryChunkLookup lookup,
        GeospatialMapTransform transform,
        List<string> failed)
    {
        var samples = new List<ImagerySample>(controls.Count);
        var placements = new List<SedanSkirmishImageryPlacement>(controls.Count);

        if (controls.Count == 0)
        {
            return (samples, placements);
        }

        if (pixelsPerSample is null || pixelsPerSample.Value <= 0)
        {
            failed.Add("the payload declares no imagery layer");
            return (samples, placements);
        }

        var pixels = pixelsPerSample.Value;
        var transformer = new WgsTransverseMercatorTransformer();

        foreach (var control in controls)
        {
            if (control.Longitude is not { } longitude || control.Latitude is not { } latitude)
            {
                failed.Add($"imagery control {control.Name} declares no longitude/latitude");
                continue;
            }

            if (!transformer.TryTransform(new Vector2d(longitude, latitude), CoordinateSystemId.Wgs84, transform.ProjectedCoordinateSystem, out var projected, out var transformDiagnostic))
            {
                failed.Add($"imagery control {control.Name}: the coordinate transform failed: {transformDiagnostic?.Message}");
                continue;
            }

            var gameX = (projected.X - transform.OriginEastingNorthing.X) / transform.MetersPerGameUnit;
            var gameY = (projected.Y - transform.OriginEastingNorthing.Y) / transform.MetersPerGameUnit;

            if (!ImageryInsideGlobalGrid(gameX, gameY, pixels, chunksX, chunksY))
            {
                failed.Add($"imagery control {control.Name} has a surrounding pixel outside the global pixel grid");
                continue;
            }

            try
            {
                var sample = SedanPackageProofPackage.SampleImagery(lookup, control.Name, gameX, gameY, pixels, control.R, control.G, control.B, control.ToleranceBytes);

                if (!sample.Passed)
                {
                    failed.Add($"imagery control {control.Name} is outside its tolerance on the reopened package");
                }

                samples.Add(sample);
                placements.Add(new SedanSkirmishImageryPlacement(control.Name, gameX, gameY));
            }
            catch (InvalidOperationException exception)
            {
                failed.Add($"imagery control {control.Name} could not be sampled: {exception.Message}");
            }
        }

        return (samples, placements);
    }

    /// <summary>True when all four pixels around the position lie inside the global pixel grid, without clamping.</summary>
    private static bool ImageryInsideGlobalGrid(double gameX, double gameY, int pixelsPerSample, int chunksX, int chunksY)
    {
        var pixelSpacing = ChunkLayout.SampleSpacingGameUnits / (double)pixelsPerSample;
        var column = (int)Math.Floor((gameX / pixelSpacing) - 0.5d);
        var row = (int)Math.Floor((gameY / pixelSpacing) - 0.5d);
        var globalWidth = chunksX * ChunkLayout.IntervalsPerChunk * pixelsPerSample;
        var globalHeight = chunksY * ChunkLayout.IntervalsPerChunk * pixelsPerSample;

        return column >= 0 && row >= 0 && column + 1 < globalWidth && row + 1 < globalHeight;
    }

    private static SedanPackageProofImageryChunkLookup BuildImageryLookup(MapInterchange package)
    {
        var layers = new Dictionary<(int Cx, int Cy), ImageryLayer>();

        foreach (var chunk in package.Layout.Chunks)
        {
            if (chunk.Imagery is not null)
            {
                layers[(chunk.Key.Cx, chunk.Key.Cy)] = chunk.Imagery;
            }
        }

        return (chunkX, chunkY) => layers.TryGetValue((chunkX, chunkY), out var layer) ? layer : null;
    }

    private static void RequirePassed(IReadOnlyList<PayloadValidationCheck> checks, string name, List<string> failed)
    {
        var check = checks.FirstOrDefault(candidate => candidate.Name == name);

        if (check is null || check.Status != PayloadValidationStatus.Passed)
        {
            failed.Add($"control-point check {name} is missing or did not pass");
        }
    }

    private static void RequireCount(int actual, int expected, string label, List<string> failed)
    {
        if (actual != expected)
        {
            failed.Add($"the first save holds {actual} {label} members, expected {expected}");
        }
    }

    private static bool ManifestDeclaresControlPoints(string manifestPath)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));

        return document.RootElement.TryGetProperty(ControlPointsProperty, out _);
    }

    private static string? Text(double? value)
    {
        return value?.ToString("R", CultureInfo.InvariantCulture);
    }

    private static string Describe(IEnumerable<string> messages)
    {
        var text = string.Join("; ", messages);

        return text.Length == 0 ? "no diagnostics" : text;
    }
}
