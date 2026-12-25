#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.FileFormats.BigHugeGames;

namespace Panopticon.Content.Importing.RiseOfLegends;

/// <summary>
/// Converts a measured Legends BHA clip into fixed-time C1 animation channels
/// on a target BH3 skeleton. The clip is topology-validated against its own
/// source model by <see cref="RiseOfLegendsTopologyValidator"/> first, then
/// every track is retargeted onto the target skeleton: the root track maps to
/// the target root bone by preorder position (the corpus spells the root
/// "root$$$" on clips and "root $$$" on models, so the root name is not a
/// match key), and every other track maps by case-insensitive exact bone
/// name, never a fuzzy normalization. A name with no target bone throws
/// <see cref="TargetMissingReason"/>; a name matching several target bones,
/// or several source tracks reaching one target bone, throws
/// <see cref="TargetAmbiguousReason"/>. Every mapping and every track is
/// prepared before any channel is constructed, so a failure never returns
/// partial channels.
/// </summary>
/// <remarks>
/// <para>
/// Key times follow the measured Legends reading, which differs from the RoN
/// converter (<see cref="Ron.RonAnimationConverter"/>): a stored duration is
/// the interval to the next key, so key k sits at the cumulative sum of
/// durations 0 through k-1 with key 0 at t=0, while the clip duration stays
/// the root track's sum of all durations. The installed corpus decides the
/// reading: 90507 of 90542 tracks end in a key of duration exactly 0 (a
/// terminal key has no following interval), static two-key tracks are stored
/// as clipLength then 0, and jaguarknight_walk's last key equals its first,
/// all impossible when a key owns its own lead-in.
/// </para>
/// <para>
/// Each stored key is an offset on the bind pose composed by the runtime as
/// <c>AnimatedOffset.Matrix * bind</c>, never a resample of an assumed fps;
/// rotations are normalized in double precision and conjugated, the same
/// inverse-bind convention the model importer applies to binds. Translation
/// stays raw, because the target root bind carries unitScale times
/// <see cref="RiseOfLegendsModelImporter.LegendsToEngineScale"/> exactly once
/// and composition scales the root offset through it; scaling here would
/// apply the calibration twice. The trailing key field is a uniform scale:
/// validated finite positive and emitted as a Scale channel beside the
/// quaternion and the three translation channels. Raw chunk-130 flag bytes
/// never drop values or change interpolation. unitScale is validated but
/// never applied to key data. Times that cannot be represented as a
/// <see cref="TimeSpan"/> throw a classified exception before any channel
/// exists.
/// </para>
/// </remarks>
internal static class RiseOfLegendsAnimationConverter
{
    public const string TrackEmptyReason = "track_empty";
    public const string KeyTimeInvalidReason = "key_time_invalid";
    public const string KeyRotationInvalidReason = "key_rotation_invalid";
    public const string KeyTranslationInvalidReason = "key_translation_invalid";
    public const string KeyScaleInvalidReason = "key_scale_invalid";
    public const string TimeUnrepresentableReason = "time_unrepresentable";
    public const string TargetMissingReason = "target_missing";
    public const string TargetAmbiguousReason = "target_ambiguous";
    public const string UnitScaleInvalidReason = RiseOfLegendsModelImporter.UnitScaleInvalidReason;

    private const double TicksExclusiveLimit = 9223372036854775808.0;

    /// <summary>
    /// Converts <paramref name="animation"/> from its <paramref name="sourceModel"/> skeleton onto
    /// <paramref name="targetModel"/>. Topology, retarget mapping, and every track are validated in
    /// full before any channel is added, so a failure throws classified and never returns partial
    /// channels.
    /// </summary>
    public static ImportedAnimation Convert(BhaLegendsFile animation, Bh3LegendsFile sourceModel, Bh3LegendsFile targetModel, string name, float unitScale)
    {
        ArgumentNullException.ThrowIfNull(animation);
        ArgumentNullException.ThrowIfNull(sourceModel);
        ArgumentNullException.ThrowIfNull(targetModel);
        ArgumentException.ThrowIfNullOrEmpty(name);

        if (!float.IsFinite(unitScale) || unitScale <= 0f)
        {
            throw new BigHugeGamesMalformedException(
                UnitScaleInvalidReason,
                $"Unit scale {unitScale} for animation '{name}' is not a finite positive number; the clip is not converted.",
                animation.FilePath);
        }

        RiseOfLegendsTopologyValidator.Validate(animation, sourceModel);

        var targets = MapTracks(animation, sourceModel, targetModel, name);

        if (!TryToTicks(animation.Duration, out var duration))
        {
            throw new BigHugeGamesMalformedException(
                TimeUnrepresentableReason,
                $"Animation duration {animation.Duration} seconds is not representable as a TimeSpan; the clip is not converted.",
                animation.FilePath);
        }

        var prepared = new List<PreparedTrack>(animation.Tracks.Count);
        for (var i = 0; i < animation.Tracks.Count; i++)
        {
            prepared.Add(PrepareTrack(animation.Tracks[i], targets[i], animation.FilePath));
        }

        var channels = new List<ImportedAnimationChannel>(prepared.Count * 5);
        foreach (var track in prepared)
        {
            AddTrackChannels(track, channels);
        }

        return new ImportedAnimation(name, duration, channels);
    }

    /// <summary>
    /// Resolves every source track onto a target bone index. The same file object as source and
    /// target maps each track to its own preorder index, so duplicate bone names stay
    /// direct-indexed; two distinct files retarget by case-insensitive exact bone name, with the
    /// root claimed by position ahead of any name match.
    /// </summary>
    private static int[] MapTracks(BhaLegendsFile animation, Bh3LegendsFile sourceModel, Bh3LegendsFile targetModel, string name)
    {
        int trackCount = animation.Tracks.Count;
        var targets = new int[trackCount];

        if (ReferenceEquals(sourceModel, targetModel))
        {
            for (var i = 0; i < trackCount; i++)
            {
                targets[i] = i;
            }

            return targets;
        }

        int targetBoneCount = targetModel.Bones.Count;
        if (targetBoneCount == 0)
        {
            throw new BigHugeGamesMalformedException(
                TargetMissingReason,
                $"The target skeleton of animation '{name}' carries no bones; the clip is not converted.",
                animation.FilePath);
        }

        for (var i = 0; i < trackCount; i++)
        {
            if (i == 0)
            {
                // The root maps by preorder position: clip and model spell the
                // root differently ("root$$$" versus "root $$$"), so its name
                // is not a match key.
                targets[0] = 0;
                continue;
            }

            string boneName = sourceModel.Bones[i].Name;
            var matches = new List<int>();
            for (var b = 0; b < targetBoneCount; b++)
            {
                if (string.Equals(targetModel.Bones[b].Name, boneName, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(b);
                }
            }

            if (matches.Count == 0)
            {
                throw new BigHugeGamesMalformedException(
                    TargetMissingReason,
                    $"BHA track {i} bone '{boneName}' of animation '{name}' has no case-insensitive exact name match on the target skeleton ({targetBoneCount} bones); the clip is not converted.",
                    animation.FilePath);
            }

            if (matches.Count > 1)
            {
                throw new BigHugeGamesMalformedException(
                    TargetAmbiguousReason,
                    $"BHA track {i} bone '{boneName}' of animation '{name}' matches {matches.Count} target bones ({DescribeIndices(matches)}); the clip is not converted.",
                    animation.FilePath);
            }

            targets[i] = matches[0];
        }

        // Two source tracks reaching one target bone would overwrite each
        // other's channels, so the retarget is refused instead.
        var owners = new int[targetBoneCount];
        Array.Fill(owners, -1);
        for (var i = 0; i < trackCount; i++)
        {
            int target = targets[i];
            if (owners[target] >= 0)
            {
                throw new BigHugeGamesMalformedException(
                    TargetAmbiguousReason,
                    $"BHA tracks {owners[target]} and {i} of animation '{name}' both map to target bone {target} '{targetModel.Bones[target].Name}'; the clip is not converted.",
                    animation.FilePath);
            }

            owners[target] = i;
        }

        return targets;
    }

    private static PreparedTrack PrepareTrack(BhaLegendsTrack track, int targetBoneIndex, string? filePath)
    {
        var keys = track.Keys;
        if (keys.Count == 0)
        {
            throw new BigHugeGamesMalformedException(
                TrackEmptyReason,
                $"BHA track {track.Index} carries no keys; a track with no keys cannot bind to its bone, so the clip is not converted.",
                filePath);
        }

        var times = new TimeSpan[keys.Count];
        var rotations = new Quaternion[keys.Count];
        var translations = new Vector3[keys.Count];
        var scales = new float[keys.Count];

        double cumulativeSeconds = 0.0;
        for (var k = 0; k < keys.Count; k++)
        {
            var key = keys[k];

            // Second line of defence: BhaLegendsFile.Read already rejects
            // non-finite and negative durations, so a hand-built track is the
            // only path that reaches this check.
            if (!float.IsFinite(key.Duration) || key.Duration < 0f)
            {
                throw new BigHugeGamesMalformedException(
                    KeyTimeInvalidReason,
                    $"BHA track {track.Index} key {k} duration {key.Duration} is not a finite non-negative duration.",
                    filePath);
            }

            // Each stored duration is the interval to the next key, so key k
            // reads the accumulated time of durations 0 through k-1 before its
            // own duration joins the sum.
            if (!TryToTicks(cumulativeSeconds, out var time))
            {
                throw new BigHugeGamesMalformedException(
                    TimeUnrepresentableReason,
                    $"BHA track {track.Index} key {k} time {cumulativeSeconds} seconds is not representable as a TimeSpan; the clip is not converted.",
                    filePath);
            }

            cumulativeSeconds += key.Duration;

            // Second line of defence for the accumulated total, including the
            // final key's duration: on the reader path the clip-duration check
            // and the reader's timeline check refuse such a total earlier.
            if (!TryToTicks(cumulativeSeconds, out _))
            {
                throw new BigHugeGamesMalformedException(
                    TimeUnrepresentableReason,
                    $"BHA track {track.Index} accumulated time {cumulativeSeconds} seconds is not representable as a TimeSpan; the clip is not converted.",
                    filePath);
            }

            rotations[k] = NormalizeStoredRotation(key.Rotation, track.Index, k, filePath);

            var translation = key.Translation;
            if (!float.IsFinite(translation.X) || !float.IsFinite(translation.Y) || !float.IsFinite(translation.Z))
            {
                throw new BigHugeGamesMalformedException(
                    KeyTranslationInvalidReason,
                    $"BHA track {track.Index} key {k} translation is non-finite.",
                    filePath);
            }

            if (!float.IsFinite(key.Scale) || key.Scale <= 0f)
            {
                throw new BigHugeGamesMalformedException(
                    KeyScaleInvalidReason,
                    $"BHA track {track.Index} key {k} scale {key.Scale} is not a finite positive number.",
                    filePath);
            }

            times[k] = time;
            translations[k] = translation;
            scales[k] = key.Scale;
        }

        return new PreparedTrack(targetBoneIndex, times, rotations, translations, scales);
    }

    /// <summary>
    /// Normalizes a stored rotation in double precision and conjugates it, the same inverse-bind
    /// convention the model importer applies to bind rotations. Non-finite components and squared
    /// lengths below <see cref="RiseOfLegendsModelImporter.MinimumQuaternionLengthSquared"/>
    /// (the importer's existing degeneracy convention) throw
    /// <see cref="KeyRotationInvalidReason"/>. Any other finite magnitude is accepted: the squares
    /// and the norm are computed in double, where finite float components cannot overflow, and the
    /// normalized components are bounded by 1.
    /// </summary>
    private static Quaternion NormalizeStoredRotation(Quaternion stored, int trackIndex, int keyIndex, string? filePath)
    {
        if (!float.IsFinite(stored.X) || !float.IsFinite(stored.Y) || !float.IsFinite(stored.Z) || !float.IsFinite(stored.W))
        {
            throw new BigHugeGamesMalformedException(
                KeyRotationInvalidReason,
                $"BHA track {trackIndex} key {keyIndex} rotation has a non-finite component.",
                filePath);
        }

        double x = stored.X, y = stored.Y, z = stored.Z, w = stored.W;
        double lengthSquared = (x * x) + (y * y) + (z * z) + (w * w);
        if (!(lengthSquared >= RiseOfLegendsModelImporter.MinimumQuaternionLengthSquared))
        {
            throw new BigHugeGamesMalformedException(
                KeyRotationInvalidReason,
                $"BHA track {trackIndex} key {keyIndex} rotation is degenerate (squared length {lengthSquared}).",
                filePath);
        }

        double norm = Math.Sqrt(lengthSquared);
        var normalized = new Quaternion(
            (float)(x / norm), (float)(y / norm), (float)(z / norm), (float)(w / norm));
        return Quaternion.Conjugate(normalized);
    }

    private static void AddTrackChannels(PreparedTrack track, List<ImportedAnimationChannel> channels)
    {
        var count = track.Times.Length;

        var rotationKeys = new ImportedKeyframe[count];
        var txKeys = new ImportedKeyframe[count];
        var tyKeys = new ImportedKeyframe[count];
        var tzKeys = new ImportedKeyframe[count];
        var scaleKeys = new ImportedKeyframe[count];
        for (var k = 0; k < count; k++)
        {
            var time = track.Times[k];
            rotationKeys[k] = ImportedKeyframe.FromQuaternion(time, track.Rotations[k]);
            txKeys[k] = ImportedKeyframe.FromFloat(time, track.Translations[k].X);
            tyKeys[k] = ImportedKeyframe.FromFloat(time, track.Translations[k].Y);
            tzKeys[k] = ImportedKeyframe.FromFloat(time, track.Translations[k].Z);
            scaleKeys[k] = ImportedKeyframe.FromFloat(time, track.Scales[k]);
        }

        channels.Add(new ImportedAnimationChannel(track.TargetBoneIndex, ImportedAnimationChannelType.Quaternion, rotationKeys));
        channels.Add(new ImportedAnimationChannel(track.TargetBoneIndex, ImportedAnimationChannelType.TranslationX, txKeys));
        channels.Add(new ImportedAnimationChannel(track.TargetBoneIndex, ImportedAnimationChannelType.TranslationY, tyKeys));
        channels.Add(new ImportedAnimationChannel(track.TargetBoneIndex, ImportedAnimationChannelType.TranslationZ, tzKeys));
        channels.Add(new ImportedAnimationChannel(track.TargetBoneIndex, ImportedAnimationChannelType.Scale, scaleKeys));
    }

    private static string DescribeIndices(List<int> indices)
        => string.Join(", ", indices);

    /// <summary>
    /// Seconds to a <see cref="TimeSpan"/> at tick resolution, failing instead of overflowing. Returns
    /// false for non-finite, negative, or beyond-<see cref="TimeSpan.MaxValue"/> values.
    /// <see cref="TimeSpan.FromSeconds(double)"/> is avoided because it rounds to whole milliseconds,
    /// which would quantize the measured 1/30 s key durations.
    /// </summary>
    private static bool TryToTicks(double seconds, out TimeSpan time)
    {
        time = TimeSpan.Zero;
        if (!double.IsFinite(seconds) || seconds < 0.0)
        {
            return false;
        }

        double ticks = Math.Round(seconds * TimeSpan.TicksPerSecond);

        // Exclusive bound 2^63: long.MaxValue is not exactly representable as a double, so the
        // comparison uses the power of two and every accepted value casts without overflow.
        if (!(ticks < TicksExclusiveLimit))
        {
            return false;
        }

        time = TimeSpan.FromTicks((long)ticks);
        return true;
    }

    private sealed record PreparedTrack(int TargetBoneIndex, TimeSpan[] Times, Quaternion[] Rotations, Vector3[] Translations, float[] Scales);
}
