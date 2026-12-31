#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using Panopticon.FileFormats.W3d;
using Panopticon.IO;

namespace Panopticon.Content.Importing.W3d;

/// <summary>
/// Opens and parses one W3D file for the importers. A file that fails to parse is logged and
/// reported as unreadable so the caller treats it like a missing file. Parse diagnostics of a
/// file that parses are logged as warnings.
/// </summary>
internal static class W3dFileReader
{
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    public static bool TryRead(FileSystemEntry entry, [NotNullWhen(true)] out W3dFile? file)
    {
        using var entryStream = entry.Open();

        W3dFile parsed;
        try
        {
            parsed = W3dFile.FromStream(entryStream, entry.FilePath);
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException or NotSupportedException)
        {
            Logger.Warn($"W3D100 {entry.FilePath}: {exception.Message}");
            file = null;
            return false;
        }

        foreach (var diagnostic in parsed.Diagnostics)
        {
            Logger.Warn(
                $"{entry.FilePath}: {diagnostic.Code} {diagnostic.Message} " +
                $"(chunk {diagnostic.ChunkPath}, offset {diagnostic.Offset})");
        }

        file = parsed;
        return true;
    }
}
