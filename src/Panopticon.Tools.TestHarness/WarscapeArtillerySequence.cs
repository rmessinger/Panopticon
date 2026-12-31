using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Graphics;
using Panopticon.Graphics.Animation;
using Panopticon.Mathematics;
using Veldrid;
using Session = Panopticon.Tools.TestHarness.WarscapeAnimatedProof.Session;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// A GIF over one or more clip segments played back to back on one piece. <see cref="WarscapeAnimatedProof.RunTopic"/> plays
/// a single clip, so the FIRE then RETURN_TO_FIRING_POSITION sequence is rendered here with the same camera, near plane,
/// warm-up, and frame naming. Output: <c>c13g-&lt;stamp&gt;-&lt;title&gt;-&lt;slug&gt;.gif</c> with frames under <c>frames/</c>.
/// </summary>
internal static class WarscapeArtillerySequence
{
    private const int MinimumMotionHashes = 3;

    /// <summary>One clip and the times to render it at, in order.</summary>
    internal sealed record Segment(ModelAnimation Animation, float[] Times);

    /// <summary>
    /// Renders every segment's frames in order to one GIF with a camera fitted over <paramref name="fit"/>. Returns the number
    /// of failed checks; refuses to overwrite an existing GIF or frame directory.
    /// </summary>
    internal static int WriteGif(
        Session session,
        WarscapeArtilleryProof.ArtilleryRun run,
        string slug,
        ImportedModel model,
        Model runtime,
        IReadOnlyList<Segment> segments,
        AxisAlignedBoundingBox fit,
        float orbit,
        float elevation)
    {
        var baseName = $"{WarscapeArtilleryProof.FilePrefix}-{run.Stamp}-{run.Title.Slug}-{slug}";
        var gifPath = Path.Combine(run.OutputDirectory, baseName + ".gif");
        var framesDirectory = Path.Combine(run.OutputDirectory, "frames", baseName);
        if (File.Exists(gifPath) || Directory.Exists(framesDirectory))
        {
            run.Reporter.Error($"{baseName}: output already exists; refusing to overwrite.");
            return 1;
        }

        var failures = 0;
        var frames = segments
            .SelectMany(segment => segment.Times.Select(seconds => (Animation: segment.Animation, Seconds: seconds)))
            .ToList();
        if (frames.Count == 0)
        {
            run.Reporter.Error($"{baseName}: no frames.");
            return failures + 1;
        }

        var everything = new List<Vector3>();
        foreach (var frame in frames)
        {
            var subject = WarscapeArtilleryProof.Posed(model, runtime, frame.Animation);
            foreach (Vector3[] part in WarscapeAnimatedProof.SubObjectPoints(session, subject, frame.Seconds))
            {
                everything.AddRange(part);
            }
        }

        StandaloneCaptureCamera camera = WarscapeAnimatedProof.FrameCamera(
            WarscapeUnitProofScenario.Corners(fit).ToList(),
            orbit,
            elevation,
            WarscapeArtilleryProof.FieldOfViewRadians,
            WarscapeArtilleryProof.SingleSize,
            WarscapeArtilleryProof.SingleSize);
        ThreeKingdomsSquadProof.NearPlaneCheck near = ThreeKingdomsSquadProof.ComputeNearPlane(fit, camera, everything, WarscapeArtilleryProof.EngineUnitsPerMetre);
        run.Reporter.Info(ThreeKingdomsSquadProof.DescribeNearPlane(baseName, near));
        if (!near.InFront || !near.StepWithinLimit)
        {
            run.Reporter.Error($"{baseName}: near plane check failed (in front: {near.InFront}; depth step within limit: {near.StepWithinLimit}).");
            failures++;
        }

        StandaloneCaptureOptions options = WarscapeUnitProofScenario.Options(camera, fit, near.Near, groundComparison: true);
        var size = new Size(WarscapeArtilleryProof.SingleSize, WarscapeArtilleryProof.SingleSize);

        var warmPath = Path.Combine(run.OutputDirectory, baseName + "-warmup.png");
        WarscapeAnimatedProof.RenderFrame(
            session,
            [WarscapeArtilleryProof.Posed(model, runtime, frames[0].Animation)],
            frames[0].Seconds,
            warmPath,
            size,
            options);
        File.Delete(warmPath);

        Directory.CreateDirectory(framesDirectory);
        var digests = new List<string>(frames.Count);
        for (var i = 0; i < frames.Count; i++)
        {
            var path = Path.Combine(framesDirectory, $"frame-{i:0000}.png");
            WarscapeAnimatedProof.RenderFrame(
                session,
                [WarscapeArtilleryProof.Posed(model, runtime, frames[i].Animation)],
                frames[i].Seconds,
                path,
                size,
                options);
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
            {
                run.Reporter.Error($"{baseName}: capture '{path}' was not written.");
                return failures + 1;
            }

            var digest = WarscapeAnimatedProof.Sha256(path);
            digests.Add(digest);
            run.Hashes.Add($"{slug}\t{i:0000}\t{digest}");
        }

        if (digests.Distinct(StringComparer.Ordinal).Count() < MinimumMotionHashes)
        {
            run.Reporter.Error($"{baseName}: fewer than {MinimumMotionHashes} distinct frames; no motion.");
            failures++;
        }

        if (!ThreeKingdomsAnimatedProof.RenderGif(framesDirectory, gifPath, run.Reporter, loop: 0))
        {
            return failures + 1;
        }

        run.Hashes.Add($"{slug}\tgif\t{WarscapeAnimatedProof.Sha256(gifPath)}");
        run.Reporter.Info($"Topic {baseName}: {frames.Count} frame(s) in {segments.Count} segment(s) written to '{gifPath}'.");
        return failures;
    }
}
