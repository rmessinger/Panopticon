#nullable enable

using System;

namespace Panopticon.Content;

/// <summary>
/// Where a title's boot subsystem legend comes from: an installation file, or text the host ships.
/// </summary>
public sealed class SubsystemLegendSource
{
    private SubsystemLegendSource(string? installFilePath, string? builtInText)
    {
        InstallFilePath = installFilePath;
        BuiltInText = builtInText;
    }

    public string? InstallFilePath { get; }

    public string? BuiltInText { get; }

    public static SubsystemLegendSource FromInstallFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        return new SubsystemLegendSource(filePath, null);
    }

    public static SubsystemLegendSource FromBuiltInText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return new SubsystemLegendSource(null, text);
    }
}
