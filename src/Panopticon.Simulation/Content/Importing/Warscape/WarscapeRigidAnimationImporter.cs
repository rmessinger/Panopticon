#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Imports EMPIRE and NAPOLEON <c>.rigid_model_animation</c> files. The part records give rigid sub-objects parented to
/// their bones. The embedded clip's frame 0 is the skeleton, and the same clip is the animation against it. A file with
/// no parts is a clip only: it imports as an animation and has no model.
/// </summary>
internal sealed class WarscapeRigidAnimationImporter : IModelImporter, IAnimationImporter
{
    public const string FormatId = "WARSCAPE_RIGID_ANIMATION";

    private readonly ExternalImportDiagnostics? _diagnostics;
    private readonly WarscapeTextureResolver _textures = new();
    private readonly WarscapeAnimationImporter _animations;

    public WarscapeRigidAnimationImporter(ExternalImportDiagnostics? diagnostics)
    {
        _diagnostics = diagnostics;
        _animations = new WarscapeAnimationImporter(diagnostics);
    }

    public string Id => FormatId;

    public ImportedModel? ImportModel(string name, AssetImportContext context)
    {
        return Import(name, context, textureDirectory: null);
    }

    /// <summary>Imports the model with its textures resolved from <paramref name="textureDirectory"/> when given. Returns null when the file is absent.</summary>
    internal ImportedModel? Import(string name, AssetImportContext context, string? textureDirectory)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!TryLocate(name, context, out string path, out FileSystemEntry? entry) || entry is null)
        {
            return null;
        }

        WarscapeRigidAnimationFile file = WarscapeRigidAnimationFile.Read(ReadBytes(entry), path);
        if (file.Parts.Count == 0)
        {
            throw new NotSupportedException($"RIGID '{path}' has no mesh with geometry (clip only).");
        }

        ImportedSkeleton skeleton = EmbeddedSkeleton(file.ClipBytes.ToArray(), path);
        List<ImportedSubObject> subObjects = WarscapeRigidModelImporter.BuildSubObjects(
            path,
            file.Parts.Select(part => part.Mesh).ToList(),
            file.Parts.Select(part => CheckedBone(part, skeleton, path)).ToArray(),
            bounds: null,
            context,
            _textures,
            _diagnostics,
            textureDirectory);

        return new ImportedModel(path, skeleton, subObjects, ImportedSkeletonOrigin.Embedded, context.EnabledFeatureGates);
    }

    /// <summary>The embedded clip's frame 0 skeleton. Returns null when the name is blank or the file is absent.</summary>
    public ImportedSkeleton? ImportSkeleton(string name, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!TryLocate(name, context, out string path, out FileSystemEntry? entry) || entry is null)
        {
            return null;
        }

        WarscapeRigidAnimationFile file = WarscapeRigidAnimationFile.Read(ReadBytes(entry), path);
        return EmbeddedSkeleton(file.ClipBytes.ToArray(), path);
    }

    /// <summary>The embedded clip, bound to its own frame 0 (the same skeleton <see cref="ImportModel"/> uses).</summary>
    public ImportedAnimation? ImportAnimation(string name, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!TryLocate(name, context, out string path, out FileSystemEntry? entry) || entry is null)
        {
            return null;
        }

        WarscapeRigidAnimationFile file = WarscapeRigidAnimationFile.Read(ReadBytes(entry), path);
        byte[] clip = file.ClipBytes.ToArray();
        ImportedSkeleton skeleton = EmbeddedSkeleton(clip, path);
        return _animations.ImportClip(path, clip, context.FileSystem, skeleton);
    }

    private static bool TryLocate(string name, AssetImportContext context, out string path, out FileSystemEntry? entry)
    {
        entry = null;
        path = string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        path = WarscapeRigidModelImporter.Normalize(name);
        if (path.StartsWith(WarscapeRigidModelImporter.ShipPathPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException(WarscapeRigidModelImporter.ShipMessage);
        }

        entry = context.FileSystem.GetFile(path);
        return entry is not null;
    }

    private static ImportedSkeleton EmbeddedSkeleton(byte[] clipBytes, string path)
    {
        AnimFile clip = WarscapeAnimationImporter.ParseClip(clipBytes, path);
        if (clip.Bones.Count == 0)
        {
            throw new NotSupportedException($"RIGID animation '{path}' embedded clip has no bones (no_bones).");
        }

        return Shogun2SkeletonImporter.CreateSkeleton(path, clip);
    }

    private static int CheckedBone(WarscapeRigidPart part, ImportedSkeleton skeleton, string path)
    {
        if (part.BoneIndex >= skeleton.Bones.Count)
        {
            throw new InvalidDataException(
                $"RIGID animation '{path}': bone index {part.BoneIndex} is not below the clip bone count {skeleton.Bones.Count}.");
        }

        return (int)part.BoneIndex;
    }

    private static byte[] ReadBytes(FileSystemEntry entry)
    {
        using Stream stream = entry.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
