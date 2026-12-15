#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Maps;

namespace Panopticon.Simulation.GeneratedBuildings;

/// <summary>A lattice cell whose runtime masks changed. Impassable and Unbuildable hold the cell's state after the change.</summary>
internal readonly record struct FootprintCellChange(int X, int Y, bool Impassable, bool Unbuildable);

/// <summary>
/// Runtime mask state of generated building footprints. The package writes the final masks (buildings included) and the
/// non-building baseline. A cell a building claims is blocked while any live building claims it and otherwise takes its
/// baseline bits, so destroying the last claimant restores the cell's non-building state. Which buildings are live is the
/// only input that changes, so restore recomputes the state from the live set instead of persisting it.
/// </summary>
internal sealed class GeneratedBuildingFootprints
{
    private const byte ImpassableBit = (byte)MapMaskFlags.Impassable;

    private const byte UnbuildableBit = (byte)MapMaskFlags.Unbuildable;

    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    private readonly int _width;

    private readonly byte[] _final;

    private readonly byte[] _baseline;

    private readonly byte[] _applied;

    private readonly int[] _claims;

    private readonly Dictionary<string, int[]> _cellsBySource;

    private readonly int[] _claimedCells;

    private readonly HashSet<string> _live = new(StringComparer.Ordinal);

    private GeneratedBuildingFootprints(int width, byte[] final, byte[] baseline, Dictionary<string, int[]> cellsBySource, int[] claimedCells)
    {
        _width = width;
        _final = final;
        _baseline = baseline;
        _applied = (byte[])final.Clone();
        _claims = new int[final.Length];
        _cellsBySource = cellsBySource;
        _claimedCells = claimedCells;

        // Every building is live when the map loads; the claims are counted before any destruction.
        Synchronize(cellsBySource.Keys);
    }

    /// <summary>Whether a cell is impassable in the current runtime state.</summary>
    public bool IsImpassable(int x, int y) => (_applied[Index(x, y)] & ImpassableBit) != 0;

    /// <summary>Whether a cell is unbuildable in the current runtime state. Nothing reads this yet; it tracks the state for a placement consumer.</summary>
    public bool IsUnbuildable(int x, int y) => (_applied[Index(x, y)] & UnbuildableBit) != 0;

    /// <summary>
    /// Builds the state from the package masks, or returns null when the package cannot attribute its footprints: the layer carries no
    /// baseline masks (version 4 and older), or a building carries no claimed cells. The reason is logged once per load.
    /// </summary>
    public static GeneratedBuildingFootprints? TryCreate(MapInterchange model, IReadOnlyList<GeneratedBuilding> buildings)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(buildings);

        var width = model.Layout.LatticeWidth;
        var height = model.Layout.LatticeHeight;

        if (model.Layout.Chunks.Any(chunk => chunk.BaselineMasks is null))
        {
            Logger.Warn("Generated building footprints stay blocked when destroyed: the map carries no baseline masks (package version predates 5).");
            return null;
        }

        if (buildings.FirstOrDefault(building => building.ClaimedCells is null) is { } unattributed)
        {
            Logger.Warn($"Generated building footprints stay blocked when destroyed: building '{unattributed.SourceId}/{unattributed.FeatureId}' has no claimed cells.");
            return null;
        }

        var final = new byte[width * height];
        var baseline = new byte[width * height];
        foreach (var chunk in model.Layout.Chunks)
        {
            CopyCore(chunk.Masks!.Flags, chunk.Key, width, height, final);
            CopyCore(chunk.BaselineMasks!.Flags, chunk.Key, width, height, baseline);
        }

        var cellsBySource = new Dictionary<string, int[]>(StringComparer.Ordinal);
        var claimed = new SortedSet<int>();
        foreach (var building in buildings)
        {
            var cells = new SortedSet<int>();
            foreach (var cell in building.ClaimedCells!)
            {
                if (cell.X < 0 || cell.Y < 0 || cell.X >= width || cell.Y >= height)
                {
                    throw new InvalidDataException($"Building '{building.SourceId}/{building.FeatureId}' claims cell ({cell.X}, {cell.Y}) outside the {width} x {height} lattice.");
                }

                cells.Add((cell.Y * width) + cell.X);
            }

            var identity = GeneratedBuildingObjects.IdentityOf(building);
            cellsBySource[identity] = cells.ToArray();
            claimed.UnionWith(cells);
        }

        return new GeneratedBuildingFootprints(width, final, baseline, cellsBySource, claimed.ToArray());
    }

    /// <summary>Marks a destroyed building's claims released. Returns the cells whose state changed; empty when the building was not live.</summary>
    public IReadOnlyList<FootprintCellChange> Release(string sourceId)
    {
        if (!_live.Remove(sourceId) || !_cellsBySource.TryGetValue(sourceId, out var cells))
        {
            return [];
        }

        foreach (var cell in cells)
        {
            _claims[cell]--;
        }

        return Recompute(cells);
    }

    /// <summary>
    /// Recomputes every claimed cell from the live set. Used after a save restore, where the live set may differ from the one
    /// the state was last updated with. Returns the cells whose state changed relative to the current runtime state.
    /// </summary>
    public IReadOnlyList<FootprintCellChange> Synchronize(IEnumerable<string> liveSourceIds)
    {
        ArgumentNullException.ThrowIfNull(liveSourceIds);

        Array.Clear(_claims);
        _live.Clear();
        foreach (var sourceId in liveSourceIds)
        {
            if (!_cellsBySource.TryGetValue(sourceId, out var cells) || !_live.Add(sourceId))
            {
                continue;
            }

            foreach (var cell in cells)
            {
                _claims[cell]++;
            }
        }

        return Recompute(_claimedCells);
    }

    /// <summary>Whether a building's claims are currently counted.</summary>
    public bool IsLive(string sourceId) => _live.Contains(sourceId);

    private IReadOnlyList<FootprintCellChange> Recompute(IEnumerable<int> cells)
    {
        var changes = new List<FootprintCellChange>();
        foreach (var cell in cells.Distinct().OrderBy(index => index))
        {
            var desired = _claims[cell] > 0 ? _final[cell] : _baseline[cell];
            if (desired == _applied[cell])
            {
                continue;
            }

            _applied[cell] = desired;
            changes.Add(new FootprintCellChange(
                cell % _width,
                cell / _width,
                (desired & ImpassableBit) != 0,
                (desired & UnbuildableBit) != 0));
        }

        return changes;
    }

    private int Index(int x, int y) => (y * _width) + x;

    private static void CopyCore(IReadOnlyList<byte> flags, ChunkKey key, int width, int height, byte[] target)
    {
        var originX = key.Cx * MapChunkGeometry.IntervalsPerChunkAxis;
        var originY = key.Cy * MapChunkGeometry.IntervalsPerChunkAxis;
        var coreWidth = Math.Min(MapChunkGeometry.CorePointsPerAxis, width - originX);
        var coreHeight = Math.Min(MapChunkGeometry.CorePointsPerAxis, height - originY);

        for (var j = 0; j < coreHeight; j++)
        {
            for (var i = 0; i < coreWidth; i++)
            {
                target[((originY + j) * width) + originX + i] = flags[(j * coreWidth) + i];
            }
        }
    }
}
