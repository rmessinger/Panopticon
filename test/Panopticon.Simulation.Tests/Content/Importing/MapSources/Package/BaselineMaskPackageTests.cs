using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Xunit;

namespace Panopticon.Tests.Content.Importing.MapSources.Package;

/// <summary>Baseline masks (non-building bits) round-trip through the package and stay absent from old packages.</summary>
public sealed class BaselineMaskPackageTests
{
    private const int CoreCells = 129 * 129;

    [Fact]
    public void BaselineMasksRoundTripAndRaiseThePackageVersion()
    {
        var baseline = new byte[CoreCells];
        baseline[5] = 3;
        baseline[CoreCells - 1] = 1;
        var interchange = LegacyMapPackageImporterTests.BuildValidInterchange(baseline);

        using var directory = new TempPackage();
        var result = LegacyMapPackageImporter.Import(interchange, directory.Path);
        Assert.True(result.Success);

        var reloaded = new PackageReader(directory.Path).Read();
        var chunk = Assert.Single(reloaded.Layout.Chunks);
        Assert.NotNull(chunk.BaselineMasks);
        Assert.Equal(baseline, chunk.BaselineMasks!.Flags.ToArray());

        var manifest = File.ReadAllText(Path.Combine(directory.Path, MapPackageFormat.ManifestFileName));
        Assert.Matches($"\"packageVersion\"\\s*:\\s*{MapPackageFormat.BaselineMaskPackageVersion}", manifest);
        Assert.Contains(MapPackageFormat.LayerKindBaselineMasks, manifest);
    }

    [Fact]
    public void PackageWithoutBaselineMasksReadsWithNoBaseline()
    {
        using var directory = new TempPackage();
        var result = LegacyMapPackageImporter.Import(LegacyMapPackageImporterTests.BuildValidInterchange(), directory.Path);
        Assert.True(result.Success);

        var reloaded = new PackageReader(directory.Path).Read();

        Assert.Null(Assert.Single(reloaded.Layout.Chunks).BaselineMasks);
        Assert.DoesNotContain(MapPackageFormat.LayerKindBaselineMasks, File.ReadAllText(Path.Combine(directory.Path, MapPackageFormat.ManifestFileName)));
    }

    [Fact]
    public void BaselineMasksOfTheWrongLengthFailValidation()
    {
        var interchange = LegacyMapPackageImporterTests.BuildValidInterchange(new byte[CoreCells - 1]);

        var diagnostics = MapInterchangeValidator.Validate(interchange);

        Assert.Contains(diagnostics, d => d.Code == MapInterchangeDiagnostic.MaskLength);
    }

    private sealed class TempPackage : IDisposable
    {
        public TempPackage()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "PanopticonTests", Guid.NewGuid().ToString("N"), "package");
        }

        public string Path { get; }

        public void Dispose()
        {
            var root = System.IO.Path.GetDirectoryName(Path);
            if (root is not null && Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
