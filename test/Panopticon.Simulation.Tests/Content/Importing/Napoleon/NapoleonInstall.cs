using System;
using System.IO;
using Panopticon.IO;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>
/// Resolves the NAPOLEON: Total War install for Interactive tests. NAPOLEON_TOTAL_WAR_PATH names the install
/// root that holds the data directory with the .pack files.
/// </summary>
internal static class NapoleonInstall
{
    public const string PathEnvironmentVariable = "NAPOLEON_TOTAL_WAR_PATH";

    public static bool TryGetDataDirectory(out string dataDirectory, out string skipReason)
    {
        var root = Environment.GetEnvironmentVariable(PathEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(root))
        {
            dataDirectory = string.Empty;
            skipReason = $"NAPOLEON: Total War install not configured. Set {PathEnvironmentVariable} to the install root containing data.";
            return false;
        }

        dataDirectory = Path.Combine(root, "data");
        if (!Directory.Exists(dataDirectory))
        {
            skipReason = $"NAPOLEON: Total War data directory not found at '{dataDirectory}' ({PathEnvironmentVariable}).";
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
