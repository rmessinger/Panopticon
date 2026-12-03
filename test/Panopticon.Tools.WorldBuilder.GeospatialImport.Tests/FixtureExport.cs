using System;
using System.IO;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Materializes the synthetic import project on disk for the WorldBuilder import capture
/// recipe (docs/screenshots.md). No-op unless WB_IMPORT_FIXTURE_OUTPUT names a directory,
/// so the regular suite runs the test for free.
/// </summary>
public sealed class FixtureExport
{
    [Fact]
    public void ExportFixture_WhenRequested()
    {
        var output = Environment.GetEnvironmentVariable("WB_IMPORT_FIXTURE_OUTPUT");
        if (string.IsNullOrWhiteSpace(output))
        {
            return;
        }

        using var fixture = GeneratedImportProjectFixture.Create();
        CopyTree(fixture.Root, output);
        Assert.True(File.Exists(Path.Combine(output, "manifest.json")));
    }

    private static void CopyTree(string source, string destination)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}
