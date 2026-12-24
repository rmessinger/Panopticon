#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.FileFormats.BigHugeGames;

namespace Panopticon.Content.Importing.Ron;

/// <summary>
/// Converts a validated Rise of Nations BHA clip into direct-index C1 animation channels for the
/// BH3 bone hierarchy it is bound to. Each track maps to the bone with the same preorder index,
/// and only after <see cref="RonTopologyValidator"/> has matched the two child-count sequences, so
/// a topology mismatch throws before any channel exists.
/// </summary>
/// <remarks>
/// Interpreted, not proven (docs/roadmap/deep-dives/c14-rise-of-nations-models.md sections 2.5 and 7).
/// The pinned reference's glTF output for one fixture is consistent with these readings. That output
/// does not establish the game's semantics. No C14c proof capture exists yet; a future capture can
/// support the readings but would not prove them.
/// <list type="bullet">
/// <item>Key offsets: each stored key is read as an offset on the bind pose, composed by the runtime
/// as <c>AnimatedOffset.Matrix * bind</c>.</item>
/// <item>Rotation: normalized in double precision, then inverted with the same convention as the
/// bound bind rotation (<see cref="RonModelImporter.InvertBindQuaternions"/>), so the offset and the
/// bind share one frame. Non-finite and degenerate rotations are rejected.</item>
/// <item>Translation: raw and unscaled. The bound root carries the calibration (XML scale times
/// <see cref="RonModelImporter.RonToEngineScale"/>) on its bind scale, and composition scales the
/// root offset through it once; scaling here would apply the calibration twice.</item>
/// <item>Timing: cumulative end times, so key i sits at the sum of durations 0 through i.</item>
/// </list>
/// Times that cannot be represented as a <see cref="TimeSpan"/> throw a classified exception before any
/// channel is produced. The unit scale is validated but not applied here (the root bind carries it,
/// see the translation remark).
/// </remarks>
internal static class RonAnimationConverter
{
    public const string TrackEmptyReason = "track_empty";
    public const string KeyTimeInvalidReason = "key_time_invalid";
    public const string KeyRotationInvalidReason = "key_rotation_invalid";
    public const string KeyTranslationInvalidReason = "key_translation_invalid";
    public const string TimeUnrepresentableReason = "time_unrepresentable";
    public const string UnitScaleInvalidReason = RonModelImporter.UnitScaleInvalidReason;

    private const double TicksExclusiveLimit = 9223372036854775808.0;

    /// <summary>
    /// Converts <paramref name="animation"/> for <paramref name="model"/>. Topology is validated first,
    /// then every track is prepared in full before any channel is added, so a failure throws
    /// classified and never returns partial channels.
    /// </summary>
    public static ImportedAnimation Convert(BhaFile animation, Bh3File model, string name, float unitScale)
    {
        ArgumentNullException.ThrowIfNull(animation);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentException.ThrowIfNullOrEmpty(name);

        if (!float.IsFinite(unitScale) || unitScale <= 0f)
        {
            throw new BigHugeGamesMalformedException(
                UnitScaleInvalidReason,
                $"Unit scale {unitScale} for animation '{name}' is not a finite positive number; the clip is not converted.",
                animation.FilePath);
        }

        RonTopologyValidator.Validate(animation, model);

        if (!TryToTicks(animation.Duration, out var duration))
        {
            throw new BigHugeGamesMalformedException(
                TimeUnrepresentableReason,
                $"Animation duration {animation.Duration} seconds is not representable as a TimeSpan; the clip is not converted.",
                animation.FilePath);
        }

        var prepared = new List<PreparedTrack>(animation.Tracks.Count);
        foreach (var track in animation.Tracks)
        {
            prepared.Add(PrepareTrack(track, animation.FilePath));
        }

        var channels = new List<ImportedAnimationChannel>(prepared.Count * 4);
        foreach (var track in prepared)
        {
            AddTrackChannels(track, channels);
        }

        return new ImportedAnimation(name, duration, channels);
    }

    private static PreparedTrack PrepareTrack(BhaTrack track, string? filePath)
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

        double cumulativeSeconds = 0.0;
        for (var k = 0; k < keys.Count; k++)
        {
            var key = keys[k];

            if (!float.IsFinite(key.Time) || key.Time < 0f)
            {
                throw new BigHugeGamesMalformedException(
                    KeyTimeInvalidReason,
                    $"BHA track {track.Index} key {k} time {key.Time} is not a finite non-negative duration.",
                    filePath);
            }

            cumulativeSeconds += key.Time;
            if (!TryToTicks(cumulativeSeconds, out var time))
            {
                throw new BigHugeGamesMalformedException(
                    TimeUnrepresentableReason,
                    $"BHA track {track.Index} key {k} cumulative time {cumulativeSeconds} seconds is not representable as a TimeSpan; the clip is not converted.",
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

            times[k] = time;
            translations[k] = translation;
        }

        return new PreparedTrack(track.Index, times, rotations, translations);
    }

    /// <summary>
    /// Normalizes a stored rotation in double precision and applies the bind-convention inversion.
    /// Non-finite components and squared lengths below <see cref="RonModelImporter.MinimumQuaternionLengthSquared"/>
    /// (the importer's existing degeneracy convention) throw <see cref="KeyRotationInvalidReason"/>.
    /// Any other finite magnitude is accepted: the squares and the norm are computed in double, where
    /// finite float components cannot overflow, and the normalized components are bounded by 1.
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
        double lengthSquared = x * x + y * y + z * z + w * w;
        if (!(lengthSquared >= RonModelImporter.MinimumQuaternionLengthSquared))
        {
            throw new BigHugeGamesMalformedException(
                KeyRotationInvalidReason,
                $"BHA track {trackIndex} key {keyIndex} rotation is degenerate (squared length {lengthSquared}).",
                filePath);
        }

        double norm = Math.Sqrt(lengthSquared);
        var normalized = new Quaternion(
            (float)(x / norm), (float)(y / norm), (float)(z / norm), (float)(w / norm));
        return RonModelImporter.InvertBindQuaternions ? Quaternion.Conjugate(normalized) : normalized;
    }

    private static void AddTrackChannels(PreparedTrack track, List<ImportedAnimationChannel> channels)
    {
        var count = track.Times.Length;

        var rotationKeys = new ImportedKeyframe[count];
        var txKeys = new ImportedKeyframe[count];
        var tyKeys = new ImportedKeyframe[count];
        var tzKeys = new ImportedKeyframe[count];
        for (var k = 0; k < count; k++)
        {
            var time = track.Times[k];
            var rotation = track.Rotations[k];
            var translation = track.Translations[k];
            rotationKeys[k] = ImportedKeyframe.FromQuaternion(time, rotation);
            txKeys[k] = ImportedKeyframe.FromFloat(time, translation.X);
            tyKeys[k] = ImportedKeyframe.FromFloat(time, translation.Y);
            tzKeys[k] = ImportedKeyframe.FromFloat(time, translation.Z);
        }

        channels.Add(new ImportedAnimationChannel(track.BoneIndex, ImportedAnimationChannelType.Quaternion, rotationKeys));
        channels.Add(new ImportedAnimationChannel(track.BoneIndex, ImportedAnimationChannelType.TranslationX, txKeys));
        channels.Add(new ImportedAnimationChannel(track.BoneIndex, ImportedAnimationChannelType.TranslationY, tyKeys));
        channels.Add(new ImportedAnimationChannel(track.BoneIndex, ImportedAnimationChannelType.TranslationZ, tzKeys));
    }

    /// <summary>
    /// Seconds to a <see cref="TimeSpan"/> at tick resolution, failing instead of overflowing. Returns
    /// false for non-finite, negative, or beyond-<see cref="TimeSpan.MaxValue"/> values.
    /// <see cref="TimeSpan.FromSeconds(double)"/> is avoided because it rounds to whole milliseconds,
    /// which would quantize 1/30 s key durations.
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

    private sealed record PreparedTrack(int BoneIndex, TimeSpan[] Times, Quaternion[] Rotations, Vector3[] Translations);
}
