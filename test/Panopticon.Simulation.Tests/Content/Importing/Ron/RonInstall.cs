using System;
using System.IO;
using Panopticon.Content.Importing.Ron;
using Panopticon.IO;

namespace Panopticon.Tests.Content.Importing.Ron;

/// <summary>
/// Resolves the installed Rise of Nations root for Interactive tests. RON_PATH names the install
/// root that must hold <c>Data/current_version.xml</c> and an <c>art</c> directory, the same
/// markers <see cref="RonDefinition"/> probes. Discovery never throws: an unset, absent, or
/// invalid root yields a skip reason. The verdict is cached because the environment is fixed for
/// the run (the "Ron install" collection serializes any mutation) and probing walks the whole
/// install tree.
/// </summary>
internal static class RonInstall
{
    public const string PathEnvironmentVariable = "RON_PATH";

    private static readonly string Root = string.Empty;
    private static readonly string SkipReason = string.Empty;

    static RonInstall()
    {
        var candidate = Environment.GetEnvironmentVariable(PathEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(candidate))
        {
            SkipReason = $"Rise of Nations install not configured. Set {PathEnvironmentVariable} to the install root containing Data/current_version.xml and art.";
            return;
        }

        if (!Directory.Exists(candidate))
        {
            SkipReason = $"Rise of Nations install root not found at '{candidate}' ({PathEnvironmentVariable}).";
            return;
        }

        try
        {
            if (!RonDefinition.Instance.Probe(candidate))
            {
                SkipReason = $"'{candidate}' ({PathEnvironmentVariable}) is not a Rise of Nations install: the Data/current_version.xml marker and an art directory must resolve case-insensitively.";
                return;
            }
        }
        catch (Exception exception)
        {
            SkipReason = $"Probing '{candidate}' ({PathEnvironmentVariable}) failed: {exception.GetType().Name}: {exception.Message}";
            return;
        }

        Root = candidate;
    }

    public static bool TryGetRoot(out string root, out string skipReason)
    {
        root = Root;
        skipReason = SkipReason;
        return Root.Length > 0;
    }

    public static string GetRoot()
    {
        if (!TryGetRoot(out var root, out var skipReason))
        {
            throw new InvalidOperationException(skipReason);
        }

        return root;
    }

    public static DiskFileSystem CreateFileSystem()
    {
        return new DiskFileSystem(GetRoot());
    }

    public static RonUnitCatalog CreateCatalog()
    {
        return new RonUnitCatalog(CreateFileSystem());
    }
}
