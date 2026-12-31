#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Imports EMPIRE and NAPOLEON frame-rate-first <c>.anim</c> clips as <see cref="ImportedAnimation"/>. Channels use the
/// SHOGUN 2 offset rule of <see cref="Shogun2AnimationImporter"/>. The bind is the first reference skeleton with the
/// clip's bone table, otherwise the clip's own frame 0. The three trailing floats of each record are reported, not decoded.
/// </summary>
internal sealed class WarscapeAnimationImporter : IAnimationImporter
{
    public const string FormatId = "WARSCAPE_ANIM";

    private const float QuaternionLengthTolerance = 0.01f;

    private readonly ExternalImportDiagnostics? _diagnostics;

    public WarscapeAnimationImporter(ExternalImportDiagnostics? diagnostics)
    {
        _diagnostics = diagnostics;
    }

    public string Id => FormatId;

    public ImportedAnimation? ImportAnimation(string name, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var path = name.Replace('\\', '/').Trim();
        FileSystemEntry? entry = context.FileSystem.GetFile(path);
        if (entry is null)
        {
            return null;
        }

        return ImportClip(path, ReadBytes(entry), context.FileSystem, bind: null);
    }

    /// <summary>
    /// Imports a clip under <paramref name="bind"/> instead of the reference search. The clip's bone table must equal the
    /// bind's, else <see cref="InvalidDataException"/>. Used for clips that play relative to a fixed rest pose, such as an
    /// artillery piece's STAND clip.
    /// </summary>
    internal ImportedAnimation? ImportAnimationAgainst(string name, AssetImportContext context, ImportedSkeleton bind)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(bind);
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var path = name.Replace('\\', '/').Trim();
        FileSystemEntry? entry = context.FileSystem.GetFile(path);
        if (entry is null)
        {
            return null;
        }

        return ImportClip(path, ReadBytes(entry), context.FileSystem, bind);
    }

    /// <summary>
    /// Validates and imports clip bytes. A null <paramref name="bind"/> selects the reference skeleton as
    /// <see cref="ResolveBind"/> does; a given bind must hold the clip's bone table.
    /// </summary>
    internal ImportedAnimation ImportClip(string path, byte[] bytes, FileSystem fileSystem, ImportedSkeleton? bind)
    {
        if (bytes.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == 1)
        {
            throw new NotSupportedException(
                $"WARSCAPE_ANIM '{path}' is a version 1 clip (version_1); this importer reads only the frame-rate-first layout.");
        }

        switch (WarscapeAnimLayout.Detect(bytes))
        {
            case WarscapeAnimLayoutKind.Records40:
                break;
            case WarscapeAnimLayoutKind.Records28:
                throw new NotSupportedException(
                    $"WARSCAPE_ANIM '{path}' stores 28 bytes per record (records_28_byte); not imported yet.");
            case WarscapeAnimLayoutKind.NoBoneNames:
                throw new NotSupportedException(
                    $"WARSCAPE_ANIM '{path}' has no bone names (no_bone_names); not imported yet.");
            default:
                throw new InvalidDataException($"WARSCAPE_ANIM '{path}' matches no known layout (unrecognised_layout).");
        }

        AnimFile clip = ReadClip(bytes, path);
        if (clip.Bones.Count == 0)
        {
            throw new NotSupportedException($"WARSCAPE_ANIM '{path}' has no bones (no_bones).");
        }

        ValidateClip(clip);

        IReadOnlyList<string> names = Shogun2SkeletonImporter.CanonicalBoneNamesOf(clip);
        var (resolved, kind, family, absent) = bind is null
            ? ResolveBind(clip, names, fileSystem, path)
            : RequireBind(clip, names, bind, path);

        var shogunDiagnostics = new Shogun2ImportDiagnostics();
        ImportedAnimation animation = Shogun2AnimationImporter.BuildAnimation(clip, resolved, shogunDiagnostics);

        // BuildAnimation's only warning is the non-unit scale check; the reason code names that check.
        for (var warning = 0; warning < shogunDiagnostics.Warnings.Count; warning++)
        {
            Add(path, "non_unit_scale", ExternalImportStatus.ImportedWithDiagnostics);
        }

        if (kind == BindKind.Partial)
        {
            Add(path, "partial_reference_skeleton", ExternalImportStatus.ImportedWithDiagnostics, slot: $"{family}: {absent}");
        }

        if (kind == BindKind.OwnFrameZero)
        {
            Add(path, "no_reference_skeleton", ExternalImportStatus.ImportedWithDiagnostics);
        }

        Add(path, "frame_vector_unused", ExternalImportStatus.ImportedWithDiagnostics,
            slot: $"{clip.Bones.Count} bones x {clip.FrameCount} frames x 3 f32");
        if (clip.EventCount > 0)
        {
            var eventNames = clip.Events
                .Where(strings => strings.Count > 0)
                .Select(strings => strings[0])
                .Distinct(StringComparer.Ordinal);
            Add(path, "events_unused", ExternalImportStatus.ImportedWithDiagnostics, slot: string.Join(", ", eventNames));
        }

        return animation;
    }

    private static (ImportedSkeleton Skeleton, BindKind Kind, string Family, string Absent) RequireBind(
        AnimFile clip,
        IReadOnlyList<string> names,
        ImportedSkeleton bind,
        string path)
    {
        if (!Shogun2AnimationImporter.HasSameBoneTable(bind, clip, names))
        {
            throw new InvalidDataException($"WARSCAPE_ANIM '{path}' does not have the bone table of the bind skeleton '{bind.Name}'.");
        }

        return (bind, BindKind.Exact, bind.Name, string.Empty);
    }

    /// <summary>Parses clip bytes into an <see cref="AnimFile"/>. Throws <see cref="InvalidDataException"/> on a malformed clip.</summary>
    internal static AnimFile ParseClip(byte[] bytes, string path)
    {
        return ReadClip(bytes, path);
    }

    private static AnimFile ReadClip(byte[] bytes, string path)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            return AnimFile.Read(stream, path);
        }
        catch (NotSupportedException exception) when (exception.InnerException is InvalidDataException inner)
        {
            throw new InvalidDataException(inner.Message, inner);
        }
    }

    /// <summary>Rejects non-finite values, zero frames, and rotations whose length is not 1 within tolerance.</summary>
    private static void ValidateClip(AnimFile clip)
    {
        if (clip.FrameCount == 0)
        {
            throw new InvalidDataException($"WARSCAPE_ANIM '{clip.Path}' has zero frames.");
        }

        if (!float.IsFinite(clip.FrameRate) || !float.IsFinite(clip.DurationSeconds))
        {
            throw new InvalidDataException(
                $"WARSCAPE_ANIM '{clip.Path}' has a non_finite frame rate or duration ({clip.FrameRate}, {clip.DurationSeconds}).");
        }

        for (var f = 0; f < clip.FrameCount; f++)
        {
            for (var b = 0; b < clip.Bones.Count; b++)
            {
                AnimLocalPose pose = clip.GetLocalPose(f, b);
                if (!IsFinite(pose.Translation) || !IsFinite(pose.Rotation))
                {
                    throw new InvalidDataException(
                        $"WARSCAPE_ANIM '{clip.Path}' frame {f} bone {b} has a non_finite translation or rotation.");
                }

                if (MathF.Abs(pose.Rotation.Length() - 1.0f) > QuaternionLengthTolerance)
                {
                    throw new InvalidDataException(
                        $"WARSCAPE_ANIM '{clip.Path}' frame {f} bone {b} has a rotation of length {pose.Rotation.Length()} (invalid_quaternion).");
                }
            }
        }
    }

    /// <summary>
    /// Bind rule, in order: the first reference with the exact bone table; else the first reference that holds every
    /// clip bone by name with the same parent name (a partial bind); else the clip's own frame 0.
    /// </summary>
    private static (ImportedSkeleton Skeleton, BindKind Kind, string Family, string Absent) ResolveBind(
        AnimFile clip,
        IReadOnlyList<string> names,
        FileSystem fileSystem,
        string path)
    {
        IReadOnlyList<WarscapeWeightedReference> references = WarscapeWeightedReferences.For(fileSystem);
        foreach (WarscapeWeightedReference reference in references)
        {
            if (Shogun2AnimationImporter.HasSameBoneTable(reference.Skeleton, clip, names))
            {
                return (reference.Skeleton, BindKind.Exact, reference.Family, string.Empty);
            }
        }

        foreach (WarscapeWeightedReference reference in references)
        {
            ImportedSkeleton? partial = TryPartialBind(reference, clip, names, out string absent);
            if (partial is not null)
            {
                return (partial, BindKind.Partial, reference.Family, absent);
            }
        }

        return (Shogun2SkeletonImporter.CreateSkeleton(path, clip), BindKind.OwnFrameZero, string.Empty, string.Empty);
    }

    /// <summary>
    /// Bind built from the reference bones of the clip's names, in clip order, with the clip's parent indices. Null when a
    /// clip bone is missing from the reference, when a parent name differs, or when a clip parent does not precede its child.
    /// <paramref name="absent"/> lists the reference bones the clip does not use.
    /// </summary>
    private static ImportedSkeleton? TryPartialBind(
        WarscapeWeightedReference reference,
        AnimFile clip,
        IReadOnlyList<string> names,
        out string absent)
    {
        absent = string.Empty;
        IReadOnlyList<ImportedBone> source = reference.Skeleton.Bones;
        var indexByName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var r = 0; r < source.Count; r++)
        {
            indexByName.TryAdd(source[r].Name, r);
        }

        var matched = new int[names.Count];
        for (var b = 0; b < names.Count; b++)
        {
            if (!indexByName.TryGetValue(names[b], out int r))
            {
                return null;
            }

            int clipParent = clip.Bones[b].ParentIndex;
            if (clipParent >= b)
            {
                return null;
            }

            string? clipParentName = clipParent < 0 ? null : names[clipParent];
            int referenceParent = source[r].ParentIndex;
            string? referenceParentName = referenceParent < 0 ? null : source[referenceParent].Name;
            if (!string.Equals(clipParentName, referenceParentName, StringComparison.Ordinal))
            {
                return null;
            }

            matched[b] = r;
        }

        var used = new bool[source.Count];
        var bones = new ImportedBone[names.Count];
        for (var b = 0; b < names.Count; b++)
        {
            ImportedBone referenceBone = source[matched[b]];
            used[matched[b]] = true;
            bones[b] = new ImportedBone(
                names[b],
                clip.Bones[b].ParentIndex,
                referenceBone.BindTranslation,
                referenceBone.BindRotation,
                referenceBone.InverseBindMatrix,
                referenceBone.BindScale,
                referenceBone.BindLocalMatrix);
        }

        var absentNames = new List<string>();
        for (var r = 0; r < source.Count; r++)
        {
            if (!used[r])
            {
                absentNames.Add(source[r].Name);
            }
        }

        absent = string.Join(", ", absentNames);
        return new ImportedSkeleton(reference.Family, bones);
    }

    private void Add(string path, string reason, ExternalImportStatus status, string? slot = null)
    {
        _diagnostics?.Add(status, reason, path, slot: slot);
    }

    private static bool IsFinite(Vector3 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }

    private static bool IsFinite(Quaternion value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) && float.IsFinite(value.W);
    }

    private static byte[] ReadBytes(FileSystemEntry entry)
    {
        using Stream stream = entry.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}

/// <summary>Which bind rule supplied the bind skeleton of an imported clip.</summary>
internal enum BindKind
{
    Exact,
    Partial,
    OwnFrameZero,
}
