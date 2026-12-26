#nullable enable

using System.IO;

namespace Panopticon.Content;

/// <summary>
/// A required INI file named by the boot subsystem legend is absent from the content source.
/// </summary>
public sealed class RequiredIniFileMissingException : FileNotFoundException
{
    public RequiredIniFileMissingException(string filePath, string providerId, string providerName, string? installationPath)
        : base(BuildMessage(filePath, providerId, providerName, installationPath), filePath)
    {
        FilePath = filePath;
        ProviderId = providerId;
        ProviderName = providerName;
        InstallationPath = installationPath;
    }

    public string FilePath { get; }

    public string ProviderId { get; }

    public string ProviderName { get; }

    /// <summary>Null for engine-owned content with no installation behind it.</summary>
    public string? InstallationPath { get; }

    private static string BuildMessage(string filePath, string providerId, string providerName, string? installationPath)
    {
        var source = installationPath is null
            ? $"the engine-owned content of {providerName} (provider '{providerId}')"
            : $"{providerName} (provider '{providerId}') at installation path '{installationPath}'";

        return $"Required INI file '{filePath}' is missing from {source}.";
    }
}
