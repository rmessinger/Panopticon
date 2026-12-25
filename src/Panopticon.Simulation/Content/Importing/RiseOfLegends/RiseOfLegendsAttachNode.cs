#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.FileFormats.BigHugeGames;

namespace Panopticon.Content.Importing.RiseOfLegends;

/// <summary>
/// Locates one attachment node bone on a target BH3 skeleton and returns its
/// attach factor K: the rotation R of the node's stored BH3 quaternion through
/// the <see cref="RiseOfLegendsCoordinates"/> Y-reflection boundary, the
/// inverse of the node's imported bind rotation. Attach rule (inferred from
/// the data, verified by hand contact on installed clips in two authoring
/// conventions): <c>attachmentWorld = K * nodeAbsolute</c> with zero
/// translation offset, so an attachment model imported at bind scale 1 lands
/// on the node with its stored orientation. K is identity for hand-child
/// nodes (stored q identity, for example assassin and imp_musk_lod_2/3) and
/// a cyclic axis permutation for root-parented nodes (imp_musk_lod_0/1 grip0
/// stored q (-0.5, -0.5, -0.5, 0.5)). The name match is case-insensitive
/// over the preorder bones; a node the skeleton lacks diagnoses
/// <see cref="NodeMissingReason"/> and returns null, never a substitute.
/// </summary>
internal static class RiseOfLegendsAttachNodeResolver
{
    public const string NodeMissingReason = "attachment_node_missing";

    /// <summary>
    /// Resolves the named node: the first case-insensitive preorder match and
    /// its K rotation (stored quaternion normalized in double precision and
    /// reflected once through the <see cref="RiseOfLegendsCoordinates"/>
    /// boundary, so the placement composes entirely in engine space).
    /// </summary>
    public static RiseOfLegendsAttachNode? Resolve(
        IReadOnlyList<Bh3LegendsBone> bones,
        string nodeName,
        ExternalImportDiagnostics? diagnostics = null,
        string? path = null,
        string? unitKey = null)
    {
        ArgumentNullException.ThrowIfNull(bones);

        ArgumentException.ThrowIfNullOrEmpty(nodeName);

        for (var i = 0; i < bones.Count; i++)
        {
            if (string.Equals(bones[i].Name, nodeName, StringComparison.OrdinalIgnoreCase))
            {
                return new RiseOfLegendsAttachNode(i, RiseOfLegendsCoordinates.TransformRotation(NormalizeStored(bones[i].LocalRotation)));
            }
        }

        diagnostics?.Add(
            ExternalImportStatus.ImportedWithDiagnostics,
            NodeMissingReason,
            path,
            unitKey,
            nodeName);
        return null;
    }

    /// <summary>Stored quaternion normalized in double precision, the converter's convention without conjugation.</summary>
    private static Quaternion NormalizeStored(Quaternion stored)
    {
        double x = stored.X, y = stored.Y, z = stored.Z, w = stored.W;
        var norm = Math.Sqrt((x * x) + (y * y) + (z * z) + (w * w));
        return new Quaternion((float)(x / norm), (float)(y / norm), (float)(z / norm), (float)(w / norm));
    }
}

/// <summary>
/// One resolved attachment node: the preorder bone index of the named node
/// and its K rotation, the stored BH3 quaternion of the bone on the skeleton
/// in use.
/// </summary>
/// <param name="BoneIndex">Preorder bone index; the binding key of the skeleton.</param>
/// <param name="Rotation">K = R(stored bind quaternion) through the
/// RiseOfLegendsCoordinates boundary; pure rotation, no translation offset.</param>
internal sealed record RiseOfLegendsAttachNode(int BoneIndex, Quaternion Rotation);
