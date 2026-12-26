using System;
using System.IO;

namespace Panopticon.Data;

public static class InstallationPath
{
    // Windows and macOS file systems are case-insensitive by default; Linux file systems are not.
    public static StringComparer Comparer { get; } =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    public static string Normalize(string path)
    {
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }
}
