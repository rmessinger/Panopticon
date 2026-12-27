using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data;
using Panopticon.Data.Map;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Grid;
using Panopticon.Graphics;
using Panopticon.Input;
using Panopticon.Terrain;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tools.WorldBuilder.Avalonia.Services;

/// <summary>
/// WP1043 headless import roundtrip workflow, the console twin of the --wb-import-roundtrip
/// capture: imports a manifest, saves the setup package, applies scripted tool edits with
/// explicit world positions on the imported document, saves that instance again, reopens
/// the saved package, and captures before-edit, after-edit, after-reload, and play stages
/// as clean stills plus ordered frames through the GameViewportRenderer, without a window
/// or display. Every check lands in workflow-report.txt as OK or MISMATCH; exit 0 when all
/// checks pass, 2 on any mismatch, 1 on an import failure.
/// </summary>
internal static class WbImportRoundtripWorkflow
{
    private const int RenderWidth = 1280;

    private const int RenderHeight = 800;

    private const int StageFrameCount = 6;

    private const int WarmupFrameCount = 3;

    private const int SettleFrameCount = 40;

    private const int ZoomNotches = 9;

    private const int BootSeed = 20260103;

    // Open terrain: clear of the fixture buildings (100..220, 100..160) and (1400..1500,
    // 1400..1480) and the impassable plaza (1595..2005, 395..805); the mapped waypoints
    // sit at (1500, 300) and (2300, 900), far outside the brush footprint.
    private const float BrushWorldX = 700f;

    private const float BrushWorldY = 500f;

    private const float PlaceWorldX = 760f;

    private const float PlaceWorldY = 540f;

    private const float CameraSiteX = 730f;

    private const float CameraSiteY = 523f;

    private const int BrushRadiusCells = 5;

    private const int BrushHeightDelta = 300;

    private const int BrushFootprintReach = 6;

    private const int PlayStageCount = 10;

    private const int FramesPerPlayStage = 30;

    private const string MapName = "WbRoundtrip";

    private const string RangerType = "AmericaInfantryRanger";

    private static readonly string[] GeneratedOnlyPrefixes =
    [
        "layers/materials_",
        "layers/masks_",
        "layers/imagery_",
        "vectors/",
        "buildings/",
    ];

    internal static int Run(string manifestPath, string outputDirectory, string? texturesPath)
    {
        var resolution = WorldBuilderInstallationResolver.Resolve(WorldBuilderPreferences.SavedGeneralsPath);
        if (resolution.Notice is { } notice)
        {
            Console.Error.WriteLine(notice);
        }

        if (resolution.Installation is not { } installation)
        {
            Console.Error.WriteLine(
                $"No Generals installation: {resolution.Reason} " +
                "Set CNC_GENERALS_PATH for headless captures, or save the path in Help > Settings.");
            return 1;
        }

        try
        {
            Directory.CreateDirectory(outputDirectory);
            var framesRoot = Path.Combine(outputDirectory, "frames");
            var checks = new List<string>();
            var measurements = new List<string>();

            void Check(string name, bool ok) => checks.Add($"{name}: {(ok ? "OK" : "MISMATCH")}");

            void Measure(string line) => measurements.Add(line);

            // a. Texture map from the file when given, otherwise the dialog default.
            var textureBag = new GeoDiagnosticBag();
            var textureMap = texturesPath is null
                ? WorldBuilderGeospatialImportTextureMaps.CreateDefault(installation, textureBag)
                : WorldBuilderGeospatialImportTextureMaps.CreateFromFile(texturesPath, installation, textureBag);
            Measure(texturesPath is null ? "TextureMap: default" : $"TextureMap: file {texturesPath}");
            if (textureMap is null)
            {
                foreach (var diagnostic in textureBag.Items)
                {
                    Console.Error.WriteLine($"diagnostic {diagnostic.Code} workflow {diagnostic.Message}");
                }

                return 1;
            }

            // b. Import on one document.
            var import = WorldBuilderGeospatialImporter.Run(
                new WorldBuilderGeospatialImportOptions(manifestPath, MapName, textureMap));
            if (!import.Success || import.Document is not { } document)
            {
                foreach (var diagnostic in import.Diagnostics)
                {
                    Console.Error.WriteLine($"diagnostic {diagnostic.Code} workflow-import {diagnostic.Message}");
                }

                return 1;
            }

            Check("ImportSucceeded", true);
            Check("DocumentDirtyAtImport", document.IsDirty);
            Check("DocumentPathNullAtImport", document.FilePath is null);
            Check("DocumentIsPackageAtImport", document.IsPackage);
            Check("UndoEmptyAtImport", !document.UndoStack.CanUndo);

            // c. First save is setup only: the same instance keeps editing; the copy feeds
            // the first-versus-final comparison.
            var packageDirectory = Path.Combine(outputDirectory, "package");
            document.SaveAsPackage(packageDirectory);
            var packageFirstDirectory = Path.Combine(outputDirectory, "package-first");
            CopyTree(packageDirectory, packageFirstDirectory);

            // d. Stage before-edit: renderer session A on the saved package, framed on the
            // brush site through the existing camera input.
            CaptureFramedStage(installation, packageDirectory, framesRoot, outputDirectory, "before-edit");

            // e. Scripted tool edits on the imported document with explicit world positions.
            var heightMapData = document.MapFile.HeightMapData!;
            var uneditedHeights = (ushort[,])heightMapData.Elevations.Clone();
            var uneditedObjectCount = document.MapFile.ObjectsList.Objects.Length;
            var border = (int)heightMapData.BorderWidth;
            var brushCenterI = (int)(BrushWorldX / ChunkLayout.SampleSpacingGameUnits) + border;
            var brushCenterJ = (int)(BrushWorldY / ChunkLayout.SampleSpacingGameUnits) + border;
            var centerElevationBefore = uneditedHeights[brushCenterI, brushCenterJ];

            var brush = new HeightBrushTool
            {
                Mode = HeightBrushMode.Mound,
                Brush = { RadiusCells = BrushRadiusCells, Strength = 1f, HeightDelta = BrushHeightDelta },
            };
            var brushWorld = CellCentreWorld(brushCenterI, brushCenterJ, border);
            brush.OnPointerDown(PointerEvent(ViewportPointerEventType.Down, brushWorld), document);
            brush.OnPointerUp(PointerEvent(ViewportPointerEventType.Up, brushWorld), document);

            var placer = new PlaceObjectTool { SelectedObjectType = RangerType };
            var placeWorld = new Vector3((float)(PlaceWorldX * UnitConversionPolicy.GeneralsFeetToMeters), (float)(PlaceWorldY * UnitConversionPolicy.GeneralsFeetToMeters), 0f);
            placer.OnPointerDown(PointerEvent(ViewportPointerEventType.Down, placeWorld), document);

            var centerElevationAfter = heightMapData.Elevations[brushCenterI, brushCenterJ];
            var changedCells = CountChangedCells(uneditedHeights, heightMapData.Elevations);
            var editedObjectCount = document.MapFile.ObjectsList.Objects.Length;
            var authoredObject = document.MapFile.ObjectsList.Objects
                .Single(mapObject => mapObject.TypeName == RangerType);

            Measure($"BrushCenterCell: ({brushCenterI}, {brushCenterJ})");
            Measure($"CenterElevationBefore: {centerElevationBefore}");
            Measure($"CenterElevationAfter: {centerElevationAfter}");
            Measure($"ChangedCells: {changedCells}");
            Measure($"BrushRadiusCells: {BrushRadiusCells}");
            Measure($"BrushHeightDelta: {BrushHeightDelta}");
            Measure($"ObjectCountBeforeEdits: {uneditedObjectCount}");
            Measure($"ObjectCountAfterEdits: {editedObjectCount}");
            Measure($"AuthoredObject: {authoredObject.TypeName} at {FormatWorld(authoredObject.Position)}");
            Measure($"CanUndoAfterEdits: {document.UndoStack.CanUndo}");

            // f. Edit-only history at document level: two undos restore the pre-edit state,
            // a third is a no-op, and two redos bring both edits back.
            var heightsAfterEdits = (ushort[,])heightMapData.Elevations.Clone();

            document.UndoStack.Undo();
            document.UndoStack.Undo();
            Check("UndoRestoresHeights", SameHeights(uneditedHeights, heightMapData.Elevations));
            Check(
                "UndoRestoresObjectCount",
                document.MapFile.ObjectsList.Objects.Length == uneditedObjectCount);
            Check("UndoStackEmptyAfterUndos", !document.UndoStack.CanUndo);

            document.UndoStack.Undo();
            Check(
                "ThirdUndoNoOp",
                SameHeights(uneditedHeights, heightMapData.Elevations)
                && document.MapFile.ObjectsList.Objects.Length == uneditedObjectCount
                && !document.UndoStack.CanUndo);

            document.UndoStack.Redo();
            Check(
                "RedoRestoresMound",
                heightMapData.Elevations[brushCenterI, brushCenterJ] == centerElevationAfter);
            document.UndoStack.Redo();
            Check(
                "RedoRestoresObject",
                document.MapFile.ObjectsList.Objects.Any(mapObject =>
                    mapObject.TypeName == authoredObject.TypeName
                    && mapObject.Position == authoredObject.Position));
            Measure(
                $"HeightsAfterRedosMatchPostEdit: {SameHeights(heightsAfterEdits, heightMapData.Elevations)}");
            Measure($"CanRedoAfterUndos: {document.UndoStack.CanRedo}");

            // g. Second save of the same instance at the path the first save targeted.
            document.Save();

            // h. Stage after-edit: renderer session B on the saved package, identical framing.
            CaptureFramedStage(installation, packageDirectory, framesRoot, outputDirectory, "after-edit");

            // i. Fresh reopen and equality, package parity, and waypoint identity.
            var reopened = EditorMap.OpenPackage(packageDirectory);
            Check("ReopenNotDirty", !reopened.IsDirty);
            Check(
                "ReopenHeightsEqual",
                SameHeights(document.MapFile.HeightMapData.Elevations, reopened.MapFile.HeightMapData.Elevations));
            Check(
                "ReopenObjectsEqual",
                ObjectsEqual(
                    document.MapFile.ObjectsList.Objects,
                    reopened.MapFile.ObjectsList.Objects));
            Check(
                "ReopenCompanionsEqual",
                document.MapIniContent == reopened.MapIniContent
                && document.MapStrContent == reopened.MapStrContent);
            Check(
                "AuthoredCenterValuePresent",
                reopened.MapFile.HeightMapData.Elevations[brushCenterI, brushCenterJ] == centerElevationAfter);
            Check(
                "AuthoredObjectPresent",
                reopened.MapFile.ObjectsList.Objects.Any(mapObject =>
                    mapObject.TypeName == authoredObject.TypeName
                    && mapObject.Position == authoredObject.Position));
            Measure(
                $"ReopenedCenterElevation: {reopened.MapFile.HeightMapData.Elevations[brushCenterI, brushCenterJ]}");
            Measure($"ReopenedObjectCount: {reopened.MapFile.ObjectsList.Objects.Length}");

            var firstGenerated = GeneratedOnlyHashes(packageFirstDirectory);
            var finalGenerated = GeneratedOnlyHashes(packageDirectory);
            Check(
                "GeneratedOnlyFilesPresent",
                firstGenerated.Count > 0 && finalGenerated.Count > 0);
            Check(
                "GeneratedOnlyNamesMatch",
                firstGenerated.Count == finalGenerated.Count
                && firstGenerated.Keys.SequenceEqual(finalGenerated.Keys));
            Check(
                "GeneratedOnlyHashesMatch",
                firstGenerated.Count == finalGenerated.Count
                && !firstGenerated.Except(finalGenerated).Any());
            Measure($"GeneratedOnlyFileCount: {finalGenerated.Count}");

            var firstHeights = EditorMap.OpenPackage(packageFirstDirectory).MapFile.HeightMapData.Elevations;
            var finalHeights = reopened.MapFile.HeightMapData.Elevations;
            var footprintDiffs = 0;
            var outsideDiffs = 0;
            for (var j = 0; j < finalHeights.GetLength(1); j++)
            {
                for (var i = 0; i < finalHeights.GetLength(0); i++)
                {
                    if (firstHeights[i, j] == finalHeights[i, j])
                    {
                        continue;
                    }

                    if (Math.Abs(i - brushCenterI) <= BrushFootprintReach
                        && Math.Abs(j - brushCenterJ) <= BrushFootprintReach)
                    {
                        footprintDiffs++;
                    }
                    else
                    {
                        outsideDiffs++;
                    }
                }
            }

            Check("FirstVsFinalHeightsOnlyInFootprint", outsideDiffs == 0);
            Measure($"FirstVsFinalFootprintDiffs: {footprintDiffs}");
            Measure($"FirstVsFinalOutsideDiffs: {outsideDiffs}");

            var firstWaypoints = ReadWaypoints(packageFirstDirectory);
            var finalWaypoints = ReadWaypoints(packageDirectory);
            Check(
                "WaypointsMatchFirstFinal",
                WaypointsMatch(firstWaypoints, finalWaypoints));
            Check(
                "WaypointsExpectedValues",
                finalWaypoints.Count == 2
                && HasWaypoint(finalWaypoints, "Player_1_Start", 1500d, 300d)
                && HasWaypoint(finalWaypoints, "Player_2_Start", 2300d, 900d));
            foreach (var waypoint in finalWaypoints)
            {
                Measure($"Waypoint: {waypoint.Id} | {waypoint.Name} | {Format(waypoint.X)}, {Format(waypoint.Y)}");
            }

            // j. Stage after-reload: renderer session C on the reopened document, first at
            // the default framing, then at the mound-and-ranger camera site.
            // k. Real play in the same session: fixed-step logic advances one frame per
            // update, sampled every thirtieth frame.
            using (var renderer = NewRenderer(installation))
            {
                renderer.LoadMap(reopened);
                renderer.Initialize(RenderWidth, RenderHeight);

                for (var i = 0; i < WarmupFrameCount; i++)
                {
                    renderer.RenderFrame();
                }

                CaptureStage(
                    renderer,
                    Path.Combine(framesRoot, "after-reload"),
                    Path.Combine(outputDirectory, "after-reload.png"));

                FrameSite(renderer, CameraSiteX, CameraSiteY);
                CaptureStage(
                    renderer,
                    Path.Combine(framesRoot, "after-reload-site"),
                    Path.Combine(outputDirectory, "after-reload-site.png"));

                renderer.EnableFixedLogicTimestep();
                var startLogicFrame = renderer.CurrentLogicFrame;
                var playDirectory = Path.Combine(framesRoot, "play");
                Directory.CreateDirectory(playDirectory);
                var playCounts = new List<int>();
                for (var stage = 1; stage <= PlayStageCount; stage++)
                {
                    for (var frame = 0; frame < FramesPerPlayStage; frame++)
                    {
                        renderer.RenderFrame();
                    }

                    FrameCapturer.CaptureToPng(
                        renderer.GraphicsDevice!,
                        renderer.FrameTexture!,
                        Path.Combine(playDirectory, $"frame_{stage * FramesPerPlayStage:D4}.png"));
                    playCounts.Add(renderer.LoadedGameObjectCount);
                }

                var endLogicFrame = renderer.CurrentLogicFrame;
                var playDelta = (int)(endLogicFrame - startLogicFrame);
                Measure($"PlayStartLogicFrame: {startLogicFrame}");
                Measure($"PlayEndLogicFrame: {endLogicFrame}");
                Measure($"PlayDeltaFrames: {playDelta}");
                Measure($"PlayGameObjectCounts: {string.Join(", ", playCounts)}");
                Check("PlayDeltaAtLeast300", playDelta >= 300);
            }

            // l. Report: every check and measurement plus the produced file list.
            WriteReport(outputDirectory, manifestPath, texturesPath, checks, measurements);
            Console.WriteLine($"Workflow complete: {outputDirectory}");
            return checks.All(check => check.EndsWith(": OK", StringComparison.Ordinal)) ? 0 : 2;
        }
        catch (MapImportException exception)
        {
            foreach (var diagnostic in exception.Diagnostics)
            {
                Console.Error.WriteLine($"diagnostic {diagnostic.Code} workflow {diagnostic.Message}");
            }

            return 1;
        }
    }

    /// <summary>One renderer session on the saved package at the brush-site framing.</summary>
    private static void CaptureFramedStage(
        GameInstallation installation,
        string packageDirectory,
        string framesRoot,
        string outputDirectory,
        string stageName)
    {
        using var renderer = NewRenderer(installation);
        renderer.LoadMap(EditorMap.OpenPackage(packageDirectory));
        renderer.Initialize(RenderWidth, RenderHeight);
        FrameSite(renderer, BrushWorldX, BrushWorldY);
        CaptureStage(
            renderer,
            Path.Combine(framesRoot, stageName),
            Path.Combine(outputDirectory, $"{stageName}.png"));
    }

    private static GameViewportRenderer NewRenderer(GameInstallation installation) => new()
    {
        Installation = installation,
        BootSeed = BootSeed,
    };

    private static void FrameSite(GameViewportRenderer renderer, float worldX, float worldY)
    {
        if (!renderer.CenterOn(worldX, worldY))
        {
            throw new InvalidOperationException(
                $"CenterOn({Format(worldX)}, {Format(worldY)}) failed although the scene is loaded.");
        }

        var centre = new Vector2(RenderWidth / 2f, RenderHeight / 2f);
        for (var notch = 0; notch < ZoomNotches; notch++)
        {
            renderer.OnPointerEvent(new ViewportPointerEvent
            {
                Position = centre,
                EventType = ViewportPointerEventType.Scroll,
                Button = ViewportMouseButton.None,
                ScrollDelta = 1f,
            });
        }

        // The tactical camera glides after a CenterOn and a zoom; let it settle so the
        // stages compare like for like.
        for (var i = 0; i < SettleFrameCount; i++)
        {
            renderer.RenderFrame();
        }
    }

    private static void CaptureStage(GameViewportRenderer renderer, string framesDirectory, string stillPath)
    {
        Directory.CreateDirectory(framesDirectory);
        string lastFrame = string.Empty;
        for (var i = 0; i < StageFrameCount; i++)
        {
            renderer.RenderFrame();
            lastFrame = Path.Combine(framesDirectory, $"frame_{i:D4}.png");
            FrameCapturer.CaptureToPng(renderer.GraphicsDevice!, renderer.FrameTexture!, lastFrame);
        }

        File.Copy(lastFrame, stillPath, overwrite: true);
        Console.WriteLine(
            $"Wrote {stillPath} (+{StageFrameCount} frames in {framesDirectory})");
    }

    private static void WriteReport(
        string outputDirectory,
        string manifestPath,
        string? texturesPath,
        List<string> checks,
        List<string> measurements)
    {
        var report = new List<string>
        {
            "WbImportRoundtripWorkflow",
            $"Manifest: {manifestPath}",
            $"Textures: {texturesPath ?? "default"}",
            $"OutputDirectory: {outputDirectory}",
            string.Empty,
            "Checks:",
        };
        report.AddRange(checks);
        report.Add(string.Empty);
        report.Add("Measurements:");
        report.AddRange(measurements);
        report.Add(string.Empty);
        report.Add("Files:");

        var files = Directory.EnumerateFiles(outputDirectory, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(outputDirectory, file).Replace('\\', '/'))
            .OrderBy(relative => relative, StringComparer.Ordinal)
            .ToList();
        foreach (var relative in files)
        {
            var path = Path.Combine(outputDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
            report.Add($"{relative} {new FileInfo(path).Length} bytes");
        }

        File.WriteAllLines(Path.Combine(outputDirectory, "workflow-report.txt"), report);
    }

    private static void CopyTree(string source, string destination)
    {
        if (Directory.Exists(destination))
        {
            Directory.Delete(destination, recursive: true);
        }

        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static SortedDictionary<string, string> GeneratedOnlyHashes(string packageDirectory)
    {
        var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(packageDirectory, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(packageDirectory, file).Replace('\\', '/');
            if (GeneratedOnlyPrefixes.Any(relative.StartsWith))
            {
                hashes[relative] = Sha256Of(file);
            }
        }

        return hashes;
    }

    private static List<(string? Id, string? Name, double X, double Y)> ReadWaypoints(string packageDirectory)
    {
        var entries = new List<(string? Id, string? Name, double X, double Y)>();
        var manifestJson = File.ReadAllText(Path.Combine(packageDirectory, MapPackageFormat.ManifestFileName));
        var (manifest, _) = MapPackageManifest.FromJson(manifestJson);
        if (manifest?.Waypoints is null)
        {
            return entries;
        }

        foreach (var waypoint in manifest.Waypoints)
        {
            entries.Add((waypoint.StableId, waypoint.Name, waypoint.X.Value, waypoint.Y.Value));
        }

        return entries;
    }

    private static bool WaypointsMatch(
        List<(string? Id, string? Name, double X, double Y)> expected,
        List<(string? Id, string? Name, double X, double Y)> actual)
    {
        return expected.Count == actual.Count
            && expected.Zip(actual, (first, final) =>
                first.Id == final.Id
                && first.Name == final.Name
                && Math.Abs(first.X - final.X) <= 0.01
                && Math.Abs(first.Y - final.Y) <= 0.01).All(match => match);
    }

    private static bool HasWaypoint(
        List<(string? Id, string? Name, double X, double Y)> entries,
        string name,
        double x,
        double y)
    {
        return entries.Any(entry => entry.Name == name
            && Math.Abs(entry.X - x) <= 0.01
            && Math.Abs(entry.Y - y) <= 0.01);
    }

    private static bool ObjectsEqual(MapObject[] expected, MapObject[] actual)
    {
        if (expected.Length != actual.Length)
        {
            return false;
        }

        for (var index = 0; index < expected.Length; index++)
        {
            if (!string.Equals(expected[index].TypeName, actual[index].TypeName, StringComparison.Ordinal)
                || expected[index].Position != actual[index].Position)
            {
                return false;
            }
        }

        return true;
    }

    private static int CountChangedCells(ushort[,] before, ushort[,] after)
    {
        var count = 0;
        for (var j = 0; j < after.GetLength(1); j++)
        {
            for (var i = 0; i < after.GetLength(0); i++)
            {
                if (before[i, j] != after[i, j])
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static bool SameHeights(ushort[,] expected, ushort[,] actual)
    {
        if (expected.GetLength(0) != actual.GetLength(0) || expected.GetLength(1) != actual.GetLength(1))
        {
            return false;
        }

        for (var j = 0; j < actual.GetLength(1); j++)
        {
            for (var i = 0; i < actual.GetLength(0); i++)
            {
                if (expected[i, j] != actual[i, j])
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Runtime world position at the centre of one lattice cell. The fixture sites name lattice
    /// cells in game units; the cell centre keeps the tool's cell assignment clear of the float
    /// rounding of node positions.
    /// </summary>
    private static Vector3 CellCentreWorld(int cellI, int cellJ, int border) => new(
        (cellI - border + 0.5f) * HeightMap.HorizontalScale,
        (cellJ - border + 0.5f) * HeightMap.HorizontalScale,
        0f);

    private static ViewportPointerEvent PointerEvent(ViewportPointerEventType eventType, Vector3 worldPosition) => new()
    {
        Position = new Vector2(worldPosition.X, worldPosition.Y),
        EventType = eventType,
        Button = ViewportMouseButton.Left,
        WorldPosition = worldPosition,
    };

    private static string FormatWorld(Vector3 world) => $"{Format(world.X)}, {Format(world.Y)}, {Format(world.Z)}";

    private static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Sha256Of(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
}
