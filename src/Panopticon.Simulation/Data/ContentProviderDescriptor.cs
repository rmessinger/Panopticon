#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Units;
using Panopticon.IO;

namespace Panopticon.Data;

[Flags]
public enum ContentProviderCapabilities
{
    None = 0,
    Models = 1,
    Maps = 2,
    Rules = 4,
}

public sealed record ContentProviderProbeResult(bool IsValid, IReadOnlyList<string> Missing)
{
    public static ContentProviderProbeResult Valid { get; } = new(true, []);

    public static ContentProviderProbeResult Invalid(params string[] missing) => new(false, missing);
}

/// <summary>
/// Identity, capabilities and installation rules of one content provider. Providers that need an
/// installation are probed by files under a directory; engine-owned providers need none.
/// </summary>
public sealed class ContentProviderDescriptor
{
    private ContentProviderDescriptor(
        ContentSource source,
        string displayName,
        ContentProviderCapabilities capabilities,
        IGameDefinition? definition,
        string? environmentVariable,
        string? requiredBaseSourceId,
        string[] requiredInstallFiles,
        Func<string, ContentProviderProbeResult> probe,
        Func<FileSystem>? fileSystemFactory)
    {
        Source = source;
        DisplayName = displayName;
        Capabilities = capabilities;
        Definition = definition;
        EnvironmentVariable = environmentVariable;
        RequiredBaseSourceId = requiredBaseSourceId;
        RequiredInstallFiles = requiredInstallFiles;
        Probe = probe;
        FileSystemFactory = fileSystemFactory;
    }

    public ContentSource Source { get; }
    public string DisplayName { get; }
    public ContentProviderCapabilities Capabilities { get; }
    public IGameDefinition? Definition { get; }
    public string? EnvironmentVariable { get; }
    public string? RequiredBaseSourceId { get; }
    public IReadOnlyList<string> RequiredInstallFiles { get; }
    public Func<string, ContentProviderProbeResult> Probe { get; }
    public Func<FileSystem>? FileSystemFactory { get; }
    public bool RequiresInstallation => FileSystemFactory is null;

    /// <summary>
    /// True when this provider is a game title advertising models: its unit definitions need that
    /// title's rules, so a session using its models must be hosted by the title or one of its expansions.
    /// </summary>
    public bool ModelsRequireOwnRulesHost => Definition is not null && Capabilities.HasFlag(ContentProviderCapabilities.Models);

    public static ContentProviderDescriptor ForDefinition(
        ContentSource source,
        IGameDefinition definition,
        ContentProviderCapabilities capabilities,
        IEnumerable<string> requiredInstallFiles,
        string? requiredBaseSourceId = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(definition);
        Ensure.NotNullOrWhiteSpace(definition.Identifier, "Game definition identifier must not be empty.");

        var files = CopyFiles(requiredInstallFiles);
        return new ContentProviderDescriptor(
            source,
            definition.DisplayName,
            capabilities,
            definition,
            definition.Identifier.ToUpperInvariant() + "_PATH",
            ValidateBaseSourceId(requiredBaseSourceId),
            files,
            ProbeFiles(files),
            null);
    }

    public static ContentProviderDescriptor ForPathSource(
        ContentSource source,
        string displayName,
        ContentProviderCapabilities capabilities,
        string environmentVariable,
        IEnumerable<string> requiredInstallFiles,
        string? requiredBaseSourceId = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        Ensure.NotNullOrWhiteSpace(displayName, "Content provider display name must not be empty.");
        Ensure.NotNullOrWhiteSpace(environmentVariable, "Content provider environment variable must not be empty.");

        var files = CopyFiles(requiredInstallFiles);
        return new ContentProviderDescriptor(
            source,
            displayName,
            capabilities,
            null,
            environmentVariable,
            ValidateBaseSourceId(requiredBaseSourceId),
            files,
            ProbeFiles(files),
            null);
    }

    /// <summary>
    /// Path-only provider whose root must contain every required directory. Names are relative paths
    /// separated by <c>/</c> or <c>\</c>, matched case-insensitively per segment. Has no environment variable.
    /// </summary>
    public static ContentProviderDescriptor ForDirectorySource(
        ContentSource source,
        string displayName,
        ContentProviderCapabilities capabilities,
        IEnumerable<string> requiredDirectories)
    {
        ArgumentNullException.ThrowIfNull(source);
        Ensure.NotNullOrWhiteSpace(displayName, "Content provider display name must not be empty.");

        var directories = CopyFiles(requiredDirectories);
        return new ContentProviderDescriptor(
            source,
            displayName,
            capabilities,
            null,
            null,
            null,
            directories,
            ProbeDirectories(directories),
            null);
    }

    public static ContentProviderDescriptor ForEngineHost(
        ContentSource source,
        string displayName,
        IGameDefinition definition,
        Func<FileSystem> fileSystemFactory)
    {
        ArgumentNullException.ThrowIfNull(source);
        Ensure.NotNullOrWhiteSpace(displayName, "Content provider display name must not be empty.");
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(fileSystemFactory);

        return new ContentProviderDescriptor(
            source,
            displayName,
            ContentProviderCapabilities.Rules,
            definition,
            null,
            null,
            [],
            _ => ContentProviderProbeResult.Valid,
            fileSystemFactory);
    }

    /// <summary>
    /// A host the session already holds. The probe is never used; a host that supplies its own file system does not require an installation.
    /// </summary>
    internal static ContentProviderDescriptor ForSessionHost(
        ContentSource source,
        IGameDefinition definition,
        string? requiredBaseSourceId,
        bool requiresInstallation)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(definition);

        return new ContentProviderDescriptor(
            source,
            definition.DisplayName,
            ContentProviderCapabilities.Maps | ContentProviderCapabilities.Models | ContentProviderCapabilities.Rules,
            definition,
            null,
            requiredBaseSourceId,
            [],
            _ => ContentProviderProbeResult.Valid,
            requiresInstallation ? null : ThrowingFileSystemFactory);
    }

    private static FileSystem ThrowingFileSystemFactory()
    {
        throw new NotSupportedException("A session host's file system is provided by its installation.");
    }

    // Test seam: lets tests inject a probe, for example one that throws.
    internal static ContentProviderDescriptor ForProbe(
        ContentSource source,
        string displayName,
        ContentProviderCapabilities capabilities,
        string environmentVariable,
        Func<string, ContentProviderProbeResult> probe)
    {
        ArgumentNullException.ThrowIfNull(source);
        Ensure.NotNullOrWhiteSpace(displayName, "Content provider display name must not be empty.");
        Ensure.NotNullOrWhiteSpace(environmentVariable, "Content provider environment variable must not be empty.");
        ArgumentNullException.ThrowIfNull(probe);

        return new ContentProviderDescriptor(
            source,
            displayName,
            capabilities,
            null,
            environmentVariable,
            null,
            [],
            probe,
            null);
    }

    private static string[] CopyFiles(IEnumerable<string> requiredInstallFiles)
    {
        ArgumentNullException.ThrowIfNull(requiredInstallFiles);

        var files = requiredInstallFiles.ToArray();
        foreach (var file in files)
        {
            Ensure.NotNullOrWhiteSpace(file, "Required install file names must not be empty.");
        }

        return files;
    }

    private static string? ValidateBaseSourceId(string? requiredBaseSourceId)
    {
        if (requiredBaseSourceId is null)
        {
            return null;
        }

        Ensure.NotNullOrWhiteSpace(requiredBaseSourceId, "Required base source id must not be empty.");
        return requiredBaseSourceId;
    }

    /// <summary>
    /// True when <paramref name="id"/> names a title in this provider's declared base chain: its
    /// required base, that base's required base, and so on, resolved through <paramref name="catalog"/>.
    /// </summary>
    public bool BaseChainContains(IReadOnlyList<ContentProviderDescriptor> catalog, string id)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        Ensure.NotNullOrWhiteSpace(id, "Base source id must not be empty.");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var current = RequiredBaseSourceId;
        while (current is not null && seen.Add(current))
        {
            if (string.Equals(current, id, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            current = Find(catalog, current)?.RequiredBaseSourceId;
        }

        return false;
    }

    private static ContentProviderDescriptor? Find(IReadOnlyList<ContentProviderDescriptor> catalog, string id)
    {
        return catalog.FirstOrDefault(provider => string.Equals(provider.Source.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    private static Func<string, ContentProviderProbeResult> ProbeFiles(string[] requiredInstallFiles)
    {
        return directory =>
        {
            var missing = InstallationFileProbe.GetMissingFiles(directory, requiredInstallFiles);
            return missing.Count == 0 ? ContentProviderProbeResult.Valid : ContentProviderProbeResult.Invalid(missing.ToArray());
        };
    }

    private static Func<string, ContentProviderProbeResult> ProbeDirectories(string[] requiredDirectories)
    {
        return root =>
        {
            var missing = requiredDirectories.Where(directory => !DirectoryExists(root, directory)).ToArray();
            return missing.Length == 0 ? ContentProviderProbeResult.Valid : ContentProviderProbeResult.Invalid(missing);
        };
    }

    private static bool DirectoryExists(string root, string relativePath)
    {
        var segments = relativePath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || !Directory.Exists(root))
        {
            return false;
        }

        try
        {
            var current = root;
            foreach (var segment in segments)
            {
                var next = Directory.EnumerateDirectories(current)
                    .FirstOrDefault(entry => string.Equals(Path.GetFileName(entry), segment, StringComparison.OrdinalIgnoreCase));
                if (next is null)
                {
                    return false;
                }

                current = next;
            }

            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
