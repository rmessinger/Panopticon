using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.W3d;
using Panopticon.FileFormats.Big;
using Panopticon.FileFormats.W3d;
using Panopticon.IO;
using Panopticon.Tests.Data;
using Panopticon.Tests.Data.W3d;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing;

/// <summary>
/// Installed check (OP #571): every BFME-family <c>.w3d</c> with an animation chunk, with or without render
/// objects, converts through <see cref="W3dAnimationImporter"/> to well-formed channels. No clip is excluded.
/// Also records root motion on pivot 0. Interactive: skipped unless the game's install environment variable is set.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class SageW3dAnimationCorpusTests
{
    private const int RootPivot = 0;
    private const int MaxPrintedFailures = 50;
    private const int TopRootMotionClips = 10;
    private const float MovingEpsilon = 1e-4f;
    private const float QuaternionLengthTolerance = 1e-3f;

    // Raw delta-decoded quaternion length errors. The measured maxima are 0.118, 0.054, and 0.018, rounded up.
    private const double AdaptiveRawLengthLimit = 0.125;
    private const double Delta4RawLengthLimit = 0.06;
    private const double Delta8RawLengthLimit = 0.02;

    private const string AdaptiveRoute = "Adaptive delta flavor 1";
    private const string Delta4Route = "Motion Delta4";
    private const string Delta8Route = "Motion Delta8";

    private static readonly string[] AdaptiveDeltaFiles =
    [
        "art/w3d/du/dudain_atka.w3d",
        "art/w3d/du/dudain_atnb.w3d",
        "art/w3d/du/dudain_chra.w3d",
        "art/w3d/du/dudain_idla.w3d",
        "art/w3d/du/dudain_runb.w3d",
    ];

    private static readonly TimeSpan OneTick = TimeSpan.FromTicks(1);

    private readonly ITestOutputHelper _output;

    public SageW3dAnimationCorpusTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [GameFact(SageGame.Bfme)]
    public void BfmeAnimationsAreWellFormed()
    {
        RunCorpus(SageGame.Bfme);
    }

    [GameFact(SageGame.Bfme2)]
    public void Bfme2AnimationsAreWellFormed()
    {
        RunCorpus(SageGame.Bfme2);
    }

    [GameFact(SageGame.Bfme2Rotwk)]
    public void Bfme2RotwkAnimationsAreWellFormed()
    {
        RunCorpus(SageGame.Bfme2Rotwk);
    }

    private void RunCorpus(SageGame game)
    {
        var gameKey = game.ToString();
        var manifest = SageW3dCorpusManifest.Load().GetGame(gameKey);
        var installation = InstalledFilesTestData.GetInstallation(game);
        var root = installation.Path ?? throw new InvalidOperationException($"{gameKey} installation has no path.");

        var parseFailurePaths = manifest.ParseFailures.Select(entry => entry.Path).ToHashSet(StringComparer.Ordinal);
        var state = new CorpusState();

        // Own-root enumeration, as in SageW3dCorpusTests. Animation data is read from the file itself.
        using var ownFiles = new CompositeFileSystem(new DiskFileSystem(root), new BigFileSystem(root));
        foreach (var entry in ownFiles.GetFilesInDirectory("", "*.w3d", SearchOption.AllDirectories))
        {
            state.Files++;
            var path = SageW3dCorpusManifest.NormalizePath(entry.FilePath);
            var file = TryParse(entry, path, parseFailurePaths, gameKey, state);
            if (file is not null)
            {
                ProcessFile(gameKey, path, file, state);
            }
        }

        if (game == SageGame.Bfme2)
        {
            CheckAdaptiveDeltaFiles(gameKey, state);
            CheckMotionDeltaCoverage(gameKey, state);
        }

        PrintSummary(gameKey, state);
        PrintRootMotion(gameKey, state);
        PrintFailures(state);

        Assert.True(state.Failures.Count == 0, $"{gameKey}: {state.Failures.Count} failure(s). See test output.");
    }

    private static W3dFile? TryParse(
        FileSystemEntry entry,
        string path,
        HashSet<string> parseFailurePaths,
        string gameKey,
        CorpusState state)
    {
        try
        {
            var bytes = ReadAllBytes(entry);
            using var parseStream = new MemoryStream(bytes);
            return W3dFile.FromStream(parseStream, entry.FilePath);
        }
        catch (Exception exception)
        {
            // Files the manifest lists as parse failures are skipped. Any other parse failure is a violation.
            if (parseFailurePaths.Contains(path))
            {
                state.ParseSkipped++;
                return null;
            }

            state.Failures.Add($"{gameKey} {path}: unlisted parse failure {exception.GetType().Name}: {FirstLine(exception)}");
            return null;
        }
    }

    private static void ProcessFile(string gameKey, string path, W3dFile file, CorpusState state)
    {
        var hasAnimation = file.GetAnimations().Count + file.GetCompressedAnimations().Count > 0;
        if (!hasAnimation)
        {
            state.NoAnimation++;
            return;
        }

        state.AnimationFiles++;

        ImportedAnimation clip;
        try
        {
            clip = W3dAnimationImporter.Convert(file)
                ?? throw new InvalidOperationException($"'{path}' has an animation chunk but converted to null.");
        }
        catch (Exception exception)
        {
            state.Failures.Add($"{gameKey} {path}: convert {exception.GetType().Name}: {FirstLine(exception)}");
            state.FailingPaths.Add(path);
            return;
        }

        state.Clips++;
        state.CheckedPaths.Add(path);

        var failuresBefore = state.Failures.Count;
        CheckChannels(gameKey, path, clip, state);
        if (state.Failures.Count > failuresBefore)
        {
            state.FailingPaths.Add(path);
        }

        RecordSource(gameKey, file, path, state);
        AnalyzeRootMotion(path, clip, state);
    }

    private static void CheckChannels(string gameKey, string path, ImportedAnimation clip, CorpusState state)
    {
        foreach (var channel in clip.Channels)
        {
            state.Channels++;
            var keyframes = channel.Keyframes;

            if (keyframes.Count == 0)
            {
                state.Failures.Add(Describe(gameKey, path, clip, channel, -1, "no-keyframes", "none"));
                continue;
            }

            for (var i = 0; i < keyframes.Count; i++)
            {
                var keyframe = keyframes[i];

                if (i > 0 && keyframe.Time < keyframes[i - 1].Time)
                {
                    state.Failures.Add(Describe(gameKey, path, clip, channel, i, "time-decreasing", keyframe.Time.ToString()));
                }

                if (keyframe.Time < TimeSpan.Zero)
                {
                    state.Failures.Add(Describe(gameKey, path, clip, channel, i, "time-negative", keyframe.Time.ToString()));
                }
                else if (keyframe.Time > clip.Duration)
                {
                    if (keyframe.Time - clip.Duration <= OneTick)
                    {
                        state.ToleranceUses++;
                    }
                    else
                    {
                        state.Failures.Add(Describe(gameKey, path, clip, channel, i, "time-after-duration", $"{keyframe.Time} > {clip.Duration}"));
                    }
                }

                if (channel.ChannelType == ImportedAnimationChannelType.Quaternion)
                {
                    var quaternion = keyframe.QuaternionValue;
                    var length = quaternion.Length();
                    if (!(Math.Abs(length - 1f) <= QuaternionLengthTolerance))
                    {
                        state.Failures.Add(Describe(
                            gameKey,
                            path,
                            clip,
                            channel,
                            i,
                            "quaternion-length",
                            FormattableString.Invariant($"({quaternion.X}, {quaternion.Y}, {quaternion.Z}, {quaternion.W}) length {length}")));
                    }
                }
                else if (IsTranslation(channel.ChannelType) && !float.IsFinite(keyframe.FloatValue))
                {
                    state.Failures.Add(Describe(gameKey, path, clip, channel, i, "translation-not-finite", keyframe.FloatValue.ToString()));
                }
            }
        }
    }

    // Source-side counts, and the raw length check on delta-decoded quaternions. The raw values are read before
    // the importer renormalises them.
    private static void RecordSource(string gameKey, W3dFile file, string path, CorpusState state)
    {
        var compressed = file.GetCompressedAnimations();
        if (compressed.Count != 1)
        {
            state.UncompressedClips++;
            return;
        }

        var animation = compressed[0];
        Increment(state.Flavors, animation.Header.Flavor);

        if (animation.Header.Flavor == W3dCompressedAnimationFlavor.AdaptiveDelta4 && animation.AdaptiveDeltaChannels.Count > 0)
        {
            state.AdaptiveDeltaPaths.Add(path);
        }

        foreach (var channel in animation.AdaptiveDeltaChannels.Where(channel => channel.ChannelType == W3dAnimationChannelType.Quaternion))
        {
            var decoded = W3dAdaptiveDeltaCodec.Decode(channel.Data, channel.NumTimeCodes, channel.Scale);
            RecordRawLengths(gameKey, state, AdaptiveRoute, AdaptiveRawLengthLimit, path, animation.Header.Name, channel.Pivot, decoded.Select(datum => datum.Quaternion));
        }

        var pivotZeroMotion = animation.MotionChannels.Where(channel => channel.Pivot == RootPivot).ToList();
        if (pivotZeroMotion.Count > 0)
        {
            state.PivotZeroMotionClips++;
        }

        foreach (var channel in pivotZeroMotion)
        {
            Increment(state.PivotZeroMotionByType, channel.ChannelType);
        }

        foreach (var channel in animation.MotionChannels)
        {
            var counts = channel.ChannelType == W3dAnimationChannelType.UnknownBfme
                ? state.SkippedMotionByDelta
                : state.MotionByDelta;
            Increment(counts, channel.DeltaType);
        }

        foreach (var channel in animation.MotionChannels.Where(channel => channel.ChannelType == W3dAnimationChannelType.Quaternion))
        {
            var route = channel.DeltaType switch
            {
                W3dMotionChannelDeltaType.Delta4 => Delta4Route,
                W3dMotionChannelDeltaType.Delta8 => Delta8Route,
                _ => null,
            };
            if (route is null)
            {
                continue;
            }

            var limit = channel.DeltaType == W3dMotionChannelDeltaType.Delta4 ? Delta4RawLengthLimit : Delta8RawLengthLimit;
            var values = channel.Data.GetKeyframesWithValues(channel).Select(keyframe => keyframe.Datum.Quaternion);
            RecordRawLengths(gameKey, state, route, limit, path, animation.Header.Name, channel.Pivot, values);
        }

        var importedDeltaTypes = animation.MotionChannels
            .Where(channel => channel.ChannelType != W3dAnimationChannelType.UnknownBfme)
            .Select(channel => channel.DeltaType)
            .Distinct();
        foreach (var deltaType in importedDeltaTypes)
        {
            Increment(state.MotionClipsByDelta, deltaType);
        }
    }

    private static void RecordRawLengths(
        string gameKey,
        CorpusState state,
        string route,
        double limit,
        string path,
        string clipName,
        ushort pivot,
        IEnumerable<Quaternion> values)
    {
        var index = 0;
        foreach (var quaternion in values)
        {
            var error = Math.Abs(quaternion.Length() - 1.0);
            state.RawKeys[route] = state.RawKeys.GetValueOrDefault(route) + 1;
            if (!state.RawMax.TryGetValue(route, out var max) || error > max)
            {
                state.RawMax[route] = error;
                state.RawMaxAt[route] = $"{path} [{clipName}], pivot {pivot}, key {index}";
            }

            if (error > limit)
            {
                state.Failures.Add(FormattableString.Invariant(
                    $"{gameKey} {path} [{clipName}] pivot {pivot} {route} key {index}: raw-length = length error {error:F4} above {limit}"));
                state.FailingPaths.Add(path);
            }

            index++;
        }
    }

    private static void AnalyzeRootMotion(string path, ImportedAnimation clip, CorpusState state)
    {
        var axes = new Dictionary<ImportedAnimationChannelType, ImportedAnimationChannel>();
        var quaternions = new List<ImportedAnimationChannel>();

        foreach (var channel in clip.Channels.Where(channel => channel.BoneIndex == RootPivot))
        {
            if (IsTranslation(channel.ChannelType))
            {
                if (!axes.TryAdd(channel.ChannelType, channel))
                {
                    state.DuplicateRootAxisChannels++;
                }
            }
            else if (channel.ChannelType == ImportedAnimationChannelType.Quaternion)
            {
                quaternions.Add(channel);
            }
        }

        state.RootQuaternionChannels += quaternions.Count;
        state.RootQuaternionChangingChannels += quaternions.Count(channel => QuaternionRange(channel) > MovingEpsilon);

        if (axes.Count == 0)
        {
            return;
        }

        state.RootTranslationClips++;

        var moves = axes.Values.Any(channel => Range(channel.Keyframes.Select(keyframe => keyframe.FloatValue)) > MovingEpsilon);
        if (!moves)
        {
            return;
        }

        var net = new Vector3(
            AxisDelta(axes, ImportedAnimationChannelType.TranslationX),
            AxisDelta(axes, ImportedAnimationChannelType.TranslationY),
            AxisDelta(axes, ImportedAnimationChannelType.TranslationZ));

        // Positions are linear between keys, so the distance from the first key is maximal at a key time.
        var times = axes.Values
            .SelectMany(channel => channel.Keyframes.Select(keyframe => keyframe.Time))
            .Distinct()
            .OrderBy(time => time)
            .ToList();
        var origin = PositionAt(axes, times[0]);
        var maxDistance = 0f;
        foreach (var time in times)
        {
            maxDistance = Math.Max(maxDistance, Vector3.Distance(PositionAt(axes, time), origin));
        }

        state.MovingClips.Add(new RootMotionClip(path, clip.Name, net, maxDistance));
    }

    private static void CheckAdaptiveDeltaFiles(string gameKey, CorpusState state)
    {
        foreach (var path in AdaptiveDeltaFiles)
        {
            if (!state.CheckedPaths.Contains(path))
            {
                state.Failures.Add($"{gameKey} {path}: adaptive-delta file was not checked (missing or not converted).");
            }
            else if (!state.AdaptiveDeltaPaths.Contains(path))
            {
                state.Failures.Add($"{gameKey} {path}: expected Flavor AdaptiveDelta4 with adaptive-delta channels.");
            }
            else if (state.FailingPaths.Contains(path))
            {
                state.Failures.Add($"{gameKey} {path}: adaptive-delta file failed channel checks.");
            }
        }
    }

    private static void CheckMotionDeltaCoverage(string gameKey, CorpusState state)
    {
        foreach (var deltaType in Enum.GetValues<W3dMotionChannelDeltaType>())
        {
            if (state.MotionByDelta.GetValueOrDefault(deltaType) == 0)
            {
                state.Failures.Add($"{gameKey}: no checked motion channel of delta type {deltaType}.");
            }
        }
    }

    private void PrintSummary(string gameKey, CorpusState state)
    {
        _output.WriteLine(
            $"{gameKey}: files={state.Files} parseSkipped={state.ParseSkipped} noAnimation={state.NoAnimation} " +
            $"animationFiles={state.AnimationFiles} checkedClips={state.Clips} checkedChannels={state.Channels} " +
            $"keyframesWithinTickTolerance={state.ToleranceUses} uncompressedClips={state.UncompressedClips}");
        _output.WriteLine($"{gameKey}: flavors {Format(state.Flavors)}");
        _output.WriteLine(
            $"{gameKey}: motion channels checked by delta type {Format(state.MotionByDelta)}, clips {Format(state.MotionClipsByDelta)}, " +
            $"skipped channel type 15 by delta type {Format(state.SkippedMotionByDelta)}");
        _output.WriteLine($"{gameKey}: source pivot 0 motion channels by channel type {Format(state.PivotZeroMotionByType)} in {state.PivotZeroMotionClips} clips");
        _output.WriteLine($"{gameKey}: adaptive-delta flavor 1 clips {state.AdaptiveDeltaPaths.Count}: {string.Join(", ", state.AdaptiveDeltaPaths)}");

        foreach (var route in new[] { AdaptiveRoute, Delta4Route, Delta8Route })
        {
            var max = state.RawMax.GetValueOrDefault(route);
            var at = state.RawMaxAt.GetValueOrDefault(route, "none");
            _output.WriteLine(FormattableString.Invariant(
                $"{gameKey}: raw delta quaternion {route}: keys={state.RawKeys.GetValueOrDefault(route)} maxLengthError={max:F4} at {at}"));
        }
    }

    private void PrintRootMotion(string gameKey, CorpusState state)
    {
        _output.WriteLine(
            $"{gameKey}: root motion: clipsWithPivot0Translation={state.RootTranslationClips} " +
            $"movingPivot0Translation={state.MovingClips.Count} pivot0QuaternionChannels={state.RootQuaternionChannels} " +
            $"changingPivot0QuaternionChannels={state.RootQuaternionChangingChannels} duplicatePivot0AxisChannels={state.DuplicateRootAxisChannels}");

        foreach (var clip in state.MovingClips)
        {
            _output.WriteLine(
                $"{gameKey}: moving root {clip.Name} ({clip.Path}): net ({clip.Net.X:F4}, {clip.Net.Y:F4}, {clip.Net.Z:F4}) m, " +
                $"length {clip.Net.Length():F4} m, max distance from first key {clip.MaxDistance:F4} m");
        }

        foreach (var clip in state.MovingClips.OrderByDescending(clip => clip.MaxDistance).Take(TopRootMotionClips))
        {
            _output.WriteLine(FormattableString.Invariant(
                $"{gameKey}: top root motion {clip.Name}: max distance {clip.MaxDistance:F4} m, net length {clip.Net.Length():F4} m"));
        }
    }

    private void PrintFailures(CorpusState state)
    {
        foreach (var failure in state.Failures.Take(MaxPrintedFailures))
        {
            _output.WriteLine(failure);
        }

        if (state.Failures.Count > 0)
        {
            _output.WriteLine($"Total failures: {state.Failures.Count} (printed {Math.Min(state.Failures.Count, MaxPrintedFailures)}); failing clips: {state.FailingPaths.Count}.");
        }
    }

    private static string Describe(
        string gameKey,
        string path,
        ImportedAnimation clip,
        ImportedAnimationChannel channel,
        int keyframe,
        string check,
        string value)
    {
        return FormattableString.Invariant(
            $"{gameKey} {path} [{clip.Name}] pivot {channel.BoneIndex} {channel.ChannelType} key {keyframe}: {check} = {value}");
    }

    private static bool IsTranslation(ImportedAnimationChannelType channelType)
    {
        return channelType is ImportedAnimationChannelType.TranslationX
            or ImportedAnimationChannelType.TranslationY
            or ImportedAnimationChannelType.TranslationZ;
    }

    private static float AxisDelta(Dictionary<ImportedAnimationChannelType, ImportedAnimationChannel> axes, ImportedAnimationChannelType axis)
    {
        var channel = axes.GetValueOrDefault(axis);
        return channel is null ? 0f : channel.Keyframes[^1].FloatValue - channel.Keyframes[0].FloatValue;
    }

    private static Vector3 PositionAt(Dictionary<ImportedAnimationChannelType, ImportedAnimationChannel> axes, TimeSpan time)
    {
        return new Vector3(
            SampleAxis(axes.GetValueOrDefault(ImportedAnimationChannelType.TranslationX), time),
            SampleAxis(axes.GetValueOrDefault(ImportedAnimationChannelType.TranslationY), time),
            SampleAxis(axes.GetValueOrDefault(ImportedAnimationChannelType.TranslationZ), time));
    }

    private static float SampleAxis(ImportedAnimationChannel? channel, TimeSpan time)
    {
        if (channel is null)
        {
            return 0f;
        }

        var keyframes = channel.Keyframes;
        if (time <= keyframes[0].Time)
        {
            return keyframes[0].FloatValue;
        }

        for (var i = 1; i < keyframes.Count; i++)
        {
            var next = keyframes[i];
            if (time < next.Time)
            {
                var previous = keyframes[i - 1];
                var span = (next.Time - previous.Time).TotalSeconds;
                var fraction = span > 0 ? (time - previous.Time).TotalSeconds / span : 1.0;
                return previous.FloatValue + (float)fraction * (next.FloatValue - previous.FloatValue);
            }
        }

        return keyframes[^1].FloatValue;
    }

    private static float QuaternionRange(ImportedAnimationChannel channel)
    {
        var values = channel.Keyframes.Select(keyframe => keyframe.QuaternionValue).ToList();
        return Math.Max(
            Math.Max(Range(values.Select(value => value.X)), Range(values.Select(value => value.Y))),
            Math.Max(Range(values.Select(value => value.Z)), Range(values.Select(value => value.W))));
    }

    private static float Range(IEnumerable<float> values)
    {
        var list = values.ToList();
        return list.Max() - list.Min();
    }

    private static void Increment<TKey>(Dictionary<TKey, int> counts, TKey key)
        where TKey : notnull
    {
        counts[key] = counts.GetValueOrDefault(key) + 1;
    }

    private static string Format<TKey>(Dictionary<TKey, int> counts)
        where TKey : notnull
    {
        return counts.Count == 0
            ? "none"
            : string.Join(", ", counts.OrderBy(pair => pair.Key).Select(pair => $"{pair.Key}={pair.Value}"));
    }

    private static string FirstLine(Exception exception)
    {
        return exception.Message.Split('\n')[0].Trim();
    }

    private static byte[] ReadAllBytes(FileSystemEntry entry)
    {
        using var source = entry.Open();
        using var buffer = new MemoryStream();
        source.CopyTo(buffer);
        return buffer.ToArray();
    }

    private sealed record RootMotionClip(string Path, string Name, Vector3 Net, float MaxDistance);

    private sealed class CorpusState
    {
        public int Files;

        public int ParseSkipped;

        public int NoAnimation;

        public int AnimationFiles;

        public int Clips;

        public int Channels;

        public int ToleranceUses;

        public int UncompressedClips;

        public int PivotZeroMotionClips;

        public int RootTranslationClips;

        public int RootQuaternionChannels;

        public int RootQuaternionChangingChannels;

        public int DuplicateRootAxisChannels;

        public Dictionary<W3dCompressedAnimationFlavor, int> Flavors { get; } = new();

        public Dictionary<W3dAnimationChannelType, int> PivotZeroMotionByType { get; } = new();

        public Dictionary<W3dMotionChannelDeltaType, int> MotionByDelta { get; } = new();

        public Dictionary<W3dMotionChannelDeltaType, int> MotionClipsByDelta { get; } = new();

        public Dictionary<W3dMotionChannelDeltaType, int> SkippedMotionByDelta { get; } = new();

        public Dictionary<string, int> RawKeys { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, double> RawMax { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> RawMaxAt { get; } = new(StringComparer.Ordinal);

        public SortedSet<string> AdaptiveDeltaPaths { get; } = new(StringComparer.Ordinal);

        public HashSet<string> CheckedPaths { get; } = new(StringComparer.Ordinal);

        public HashSet<string> FailingPaths { get; } = new(StringComparer.Ordinal);

        public List<RootMotionClip> MovingClips { get; } = [];

        public List<string> Failures { get; } = [];
    }
}
