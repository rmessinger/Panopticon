using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Geospatial.Interchange;
using Panopticon.Logic.Map;
using Panopticon.Terrain.Overlays;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Pixel gates of the installed proof. Masks are rasterised from the overlay mesh, the road
/// geometry and the water surface; changed pixels are gated per shot and per lot edge.
/// </summary>
internal static partial class SedanPavedAreasProofFlow
{
    /// <summary>Square dilation, in pixels, applied to the overlay and removed-road masks for gate A.</summary>
    private const int OverlayDilationPixels = 3;

    /// <summary>Outside spill ignores changed pixels within this distance of the overlay mask.</summary>
    private const int SpillToleranceNearPixels = 1;

    /// <summary>Removed-road ends are wider than their splat; spill ignores changed pixels within this distance of them.</summary>
    private const int SpillRemovedRoadPixels = 4;

    /// <summary>Spill inside this distance of the union is near; beyond it, far.</summary>
    private const int SpillNearPixels = 3;

    /// <summary>Half-size of the probe block: a probe is changed when any pixel of its 3 by 3 block changed.</summary>
    private const int ProbeBlockRadius = 1;

    private const long MinimumChangedPixels = 2000;
    private const double MinimumContainment = 0.90;
    private const double MinimumFillShare = 0.50;
    private const double MinimumInsideShare = 0.80;
    private const double MaximumOutsideSpillShare = 0.03;
    private const int MinimumEvaluatedPerLot = 20;
    private const double EdgeSampleSpacingMeters = 2.0;
    private const double ProbeMinimumGameUnits = 4.0;
    private const double ProbePixels = 1.5;
    /// <summary>Rendered water footprint (pixels differing with the water hidden) dilated by this many pixels.</summary>
    private const int WaterMaskDilationPixels = 2;

    /// <summary>Water footprint threshold for shots with <see cref="CameraShot.LocalFillJudged"/>; sub-visible grass noise sits below it.</summary>
    private const int WaterMaskMinimumDelta = 8;


    /// <summary>
    /// A pixel is changed when its maximum channel difference reaches this value. The off-versus-off
    /// noise is confined to the water surface, which the gates exclude, so any difference counts.
    /// </summary>
    private const int ChangedChannelDelta = 1;

    /// <summary>Judged fill: a pixel is filled when the roads-hidden off and on frames differ by at least this much.</summary>
    internal const int FillChangedChannelDelta = 3;
    private const double BrightShareMinimum = 0.5;

    /// <summary>Every overlay with at least this many evaluated pixels must reach <see cref="MinimumLotFillShare"/>.</summary>
    private const long MinimumLotFillPixels = 500;
    private const double MinimumLotFillShare = 0.90;

    /// <summary>Local gate: square blocks of this side are judged when enough of their pixels lie in the overlay.</summary>
    internal const int LocalBlockPixels = 16;
    internal const double MinimumBlockCoverage = 0.90;
    internal const double MinimumBlockChangedShare = 0.60;
    internal const double MaximumFailingBlockShare = 0.02;

    internal sealed record LocalFillResult(long BlocksEvaluated, long BlocksFailed)
    {
        public double FailingShare => BlocksEvaluated == 0 ? 0d : (double)BlocksFailed / BlocksEvaluated;

        public bool Passed => FailingShare <= MaximumFailingBlockShare;
    }

    /// <summary>
    /// Tiles a square frame of <paramref name="side"/> pixels into <see cref="LocalBlockPixels"/> blocks. A block is
    /// judged when at least <see cref="MinimumBlockCoverage"/> of its pixels are eligible (overlay, not road or water);
    /// it fails when its changed share over the eligible pixels is below <see cref="MinimumBlockChangedShare"/>.
    /// No region is excluded for missing mesh; the caller supplies the eligible mask.
    /// </summary>
    internal static LocalFillResult LocalBlockFill(bool[] eligible, bool[] changed, int side)
    {
        long evaluated = 0;
        long failed = 0;
        const int area = LocalBlockPixels * LocalBlockPixels;
        for (var top = 0; top + LocalBlockPixels <= side; top += LocalBlockPixels)
        {
            for (var left = 0; left + LocalBlockPixels <= side; left += LocalBlockPixels)
            {
                long eligibleCount = 0;
                long changedCount = 0;
                for (var y = top; y < top + LocalBlockPixels; y++)
                {
                    for (var x = left; x < left + LocalBlockPixels; x++)
                    {
                        var pixel = (y * side) + x;
                        if (eligible[pixel])
                        {
                            eligibleCount++;
                            if (changed[pixel])
                            {
                                changedCount++;
                            }
                        }
                    }
                }

                if (eligibleCount < MinimumBlockCoverage * area)
                {
                    continue;
                }

                evaluated++;
                if ((double)changedCount / eligibleCount < MinimumBlockChangedShare)
                {
                    failed++;
                }
            }
        }

        return new LocalFillResult(evaluated, failed);
    }

    internal sealed record LotFillRecord(string Id, long EligiblePixels, double Fill);

    internal sealed record LotEdgeRecord(
        string Id,
        long ValidSamples,
        long ExcludedSamples,
        long EvaluatedSamples,
        long InsideChanged,
        double InsideShare,
        long OutsideSpill,
        double OutsideSpillShare,
        long SpillNear,
        long SpillFar,
        bool Gated,
        bool? Passed,
        double? RoadCoveredShare);

    internal sealed record EdgeTotals(
        long ValidSamples,
        long ExcludedSamples,
        long EvaluatedSamples,
        long InsideChanged,
        double InsideShare,
        long OutsideSpill,
        double OutsideSpillShare,
        double ProbeMin,
        double ProbeMax,
        long AmbiguousSamples,
        int GatedLots,
        IReadOnlyList<string> FailedLots,
        long SpillNear,
        long SpillFar);

    internal sealed record ShotMetrics(
        string GateFrames,
        long OverlayMaskPixels,
        long RemovedRoadMaskPixels,
        long Changed,
        long OnMask,
        double OnMaskShare,
        long WaterExcluded,
        double FillShare,
        EdgeTotals Edge,
        IReadOnlyList<LotEdgeRecord> Lots,
        IReadOnlyList<LotFillRecord> LotFills,
        double? LotFillMin,
        string? LotFillMinId,
        long LocalBlocksEvaluated,
        long LocalBlocksFailed,
        bool Passed);

    internal sealed record ShotAnalysis(
        ShotMetrics Metrics,
        IReadOnlyList<string> Failures,
        IReadOnlyDictionary<string, long> EvaluatedByOverlay,
        IReadOnlyDictionary<string, List<ProbeSample>> Probes,
        IReadOnlyDictionary<string, List<List<Vector2>>> Outlines);

    /// <summary>One valid edge probe pair in screen pixels; Evaluated excludes road-covered P_in.</summary>
    /// <summary>Rendered masks of one shot: the road footprints drawn in each package and the water footprint.</summary>
    /// <summary>
    /// Filled is the roads-hidden fill of a judged shot: pixels whose max channel difference between the off and on
    /// roads-hidden bare frames reaches <see cref="FillChangedChannelDelta"/>. Required for judged shots only.
    /// </summary>
    internal sealed record ShotMasks(bool[] RoadOff, bool[] RoadOn, bool[] Water, bool[]? Filled = null);

    internal sealed record ProbeSample(double InX, double InY, double OutX, double OutY, bool Evaluated, bool Changed, bool Spilling);

    private sealed class LotTally
    {
        public long Valid;
        public long Excluded;
        public long Evaluated;
        public long InsideChanged;
        public long OutsideSpill;
        public long SpillNear;
        public long SpillFar;
    }

    private static ShotAnalysis AnalyseShot(
        Game game,
        CameraShot shot,
        ShotCaptures captures,
        IReadOnlyList<TerrainOverlay> overlays,
        IReadOnlyDictionary<string, TerrainOverlayMesh> meshes,
        ShotMasks masks,
        double metersPerGameUnit,
        string gatePath,
        bool edgeJudged)
    {
        var failures = new List<string>();
        var gateNormal = captures.OffBare.Pixels.SequenceEqual(captures.OffNormal.Pixels)
            && captures.OnBare.Pixels.SequenceEqual(captures.OnNormal.Pixels);
        var offFrame = gateNormal ? captures.OffNormal : captures.OffBare;
        var onFrame = gateNormal ? captures.OnNormal : captures.OnBare;

        foreach (var (label, capture) in new[]
        {
            ("paved-off", captures.OffNormal),
            ("paved-on", captures.OnNormal),
            ("bare-off", captures.OffBare),
            ("bare-on", captures.OnBare),
        })
        {
            if (capture.BrightShare < BrightShareMinimum)
            {
                failures.Add($"{shot.Name} {label}: mostly black, bright share {capture.BrightShare:F4}.");
            }
        }

        if (!SameCamera(captures.OffNormal.ViewProjection, captures.OnNormal.ViewProjection)
            || !SameCamera(captures.OffBare.ViewProjection, captures.OnBare.ViewProjection))
        {
            failures.Add($"{shot.Name}: the camera differs between the off and on captures (largest view-projection entry delta: normal {MaxCameraDelta(captures.OffNormal.ViewProjection, captures.OnNormal.ViewProjection):G6}, bare {MaxCameraDelta(captures.OffBare.ViewProjection, captures.OnBare.ViewProjection):G6}).");
        }

        var camera = game.Scene3D.Camera;
        var overlayMask = OverlayMask(camera, overlays.Select(overlay => meshes[overlay.Id]));
        var water = masks.Water;
        var roadMask = masks.RoadOn;
        var removedMask = Subtract(masks.RoadOff, masks.RoadOn, out var removedPixels);
        var overlayPixels = overlayMask.LongCount(value => value);

        var changed = new bool[FrameSize * FrameSize];
        long changedCount = 0;
        long waterExcluded = 0;
        var off = offFrame.Pixels;
        var on = onFrame.Pixels;
        for (var pixel = 0; pixel < changed.Length; pixel++)
        {
            var offset = pixel * 4;
            if (MaxChannelDelta(off, on, offset) < ChangedChannelDelta)
            {
                continue;
            }

            if (water[pixel] && !overlayMask[pixel])
            {
                waterExcluded++;
                continue;
            }

            changed[pixel] = true;
            changedCount++;
        }

        var union = new bool[changed.Length];
        for (var pixel = 0; pixel < union.Length; pixel++)
        {
            union[pixel] = overlayMask[pixel] || masks.RoadOff[pixel] || masks.RoadOn[pixel];
        }

        var dilated = Dilate(union, OverlayDilationPixels);
        long onMask = 0;
        for (var pixel = 0; pixel < changed.Length; pixel++)
        {
            if (changed[pixel] && dilated[pixel])
            {
                onMask++;
            }
        }

        var onMaskShare = changedCount == 0 ? 0d : (double)onMask / changedCount;
        if (changedCount < MinimumChangedPixels || onMaskShare < MinimumContainment)
        {
            failures.Add($"{shot.Name}: gate A containment {onMaskShare:P2} ({onMask} of {changedCount} changed pixels; need at least {MinimumChangedPixels} changed and {MinimumContainment:P0} on the dilated overlay or removed road).");
        }

        long fillDenominator = 0;
        long fillNumerator = 0;
        for (var pixel = 0; pixel < changed.Length; pixel++)
        {
            if (!overlayMask[pixel] || roadMask[pixel] || water[pixel])
            {
                continue;
            }

            fillDenominator++;
            if (changed[pixel])
            {
                fillNumerator++;
            }
        }

        var fillShare = fillDenominator == 0 ? 0d : (double)fillNumerator / fillDenominator;
        if (fillShare < MinimumFillShare)
        {
            failures.Add($"{shot.Name}: gate C fill {fillShare:P2} over {fillDenominator} overlay pixels is below {MinimumFillShare:P0}.");
        }

        // Judged shots fill from the roads-hidden pair only: no road, tree or building pixels enter the fill.
        // Controls keep the rendered-difference fill and the road exclusion.
        var fillFlags = shot.LocalFillJudged ? masks.Filled ?? throw new InvalidOperationException($"{shot.Name}: judged fill needs the roads-hidden fill mask.") : changed;

        // Per-lot fill is reported for every shot. Gates D and E judge only shots with LocalFillJudged; the controls keep the old gates.
        double? lotFillMin = null;
        string? lotFillMinId = null;
        var lotFills = new List<LotFillRecord>();
        foreach (var overlay in overlays)
        {
            var lotMask = OverlayMask(camera, [meshes[overlay.Id]]);
            long lotDenominator = 0;
            long lotNumerator = 0;
            for (var pixel = 0; pixel < changed.Length; pixel++)
            {
                if (!lotMask[pixel] || water[pixel] || (!shot.LocalFillJudged && roadMask[pixel]))
                {
                    continue;
                }

                lotDenominator++;
                if (fillFlags[pixel])
                {
                    lotNumerator++;
                }
            }

            var fillOfLot = lotDenominator == 0 ? 0d : (double)lotNumerator / lotDenominator;
            lotFills.Add(new LotFillRecord(overlay.Id, lotDenominator, fillOfLot));
            if (lotDenominator < MinimumLotFillPixels)
            {
                continue;
            }

            if (lotFillMin is null || fillOfLot < lotFillMin)
            {
                lotFillMin = fillOfLot;
                lotFillMinId = overlay.Id;
            }

            // Gate D: every lot with enough eligible pixels is filled on its own; the aggregate gate C can hide one lot.
            if (shot.LocalFillJudged && fillOfLot < MinimumLotFillShare)
            {
                failures.Add($"{shot.Name} {overlay.Id}: gate D lot fill {fillOfLot:P2} over {lotDenominator} overlay pixels is below {MinimumLotFillShare:P0}.");
            }
        }

        // Gate E: local fill. Judged blocks are those mostly inside the overlay, so a ragged hole cannot hide in the aggregate.
        var local = new LocalFillResult(0, 0);
        if (shot.LocalFillJudged)
        {
            var eligible = new bool[changed.Length];
            for (var pixel = 0; pixel < eligible.Length; pixel++)
            {
                eligible[pixel] = overlayMask[pixel] && !water[pixel];
            }

            local = LocalBlockFill(eligible, fillFlags, FrameSize);
            if (!local.Passed)
            {
                failures.Add($"{shot.Name}: gate E local fill {local.BlocksFailed} of {local.BlocksEvaluated} {LocalBlockPixels}x{LocalBlockPixels} blocks fail (block changed share below {MinimumBlockChangedShare:P0}); {local.FailingShare:P2} exceeds {MaximumFailingBlockShare:P0}.");
            }
        }

        var spillExcluded = Dilate(overlayMask, SpillToleranceNearPixels);
        var removedSpill = Dilate(Union(masks.RoadOff, masks.RoadOn), SpillRemovedRoadPixels);
        for (var pixel = 0; pixel < spillExcluded.Length; pixel++)
        {
            spillExcluded[pixel] = spillExcluded[pixel] || removedSpill[pixel];
        }

        var edge = EdgeGate(game, overlays, changed, roadMask, union, spillExcluded, dilated, metersPerGameUnit, out var tallies, out var probes);
        var outlines = overlays.ToDictionary(overlay => overlay.Id, overlay => OutlineOnScreen(game, overlay), StringComparer.Ordinal);
        var roadCovered = new Dictionary<string, double>(StringComparer.Ordinal);
        if (edgeJudged)
        {
            var maskDirectory = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(gatePath)!, "..", "receipts", "masks"));
            Directory.CreateDirectory(maskDirectory);
            SaveMask(Path.Combine(maskDirectory, Path.GetFileName(gatePath).Replace("-gate-masks.png", "-road-mask.png")), roadMask);
            foreach (var overlay in overlays)
            {
                var lotMask = OverlayMask(camera, [meshes[overlay.Id]]);
                long lotPixels = 0;
                long covered = 0;
                for (var pixel = 0; pixel < lotMask.Length; pixel++)
                {
                    if (lotMask[pixel])
                    {
                        lotPixels++;
                        if (roadMask[pixel])
                        {
                            covered++;
                        }
                    }
                }

                roadCovered[overlay.Id] = lotPixels == 0 ? 0d : (double)covered / lotPixels;
            }
        }

        var lots = new List<LotEdgeRecord>();
        var evaluated = new Dictionary<string, long>(StringComparer.Ordinal);
        var failedLots = new List<string>();
        var gatedLots = 0;
        foreach (var overlay in overlays)
        {
            if (!tallies.TryGetValue(overlay.Id, out var tally))
            {
                continue;
            }

            evaluated[overlay.Id] = tally.Evaluated;
            var insideShare = tally.Evaluated == 0 ? 0d : (double)tally.InsideChanged / tally.Evaluated;
            var spillShare = tally.InsideChanged == 0 ? 0d : (double)tally.OutsideSpill / tally.InsideChanged;
            // Oblique shots only report per-lot values; facade lean hides lot edges there.
            var gated = edgeJudged && tally.Evaluated >= MinimumEvaluatedPerLot;
            bool? passed = edgeJudged ? !gated || (insideShare >= MinimumInsideShare && spillShare <= MaximumOutsideSpillShare) : null;
            if (gated)
            {
                gatedLots++;
            }

            if (gated && passed == false)
            {
                failedLots.Add(overlay.Id);
                failures.Add($"{shot.Name} {overlay.Id}: inside share {insideShare:P2} (need {MinimumInsideShare:P0}), outside spill {spillShare:P2} (need at most {MaximumOutsideSpillShare:P0}; near {tally.SpillNear}, far {tally.SpillFar}); evaluated {tally.Evaluated}.");
            }

            lots.Add(new LotEdgeRecord(
                overlay.Id,
                tally.Valid,
                tally.Excluded,
                tally.Evaluated,
                tally.InsideChanged,
                insideShare,
                tally.OutsideSpill,
                spillShare,
                tally.SpillNear,
                tally.SpillFar,
                gated,
                passed,
                edgeJudged && roadCovered.TryGetValue(overlay.Id, out var covered) ? covered : null));
        }

        WriteGateDiagnostic(gatePath, on, changed, overlayMask, removedMask);


        var metrics = new ShotMetrics(
            gateNormal ? "normal" : "bare",
            overlayPixels,
            removedPixels,
            changedCount,
            onMask,
            onMaskShare,
            waterExcluded,
            fillShare,
            edge with { GatedLots = gatedLots, FailedLots = failedLots },
            lots,
            lotFills,
            lotFillMin,
            lotFillMinId,
            local.BlocksEvaluated,
            local.BlocksFailed,
            failures.Count == 0);
        return new ShotAnalysis(metrics, failures, evaluated, probes, outlines);
    }

    /// <summary>
    /// Gate B. Each ring edge is sampled every 2 m. The probe pair sits at distance max(4 game units, 1.5 px)
    /// on either side of the edge; the side inside the overlay is P_in and the other side P_out.
    /// </summary>
    private static EdgeTotals EdgeGate(
        Game game,
        IReadOnlyList<TerrainOverlay> overlays,
        bool[] changed,
        bool[] roadMask,
        bool[] union,
        bool[] spillExcluded,
        bool[] union3,
        double metersPerGameUnit,
        out Dictionary<string, LotTally> tallies,
        out Dictionary<string, List<ProbeSample>> probes)
    {
        tallies = new Dictionary<string, LotTally>(StringComparer.Ordinal);
        probes = new Dictionary<string, List<ProbeSample>>(StringComparer.Ordinal);
        var step = EdgeSampleSpacingMeters / metersPerGameUnit;
        long valid = 0;
        long excluded = 0;
        long evaluated = 0;
        long insideChanged = 0;
        long spill = 0;
        long ambiguous = 0;
        long spillNear = 0;
        long spillFar = 0;
        var probeMin = double.MaxValue;
        var probeMax = double.MinValue;
        foreach (var overlay in overlays)
        {
            var lot = ToPlanar(overlay);
            var tally = new LotTally();
            tallies[overlay.Id] = tally;
            var lotProbes = new List<ProbeSample>();
            probes[overlay.Id] = lotProbes;
            foreach (var ring in RingsOf(lot))
            {
                for (var e = 0; e < ring.Count; e++)
                {
                    var a = ring[e];
                    var b = ring[(e + 1) % ring.Count];
                    var edgeX = b.X - a.X;
                    var edgeY = b.Y - a.Y;
                    var length = Math.Sqrt((edgeX * edgeX) + (edgeY * edgeY));
                    if (length == 0)
                    {
                        continue;
                    }

                    var dirX = edgeX / length;
                    var dirY = edgeY / length;
                    var normalX = -dirY;
                    var normalY = dirX;
                    for (double s = 0; s < length; s += step)
                    {
                        var px = a.X + (dirX * s);
                        var py = a.Y + (dirY * s);
                        var pixelsPerUnit = PixelsPerGameUnit(game, px, py);
                        if (pixelsPerUnit <= 0)
                        {
                            ambiguous++;
                            continue;
                        }

                        var distance = Math.Max(ProbeMinimumGameUnits, ProbePixels / pixelsPerUnit);
                        probeMin = Math.Min(probeMin, distance);
                        probeMax = Math.Max(probeMax, distance);
                        var q1 = new Vector2d(px + (normalX * distance), py + (normalY * distance));
                        var q2 = new Vector2d(px - (normalX * distance), py - (normalY * distance));
                        var inside1 = PointInPolygon(lot, q1);
                        var inside2 = PointInPolygon(lot, q2);
                        if (inside1 == inside2)
                        {
                            ambiguous++;
                            continue;
                        }

                        var pin = inside1 ? q1 : q2;
                        var pout = inside1 ? q2 : q1;
                        var screenIn = ProjectGround(game, pin.X, pin.Y);
                        var screenOut = ProjectGround(game, pout.X, pout.Y);
                        if (screenIn is null || screenOut is null || !InFrame(screenIn.Value) || !InFrame(screenOut.Value))
                        {
                            continue;
                        }

                        valid++;
                        tally.Valid++;
                        var inX = (int)Math.Floor(screenIn.Value.X);
                        var inY = (int)Math.Floor(screenIn.Value.Y);
                        var outX = (int)Math.Floor(screenOut.Value.X);
                        var outY = (int)Math.Floor(screenOut.Value.Y);
                        var roadCovered = Center(roadMask, inX, inY);
                        var changedIn = Block(changed, inX, inY);
                        var spilling = false;
                        if (roadCovered)
                        {
                            excluded++;
                            tally.Excluded++;
                        }
                        else
                        {
                            evaluated++;
                            tally.Evaluated++;
                            if (changedIn)
                            {
                                insideChanged++;
                                tally.InsideChanged++;
                                // Changed P_out pixels within 1 px of the union are edge bleed, not spill.
                                if (!Center(union, outX, outY) && BlockBeyond(changed, spillExcluded, outX, outY))
                                {
                                    spilling = true;
                                    spill++;
                                    tally.OutsideSpill++;
                                    if (Center(union3, outX, outY))
                                    {
                                        spillNear++;
                                        tally.SpillNear++;
                                    }
                                    else
                                    {
                                        spillFar++;
                                        tally.SpillFar++;
                                    }
                                }
                            }
                        }

                        lotProbes.Add(new ProbeSample(
                            screenIn.Value.X,
                            screenIn.Value.Y,
                            screenOut.Value.X,
                            screenOut.Value.Y,
                            !roadCovered,
                            !roadCovered && changedIn,
                            spilling));
                    }
                }
            }
        }

        var totals = new EdgeTotals(
            valid,
            excluded,
            evaluated,
            insideChanged,
            evaluated == 0 ? 0d : (double)insideChanged / evaluated,
            spill,
            insideChanged == 0 ? 0d : (double)spill / insideChanged,
            valid == 0 ? 0d : probeMin,
            valid == 0 ? 0d : probeMax,
            ambiguous,
            0,
            Array.Empty<string>(),
            spillNear,
            spillFar);
        return totals;
    }

    /// <summary>The overlay's outer ring and holes projected to the screen; vertices behind the camera are skipped.</summary>
    private static List<List<Vector2>> OutlineOnScreen(Game game, TerrainOverlay overlay)
    {
        var rings = new List<List<Vector2>>();
        foreach (var ring in RingsOf(ToPlanar(overlay)))
        {
            var projected = new List<Vector2>(ring.Count);
            foreach (var point in ring)
            {
                if (ProjectGround(game, point.X, point.Y) is { } screen)
                {
                    projected.Add(new Vector2(screen.X, screen.Y));
                }
            }

            rings.Add(projected);
        }

        return rings;
    }

    /// <summary>Screen pixels per game unit at a ground point, averaged over the x and y axes.</summary>
    private static double PixelsPerGameUnit(Game game, double x, double y)
    {
        var origin = ProjectGround(game, x, y);
        var alongX = ProjectGround(game, x + 1, y);
        var alongY = ProjectGround(game, x, y + 1);
        if (origin is null || alongX is null || alongY is null)
        {
            return 0;
        }

        var dx = Vector2.Distance(new Vector2(origin.Value.X, origin.Value.Y), new Vector2(alongX.Value.X, alongX.Value.Y));
        var dy = Vector2.Distance(new Vector2(origin.Value.X, origin.Value.Y), new Vector2(alongY.Value.X, alongY.Value.Y));
        return (dx + dy) / 2;
    }

    /// <summary>Projects a package ground point, in legacy game units, through the runtime camera in meters.</summary>
    private static Vector3? ProjectGround(Game game, double x, double y)
    {
        var fx = (float)(x * S);
        var fy = (float)(y * S);
        var screen = game.Scene3D.Camera.WorldToScreenPoint(new Vector3(fx, fy, game.TerrainLogic.GetGroundHeight(fx, fy)));
        return screen.Z is < 0 or > 1 ? null : screen;
    }

    private static bool InFrame(Vector3 screen) =>
        screen.X >= 0 && screen.Y >= 0 && screen.X < FrameSize && screen.Y < FrameSize;

    private static bool Center(bool[] mask, int x, int y) =>
        x >= 0 && y >= 0 && x < FrameSize && y < FrameSize && mask[(y * FrameSize) + x];

    /// <summary>True when a 3 by 3 block holds a changed pixel that lies outside the excluded mask.</summary>
    private static bool BlockBeyond(bool[] changed, bool[] excluded, int x, int y)
    {
        for (var row = y - ProbeBlockRadius; row <= y + ProbeBlockRadius; row++)
        {
            for (var column = x - ProbeBlockRadius; column <= x + ProbeBlockRadius; column++)
            {
                if (Center(changed, column, row) && !Center(excluded, column, row))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool Block(bool[] mask, int x, int y)
    {
        for (var row = y - ProbeBlockRadius; row <= y + ProbeBlockRadius; row++)
        {
            for (var column = x - ProbeBlockRadius; column <= x + ProbeBlockRadius; column++)
            {
                if (Center(mask, column, row))
                {
                    return true;
                }
            }
        }

        return false;
    }


    private static bool[] OverlayMask(Panopticon.Graphics.Cameras.Camera camera, IEnumerable<TerrainOverlayMesh> meshes)
    {
        var mask = new bool[FrameSize * FrameSize];
        foreach (var mesh in meshes)
        {
            for (var i = 0; i + 2 < mesh.Indices.Length; i += 3)
            {
                var a = camera.WorldToScreenPoint(mesh.Vertices[mesh.Indices[i]].Position);
                var b = camera.WorldToScreenPoint(mesh.Vertices[mesh.Indices[i + 1]].Position);
                var c = camera.WorldToScreenPoint(mesh.Vertices[mesh.Indices[i + 2]].Position);
                if (a.Z is < 0 or > 1 || b.Z is < 0 or > 1 || c.Z is < 0 or > 1)
                {
                    continue;
                }

                FillTriangle(mask, new Vector2(a.X, a.Y), new Vector2(b.X, b.Y), new Vector2(c.X, c.Y));
            }
        }

        return mask;
    }

    private static void FillTriangle(bool[] mask, Vector2 a, Vector2 b, Vector2 c)
    {
        var area = ((b.X - a.X) * (c.Y - a.Y)) - ((b.Y - a.Y) * (c.X - a.X));
        if (MathF.Abs(area) < 1e-9f)
        {
            return;
        }

        var minX = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))));
        var maxX = Math.Min(FrameSize - 1, (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))));
        var minY = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))));
        var maxY = Math.Min(FrameSize - 1, (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))));
        const float epsilon = 1e-5f;
        for (var y = minY; y <= maxY; y++)
        {
            for (var x = minX; x <= maxX; x++)
            {
                var px = x + 0.5f;
                var py = y + 0.5f;
                var w0 = (((b.X - px) * (c.Y - py)) - ((b.Y - py) * (c.X - px))) / area;
                var w1 = (((c.X - px) * (a.Y - py)) - ((c.Y - py) * (a.X - px))) / area;
                var w2 = 1 - w0 - w1;
                if (w0 >= -epsilon && w1 >= -epsilon && w2 >= -epsilon)
                {
                    mask[(y * FrameSize) + x] = true;
                }
            }
        }
    }

    private static Vector2 Screen(Vector3 point) => new(point.X, point.Y);

    private static void SaveMask(string path, bool[] mask)
    {
        using var image = new Image<Rgba32>(FrameSize, FrameSize);
        for (var y = 0; y < FrameSize; y++)
        {
            for (var x = 0; x < FrameSize; x++)
            {
                image[x, y] = mask[(y * FrameSize) + x] ? new Rgba32(255, 255, 255, 255) : new Rgba32(0, 0, 0, 255);
            }
        }

        image.SaveAsPng(path);
    }

    /// <summary>Pixels set in a but not in b.</summary>
    private static bool[] Subtract(bool[] a, bool[] b, out long count)
    {
        var result = new bool[a.Length];
        count = 0;
        for (var pixel = 0; pixel < a.Length; pixel++)
        {
            if (a[pixel] && !b[pixel])
            {
                result[pixel] = true;
                count++;
            }
        }

        return result;
    }

    /// <summary>Pixels set in a or b.</summary>
    private static bool[] Union(bool[] a, bool[] b)
    {
        var result = new bool[a.Length];
        for (var pixel = 0; pixel < a.Length; pixel++)
        {
            result[pixel] = a[pixel] || b[pixel];
        }

        return result;
    }

    /// <summary>Pixels whose maximum channel difference is above zero.</summary>
    internal static bool[] DiffMask(byte[] a, byte[] b)
    {
        Assert.Equal(a.Length, b.Length);
        var result = new bool[a.Length / 4];
        for (var pixel = 0; pixel < result.Length; pixel++)
        {
            result[pixel] = MaxChannelDelta(a, b, pixel * 4) > 0;
        }

        return result;
    }

    /// <summary>Pixels whose maximum channel difference is at least <paramref name="minimum"/>.</summary>
    internal static bool[] DiffMaskAtLeast(byte[] a, byte[] b, int minimum)
    {
        Assert.Equal(a.Length, b.Length);
        var result = new bool[a.Length / 4];
        for (var pixel = 0; pixel < result.Length; pixel++)
        {
            result[pixel] = MaxChannelDelta(a, b, pixel * 4) >= minimum;
        }

        return result;
    }

    internal static long CountOf(bool[] mask) => mask.LongCount(value => value);

    internal static long CountAnd(bool[] a, bool[] b)
    {
        long count = 0;
        for (var pixel = 0; pixel < a.Length; pixel++)
        {
            if (a[pixel] && b[pixel])
            {
                count++;
            }
        }

        return count;
    }

    private static bool[] Dilate(bool[] mask, int radius)
    {
        var horizontal = new bool[mask.Length];
        var result = new bool[mask.Length];
        for (var pixel = 0; pixel < mask.Length; pixel++)
        {
            if (!mask[pixel])
            {
                continue;
            }

            var row = pixel / FrameSize;
            var column = pixel % FrameSize;
            for (var dx = -radius; dx <= radius; dx++)
            {
                var x = column + dx;
                if (x >= 0 && x < FrameSize)
                {
                    horizontal[(row * FrameSize) + x] = true;
                }
            }
        }

        for (var pixel = 0; pixel < horizontal.Length; pixel++)
        {
            if (!horizontal[pixel])
            {
                continue;
            }

            var row = pixel / FrameSize;
            var column = pixel % FrameSize;
            for (var dy = -radius; dy <= radius; dy++)
            {
                var y = row + dy;
                if (y >= 0 && y < FrameSize)
                {
                    result[(y * FrameSize) + column] = true;
                }
            }
        }

        return result;
    }

    /// <summary>Gate diagnostic: the on frame dimmed, changed pixels coloured by the mask they fall in.</summary>
    private static void WriteGateDiagnostic(string path, byte[] on, bool[] changed, bool[] overlay, bool[] removed)
    {
        using var image = Image.LoadPixelData<Bgra32>(on, FrameSize, FrameSize);
        image.Mutate(context => context.Brightness(0.35f));
        image.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < FrameSize; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (var x = 0; x < FrameSize; x++)
                {
                    var pixel = (y * FrameSize) + x;
                    if (!changed[pixel])
                    {
                        continue;
                    }

                    if (overlay[pixel])
                    {
                        row[x] = new Bgra32(60, 220, 60, 255);
                    }
                    else if (removed[pixel])
                    {
                        row[x] = new Bgra32(40, 160, 255, 255);
                    }
                    else
                    {
                        row[x] = new Bgra32(255, 40, 40, 255);
                    }
                }
            }
        });
        image.SaveAsPng(path);
    }

    private static bool SameCamera(Matrix4x4 expected, Matrix4x4 actual)
    {
        float[] left = [expected.M11, expected.M12, expected.M13, expected.M14, expected.M21, expected.M22, expected.M23, expected.M24, expected.M31, expected.M32, expected.M33, expected.M34, expected.M41, expected.M42, expected.M43, expected.M44];
        float[] right = [actual.M11, actual.M12, actual.M13, actual.M14, actual.M21, actual.M22, actual.M23, actual.M24, actual.M31, actual.M32, actual.M33, actual.M34, actual.M41, actual.M42, actual.M43, actual.M44];
        for (var index = 0; index < left.Length; index++)
        {
            var tolerance = 1e-4f * MathF.Max(1f, MathF.Abs(left[index]));
            if (MathF.Abs(left[index] - right[index]) > tolerance)
            {
                return false;
            }
        }

        return true;
    }

    private static float MaxCameraDelta(Matrix4x4 a, Matrix4x4 b)
    {
        var d = a - b;
        return new[] { d.M11, d.M12, d.M13, d.M14, d.M21, d.M22, d.M23, d.M24, d.M31, d.M32, d.M33, d.M34, d.M41, d.M42, d.M43, d.M44 }
            .Select(MathF.Abs)
            .Max();
    }

    private static long AnyDifference(byte[] a, byte[] b)
    {
        long count = 0;
        for (var offset = 0; offset < a.Length; offset += 4)
        {
            if (MaxChannelDelta(a, b, offset) > 0)
            {
                count++;
            }
        }

        return count;
    }

    private static int MaxChannelDelta(byte[] a, byte[] b, int offset) =>
        Math.Max(Math.Abs(a[offset] - b[offset]), Math.Max(Math.Abs(a[offset + 1] - b[offset + 1]), Math.Abs(a[offset + 2] - b[offset + 2])));

    internal sealed record SplitDelta(
        long AnyOnWater,
        long AnyOffWater,
        int MaxOnWater,
        int MaxOffWater,
        long AtThresholdOnWater,
        long AtThresholdOffWater);

    /// <summary>Splits <see cref="CompareFrames"/> by the projected water mask.</summary>
    private static SplitDelta CompareFramesSplit(byte[] a, byte[] b, bool[] water)
    {
        Assert.Equal(a.Length, b.Length);
        long anyOn = 0;
        long anyOff = 0;
        long atOn = 0;
        long atOff = 0;
        var maxOn = 0;
        var maxOff = 0;
        for (var pixel = 0; pixel < water.Length; pixel++)
        {
            var delta = MaxChannelDelta(a, b, pixel * 4);
            if (water[pixel])
            {
                if (delta > 0)
                {
                    anyOn++;
                }

                if (delta >= ChangedChannelDelta)
                {
                    atOn++;
                }

                maxOn = Math.Max(maxOn, delta);
            }
            else
            {
                if (delta > 0)
                {
                    anyOff++;
                }

                if (delta >= ChangedChannelDelta)
                {
                    atOff++;
                }

                maxOff = Math.Max(maxOff, delta);
            }
        }

        return new SplitDelta(anyOn, anyOff, maxOn, maxOff, atOn, atOff);
    }

    /// <summary>Share of pixels whose BGRA luminance exceeds 8.</summary>
    private static double BrightShare(byte[] pixels)
    {
        long bright = 0;
        for (var offset = 0; offset + 3 < pixels.Length; offset += 4)
        {
            if ((0.2126d * pixels[offset + 2]) + (0.7152d * pixels[offset + 1]) + (0.0722d * pixels[offset]) > 8d)
            {
                bright++;
            }
        }

        return (double)bright / (pixels.Length / 4);
    }
}
