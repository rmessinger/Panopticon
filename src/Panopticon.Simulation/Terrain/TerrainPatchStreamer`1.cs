#nullable enable

using System;
using System.Collections.Generic;
using Panopticon.Mathematics;
using Panopticon.Terrain.Cdlod;

namespace Panopticon.Terrain;

public readonly record struct TerrainPatchKey(CdlodNode Node, int MorphBand, CdlodEdges Edges);

internal readonly record struct PatchGeometrySignature(
    CdlodNode Node,
    int MorphBand,
    CdlodEdges Edges,
    int NorthNeighbourBand,
    int EastNeighbourBand,
    int SouthNeighbourBand,
    int WestNeighbourBand);

public class TerrainPatchStreamer<TPatch> : IDisposable where TPatch : class
{
    public const int MorphBands = 8;
    public const int BytesPerResidentNode = 9248;

    private readonly Func<CdlodSelectedNode, int, TPatch> _createPatch;
    private readonly Action<TPatch> _releasePatch;
    private readonly Dictionary<CdlodNode, ResidentEntry> _resident = new();
    private bool _disposed;

    public int ResidentCount => _resident.Count;

    public long ResidentVertexBytes => (long)_resident.Count * BytesPerResidentNode;

    public int CreatedTotal { get; private set; }

    public int ReleasedTotal { get; private set; }

    public TerrainPatchStreamer(
        Func<CdlodSelectedNode, int, TPatch> createPatch,
        Action<TPatch> releasePatch)
    {
        ArgumentNullException.ThrowIfNull(createPatch);
        ArgumentNullException.ThrowIfNull(releasePatch);

        _createPatch = createPatch;
        _releasePatch = releasePatch;
    }

    public static int QuantizeMorphBand(float morphFactor)
    {
        var clamped = Math.Clamp(morphFactor, 0f, 1f);
        return (int)MathF.Round(clamped * MorphBands);
    }

    public static float QuantizeMorph(int band) => band / (float)MorphBands;

    public void Update(CdlodSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);
        if (_disposed)
        {
            throw new ObjectDisposedException(GetType().FullName);
        }

        var selectedNodes = selection.Nodes;

        var bandMap = new Dictionary<CdlodNode, int>(selectedNodes.Count);
        for (var i = 0; i < selectedNodes.Count; i++)
        {
            var item = selectedNodes[i];
            bandMap[item.Node] = QuantizeMorphBand(item.MorphFactor);
        }

        var desiredNodes = new HashSet<CdlodNode>(selectedNodes.Count);

        for (var i = 0; i < selectedNodes.Count; i++)
        {
            var selected = selectedNodes[i];
            desiredNodes.Add(selected.Node);

            var band = bandMap[selected.Node];

            var northBand = -1;
            var eastBand = -1;
            var southBand = -1;
            var westBand = -1;

            if (selected.CoarserEdges.HasFlag(CdlodEdges.North))
            {
                var coarseNode = TerrainPatchGeometry.GetCoarseNeighbour(selected.Node, CdlodEdges.North);
                if (bandMap.TryGetValue(coarseNode, out var b))
                {
                    northBand = b;
                }
            }

            if (selected.CoarserEdges.HasFlag(CdlodEdges.East))
            {
                var coarseNode = TerrainPatchGeometry.GetCoarseNeighbour(selected.Node, CdlodEdges.East);
                if (bandMap.TryGetValue(coarseNode, out var b))
                {
                    eastBand = b;
                }
            }

            if (selected.CoarserEdges.HasFlag(CdlodEdges.South))
            {
                var coarseNode = TerrainPatchGeometry.GetCoarseNeighbour(selected.Node, CdlodEdges.South);
                if (bandMap.TryGetValue(coarseNode, out var b))
                {
                    southBand = b;
                }
            }

            if (selected.CoarserEdges.HasFlag(CdlodEdges.West))
            {
                var coarseNode = TerrainPatchGeometry.GetCoarseNeighbour(selected.Node, CdlodEdges.West);
                if (bandMap.TryGetValue(coarseNode, out var b))
                {
                    westBand = b;
                }
            }

            var key = new TerrainPatchKey(selected.Node, band, selected.CoarserEdges);
            var signature = new PatchGeometrySignature(
                selected.Node,
                band,
                selected.CoarserEdges,
                northBand,
                eastBand,
                southBand,
                westBand);

            if (_resident.TryGetValue(selected.Node, out var existing))
            {
                if (!existing.Stale && existing.Signature == signature)
                {
                    continue;
                }

                // The replacement is built before the stale patch is retired, so the node stays drawn throughout.
                var rebuiltPatch = _createPatch(selected, band);
                CreatedTotal++;

                _releasePatch(existing.Patch);
                ReleasedTotal++;

                _resident[selected.Node] = new ResidentEntry(rebuiltPatch, key, signature);
            }
            else
            {
                var newPatch = _createPatch(selected, band);
                CreatedTotal++;
                _resident[selected.Node] = new ResidentEntry(newPatch, key, signature);
            }
        }

        List<CdlodNode>? exited = null;
        foreach (var (node, entry) in _resident)
        {
            if (!desiredNodes.Contains(node))
            {
                exited ??= new List<CdlodNode>();
                exited.Add(node);
            }
        }

        if (exited != null)
        {
            for (var i = 0; i < exited.Count; i++)
            {
                var node = exited[i];
                var entry = _resident[node];
                _resident.Remove(node);
                _releasePatch(entry.Patch);
                ReleasedTotal++;
            }
        }
    }

    /// <summary>
    /// Flags resident nodes at any level whose footprint intersects the lattice bounds. Flagged patches stay
    /// resident and drawn until <see cref="Update"/> builds their replacement.
    /// </summary>
    public void MarkStaleIntersecting(Rectangle latticeBounds, int latticeWidth, int latticeHeight)
    {
        List<CdlodNode>? stale = null;
        foreach (var (node, entry) in _resident)
        {
            if (!entry.Stale && Overlaps(node.ClippedExtent(latticeWidth, latticeHeight), latticeBounds))
            {
                stale ??= new List<CdlodNode>();
                stale.Add(node);
            }
        }

        if (stale == null)
        {
            return;
        }

        for (var i = 0; i < stale.Count; i++)
        {
            _resident[stale[i]] = _resident[stale[i]] with { Stale = true };
        }
    }

    private static bool Overlaps(Rectangle extent, Rectangle bounds) =>
        extent.Left < bounds.Right &&
        bounds.Left < extent.Right &&
        extent.Top < bounds.Bottom &&
        bounds.Top < extent.Bottom;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var entry in _resident.Values)
        {
            _releasePatch(entry.Patch);
            ReleasedTotal++;
        }

        _resident.Clear();
    }

    private readonly record struct ResidentEntry(TPatch Patch, TerrainPatchKey Key, PatchGeometrySignature Signature, bool Stale = false);
}
