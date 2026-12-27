#nullable enable

using System;
using System.IO;
using Panopticon.Data;

namespace Panopticon.Tests.Data.IndependentMaps;

/// <summary>Paths and content provider of the committed <c>PanopticonFlat</c> fixture under the test project.</summary>
internal static class SyntheticFlatMapFixture
{
    internal static string Root
    {
        get
        {
            var current = new DirectoryInfo(AppContext.BaseDirectory);
            while (current != null && current.Name != "bin")
            {
                current = current.Parent;
            }

            current = current?.Parent ?? throw new InvalidOperationException("Could not locate test output root.");

            return Path.Combine(current.FullName, "Data", "IndependentMaps", "PanopticonFlat");
        }
    }

    internal static string SourceDirectory => Path.Combine(Root, "Source");

    internal static string PackageDirectory => Path.Combine(Root, "Package");

    internal static string PackageGltfDirectory => Path.Combine(Root, "PackageGltf");

    internal static ContentProviderDescriptor Provider => SyntheticFlatMap.Provider();

    /// <summary>Copies the whole fixture to <c>scratchRoot/PanopticonFlat</c> and returns that path.</summary>
    internal static string CopyTo(string scratchRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scratchRoot);

        var target = Path.Combine(scratchRoot, "PanopticonFlat");
        CopyDirectory(Root, target);
        return target;
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);

        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }
}
