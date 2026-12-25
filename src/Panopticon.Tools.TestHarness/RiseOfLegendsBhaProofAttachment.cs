using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.Content.Loaders;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.Graphics;
using Panopticon.IO;
using Panopticon.Mathematics;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// One drawn Exist attachment of a <see cref="RiseOfLegendsBhaProofScenario"/> clip: the
/// materialized attachment model (bind scale 1, textured through the same composite load context
/// as the unit), the resolved attach factor K and node bone, and the source-unit local bounds
/// with the long-axis segment. Placement follows the rule inferred by the production resolver's
/// corpus analysis (not confirmed against the running game): per sampled pose,
/// <c>attachmentWorld = CreateFromQuaternion(K) * posedNodeModelSpace * unitWorld</c>, where
/// posedNodeModelSpace is the node bone's model-space transform of the posed instance
/// (<c>ModelInstance.RelativeBoneTransforms</c>, which the engine composes local times parent
/// chain and feeds the skinning matrix; the instance world matrix variant is
/// AbsoluteBoneTransforms = Relative x world). The unit factor (XML scale x
/// LegendsToEngineScale on the root bind) arrives only through that bone transform; nothing
/// scales the attachment again. Every resolution, import, node lookup, or window failure returns
/// null with the diagnostic logged; the caller fails the clip rather than substituting or
/// skipping.
/// </summary>
internal sealed record RiseOfLegendsBhaProofAttachment(
    string AmmoName,
    string NodeName,
    int StartMilliseconds,
    int EndMilliseconds,
    Quaternion AttachRotation,
    int GripBoneIndex,
    Model Model,
    ImportedModel Imported,
    AxisAlignedBoundingBox LocalBounds,
    Vector3 LongAxisLocalStart,
    Vector3 LongAxisLocalEnd)
{
    public static RiseOfLegendsBhaProofAttachment? Prepare(
        RiseOfLegendsUnitBinding binding,
        RiseOfLegendsExistAttachment attachment,
        RiseOfLegendsAmmoCatalog ammoCatalog,
        double clipDurationSeconds,
        Model unitModel,
        FileSystem rolFileSystem,
        AssetLoadContext loadContext,
        ITestHarnessReporter reporter,
        string label)
    {
        ArgumentNullException.ThrowIfNull(binding);

        ArgumentNullException.ThrowIfNull(attachment);

        ArgumentNullException.ThrowIfNull(ammoCatalog);

        ArgumentNullException.ThrowIfNull(rolFileSystem);

        ArgumentNullException.ThrowIfNull(loadContext);

        ArgumentNullException.ThrowIfNull(unitModel);

        ArgumentNullException.ThrowIfNull(reporter);

        var diagnostics = new ExternalImportDiagnostics();
        var resolved = RiseOfLegendsAttachmentResolver.ResolveAttachment(
            binding,
            attachment,
            ammoCatalog,
            clipDurationSeconds,
            diagnostics,
            binding.ModelPath,
            binding.UnitKey);
        Report(diagnostics, reporter, label, "attachment resolve");
        if (resolved is null)
        {
            reporter.Error(
                $"[{label}] Exist attachment '{attachment.Ref}' on node '{attachment.Node}' did not resolve to a " +
                $"full-clip window over {clipDurationSeconds.ToString("0.####", CultureInfo.InvariantCulture)} s; the clip fails rather than skipping it.");
            return null;
        }

        var importDiagnostics = new ExternalImportDiagnostics();
        var imported = new RiseOfLegendsModelImporter(importDiagnostics)
            .ImportAttachment(resolved.Ammo, new AssetImportContext(rolFileSystem, language: null));
        Report(importDiagnostics, reporter, label, "attachment import");
        if (imported is null)
        {
            reporter.Error($"[{label}] attachment '{resolved.Ammo.Name}' import returned null; the clip fails rather than skipping it.");
            return null;
        }

        var meshes = imported.SubObjects.Select(subObject => subObject.RenderObject).OfType<ImportedMesh>().ToList();
        if (meshes.Count == 0 || !meshes.Any(mesh => mesh.Materials.Any(material => material.PbrMetallicRoughness?.BaseColorTexture is not null)))
        {
            reporter.Error($"[{label}] attachment '{resolved.Ammo.Name}' imported without a base colour texture; the clip fails rather than drawing it untextured.");
            return null;
        }

        Model model;
        try
        {
            model = ImportedModelMaterializer.MaterializeModel(imported, loadContext);
        }
        catch (Exception exception)
        {
            reporter.Error($"[{label}] attachment '{resolved.Ammo.Name}' materialization failed: {exception.GetType().Name}: {exception.Message}");
            return null;
        }

        var target = ReadTargetBones(binding.ModelPath, rolFileSystem, reporter, label);
        if (target is null)
        {
            return null;
        }

        var nodeDiagnostics = new ExternalImportDiagnostics();
        var node = RiseOfLegendsAttachNodeResolver.Resolve(
            target.Bones,
            resolved.Node,
            nodeDiagnostics,
            binding.ModelPath,
            binding.UnitKey);
        Report(nodeDiagnostics, reporter, label, "attachment node");
        if (node is null)
        {
            reporter.Error($"[{label}] attachment node '{resolved.Node}' is not on the target skeleton; the clip fails rather than skipping it.");
            return null;
        }

        var bones = unitModel.BoneHierarchy.Bones;
        var gripIndex = -1;
        for (var i = 0; i < bones.Length; i++)
        {
            if (string.Equals(bones[i].Name, resolved.Node, StringComparison.OrdinalIgnoreCase))
            {
                gripIndex = i;
                break;
            }
        }

        if (gripIndex < 0)
        {
            reporter.Error($"[{label}] attachment node '{resolved.Node}' resolved on the BH3 but the unit model has no such bone; the clip fails.");
            return null;
        }

        if (!string.Equals(bones[node.BoneIndex].Name, resolved.Node, StringComparison.OrdinalIgnoreCase))
        {
            reporter.Error(
                $"[{label}] attach node preorder index {node.BoneIndex.ToString(CultureInfo.InvariantCulture)} names " +
                $"'{bones[node.BoneIndex].Name}' on the materialized model, not '{resolved.Node}'; the clip fails rather than trusting a misaligned index.");
            return null;
        }

        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var vertex in meshes.SelectMany(mesh => mesh.Vertices))
        {
            min = Vector3.Min(min, vertex.Position);
            max = Vector3.Max(max, vertex.Position);
        }

        var localBounds = new AxisAlignedBoundingBox(min, max);
        var extent = max - min;
        var longAxis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
        var center = (min + max) / 2f;
        var start = center;
        var end = center;
        if (longAxis == 0)
        {
            start.X = min.X;
            end.X = max.X;
        }
        else if (longAxis == 1)
        {
            start.Y = min.Y;
            end.Y = max.Y;
        }
        else
        {
            start.Z = min.Z;
            end.Z = max.Z;
        }

        reporter.Info(
            $"[{label}] attachment '{resolved.Ammo.Name}' on node '{resolved.Node}' (window [{resolved.StartMilliseconds.ToString(CultureInfo.InvariantCulture)}.." +
            $"{resolved.EndMilliseconds.ToString(CultureInfo.InvariantCulture)}] ms, full clip): K quaternion " +
            $"({node.Rotation.X.ToString("0.####", CultureInfo.InvariantCulture)}, {node.Rotation.Y.ToString("0.####", CultureInfo.InvariantCulture)}, " +
            $"{node.Rotation.Z.ToString("0.####", CultureInfo.InvariantCulture)}, {node.Rotation.W.ToString("0.####", CultureInfo.InvariantCulture)}), " +
            $"local bounds extents ({extent.X.ToString("0.###", CultureInfo.InvariantCulture)}, {extent.Y.ToString("0.###", CultureInfo.InvariantCulture)}, " +
            $"{extent.Z.ToString("0.###", CultureInfo.InvariantCulture)}) source units at bind scale 1, long axis " +
            (longAxis == 0 ? "X" : longAxis == 1 ? "Y" : "Z") + ", grip bone index " + gripIndex.ToString(CultureInfo.InvariantCulture) + ".");

        return new RiseOfLegendsBhaProofAttachment(
            resolved.Ammo.Name,
            resolved.Node,
            resolved.StartMilliseconds,
            resolved.EndMilliseconds,
            node.Rotation,
            gripIndex,
            model,
            imported,
            localBounds,
            start,
            end);
    }

    /// <summary>Per-pose world matrix: K, then the posed node's model-space transform, then the unit world.</summary>
    public Matrix4x4 WorldFor(Matrix4x4 posedNodeModelSpace, Matrix4x4 unitWorld)
    {
        return Matrix4x4.CreateFromQuaternion(AttachRotation) * posedNodeModelSpace * unitWorld;
    }

    public Vector3 LongAxisWorldStart(Matrix4x4 attachmentWorld)
    {
        return Vector3.Transform(LongAxisLocalStart, attachmentWorld);
    }

    public Vector3 LongAxisWorldEnd(Matrix4x4 attachmentWorld)
    {
        return Vector3.Transform(LongAxisLocalEnd, attachmentWorld);
    }

    public static float DistancePointSegment(Vector3 point, Vector3 segmentStart, Vector3 segmentEnd)
    {
        var segment = segmentEnd - segmentStart;
        var lengthSquared = segment.LengthSquared();
        var t = lengthSquared == 0f ? 0f : Math.Clamp(Vector3.Dot(point - segmentStart, segment) / lengthSquared, 0f, 1f);
        return Vector3.Distance(point, segmentStart + (segment * t));
    }

    private static Bh3LegendsFile? ReadTargetBones(string modelPath, FileSystem rolFileSystem, ITestHarnessReporter reporter, string label)
    {
        var entry = rolFileSystem.GetFile(modelPath);
        if (entry is null)
        {
            reporter.Error($"[{label}] attachment node lookup failed: model '{modelPath}' is missing from the Rise of Legends file system.");
            return null;
        }

        using var stream = entry.Open();
        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        try
        {
            return Bh3LegendsFile.Read(buffered.ToArray(), modelPath);
        }
        catch (Exception exception) when (exception is BigHugeGamesChunkException or InvalidDataException or NotSupportedException)
        {
            reporter.Error($"[{label}] attachment node lookup failed reading '{modelPath}': {exception.GetType().Name}: {exception.Message}");
            return null;
        }
    }

    private static void Report(ExternalImportDiagnostics source, ITestHarnessReporter reporter, string label, string stage)
    {
        foreach (var diagnostic in source.Entries)
        {
            reporter.Info(
                $"[{label}] {stage} {diagnostic.Status} {diagnostic.Reason} {diagnostic.Path}" +
                (diagnostic.Slot is null ? string.Empty : $" slot {diagnostic.Slot}"));
        }
    }
}
