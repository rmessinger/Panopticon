using System;
using System.IO;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.IO;

namespace Panopticon.Tests.Data.WarBuilder;

internal static class WarBuilderRiseOfLegendsInstall
{
    public const string PathEnvironmentVariable = "RISE_OF_LEGENDS_PATH";
    private static readonly string Root = string.Empty;
    private static readonly string SkipReason = string.Empty;

    static WarBuilderRiseOfLegendsInstall()
    {
        var candidate = Environment.GetEnvironmentVariable(PathEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(candidate))
        {
            SkipReason = $"Rise of Legends install not configured. Set {PathEnvironmentVariable}.";
            return;
        }

        try
        {
            if (!Directory.Exists(candidate) || !RiseOfLegendsDefinition.Instance.Probe(candidate))
            {
                SkipReason = $"'{candidate}' ({PathEnvironmentVariable}) is not a valid Rise of Legends install.";
                return;
            }

            Root = candidate;
        }
        catch (Exception exception)
        {
            SkipReason = $"Probing '{candidate}' failed: {exception.GetType().Name}: {exception.Message}";
        }
    }

    public static bool TryGetRoot(out string root, out string skipReason)
    {
        root = Root;
        skipReason = SkipReason;
        return Root.Length > 0;
    }

    public static string GetRoot() => TryGetRoot(out var root, out var reason)
        ? root
        : throw new InvalidOperationException(reason);

    public static DiskFileSystem CreateDiskFileSystem() => new(GetRoot());
    public static WarBuilderBigFileSystem CreateBigFileSystem() => new(GetRoot());
}
