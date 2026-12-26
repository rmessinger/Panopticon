using System;
using System.IO;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

/// <summary>
/// Resolves the Total War: THREE KINGDOMS install for opt-in tests. THREE_KINGDOMS_PATH names the
/// install root that holds the data directory with the .pack files.
/// </summary>
internal static class ThreeKingdomsInstall
{
    public const string PathEnvironmentVariable = "THREE_KINGDOMS_PATH";

    public static bool TryGetDataDirectory(out string dataDirectory, out string skipReason)
    {
        var root = Environment.GetEnvironmentVariable(PathEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(root))
        {
            dataDirectory = string.Empty;
            skipReason = $"THREE KINGDOMS install not configured. Set {PathEnvironmentVariable} to the install root containing data.";
            return false;
        }

        dataDirectory = Path.Combine(root, "data");
        if (!Directory.Exists(dataDirectory))
        {
            skipReason = $"THREE KINGDOMS data directory not found at '{dataDirectory}' ({PathEnvironmentVariable}).";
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
}
