using System;
using System.Collections.Generic;
using System.IO;

namespace Panopticon.Tests.Tools.GeoImport;

internal static class GeoImportCaptureEvidence
{
    internal const string PublishEnvironmentVariable = "PANOPTICON_PUBLISH_GEOIMPORT_CAPTURES";
    internal const string ViewerRoot = "/mnt/pit2/Network Storage/temp";

    internal static void RequireTexturedFrame(byte[] bgra, string captureName)
    {
        if (bgra.Length == 0 || bgra.Length % 4 != 0)
        {
            throw new InvalidDataException($"{captureName}: invalid BGRA frame data.");
        }

        var colors = new HashSet<int>();
        for (var index = 0; index < bgra.Length; index += 4)
        {
            var blue = bgra[index];
            var green = bgra[index + 1];
            var red = bgra[index + 2];
            colors.Add((red << 16) | (green << 8) | blue);
        }

        if (colors.Count <= 32)
        {
            throw new InvalidDataException($"{captureName}: untextured frame ({colors.Count} distinct RGB colours).");
        }
    }

    internal static string CreateRunRoot(string topic) =>
        Path.Combine(Path.GetTempPath(), "opencode", topic, Guid.NewGuid().ToString("N"));

    internal static bool IsPublicationEnabled() =>
        string.Equals(Environment.GetEnvironmentVariable(PublishEnvironmentVariable), "1", StringComparison.Ordinal);

    internal static void DeleteDirectoryPreservingFailure(string path, Exception? priorFailure)
    {
        CleanupPreservingFailure(() =>
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }, priorFailure);
    }

    internal static void CleanupPreservingFailure(Action cleanup, Exception? priorFailure)
    {
        try
        {
            cleanup();
        }
        catch (Exception cleanupFailure) when (priorFailure is not null)
        {
            Console.WriteLine($"temporary cleanup failed while preserving test failure: {cleanupFailure.Message}");
        }
    }

    internal static bool PublishFile(string source, string directory, string fileName)
    {
        Directory.CreateDirectory(directory);
        var destination = Path.Combine(directory, fileName);
        try
        {
            using var input = File.OpenRead(source);
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
            return true;
        }
        catch (IOException exception) when (
            File.Exists(destination)
            && (exception.HResult & 0xFFFF) is 17 or 80 or 183)
        {
            return false;
        }
    }

    internal static bool PublishIfEnabled(bool enabled, string source, string directory, string fileName) =>
        enabled && PublishFile(source, directory, fileName);
}
