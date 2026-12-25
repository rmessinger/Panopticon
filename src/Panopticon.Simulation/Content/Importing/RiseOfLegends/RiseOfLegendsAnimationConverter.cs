#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.Mathematics;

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
/// <para>
/// A track whose source parent bone and target parent bone names differ
/// (case-insensitive, ignoring spaces, so the root spelling difference stays
/// "same") is a re-parented attachment node such as the Assassin target's
/// "grip0 $$$" under "Bip01 R Hand": applying the root-space stored offset to
/// the hand child would put it about 150 source units from the body. Such a
/// track is re-derived instead of copied: at the sorted union of key times of
/// the node's and the target parent's source chains, the desired target local
/// transform is <c>R(qt)^-1 * R(qs) * srcAbs(node, t) * srcAbs(X, t)^-1</c>,
/// with X the source bone named like the target parent, qs/qt the stored bind
/// quaternions of the node on source/target, and srcAbs the source skeleton
/// posed by the clip the way the runtime composes and samples it (local =
/// AnimatedOffset * bind, offset rotation = conjugated stored key through the
/// <see cref="RiseOfLegendsCoordinates"/> boundary, non-step
/// channels interpolated between keys and last keys held, no calibration
/// scale). This is the physical hand-relative musket pose times
/// the two attach factors K (see <see cref="RiseOfLegendsAttachNodeResolver"/>),
/// so the offset keys are emitted to satisfy AnimatedOffset * targetBind =
/// desired local. Same-parent tracks are never touched, the source==target
/// conversion is exempt, and a missing X is a classified failure with no
/// fallback.
/// </para>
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
/// rotations are normalized in double precision, conjugated, and reflected
/// once through the <see cref="RiseOfLegendsCoordinates"/> Y-reflection
/// boundary at this entry, and key translations cross the same boundary, so
/// every prepared channel and the whole retarget math run in engine space.
/// Neither carries a calibration scale, because the target root bind carries
/// unitScale times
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
    public const string SourceParentMissingReason = "source_parent_missing";
    public const string SourceParentAmbiguousReason = "source_parent_ambiguous";
    public const string RetargetOffsetInvalidReason = "retarget_offset_invalid";
    public const string BindRotationInvalidReason = RiseOfLegendsModelImporter.BoneRotationInvalidReason;
    public const string SkinInfluenceLimitReason = RiseOfLegendsModelImporter.SkinInfluenceLimitReason;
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

        // A static-only target can never play the result, so the conversion refuses before any
        // clip work; the source model is exempt, because only its bones are read.
        var maximumTargetInfluences = RiseOfLegendsSkinInfluences.MaximumDistinctBones(targetModel);
        if (maximumTargetInfluences > RiseOfLegendsSkinInfluences.MaximumBoneInfluences)
        {
            throw new BigHugeGamesUnsupportedException(
                SkinInfluenceLimitReason,
                $"The target skeleton '{targetModel.FilePath}' of animation '{name}' imports static only ({maximumTargetInfluences} distinct bones on one render vertex exceed the {RiseOfLegendsSkinInfluences.MaximumBoneInfluences}-bone blend limit); the clip is not converted ({SkinInfluenceLimitReason}).");
        }

        RiseOfLegendsTopologyValidator.Validate(animation, sourceModel);

        var targets = MapTracks(animation, sourceModel, targetModel, name);
        var retargets = PlanReparentedTracks(animation, sourceModel, targetModel, targets, name);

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

        // Every re-derivation poses the raw prepared source keys, so the replacements land only
        // after all of them are computed.
        var replaced = retargets
            .Select(retarget => (retarget.SourceTrackIndex, PrepareReparentedTrack(retarget, prepared, sourceModel, targetModel, unitScale, name)))
            .ToArray();
        foreach (var (sourceTrackIndex, track) in replaced)
        {
            prepared[sourceTrackIndex] = track;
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

    /// <summary>
    /// Plans the re-parented track re-derivations: every track whose source
    /// parent bone name differs from its target parent bone name, compared
    /// case-insensitively ignoring spaces so the corpus root spelling
    /// difference ("root$$$" versus "root $$$") stays the same parent. The
    /// same file object as source and target is exempt, and the root track
    /// keeps its preorder mapping. Computed before any channel exists so a
    /// bad plan fails the conversion without partial output.
    /// </summary>
    private static List<ReparentedRetarget> PlanReparentedTracks(
        BhaLegendsFile animation,
        Bh3LegendsFile sourceModel,
        Bh3LegendsFile targetModel,
        int[] targets,
        string name)
    {
        var plans = new List<ReparentedRetarget>();
        if (ReferenceEquals(sourceModel, targetModel))
        {
            // The same file object as source and target is never affected: every
            // track keeps its own preorder parent.
            return plans;
        }

        for (var i = 0; i < animation.Tracks.Count; i++)
        {
            var sourceParent = sourceModel.Bones[i].ParentIndex;
            var targetParent = targetModel.Bones[targets[i]].ParentIndex;
            if (SameParentName(sourceModel, sourceParent, targetModel, targetParent))
            {
                continue;
            }

            // A target parent below the root always has a name; a source
            // bone that suddenly parents to the world has no X to derive from.
            var targetParentName = targetParent >= 0
                ? targetModel.Bones[targetParent].Name
                : throw new BigHugeGamesMalformedException(
                    SourceParentMissingReason,
                    $"BHA track {i} bone '{sourceModel.Bones[i].Name}' of animation '{name}' re-parents onto the target root, which names no parent bone to derive from; the clip is not converted.",
                    animation.FilePath);
            var x = FindSourceBone(sourceModel, targetParentName, animation, name);
            plans.Add(new ReparentedRetarget(i, targets[i], x, targetParentName));
        }

        return plans;
    }

    /// <summary>
    /// Re-derives one re-parented track: at the sorted union of key times of
    /// the node's and X's source chains, the desired target local transform
    /// <c>R(qt)^-1 * R(qs) * srcAbs(node, t) * srcAbs(X, t)^-1</c> becomes the
    /// offset keys so that <c>AnimatedOffset * targetBind</c> composes to it.
    /// A union time is a key of at least one chain track, not of all of them,
    /// so the source pose samples every track the way the runtime samples its
    /// non-step channels (see <see cref="SamplePreparedTrack"/>).
    /// Translations stay in source units exactly once (reflected through the
    /// <see cref="RiseOfLegendsCoordinates"/> boundary like every key); the
    /// unit factor arrives through the target root bind like every other
    /// track.
    /// </summary>
    private static PreparedTrack PrepareReparentedTrack(
        ReparentedRetarget plan,
        List<PreparedTrack> prepared,
        Bh3LegendsFile sourceModel,
        Bh3LegendsFile targetModel,
        float unitScale,
        string name)
    {
        var node = plan.SourceTrackIndex;
        var x = plan.SourceParentBoneIndex;

        ValidateStoredRotation(sourceModel.Bones[node].LocalRotation, $"source node '{sourceModel.Bones[node].Name}'", name);
        ValidateStoredRotation(targetModel.Bones[plan.TargetBoneIndex].LocalRotation, $"target node '{targetModel.Bones[plan.TargetBoneIndex].Name}'", name);

        var chainTracks = CollectChain(node, sourceModel);
        chainTracks.UnionWith(CollectChain(x, sourceModel));
        foreach (var trackIndex in chainTracks)
        {
            ValidateStoredRotation(sourceModel.Bones[trackIndex].LocalRotation, $"source chain bone '{sourceModel.Bones[trackIndex].Name}'", name);
        }

        var times = SampleTimes(chainTracks, prepared);

        // The attach factors: K on the source side is the stored node rotation
        // through the RiseOfLegendsCoordinates boundary, and R(qt)^-1 on the
        // target side likewise conjugated, both as rotation matrices.
        var kSource = Matrix4x4.CreateFromQuaternion(RiseOfLegendsCoordinates.TransformRotation(NormalizeStored(sourceModel.Bones[node].LocalRotation)));
        var kTargetInverse = Matrix4x4.CreateFromQuaternion(Quaternion.Conjugate(RiseOfLegendsCoordinates.TransformRotation(NormalizeStored(targetModel.Bones[plan.TargetBoneIndex].LocalRotation))));
        var targetBind = TargetBindMatrix(targetModel.Bones[plan.TargetBoneIndex], unitScale);
        var targetBindInverse = Matrix4x4Utility.Invert(targetBind);

        var rotations = new Quaternion[times.Length];
        var translations = new Vector3[times.Length];
        var scales = new float[times.Length];
        for (var k = 0; k < times.Length; k++)
        {
            var world = PoseSourceChains(chainTracks, prepared, sourceModel, times[k]);
            var relative = world[node] * Matrix4x4Utility.Invert(world[x]);
            var desired = kTargetInverse * kSource * relative;
            var offset = desired * targetBindInverse;
            if (!Matrix4x4.Decompose(offset, out var scale, out var rotation, out var translation))
            {
                throw new BigHugeGamesMalformedException(
                    RetargetOffsetInvalidReason,
                    $"BHA track {node} of animation '{name}' decomposes no offset key at {times[k].Ticks} ticks for target bone {plan.TargetBoneIndex} '{targetModel.Bones[plan.TargetBoneIndex].Name}'; the re-parented track is not converted.");
            }

            rotations[k] = rotation;
            translations[k] = translation;
            scales[k] = scale.Z;
        }

        return new PreparedTrack(plan.TargetBoneIndex, times, rotations, translations, scales);
    }

    /// <summary>
    /// Poses the source skeleton for the named chain bones at one sample time,
    /// composing exactly what the runtime composes and samples, entirely in
    /// engine space: local =
    /// AnimatedOffset * bind with the offset rotation conjugated and
    /// Y-reflected (as stored in the prepared channels), converted binds, raw
    /// translations, and the
    /// key scale, each sampled by <see cref="SamplePreparedTrack"/>, with no
    /// calibration scale anywhere.
    /// </summary>
    private static Dictionary<int, Matrix4x4> PoseSourceChains(
        HashSet<int> chainTracks,
        List<PreparedTrack> prepared,
        Bh3LegendsFile sourceModel,
        TimeSpan time)
    {
        var world = new Dictionary<int, Matrix4x4>(chainTracks.Count);
        for (var i = 0; i < sourceModel.Bones.Count; i++)
        {
            if (!chainTracks.Contains(i))
            {
                continue;
            }

            var (rotation, translation, scale) = SamplePreparedTrack(prepared[i], time);
            var local =
                Matrix4x4.CreateScale(scale)
                * Matrix4x4.CreateFromQuaternion(rotation)
                * Matrix4x4.CreateTranslation(translation);
            var bind = SourceBindMatrix(sourceModel.Bones[i]);
            var absolute = i == 0 || sourceModel.Bones[i].ParentIndex < 0 ? local * bind : local * bind * world[sourceModel.Bones[i].ParentIndex];
            world.Add(i, absolute);
        }

        return world;
    }

    /// <summary>
    /// Source bind matrix as <see cref="RiseOfLegendsModelImporter"/> builds
    /// it, without any calibration scale: the stored bind rotation and
    /// translation cross the <see cref="RiseOfLegendsCoordinates"/> boundary.
    /// </summary>
    private static Matrix4x4 SourceBindMatrix(Bh3LegendsBone bone)
    {
        return Matrix4x4.CreateScale(bone.Scale)
            * Matrix4x4.CreateFromQuaternion(RiseOfLegendsCoordinates.TransformRotation(Quaternion.Inverse(bone.LocalRotation)))
            * Matrix4x4.CreateTranslation(RiseOfLegendsCoordinates.TransformPosition(bone.LocalTranslation));
    }

    /// <summary>
    /// Target bind matrix as <see cref="RiseOfLegendsModelImporter"/> builds
    /// bones: the unitScale times calibration factor rides the root bone's
    /// scale and translation only.
    /// </summary>
    private static Matrix4x4 TargetBindMatrix(Bh3LegendsBone bone, float unitScale)
    {
        var factor = bone.ParentIndex < 0 ? unitScale * RiseOfLegendsModelImporter.LegendsToEngineScale : 1f;
        return Matrix4x4.CreateScale(bone.Scale * factor)
            * Matrix4x4.CreateFromQuaternion(RiseOfLegendsCoordinates.TransformRotation(Quaternion.Inverse(bone.LocalRotation)))
            * Matrix4x4.CreateTranslation(RiseOfLegendsCoordinates.TransformPosition(bone.LocalTranslation) * factor);
    }

    /// <summary>Preorder chain from the bone to its root, bone first, root last.</summary>
    private static HashSet<int> CollectChain(int boneIndex, Bh3LegendsFile model)
    {
        var chain = new HashSet<int>();
        var current = boneIndex;
        while (current >= 0)
        {
            chain.Add(current);
            current = model.Bones[current].ParentIndex;
        }

        return chain;
    }

    /// <summary>
    /// Sorted distinct union of the prepared key times over the chain tracks:
    /// each union time is a key time of at least one chain track, while the
    /// other chain tracks sample between their keys.
    /// </summary>
    private static TimeSpan[] SampleTimes(HashSet<int> chainTracks, List<PreparedTrack> prepared)
    {
        var union = new SortedSet<TimeSpan>();
        foreach (var trackIndex in chainTracks)
        {
            foreach (var time in prepared[trackIndex].Times)
            {
                union.Add(time);
            }
        }

        return union.ToArray();
    }

    /// <summary>
    /// Samples one prepared track the way the runtime samples its channels
    /// (<c>AnimationInstance.Evaluate</c>): the channels are non-step (the
    /// converter always emits <c>ImportedAnimationInterpolation.Linear</c>),
    /// so a time between keys interpolates with a float-millisecond amount,
    /// Quaternion.Slerp for rotations and x + amount * (y - x) for
    /// translations and scale (the runtime's <c>MathUtility.Lerp</c>), and a
    /// time past the track's own end holds the last key. A time before the
    /// first key cannot arise (every key 0 sits at t=0) and holds it anyway,
    /// and exact key times sample to amount 0, the key itself.
    /// </summary>
    private static (Quaternion Rotation, Vector3 Translation, float Scale) SamplePreparedTrack(PreparedTrack track, TimeSpan time)
    {
        var last = track.Times.Length - 1;
        if (time <= track.Times[0])
        {
            return (track.Rotations[0], track.Translations[0], track.Scales[0]);
        }

        if (time >= track.Times[last])
        {
            return (track.Rotations[last], track.Translations[last], track.Scales[last]);
        }

        var previous = 0;
        while (track.Times[previous + 1] <= time)
        {
            previous++;
        }

        var next = previous + 1;
        var progress = (float)(time - track.Times[previous]).TotalMilliseconds;
        var duration = (float)(track.Times[next] - track.Times[previous]).TotalMilliseconds;
        var amount = duration != 0 ? progress / duration : 0f;
        return (
            Quaternion.Slerp(track.Rotations[previous], track.Rotations[next], amount),
            Vector3.Lerp(track.Translations[previous], track.Translations[next], amount),
            track.Scales[previous] + (amount * (track.Scales[next] - track.Scales[previous])));
    }

    /// <summary>
    /// Parent-name equality, case-insensitive and ignoring spaces so the
    /// corpus root spelling difference ("root$$$" versus "root $$$") stays the
    /// same parent. Both parents below the world must match by name; two
    /// world-rooted parents are the same.
    /// </summary>
    private static bool SameParentName(Bh3LegendsFile sourceModel, int sourceParent, Bh3LegendsFile targetModel, int targetParent)
    {
        if (sourceParent < 0 || targetParent < 0)
        {
            return sourceParent == targetParent;
        }

        return SameName(sourceModel.Bones[sourceParent].Name, targetModel.Bones[targetParent].Name);
    }

    private static bool SameName(string left, string right)
    {
        return string.Equals(
            left.Replace(" ", string.Empty),
            right.Replace(" ", string.Empty),
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Finds the source bone named like the target parent under the same
    /// space-ignoring case-insensitive comparison; zero or several matches are
    /// classified failures, never a silent pick.
    /// </summary>
    private static int FindSourceBone(Bh3LegendsFile sourceModel, string targetParentName, BhaLegendsFile animation, string name)
    {
        var matches = new List<int>();
        for (var i = 0; i < sourceModel.Bones.Count; i++)
        {
            if (SameName(sourceModel.Bones[i].Name, targetParentName))
            {
                matches.Add(i);
            }
        }

        if (matches.Count == 0)
        {
            throw new BigHugeGamesMalformedException(
                SourceParentMissingReason,
                $"The target parent '{targetParentName}' of animation '{name}' names no source bone, so its re-parented tracks have no source-relative pose to derive from; the clip is not converted.",
                animation.FilePath);
        }

        if (matches.Count > 1)
        {
            throw new BigHugeGamesMalformedException(
                SourceParentAmbiguousReason,
                $"The target parent '{targetParentName}' of animation '{name}' matches {matches.Count} source bones ({DescribeIndices(matches)}); the clip is not converted.",
                animation.FilePath);
        }

        return matches[0];
    }

    private static void ValidateStoredRotation(Quaternion stored, string description, string name)
    {
        if (!float.IsFinite(stored.X) || !float.IsFinite(stored.Y) || !float.IsFinite(stored.Z) || !float.IsFinite(stored.W)
            || stored.LengthSquared() < RiseOfLegendsModelImporter.MinimumQuaternionLengthSquared)
        {
            throw new BigHugeGamesMalformedException(
                BindRotationInvalidReason,
                $"The {description} bind rotation of animation '{name}' is degenerate or non-finite, so its re-parented pose cannot be composed ({BindRotationInvalidReason}).");
        }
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
            translations[k] = RiseOfLegendsCoordinates.TransformPosition(translation);
            scales[k] = key.Scale;
        }

        return new PreparedTrack(targetBoneIndex, times, rotations, translations, scales);
    }

    /// <summary>Stored quaternion normalized in double precision, the converter's convention without conjugation.</summary>
    private static Quaternion NormalizeStored(Quaternion stored)
    {
        double x = stored.X, y = stored.Y, z = stored.Z, w = stored.W;
        var norm = Math.Sqrt((x * x) + (y * y) + (z * z) + (w * w));
        return new Quaternion((float)(x / norm), (float)(y / norm), (float)(z / norm), (float)(w / norm));
    }

    /// <summary>
    /// Normalizes a stored rotation in double precision and conjugates it, the same inverse-bind
    /// convention the model importer applies to bind rotations, then crosses the
    /// <see cref="RiseOfLegendsCoordinates"/> Y-reflection boundary once at this entry (the
    /// reflection conjugation commutes with the quaternion conjugate). Non-finite components and
    /// squared lengths below <see cref="RiseOfLegendsModelImporter.MinimumQuaternionLengthSquared"/>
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
        return RiseOfLegendsCoordinates.TransformRotation(Quaternion.Conjugate(normalized));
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

    /// <summary>
    /// One planned re-parented track: the source track (its preorder index is
    /// the source bone), the mapped target bone, and the source bone X named
    /// like the target parent whose posed transform the node is re-expressed
    /// against.
    /// </summary>
    private sealed record ReparentedRetarget(
        int SourceTrackIndex,
        int TargetBoneIndex,
        int SourceParentBoneIndex,
        string TargetParentName);

    /// <summary>A stored Legends BHA key sequence prepared against one target bone.</summary>
    private sealed record PreparedTrack(int TargetBoneIndex, TimeSpan[] Times, Quaternion[] Rotations, Vector3[] Translations, float[] Scales);
}
