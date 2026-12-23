using System;
using System.IO;
using Panopticon.IO;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Resolves the SHOGUN 2 Complete Edition install for Interactive tests. SHOGUN2_PATH names the
/// install root that holds the data directory with the .pack files.
/// </summary>
internal static class Shogun2Install
{
    public const string PathEnvironmentVariable = "SHOGUN2_PATH";

    public static bool TryGetDataDirectory(out string dataDirectory, out string skipReason)
    {
        var root = Environment.GetEnvironmentVariable(PathEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(root))
        {
            dataDirectory = string.Empty;
            skipReason = $"SHOGUN 2 install not configured. Set {PathEnvironmentVariable} to the install root containing data.";
            return false;
        }

        dataDirectory = Path.Combine(root, "data");
        if (!Directory.Exists(dataDirectory))
        {
            skipReason = $"SHOGUN 2 data directory not found at '{dataDirectory}' ({PathEnvironmentVariable}).";
            return false;
        }

        skipReason = string.Empty;
        return true;
    }

    public static string GetDataDirectory()
    {
        if (!TryGetDataDirectory(out var dataDirectory, out var skipReason))
        {
            throw new InvalidOperationException(skipReason);
        }

        return dataDirectory;
    }

    public static PackFileSystem CreateFileSystem()
    {
        return new PackFileSystem(GetDataDirectory());
    }
}
