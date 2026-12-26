using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

internal static class SedanOmittedMaskProof
{
    internal sealed record Cell(int X, int Y);

    internal sealed record TransitionResult(int FreedCells, IReadOnlyDictionary<string, int> FreedByTransition, int DrawnClaims);

    internal static void AssertBaselineMatches(byte[] payloadBaseline, byte[] packageBaseline)
    {
        ArgumentNullException.ThrowIfNull(payloadBaseline);
        ArgumentNullException.ThrowIfNull(packageBaseline);
        if (payloadBaseline.Length != packageBaseline.Length)
        {
            throw new InvalidDataException("Payload and package non-building baseline masks have different dimensions.");
        }

        for (var index = 0; index < payloadBaseline.Length; index++)
        {
            if (payloadBaseline[index] != packageBaseline[index])
            {
                throw new InvalidDataException($"Payload and package non-building baseline masks differ at cell {index}.");
            }
        }
    }

    internal static HashSet<int> EligibleFreedCells(
        IReadOnlySet<int> omittedFootprintCells,
        IReadOnlySet<int> drawnClaims,
        byte[] oldMasks,
        byte[] baselineMasks)
    {
        ArgumentNullException.ThrowIfNull(omittedFootprintCells);
        ArgumentNullException.ThrowIfNull(drawnClaims);
        ArgumentNullException.ThrowIfNull(oldMasks);
        ArgumentNullException.ThrowIfNull(baselineMasks);
        if (oldMasks.Length != baselineMasks.Length)
        {
            throw new InvalidDataException("Source final and non-building baseline mask lengths differ.");
        }

        if (omittedFootprintCells.Any(index => (uint)index >= (uint)oldMasks.Length)
            || drawnClaims.Any(index => (uint)index >= (uint)oldMasks.Length))
        {
            throw new InvalidDataException("A source footprint or drawn claim is outside the mask lattice.");
        }

        return omittedFootprintCells
            .Where(index => !drawnClaims.Contains(index)
                && oldMasks[index] == 3
                && oldMasks[index] != baselineMasks[index])
            .ToHashSet();
    }

    internal static byte[] NormalizeBlendTileData(byte[] bytes, int width, int height, IReadOnlySet<int> freedCells)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(freedCells);
        var result = (byte[])bytes.Clone();
        var impassabilityOffset = ImpassabilityOffset(width, height);
        if (result.Length < impassabilityOffset + (((width + 7) / 8) * height)
            || ReadUInt16(result, 0) != 8
            || ReadUInt32(result, 2) != result.Length - 6
            || ReadUInt32(result, 6) != (uint)(width * height))
        {
            throw new InvalidDataException("BlendTileData is not the expected version 8 layout or has inconsistent dimensions.");
        }

        foreach (var cellIndex in freedCells)
        {
            if ((uint)cellIndex >= (uint)(width * height))
            {
                throw new InvalidDataException($"Omitted cell index {cellIndex} is outside BlendTileData.");
            }

            var y = cellIndex / width;
            var x = cellIndex % width;
            result[impassabilityOffset + (y * ((width + 7) / 8)) + (x / 8)] |= (byte)(1 << (x % 8));
        }

        return result;
    }

    internal static SortedDictionary<string, byte[]> NormalizeMembers(
        IReadOnlyDictionary<string, byte[]> members,
        int width,
        int height,
        int chunksX,
        int chunksY,
        IReadOnlySet<int> freedCells)
    {
        var normalized = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (path, bytes) in members)
        {
            normalized.Add(path, (byte[])bytes.Clone());
        }

        var foundMaskMembers = 0;
        for (var cy = 0; cy < chunksY; cy++)
        {
            for (var cx = 0; cx < chunksX; cx++)
            {
                var path = $"layers/masks_{cx}_{cy}.bin";
                if (!normalized.TryGetValue(path, out var mask))
                {
                    throw new InvalidDataException($"The scoped package has no mask member '{path}'.");
                }

                foundMaskMembers++;

                var chunkWidth = Math.Min(129, width - (cx * 128));
                var chunkHeight = Math.Min(129, height - (cy * 128));
                if (chunkWidth <= 0 || chunkHeight <= 0 || mask.Length != chunkWidth * chunkHeight)
                {
                    throw new InvalidDataException($"Mask member '{path}' does not match its chunk dimensions.");
                }

                for (var localY = 0; localY < chunkHeight; localY++)
                {
                    for (var localX = 0; localX < chunkWidth; localX++)
                    {
                        var globalX = (cx * 128) + localX;
                        var globalY = (cy * 128) + localY;
                        if (freedCells.Contains((globalY * width) + globalX))
                        {
                            mask[(localY * chunkWidth) + localX] = 3;
                        }
                    }
                }
            }
        }

        if (foundMaskMembers != chunksX * chunksY)
        {
            throw new InvalidDataException("The scoped package mask inventory is incomplete.");
        }

        var blendPath = "retained/BlendTileData.bin";
        if (!normalized.TryGetValue(blendPath, out var blend))
        {
            throw new InvalidDataException("The scoped package has no retained BlendTileData.");
        }

        normalized[blendPath] = NormalizeBlendTileData(blend, width, height, freedCells);
        return normalized;
    }

    internal static TransitionResult ValidateTransitions(
        int width,
        int height,
        IReadOnlySet<int> freedCells,
        IReadOnlySet<int> drawnClaims,
        byte[] oldMasks,
        byte[] actualMasks,
        byte[] baselineMasks,
        byte[] blendTileData,
        IReadOnlySet<int>? requiredBlockedClaims = null)
    {
        ArgumentNullException.ThrowIfNull(freedCells);
        ArgumentNullException.ThrowIfNull(drawnClaims);
        var length = checked(width * height);
        if (width <= 0 || height <= 0 || oldMasks.Length != length || actualMasks.Length != length || baselineMasks.Length != length)
        {
            throw new InvalidDataException("Mask dimensions or lengths do not match the declared lattice.");
        }

        var impassabilityOffset = ImpassabilityOffset(width, height);
        if (blendTileData.Length < impassabilityOffset + (((width + 7) / 8) * height)
            || ReadUInt16(blendTileData, 0) != 8)
        {
            throw new InvalidDataException("BlendTileData passability layout does not match the lattice.");
        }

        if (ReadUInt32(blendTileData, 2) != blendTileData.Length - 6
            || ReadUInt32(blendTileData, 6) != (uint)length)
        {
            throw new InvalidDataException("BlendTileData asset length or tile count does not match the lattice.");
        }

        var transitions = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var index in freedCells)
        {
            if ((uint)index >= (uint)length)
            {
                throw new InvalidDataException($"Freed cell index {index} is outside the lattice.");
            }

            if (drawnClaims.Contains(index))
            {
                throw new InvalidDataException($"Freed cell {index} overlaps a drawn building claim.");
            }

            if (actualMasks[index] != baselineMasks[index])
            {
                throw new InvalidDataException($"Freed cell {index} actual={actualMasks[index]} source={oldMasks[index]} baseline={baselineMasks[index]} drawn={drawnClaims.Contains(index)}.");
            }

            if (oldMasks[index] != 3 || oldMasks[index] == baselineMasks[index])
            {
                throw new InvalidDataException($"Freed cell {index} is not an omitted impassable cell that differs from baseline.");
            }

            var transition = $"{oldMasks[index]}->{baselineMasks[index]}";
            transitions[transition] = transitions.GetValueOrDefault(transition) + 1;
        }

        for (var index = 0; index < length; index++)
        {
            var expected = freedCells.Contains(index) ? baselineMasks[index] : oldMasks[index];
            if (actualMasks[index] != expected)
            {
                throw new InvalidDataException($"Actual mask cell {index} is {actualMasks[index]}, source final is {oldMasks[index]}, baseline is {baselineMasks[index]}, drawn={drawnClaims.Contains(index)}, freed={freedCells.Contains(index)}.");
            }
        }

        foreach (var index in drawnClaims)
        {
            if ((uint)index >= (uint)length)
            {
                throw new InvalidDataException($"Drawn claim index {index} is outside the lattice.");
            }
        }

        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = (y * width) + x;
                var bit = (blendTileData[impassabilityOffset + (y * ((width + 7) / 8)) + (x / 8)] & (1 << (x % 8))) != 0;
                if (bit != ((actualMasks[index] & 1) != 0))
                {
                    throw new InvalidDataException($"BlendTileData impassability disagrees with mask cell {index}.");
                }
            }
        }

        foreach (var index in requiredBlockedClaims ?? new HashSet<int>())
        {
            if (!drawnClaims.Contains(index) || actualMasks[index] != 3)
            {
                throw new InvalidDataException($"Required drawn claim {index} is not blocked in the actual masks.");
            }
        }

        if (freedCells.Count == 0)
        {
            throw new InvalidDataException("The omitted-footprint set is empty.");
        }

        return new TransitionResult(freedCells.Count, transitions, drawnClaims.Count);
    }

    internal static SortedDictionary<string, string[]> ParseOmissionInvocations(string cliLog, IReadOnlyList<string> packagePaths)
    {
        ArgumentNullException.ThrowIfNull(cliLog);
        ArgumentNullException.ThrowIfNull(packagePaths);
        var result = new SortedDictionary<string, string[]>(StringComparer.Ordinal);
        string? currentPackage = null;
        var currentIds = new List<string>();
        foreach (var line in cliLog.Split('\n'))
        {
            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                if (currentPackage is not null)
                {
                    AddInvocation(result, currentPackage, currentIds);
                }

                currentPackage = packagePaths.SingleOrDefault(path =>
                    line.Contains(" geoimport package ", StringComparison.Ordinal)
                    && line.Contains($"--out {path} ", StringComparison.Ordinal));
                currentIds = [];
                continue;
            }

            if (currentPackage is null || !line.Contains("diagnostic: GEO-PKG-046:", StringComparison.Ordinal))
            {
                continue;
            }

            var marker = "GEO-PKG-046: Omitted building '";
            var markerIndex = line.IndexOf(marker, StringComparison.Ordinal);
            if (markerIndex < 0)
            {
                throw new InvalidDataException("GEO-PKG-046 output omitted the building identity.");
            }

            var idStart = markerIndex + marker.Length;
            var idEnd = line.IndexOf('\'', idStart);
            if (idEnd < 0)
            {
                throw new InvalidDataException("GEO-PKG-046 output omitted the building identity.");
            }

            currentIds.Add(line[idStart..idEnd]);
        }

        if (currentPackage is not null)
        {
            AddInvocation(result, currentPackage, currentIds);
        }

        if (result.Count != packagePaths.Count || packagePaths.Any(path => !result.ContainsKey(path)))
        {
            throw new InvalidDataException("The CLI receipt does not contain one package diagnostic invocation for every package.");
        }

        var first = result.Values.First();
        if (result.Values.Any(ids => !ids.SequenceEqual(first, StringComparer.Ordinal)))
        {
            throw new InvalidDataException("GEO-PKG-046 omission identities differ between package invocations.");
        }

        return result;
    }

    private static void AddInvocation(SortedDictionary<string, string[]> result, string package, List<string> ids)
    {
        var ordered = ids.Order(StringComparer.Ordinal).ToArray();
        if (ordered.Length != ordered.Distinct(StringComparer.Ordinal).Count())
        {
            throw new InvalidDataException($"GEO-PKG-046 repeats an omission identity in package invocation '{package}'.");
        }

        result.Add(package, ordered);
    }

    private static int ImpassabilityOffset(int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw new InvalidDataException("BlendTileData dimensions must be positive.");
        }

        return checked(10 + (width * height * 8));
    }

    private static ushort ReadUInt16(byte[] bytes, int offset) => (ushort)(bytes[offset] | (bytes[offset + 1] << 8));

    private static uint ReadUInt32(byte[] bytes, int offset) =>
        (uint)(bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16) | (bytes[offset + 3] << 24));
}
