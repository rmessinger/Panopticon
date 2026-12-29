#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Imports EMPIRE and NAPOLEON <c>.animatable_rigid_model</c> files. Each part is a rigid sub-object parented to its
/// bone, with no skinning. The file has no skeleton: a supplied skeleton supplies the bones; without one, placeholder
/// bones are built up to the highest referenced index and <c>engine_skeleton_not_bound</c> is reported.
/// </summary>
internal sealed class WarscapeAnimatableModelImporter : IModelImporter
{
    public const string FormatId = "WARSCAPE_ANIMATABLE";

    /// <summary>Diagnostic reason for a model imported without the engine skeleton it belongs to.</summary>
    public const string UnboundSkeletonReason = "engine_skeleton_not_bound";

    private const string PlaceholderBonePrefix = "part_bone_";
    private const int MaxPlaceholderBones = 4096;

    private readonly ExternalImportDiagnostics? _diagnostics;
    private readonly WarscapeTextureResolver _textures = new();

    public WarscapeAnimatableModelImporter(ExternalImportDiagnostics? diagnostics)
    {
        _diagnostics = diagnostics;
    }

    public string Id => FormatId;

    public ImportedModel? ImportModel(string name, AssetImportContext context)
    {
        return Import(name, context, skeleton: null, textureDirectory: null);
    }

    /// <summary>The file carries no skeleton. Returns null; the bones come with <see cref="ImportModel"/>.</summary>
    public ImportedSkeleton? ImportSkeleton(string name, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return null;
    }

    /// <summary>
    /// Imports the model against <paramref name="skeleton"/> (every part bone index must be below its bone count), or
    /// against placeholder bones when it is null. Textures resolve from <paramref name="textureDirectory"/> when given.
    /// Returns null when the file is absent.
    /// </summary>
    internal ImportedModel? Import(string name, AssetImportContext context, ImportedSkeleton? skeleton, string? textureDirectory)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        string path = WarscapeRigidModelImporter.Normalize(name);
        if (path.StartsWith(WarscapeRigidModelImporter.ShipPathPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException(WarscapeRigidModelImporter.ShipMessage);
        }

        FileSystemEntry? entry = context.FileSystem.GetFile(path);
        if (entry is null)
        {
            return null;
        }

        WarscapeAnimatableModelFile file = WarscapeAnimatableModelFile.Read(ReadBytes(entry), path);
        IReadOnlyList<WarscapeRigidPart> parts = file.Parts;
        var parentBones = parts.Select(part => BoneIndexOf(part, path)).ToArray();

        bool placeholder = skeleton is null;
        ImportedSkeleton bones = skeleton ?? PlaceholderSkeleton(parentBones, path);
        if (!placeholder)
        {
            foreach (int parent in parentBones)
            {
                if (parent >= bones.Bones.Count)
                {
                    throw new InvalidDataException(
                        $"RIGID '{path}' references bone {parent}, but skeleton '{bones.Name}' has {bones.Bones.Count} bones.");
                }
            }
        }

        List<ImportedSubObject> subObjects = WarscapeRigidModelImporter.BuildSubObjects(
            path,
            parts.Select(part => part.Mesh).ToList(),
            parentBones,
            bounds: null,
            context,
            _textures,
            _diagnostics,
            textureDirectory);

        if (placeholder)
        {
            _diagnostics?.Add(ExternalImportStatus.ImportedWithDiagnostics, UnboundSkeletonReason, path, slot: "placeholder bones");
        }

        return new ImportedModel(
            path,
            bones,
            subObjects,
            placeholder ? ImportedSkeletonOrigin.Default : ImportedSkeletonOrigin.Referenced,
            context.EnabledFeatureGates);
    }

    private static int BoneIndexOf(WarscapeRigidPart part, string path)
    {
        if (part.BoneIndex > int.MaxValue)
        {
            throw new InvalidDataException($"RIGID '{path}' bone index {part.BoneIndex} is out of range.");
        }

        return (int)part.BoneIndex;
    }

    private static ImportedSkeleton PlaceholderSkeleton(IReadOnlyList<int> parentBones, string path)
    {
        int count = parentBones.Count == 0 ? 0 : parentBones.Max() + 1;
        if (count > MaxPlaceholderBones)
        {
            throw new InvalidDataException(
                $"RIGID '{path}' references bone {count - 1}; placeholder skeletons stop at {MaxPlaceholderBones} bones.");
        }

        var bones = new ImportedBone[count];
        for (int bone = 0; bone < count; bone++)
        {
            bones[bone] = new ImportedBone(PlaceholderBonePrefix + bone, parentIndex: -1, Vector3.Zero, Quaternion.Identity);
        }

        return new ImportedSkeleton("[Placeholder]", bones);
    }

    private static byte[] ReadBytes(FileSystemEntry entry)
    {
        using Stream stream = entry.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
