using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Geospatial.Grid;
using Panopticon.Graphics;
using Panopticon.Input;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Logic.Orders;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Tests.Data;
using Rectangle = Panopticon.Mathematics.Rectangle;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>One player of the running scene as the engine reports it.</summary>
internal sealed record SedanSkirmishScenePlayer(int Index, string? Side, bool IsHuman, bool AiPlayerAttached);

/// <summary>A scene start waypoint for one slot; X and Y are null when the scene has no waypoint for it.</summary>
internal sealed record SedanSkirmishPlayStart(int Slot, double? X, double? Y, bool Matches);

/// <summary>The nearest structure of a slot's faction to its start; the distance is null when no structure exists.</summary>
internal sealed record SedanSkirmishStartBuilding(string Faction, double? DistanceToStart);

/// <summary>The ordered unit: its type, owner, and position and destroyed flag at the start and end of the run.</summary>
internal sealed record SedanSkirmishUnitFacts(string TypeName, string? OwnerSide, double StartX, double StartY, bool DestroyedAtStart, double EndX, double EndY, bool DestroyedAtEnd);

/// <summary>The ordered unit at one logic frame, with the terrain passability and restored metres under it.</summary>
internal sealed record SedanSkirmishPlaySample(int LogicFrame, double X, double Y, bool Passable, double RestoredMeters, bool IsDestroyed);

/// <summary>Objects owned by one slot's faction player at the start and end of the run.</summary>
internal sealed record SedanSkirmishObjectCount(int Slot, string Faction, int Start, int End);

/// <summary>Luminance of the last captured frame over RGB channels; bright means luminance above 8.</summary>
internal sealed record SedanSkirmishLuminance(double BrightFraction, double Minimum, double Maximum, double Mean, int Distinct, double StandardDeviation);

/// <summary>Everything one play run observed. Violated expectations are listed in <see cref="FailedChecks"/>, not thrown.</summary>
internal sealed record SedanSkirmishPlayResult
{
    public required IReadOnlyList<SedanSkirmishScenePlayer> ScenePlayers { get; init; }

    public required IReadOnlyList<SedanSkirmishPlayStart> StartWaypoints { get; init; }

    public required IReadOnlyList<SedanSkirmishStartBuilding> StartBuildings { get; init; }

    public required SedanSkirmishUnitFacts? Unit { get; init; }

    public required SedanSkirmishMoveOrder MoveOrder { get; init; }

    public required IReadOnlyList<SedanSkirmishPlaySample> Samples { get; init; }

    public required double Displacement { get; init; }

    public required double InitialDistanceToTarget { get; init; }

    public required double FinalDistanceToTarget { get; init; }

    public required int StartLogicFrame { get; init; }

    public required int LogicFramesAdvanced { get; init; }

    public required IReadOnlyList<SedanSkirmishObjectCount> ObjectCounts { get; init; }

    public required IReadOnlyList<string> CaptureFrames { get; init; }

    public required string OverviewFrame { get; init; }

    public required SedanSkirmishLuminance? Luminance { get; init; }

    public required string? FinalOverviewFrame { get; init; }

    public required string? HighOverviewFrame { get; init; }

    public required SedanSkirmishLuminance? FinalOverviewLuminance { get; init; }

    public required SedanSkirmishLuminance? HighOverviewLuminance { get; init; }

    public required List<string> FailedChecks { get; init; }

    public required bool AllPassed { get; init; }
}

/// <summary>
/// Installed play runtime: boots the real Generals game on the reopened skirmish package, checks the scene facts, orders the
/// slot unit to move toward its target, runs the fixed logic frames with per-sample passability, and captures frames. Boot
/// exceptions propagate; every violated expectation is a failed check.
/// </summary>
internal static class SedanSkirmishPlayRuntime
{
    private const int ViewportWidth = 1280;

    private const int ViewportHeight = 800;

    private const double StartBuildingRadiusGameUnits = 40d;

    private const double MinimumDisplacementGameUnits = 20d;

    private const double PositionToleranceGameUnits = 1e-3d;

    private const int SampleIntervalFrames = 10;

    private const float OverviewCameraHeight = 560f;

    private const float HighOverviewCameraHeight = 2000f;

    private const string OverviewFileName = "overview.png";

    private const double BrightLuminanceThreshold = 8d;

    private const double BrightFractionMinimum = 0.005d;

    private const double StandardDeviationMinimum = 4.0d;

    private const int DistinctValuesMinimum = 32;

    private static readonly ColorRgb[] SlotColours =
    [
        new ColorRgb(255, 0, 0),
        new ColorRgb(0, 255, 0),
        new ColorRgb(0, 0, 255),
    ];

    /// <summary>Plays the proof on the package and returns every observed fact; the caller records the boot exceptions.</summary>
    public static SedanSkirmishPlayResult Play(
        SedanSkirmishProofInputs inputs,
        string packageDirectory,
        Func<double, double, (bool Passable, double RestoredMeters)> terrainAt,
        string captureDirectory,
        string userRoot)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        ArgumentNullException.ThrowIfNull(terrainAt);
        ArgumentException.ThrowIfNullOrWhiteSpace(captureDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(userRoot);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(inputs.CaptureStride);

        var failed = new List<string>();
        var moveSlot = inputs.Slots.Single(slot => slot.Slot == inputs.MoveOrder.Slot);
        var layout = new PackageReader(packageDirectory).Read().Layout;

        // Camera overview aimed at the map centre; the chunk span is the map extent per axis.
        var centre = new Vector3(
            (float)(layout.ChunksX * (double)ChunkLayout.ChunkSpanGameUnits / 2d),
            (float)(layout.ChunksY * (double)ChunkLayout.ChunkSpanGameUnits / 2d),
            0f);

        Directory.CreateDirectory(userRoot);
        Directory.CreateDirectory(captureDirectory);

        var playerSettings = inputs.Slots
            .Select(slot => new PlayerSetting(
                slot.Slot,
                slot.FactionTemplateName,
                SlotColours[(slot.Slot - 1) % SlotColours.Length],
                0,
                slot.IsHuman ? PlayerOwner.Player : PlayerOwner.EasyAi,
                SideDisplayName(slot.FactionTemplateName)))
            .ToArray();

        using var game = new Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, UserDataRootPath = userRoot },
            window: null);

        game.StartSkirmishOrMultiPlayerGame(packageDirectory, new EchoConnection(), playerSettings, 1, isMultiPlayer: false);
        game.StartRun();
        game.VictorySystem.ConditionRule = new NeverDefeatedVictoryConditionRule();

        var scene = game.Scene3D ?? throw new InvalidOperationException("The skirmish start produced no 3D scene.");

        var scenePlayers = scene.Players
            .Select((player, index) => new SedanSkirmishScenePlayer(index, player.Side, player.IsHuman, player.AIPlayer is not null))
            .ToArray();

        // Scene facts: the faction player of each slot, its start waypoint, and a starting building within reach of it.
        var slotOwners = inputs.Slots
            .Select(slot => (Slot: slot, Owner: scene.Players.FirstOrDefault(candidate => candidate.Side == slot.FactionTemplateName)))
            .ToList();
        var startWaypoints = new List<SedanSkirmishPlayStart>(inputs.Slots.Count);
        var startBuildings = new List<SedanSkirmishStartBuilding>(inputs.Slots.Count);

        foreach (var (slot, owner) in slotOwners)
        {
            if (owner is null)
            {
                failed.Add($"no scene player has side {slot.FactionTemplateName} for slot {slot.Slot}");
            }

            var hasStart = scene.Waypoints.TryGetPlayerStart(slot.Slot, out var start) && start is not null;
            // The scene reports the waypoint in meters; the slot and the receipt row stay in game units.
            var startGameX = hasStart ? UnitConversionPolicy.UnscaleLength(start!.Position.X) : 0d;
            var startGameY = hasStart ? UnitConversionPolicy.UnscaleLength(start!.Position.Y) : 0d;
            var matches = hasStart
                && Math.Abs(startGameX - slot.GameX) <= PositionToleranceGameUnits
                && Math.Abs(startGameY - slot.GameY) <= PositionToleranceGameUnits;

            startWaypoints.Add(new SedanSkirmishPlayStart(
                slot.Slot,
                hasStart ? (double?)startGameX : null,
                hasStart ? (double?)startGameY : null,
                matches));

            if (!matches)
            {
                failed.Add($"Player_{slot.Slot}_Start is absent or not at the declared start ({slot.GameX}, {slot.GameY})");
            }

            double? nearest = null;

            if (owner is not null && hasStart)
            {
                foreach (var candidate in scene.GameObjects.Objects)
                {
                    if (candidate.Owner != owner || !candidate.Definition.KindOf.Get(ObjectKinds.Structure))
                    {
                        continue;
                    }

                    var distance = UnitConversionPolicy.UnscaleLength(PlanarDistance(candidate.Translation, start!.Position));

                    if (nearest is null || distance < nearest.Value)
                    {
                        nearest = distance;
                    }
                }
            }

            startBuildings.Add(new SedanSkirmishStartBuilding(slot.FactionTemplateName, nearest));

            if (nearest is null || nearest.Value >= StartBuildingRadiusGameUnits)
            {
                failed.Add($"the {slot.FactionTemplateName} starting building is absent or not within {StartBuildingRadiusGameUnits} game units of its start");
            }
        }

        foreach (var player in scene.Players)
        {
            player.DisableAI();
        }

        game.Scripting.Active = false;
        game.EnableFixedLogicTimestep();

        var objectCountsAtStart = inputs.Slots
            .Select(slot => (Slot: slot, Count: CountOwned(scene, slotOwners.Single(entry => entry.Slot == slot).Owner)))
            .ToList();

        // Move proof: the first non-structure object of the move slot's faction with an AI update is ordered to the target.
        var moveOwner = slotOwners.Single(entry => entry.Slot == moveSlot).Owner;
        var unit = moveOwner is null
            ? null
            : scene.GameObjects.Objects.FirstOrDefault(candidate => candidate.Owner == moveOwner
                && !candidate.Definition.KindOf.Get(ObjectKinds.Structure)
                && candidate.AIUpdate is not null);

        if (unit is null)
        {
            failed.Add($"no live unit of slot {moveSlot.Slot} with an AI update is owned by {moveSlot.FactionTemplateName}");
        }

        var unitStart = unit?.Translation ?? Vector3.Zero;
        var unitStartDestroyed = unit?.IsDestroyed ?? false;
        // The move order names a game-unit position; the runtime target is meters.
        var targetMetersX = (float)UnitConversionPolicy.ScaleLength(inputs.MoveOrder.TargetGameX);
        var targetMetersY = (float)UnitConversionPolicy.ScaleLength(inputs.MoveOrder.TargetGameY);
        var targetGroundZ = game.TerrainLogic.GetGroundHeight(targetMetersX, targetMetersY);
        var target = new Vector3(targetMetersX, targetMetersY, targetGroundZ);
        var initialDistance = UnitConversionPolicy.UnscaleLength(PlanarDistance(unitStart, target));

        if (unitStartDestroyed)
        {
            failed.Add("the ordered unit is destroyed at the start of the run");
        }

        if (unit is not null && moveOwner is not null)
        {
            OrderProcessor.MoveUnits(scene.Navigation, moveOwner, [unit], target);
        }

        // Camera set as the R3 test does, before the first update.
        var view = scene.TacticalView;
        view.InitHeightForMap();
        view.SetAngleAndPitchToDefault();
        view.SnapHeightAboveGround((float)UnitConversionPolicy.ScaleLength(OverviewCameraHeight));
        view.LookAt(centre * (float)UnitConversionPolicy.GeneralsFeetToMeters);
        RenderTo(game, Path.Combine(captureDirectory, OverviewFileName), failed, OverviewFileName);

        var empty = Array.Empty<InputMessage>();
        var startFrame = (int)game.GameLogic.CurrentFrame.Value;
        var samples = new List<SedanSkirmishPlaySample>();
        var captureFrames = new List<string>();

        for (var step = 1; step <= inputs.LogicFrames; step++)
        {
            game.Update(empty);

            if (unit is not null && step % SampleIntervalFrames == 0)
            {
                samples.Add(SampleUnit(game, unit, terrainAt));
            }

            if (step % inputs.CaptureStride == 0)
            {
                // Height first, then aim: LookAt is clamped against the height in force, so the unit stays in frame (docs/screenshots.md).
                view.SnapHeightAboveGround((float)UnitConversionPolicy.ScaleLength(inputs.CameraHeight));

                if (unit is not null)
                {
                    view.LookAt(unit.Translation);
                }

                var frameName = FrameFileName((int)game.GameLogic.CurrentFrame.Value);
                RenderTo(game, Path.Combine(captureDirectory, frameName), failed, frameName);
                captureFrames.Add(frameName);
            }
        }

        var endFrame = (int)game.GameLogic.CurrentFrame.Value;
        var advanced = endFrame - startFrame;

        if (advanced != inputs.LogicFrames)
        {
            failed.Add($"logic frames advanced {advanced}, expected {inputs.LogicFrames}; rendering must not advance logic");
        }

        var objectCounts = objectCountsAtStart
            .Select(entry => new SedanSkirmishObjectCount(
                entry.Slot.Slot,
                entry.Slot.FactionTemplateName,
                entry.Count,
                CountOwned(scene, slotOwners.Single(owner => owner.Slot == entry.Slot).Owner)))
            .ToList();

        foreach (var count in objectCounts.Where(count => count.Start != count.End))
        {
            failed.Add($"slot {count.Slot} faction {count.Faction} object count changed from {count.Start} to {count.End}");
        }

        SedanSkirmishUnitFacts? unitFacts = null;
        var displacement = 0d;
        var finalDistance = 0d;

        if (unit is not null)
        {
            var unitEnd = unit.Translation;
            var unitEndDestroyed = unit.IsDestroyed;
            // Distances and positions are meters on the object; the gate and the receipt row stay in game units.
            displacement = UnitConversionPolicy.UnscaleLength(PlanarDistance(unitEnd, unitStart));
            finalDistance = UnitConversionPolicy.UnscaleLength(PlanarDistance(unitEnd, target));
            unitFacts = new SedanSkirmishUnitFacts(
                unit.Definition.Name,
                unit.Owner?.Side,
                UnitConversionPolicy.UnscaleLength(unitStart.X),
                UnitConversionPolicy.UnscaleLength(unitStart.Y),
                unitStartDestroyed,
                UnitConversionPolicy.UnscaleLength(unitEnd.X),
                UnitConversionPolicy.UnscaleLength(unitEnd.Y),
                unitEndDestroyed);

            if (unitEndDestroyed)
            {
                failed.Add("the ordered unit is destroyed at the end of the run");
            }

            if (displacement < MinimumDisplacementGameUnits)
            {
                failed.Add($"the ordered unit moved {displacement} game units, below {MinimumDisplacementGameUnits}");
            }

            if (finalDistance >= initialDistance - MinimumDisplacementGameUnits)
            {
                failed.Add($"the distance to the target went from {initialDistance} to {finalDistance}, not smaller by {MinimumDisplacementGameUnits}");
            }
        }

        foreach (var sample in samples.Where(sample => !sample.Passable))
        {
            failed.Add($"the ordered unit sampled an impassable position at frame {sample.LogicFrame}: ({sample.X}, {sample.Y})");
        }

        // Luminance of the last captured frame: the state the final render showed.
        SedanSkirmishLuminance? luminance = null;

        if (captureFrames.Count == 0)
        {
            failed.Add("no frames were captured");
        }
        else
        {
            var lastFrame = FrameCapturer.Capture(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target);
            luminance = ComputeLuminance(lastFrame.PixelData);

            if (luminance.BrightFraction < BrightFractionMinimum)
            {
                failed.Add($"render is black: only {luminance.BrightFraction:P2} of pixels have luminance > {BrightLuminanceThreshold}");
            }

            if (luminance.StandardDeviation <= StandardDeviationMinimum || luminance.Distinct <= DistinctValuesMinimum)
            {
                failed.Add($"render is uniform: stddev {luminance.StandardDeviation:F2}, distinct values {luminance.Distinct}");
            }
        }

        string? finalOverviewFrame = null;
        string? highOverviewFrame = null;
        SedanSkirmishLuminance? finalOverviewLuminance = null;
        SedanSkirmishLuminance? highOverviewLuminance = null;

        if (captureFrames.Count > 0)
        {
            finalOverviewFrame = "overview-final.png";
            view.SnapHeightAboveGround((float)UnitConversionPolicy.ScaleLength(OverviewCameraHeight));
            view.LookAt(centre * (float)UnitConversionPolicy.GeneralsFeetToMeters);
            RenderTo(game, Path.Combine(captureDirectory, finalOverviewFrame), failed, finalOverviewFrame);
            finalOverviewLuminance = CaptureLuminance(game);

            highOverviewFrame = "overview-high.png";
            view.SnapHeightAboveGround((float)UnitConversionPolicy.ScaleLength(HighOverviewCameraHeight));
            view.LookAt(centre * (float)UnitConversionPolicy.GeneralsFeetToMeters);
            RenderTo(game, Path.Combine(captureDirectory, highOverviewFrame), failed, highOverviewFrame);
            highOverviewLuminance = CaptureLuminance(game);
        }

        if ((int)game.GameLogic.CurrentFrame.Value != endFrame)
        {
            failed.Add($"evidence overview rendering changed the logic frame from {endFrame} to {game.GameLogic.CurrentFrame.Value}");
        }

        return new SedanSkirmishPlayResult
        {
            ScenePlayers = scenePlayers,
            StartWaypoints = startWaypoints,
            StartBuildings = startBuildings,
            Unit = unitFacts,
            MoveOrder = inputs.MoveOrder,
            Samples = samples,
            Displacement = displacement,
            InitialDistanceToTarget = initialDistance,
            FinalDistanceToTarget = finalDistance,
            StartLogicFrame = startFrame,
            LogicFramesAdvanced = advanced,
            ObjectCounts = objectCounts,
            CaptureFrames = captureFrames,
            OverviewFrame = OverviewFileName,
            Luminance = luminance,
            FinalOverviewFrame = finalOverviewFrame,
            HighOverviewFrame = highOverviewFrame,
            FinalOverviewLuminance = finalOverviewLuminance,
            HighOverviewLuminance = highOverviewLuminance,
            FailedChecks = failed,
            AllPassed = failed.Count == 0,
        };
    }

    private static SedanSkirmishLuminance CaptureLuminance(Game game)
    {
        var frame = FrameCapturer.Capture(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target);
        return ComputeLuminance(frame.PixelData);
    }

    private static string SideDisplayName(string faction)
    {
        return faction switch
        {
            "FactionAmerica" => "USA",
            "FactionGLA" => "GLA",
            "FactionChina" => "China",
            _ => faction,
        };
    }

    private static string FrameFileName(int logicFrame)
    {
        return $"frame-{logicFrame:D4}.png";
    }

    private static int CountOwned(IScene3D scene, Player? owner)
    {
        return owner is null ? 0 : scene.GameObjects.Objects.Count(candidate => candidate.Owner == owner);
    }

    private static SedanSkirmishPlaySample SampleUnit(Game game, GameObject unit, Func<double, double, (bool Passable, double RestoredMeters)> terrainAt)
    {
        var position = unit.Translation;
        // The translation is meters; the terrain callback and the sample row take map-local game units.
        var gameX = UnitConversionPolicy.UnscaleLength(position.X);
        var gameY = UnitConversionPolicy.UnscaleLength(position.Y);
        var (passable, restored) = terrainAt(gameX, gameY);

        return new SedanSkirmishPlaySample(
            (int)game.GameLogic.CurrentFrame.Value,
            gameX,
            gameY,
            passable,
            restored,
            unit.IsDestroyed);
    }

    /// <summary>Renders the current state into a PNG and fails the run when rendering advanced the logic frame.</summary>
    private static void RenderTo(Game game, string path, List<string> failed, string label)
    {
        var before = game.GameLogic.CurrentFrame.Value;

        game.Panel.EnsureFrame(new Rectangle(0, 0, ViewportWidth, ViewportHeight));
        game.Render();

        if (game.GameLogic.CurrentFrame.Value != before)
        {
            failed.Add($"rendering {label} advanced the logic frame from {before} to {game.GameLogic.CurrentFrame.Value}");
        }

        FrameCapturer.CaptureToPng(game.GraphicsDevice, game.Panel.Framebuffer.ColorTargets[0].Target, path);
    }

    private static float PlanarDistance(Vector3 left, Vector3 right)
    {
        var dx = left.X - right.X;
        var dy = left.Y - right.Y;

        return MathF.Sqrt((dx * dx) + (dy * dy));
    }

    private static SedanSkirmishLuminance ComputeLuminance(byte[] pixelData)
    {
        double bright = 0;
        double sum = 0;
        var minimum = float.MaxValue;
        var maximum = float.MinValue;
        var distinct = new HashSet<byte>();

        for (var index = 0; index + 3 < pixelData.Length; index += 4)
        {
            // BGRA order (FrameCapturer); luminance from the RGB channels.
            var value = (0.299f * pixelData[index + 2]) + (0.587f * pixelData[index + 1]) + (0.114f * pixelData[index]);
            bright += value > BrightLuminanceThreshold ? 1 : 0;
            sum += value;
            minimum = MathF.Min(minimum, value);
            maximum = MathF.Max(maximum, value);
            distinct.Add((byte)(int)value);
        }

        var count = pixelData.Length / 4;
        var mean = sum / count;
        var variance = 0d;

        for (var index = 0; index + 3 < pixelData.Length; index += 4)
        {
            var value = (0.299f * pixelData[index + 2]) + (0.587f * pixelData[index + 1]) + (0.114f * pixelData[index]);
            variance += (value - mean) * (value - mean);
        }

        return new SedanSkirmishLuminance(bright / count, minimum, maximum, mean, distinct.Count, Math.Sqrt(variance / count));
    }
}
