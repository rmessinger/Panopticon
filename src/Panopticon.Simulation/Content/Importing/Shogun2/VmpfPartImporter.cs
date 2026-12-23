#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Panopticon.Mathematics;

namespace Panopticon.Content.Importing.Shogun2;

/// <summary>
/// Static importer for SHOGUN 2 VMPF part files (<c>.variant_part_mesh</c>). Formats 0 and 1 import
/// part 0, the most detailed LOD. Format 1 is skinned: each vertex keeps its two influences in bind space
/// and binds by index to the clip skeleton of its skeleton name (embedded origin). Format 0 is rigid and
/// imported as stored. Format 2 imports the lowest LOD of each named prop, each part placed through its
/// reference clip bone. Layout and axis rules: deep dive section 4.
/// </summary>
internal static class VmpfPartImporter
{
    public const string Extension = ".variant_part_mesh";

    private const int MaxVertices = ushort.MaxValue;
    private const string TextureStemFolder = "tex/texture";
    private const string MaterialNamePropertyName = "Shogun2MaterialName";
    private const string EquipPrefix = "rigid_equip_";
    private const string MissingClipMessage = "no reference clip mapped for skeleton";

    /// <summary>
    /// File-level vec4 that carries the per-slot tint weights. <c>fac</c> and <c>facti</c> are not read; their
    /// meaning is not established (known gap, deep dive section 4).
    /// </summary>
    private const string FactionColourParameter = "faction_col";
    private static readonly Regex LodSuffix = new(
        @"^(?<prop>.*)_lod(?<lod>\d+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsPartPath(string name)
    {
        return name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Default texture stem for a part: the <c>tex/texture</c> folder beside the mesh.</summary>
    public static string SiblingTextureStem(string meshPath)
    {
        var normalized = meshPath.Replace('\\', '/');
        var slash = normalized.LastIndexOf('/');
        return slash < 0 ? TextureStemFolder : normalized.Substring(0, slash + 1) + TextureStemFolder;
    }

    /// <param name="factionColours">Null for no tint. Otherwise the tint is baked per part (see <see cref="Shogun2MaterialConverter"/>).</param>
    /// <param name="bakeCache">Shared bake cache; a new cache is used when null.</param>
    public static ImportedModel? Import(
        string name,
        string? textureStem,
        AssetImportContext context,
        Shogun2ImportDiagnostics diagnostics,
        Shogun2FactionColours? factionColours = null,
        Shogun2TintBakeCache? bakeCache = null)
    {
        var entry = context.FileSystem.GetFile(name);
        if (entry is null)
        {
            return null;
        }

        var file = ReadFile(entry, name);
        var stem = textureStem ?? SiblingTextureStem(name);
        if (file.VertexFormat == 1)
        {
            var (skeleton, skinned) = ImportSkinnedPart(name, file, stem, context, diagnostics, factionColours, bakeCache);
            return new ImportedModel(
                name,
                skeleton,
                new List<ImportedSubObject> { skinned },
                ImportedSkeletonOrigin.Embedded,
                context.EnabledFeatureGates);
        }

        var subObjects = file.VertexFormat == 2
            ? ImportNamedParts(name, file, stem, context, diagnostics, factionColours, bakeCache)
            : new List<ImportedSubObject> { ImportRigidFirstPart(name, file, stem, context, diagnostics, factionColours, bakeCache) };

        if (subObjects.Count == 0)
        {
            throw new NotSupportedException($"VMPF '{name}' has no importable part.");
        }

        return new ImportedModel(
            name,
            CreateDefaultSkeleton(),
            subObjects,
            ImportedSkeletonOrigin.Default,
            context.EnabledFeatureGates);
    }

    private static (ImportedSkeleton Skeleton, ImportedSubObject SubObject) ImportSkinnedPart(
        string name,
        VmpfFile file,
        string stem,
        AssetImportContext context,
        Shogun2ImportDiagnostics diagnostics,
        Shogun2FactionColours? factionColours,
        Shogun2TintBakeCache? bakeCache)
    {
        var part = RequireFirstPart(name, file);
        RequireVertexLimit(name, part);
        if (file.Version == 0 && file.SkeletonName.Length == 0)
        {
            throw new NotSupportedException($"VMPF '{name}': version 0 skinned part has no skeleton name.");
        }

        var clip = LoadClip(file.SkeletonName, name, context);
        var skeleton = Shogun2SkeletonImporter.CreateSkeleton(file.SkeletonName, clip);
        var influences = part.GetInfluenceBindPose(clip.ComputeWorldTransforms(0));
        var material = Shogun2MaterialConverter.Convert(
            stem, name, context, diagnostics, extraProperties: null, alphaClip: true,
            factionColours: factionColours, blend: ResolveBlend(file), bakeCache: bakeCache);
        var mesh = BuildSkinnedMesh(part, influences, material);
        return (skeleton, new ImportedSubObject($"{name}.0.part", "part", 0, mesh));
    }

    private static ImportedSubObject ImportRigidFirstPart(
        string name,
        VmpfFile file,
        string stem,
        AssetImportContext context,
        Shogun2ImportDiagnostics diagnostics,
        Shogun2FactionColours? factionColours,
        Shogun2TintBakeCache? bakeCache)
    {
        var part = RequireFirstPart(name, file);
        RequireVertexLimit(name, part);

        diagnostics.Info(
            $"VMPF '{name}' part 0: rigid format 0 positions imported as stored; placement belongs to the " +
            ".unit_variant composition (WI-C12c-04).");
        var positions = part.Vertices.Select(v => v.Position0).ToArray();
        var normals = part.Vertices.Select(v => v.Normal0).ToArray();
        var tangents = part.Vertices.Select(v => v.Tangent0).ToArray();
        var binormals = part.Vertices.Select(v => v.Binormal0).ToArray();

        var material = Shogun2MaterialConverter.Convert(
            stem, name, context, diagnostics, extraProperties: null, alphaClip: true,
            factionColours: factionColours, blend: ResolveBlend(file), bakeCache: bakeCache);
        var mesh = BuildMesh(part, positions, normals, tangents, binormals, material);
        return new ImportedSubObject($"{name}.0.part", "part", 0, mesh);
    }

    private static VmpfPart RequireFirstPart(string name, VmpfFile file)
    {
        if (file.Parts.Count == 0)
        {
            throw new NotSupportedException($"VMPF '{name}' has no parts.");
        }

        return file.Parts[0];
    }

    private static List<ImportedSubObject> ImportNamedParts(
        string name,
        VmpfFile file,
        string stem,
        AssetImportContext context,
        Shogun2ImportDiagnostics diagnostics,
        Shogun2FactionColours? factionColours,
        Shogun2TintBakeCache? bakeCache)
    {
        var lodByProp = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in file.Parts)
        {
            var (prop, lod) = SplitLod(part.Name);
            if (!lodByProp.TryGetValue(prop, out var lowest) || lod < lowest)
            {
                lodByProp[prop] = lod;
            }
        }

        var subObjects = new List<ImportedSubObject>();
        IReadOnlyList<Matrix4x4>? worlds = null;
        foreach (var part in file.Parts)
        {
            var (prop, lod) = SplitLod(part.Name);
            if (lod != lodByProp[prop])
            {
                continue;
            }

            RequireVertexLimit(name, part);

            var positions = part.Vertices.Select(v => v.Position0).ToArray();
            var normals = part.Vertices.Select(v => v.Normal0).ToArray();
            var tangents = part.Vertices.Select(v => v.Tangent0).ToArray();
            var binormals = part.Vertices.Select(v => v.Binormal0).ToArray();
            if (part.BoneIndex >= 0)
            {
                worlds ??= LoadBoneWorlds(file.SkeletonName, name, context);
                if (part.BoneIndex >= worlds.Count)
                {
                    throw new InvalidDataException(
                        $"VMPF '{name}' part {part.Index} '{part.Name}' uses bone {part.BoneIndex}, " +
                        $"but the reference clip has {worlds.Count} bones.");
                }

                var bone = worlds[part.BoneIndex];
                positions = positions.Select(p => Vector3.Transform(p, bone)).ToArray();
                normals = normals.Select(n => Vector3.TransformNormal(n, bone)).ToArray();
                tangents = tangents.Select(t => Vector3.TransformNormal(t, bone)).ToArray();
                binormals = binormals.Select(b => Vector3.TransformNormal(b, bone)).ToArray();
            }

            var material = Shogun2MaterialConverter.Convert(
                stem, part.Name, context, diagnostics, NamedPartMaterialProperties(part), alphaClip: true,
                factionColours: factionColours, blend: ResolveBlend(file), bakeCache: bakeCache);
            var displayName = part.Name.Length == 0 ? "part" : part.Name;
            var mesh = BuildMesh(part, positions, normals, tangents, binormals, material);
            subObjects.Add(new ImportedSubObject($"{name}.{part.Index}.{displayName}", displayName, 0, mesh));
        }

        diagnostics.Info(
            $"VMPF '{name}': {lodByProp.Count} props; {subObjects.Count} of {file.Parts.Count} parts imported (lowest LOD).");
        return subObjects;
    }

    /// <summary>
    /// Imports one named prop of a format 2 file with its vertices left in the bone's space. Each sub-object's
    /// <c>ParentBoneIndex</c> is the part's bone index, so the caller places the prop on that bone (weapon
    /// attachment). Vertices receive only the engine axis conversion. The reference clip supplies the skeleton
    /// (its bones and frame 0 local poses), which the parent index must address.
    /// </summary>
    /// <remarks>
    /// Matching: the part name without its <c>_lodNN</c> suffix and without a leading <c>rigid_equip_</c>
    /// is compared with <paramref name="propName"/>, case-insensitively. The <c>rigid_equip_</c> strip and
    /// the case-insensitive match are inferred from the equipment file naming, not documented. Among the
    /// matched parts, the lowest LOD number is selected (<c>_lod01</c> and <c>_lod1</c> are both LOD 1).
    /// Returns null, with a warning, when the file is missing, is not format 2, has no matching prop, or
    /// matches more than one prop name. A matched part without a bone throws <see cref="InvalidDataException"/>.
    /// </remarks>
    public static ImportedModel? ImportNamedProp(
        string name,
        string propName,
        string? textureStem,
        AssetImportContext context,
        Shogun2ImportDiagnostics diagnostics)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(propName);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(diagnostics);

        var entry = context.FileSystem.GetFile(name);
        if (entry is null)
        {
            return null;
        }

        var file = ReadFile(entry, name);
        if (file.VertexFormat != 2)
        {
            diagnostics.Warn($"VMPF '{name}' is format {file.VertexFormat}, not named; prop '{propName}' not imported.");
            return null;
        }

        var matches = new List<(VmpfPart Part, string Prop, int Lod)>();
        foreach (var part in file.Parts)
        {
            var (prop, lod) = SplitLod(part.Name);
            var bareProp = StripEquipPrefix(prop);
            if (bareProp.Equals(propName, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add((part, bareProp, lod));
            }
        }

        if (matches.Count == 0)
        {
            diagnostics.Warn($"VMPF '{name}' has no prop '{propName}'; nothing imported.");
            return null;
        }

        var distinctNames = matches.Select(m => m.Prop).Distinct(StringComparer.Ordinal).ToList();
        if (distinctNames.Count > 1)
        {
            diagnostics.Warn(
                $"VMPF '{name}': prop '{propName}' matches {distinctNames.Count} names ({string.Join(", ", distinctNames)}); " +
                "nothing imported.");
            return null;
        }

        var lowestLod = matches.Min(m => m.Lod);
        var stem = textureStem ?? SiblingTextureStem(name);
        var clip = LoadClip(file.SkeletonName, name, context);
        var subObjects = new List<ImportedSubObject>();
        foreach (var (part, _, lod) in matches)
        {
            if (lod != lowestLod)
            {
                continue;
            }

            RequireVertexLimit(name, part);
            if (part.BoneIndex < 0 || part.BoneIndex >= clip.Bones.Count)
            {
                throw new InvalidDataException(
                    $"VMPF '{name}' part {part.Index} '{part.Name}' uses bone {part.BoneIndex}; " +
                    $"bone-space import needs a bone in the reference clip ({clip.Bones.Count} bones).");
            }

            var positions = part.Vertices.Select(v => v.Position0).ToArray();
            var normals = part.Vertices.Select(v => v.Normal0).ToArray();
            var tangents = part.Vertices.Select(v => v.Tangent0).ToArray();
            var binormals = part.Vertices.Select(v => v.Binormal0).ToArray();
            var material = Shogun2MaterialConverter.Convert(
                stem, part.Name, context, diagnostics, NamedPartMaterialProperties(part), alphaClip: true);
            var displayName = part.Name.Length == 0 ? "part" : part.Name;
            var mesh = BuildMesh(part, positions, normals, tangents, binormals, material);
            subObjects.Add(new ImportedSubObject($"{name}.{part.Index}.{displayName}", displayName, part.BoneIndex, mesh));
        }

        diagnostics.Info(
            $"VMPF '{name}': prop '{propName}' imported in bone space from {subObjects.Count} part(s) at LOD {lowestLod}.");
        return new ImportedModel(
            name,
            CreateClipSkeleton(clip),
            subObjects,
            ImportedSkeletonOrigin.Referenced,
            context.EnabledFeatureGates);
    }

    private static ImportedSkeleton CreateClipSkeleton(AnimFile clip)
    {
        var bones = new ImportedBone[clip.Bones.Count];
        for (var b = 0; b < bones.Length; b++)
        {
            var pose = clip.GetLocalPose(0, b);
            bones[b] = new ImportedBone(clip.Bones[b].Name, clip.Bones[b].ParentIndex, pose.Translation, pose.Rotation);
        }

        return new ImportedSkeleton(clip.Path, bones);
    }

    private static string StripEquipPrefix(string prop)
    {
        return prop.StartsWith(EquipPrefix, StringComparison.OrdinalIgnoreCase)
            ? prop.Substring(EquipPrefix.Length)
            : prop;
    }

    private static IReadOnlyList<ImportedMaterialProperty> NamedPartMaterialProperties(VmpfPart part)
    {
        var materialName = part.MaterialNames.Count > 0 ? part.MaterialNames[0] : string.Empty;
        return materialName.Length == 0
            ? Array.Empty<ImportedMaterialProperty>()
            : new[] { ImportedMaterialProperty.FromTextureName(MaterialNamePropertyName, materialName) };
    }

    private static (string Prop, int Lod) SplitLod(string partName)
    {
        var match = LodSuffix.Match(partName);
        if (match.Success && int.TryParse(match.Groups["lod"].Value, out var lod))
        {
            return (match.Groups["prop"].Value, lod);
        }

        return (partName, 0);
    }

    /// <summary>
    /// Rigid mesh in engine model space. The bounding box covers the given positions.
    /// </summary>
    private static ImportedMesh BuildMesh(
        VmpfPart part,
        Vector3[] positions,
        Vector3[] normals,
        Vector3[] tangents,
        Vector3[] binormals,
        ImportedMaterial material)
    {
        var count = part.VertexCount;
        var vertices = new ImportedVertex[count];
        var enginePositions = new Vector3[count];
        for (var i = 0; i < count; i++)
        {
            enginePositions[i] = Shogun2AxisSystem.ToEnginePosition(positions[i]);
            vertices[i] = new ImportedVertex(
                enginePositions[i],
                Rmv2ModelImporter.NormalizeOrUp(Shogun2AxisSystem.ToEngineDirection(normals[i])),
                tangent: Shogun2AxisSystem.ToEngineDirection(tangents[i]),
                binormal: Shogun2AxisSystem.ToEngineDirection(binormals[i]));
        }

        return CreateMesh(part, vertices, enginePositions, isSkinned: false, material);
    }

    /// <summary>
    /// Skinned mesh. Position and Normal hold influence 0 in model space at bind; SecondaryPosition and
    /// SecondaryNormal hold influence 1. Weights are w0 and 1 - w0, so the runtime blend at bind returns the
    /// stored bind geometry. The bounding box covers the weight-blended bind positions.
    /// </summary>
    private static ImportedMesh BuildSkinnedMesh(
        VmpfPart part,
        IReadOnlyList<VmpfInfluenceVertex> influences,
        ImportedMaterial material)
    {
        var count = part.VertexCount;
        var vertices = new ImportedVertex[count];
        var bindPositions = new Vector3[count];
        for (var i = 0; i < count; i++)
        {
            var v = influences[i];
            var position0 = Shogun2AxisSystem.ToEnginePosition(v.Position0);
            var position1 = Shogun2AxisSystem.ToEnginePosition(v.Position1);
            var normal0 = Rmv2ModelImporter.NormalizeOrUp(Shogun2AxisSystem.ToEngineDirection(v.Normal0));
            var normal1 = Rmv2ModelImporter.NormalizeOrUp(Shogun2AxisSystem.ToEngineDirection(v.Normal1));
            var weight1 = 1.0f - v.Weight0;
            bindPositions[i] = Vector3.Lerp(position0, position1, weight1);
            vertices[i] = new ImportedVertex(
                position0,
                normal0,
                secondaryPosition: v.SingleInfluence ? null : position1,
                secondaryNormal: v.SingleInfluence ? null : normal1,
                tangent: Shogun2AxisSystem.ToEngineDirection(v.Tangent),
                binormal: Shogun2AxisSystem.ToEngineDirection(v.Binormal),
                boneIndex0: v.BoneIndex0,
                boneIndex1: v.SingleInfluence ? 0u : v.BoneIndex1,
                boneWeight0: v.Weight0,
                boneWeight1: weight1);
        }

        return CreateMesh(part, vertices, bindPositions, isSkinned: true, material);
    }

    private static ImportedMesh CreateMesh(
        VmpfPart part,
        ImportedVertex[] vertices,
        Vector3[] boundedPositions,
        bool isSkinned,
        ImportedMaterial material)
    {
        var uvs = new Vector2[vertices.Length];
        for (var i = 0; i < uvs.Length; i++)
        {
            uvs[i] = Rmv2ModelImporter.ToEngineUv(part.Vertices[i].Uv);
        }

        var indices = Rmv2ModelImporter.ConvertIndices(part.Indices.ToArray());
        var box = AxisAlignedBoundingBox.CreateFromPoints(boundedPositions);
        var center = (box.Min + box.Max) / 2.0f;
        var sphere = new BoundingSphere(center, Vector3.Distance(center, box.Max));
        var meshPart = new ImportedMeshPart(
            uvs,
            null,
            startIndex: 0,
            indexCount: (uint)indices.Length,
            blendEnabled: false,
            materialIndex: 0);

        return new ImportedMesh(
            vertices,
            indices,
            box,
            sphere,
            hidden: false,
            cameraOriented: false,
            hasHouseColor: false,
            isSkinned: isSkinned,
            materials: [material],
            meshParts: [meshPart]);
    }

    /// <summary>
    /// Per-slot tint weights: the xyz of the file's <c>faction_col</c> vec4. A file without that parameter gets
    /// <c>(1,1,1)</c>, so the tint applies to every slot. ASSUMPTION: the default-on value is inferred from the
    /// shader rule and is not confirmed against a game file that lacks the parameter.
    /// </summary>
    internal static Vector3 ResolveBlend(VmpfFile file)
    {
        foreach (var parameter in file.Vector4Parameters)
        {
            if (string.Equals(parameter.Name, FactionColourParameter, StringComparison.OrdinalIgnoreCase))
            {
                return new Vector3(parameter.Value.X, parameter.Value.Y, parameter.Value.Z);
            }
        }

        return Vector3.One;
    }

    private static IReadOnlyList<Matrix4x4> LoadBoneWorlds(string skeletonName, string meshName, AssetImportContext context)
    {
        return LoadClip(skeletonName, meshName, context).ComputeWorldTransforms(0);
    }

    /// <summary>The reference clip of a skeleton, read and checked to have frame 0 (the bind pose).</summary>
    private static AnimFile LoadClip(string skeletonName, string meshName, AssetImportContext context)
    {
        if (!Shogun2ReferencePoses.TryGet(skeletonName, out var clipPath))
        {
            throw new NotSupportedException(
                $"VMPF '{meshName}': {MissingClipMessage} '{skeletonName}'.");
        }

        var entry = context.FileSystem.GetFile(clipPath);
        if (entry is null)
        {
            throw new NotSupportedException(
                $"VMPF '{meshName}': {MissingClipMessage} '{skeletonName}' (clip '{clipPath}' is missing).");
        }

        using var stream = entry.Open();
        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        buffered.Position = 0;
        var clip = AnimFile.Read(buffered, clipPath);
        if (clip.FrameCount == 0)
        {
            throw new InvalidDataException($"ANIM '{clipPath}' has no frames; frame 0 is the bind pose.");
        }

        return clip;
    }

    private static void RequireVertexLimit(string name, VmpfPart part)
    {
        if (part.VertexCount > MaxVertices)
        {
            throw new NotSupportedException(
                $"VMPF '{name}' part {part.Index} '{part.Name}' has {part.VertexCount} vertices; " +
                $"the runtime index format allows at most {MaxVertices}.");
        }
    }

    private static VmpfFile ReadFile(FileSystemEntry entry, string name)
    {
        // Pack entry streams are not seekable; buffer the part so the reader can use spans.
        using var stream = entry.Open();
        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        buffered.Position = 0;
        return VmpfFile.Read(buffered, name);
    }

    private static ImportedSkeleton CreateDefaultSkeleton()
    {
        return new ImportedSkeleton(
            "[Default]",
            [new ImportedBone(string.Empty, parentIndex: -1, Vector3.Zero, Quaternion.Identity)]);
    }
}
