using System;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;
using Panopticon.Tests.Data.IndependentMaps;
using Xunit;

namespace Panopticon.Tests.Content.Importing.MapSources;

// A map package named by a path inside the source directory loads through the independent provider,
// as <dir> and as <dir>/manifest.json, resolved from the source rather than the working directory.
// Every test runs on a scratch copy of the PanopticonFlat fixture and uses a unique relative name
// that cannot exist in the working directory.
[Collection("SerialGameTests")]
public sealed class SourceRelativePackageTests
{
    [GraphicsFact]
    public void LoadMap_DirectoryInsideSource_LoadsThePackage()
    {
        var scratch = NewScratch(out var userRoot);
        try
        {
            var relativeName = UniqueRelativeName();
            var sourceDirectory = NewSourceWithPackage(scratch, relativeName);

            var game = CreateGame(sourceDirectory, userRoot);
            game.LoadMap(relativeName, null, GameType.SinglePlayer);

            Assert.NotNull(game.MapContent);
            Assert.True(game.MapContent!.IsIndependent);
            Assert.Empty(game.MapContent.Diagnostics);

            game.Dispose();
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void LoadMap_ManifestInsideSource_LoadsThePackage()
    {
        var scratch = NewScratch(out var userRoot);
        try
        {
            var relativeName = UniqueRelativeName();
            var sourceDirectory = NewSourceWithPackage(scratch, relativeName);

            var game = CreateGame(sourceDirectory, userRoot);
            game.LoadMap(Path.Combine(relativeName, MapPackageFormat.ManifestFileName), null, GameType.SinglePlayer);

            Assert.NotNull(game.MapContent);
            Assert.True(game.MapContent!.IsIndependent);
            Assert.Empty(game.MapContent.Diagnostics);

            game.Dispose();
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void LoadMap_UnknownName_ThrowsNamingTheMapAndSource()
    {
        var scratch = NewScratch(out var userRoot);
        try
        {
            var missing = UniqueRelativeName();
            var sourceDirectory = NewFixtureSource(scratch);

            var game = CreateGame(sourceDirectory, userRoot);
            var exception = Assert.Throws<MapImportException>(() => game.LoadMap(missing, null, GameType.SinglePlayer));

            Assert.Contains(missing, exception.Message);
            Assert.Contains(SyntheticFlatMap.MapSourceId, exception.Message);
            Assert.NotEmpty(exception.Diagnostics);
            Assert.Null(game.Scene3D);
            Assert.Null(game.MapContent);

            game.Dispose();
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void LoadMap_NameEscapingTheSource_FailsInsteadOfClaimingTheNeighbouringPackage()
    {
        var scratch = NewScratch(out var userRoot);
        try
        {
            var fixtureRoot = SyntheticFlatMapFixture.CopyTo(scratch);
            var write = SyntheticFlatMap.WritePackage(
                SyntheticFlatMap.Build(new SyntheticFlatMapOptions()),
                Path.Combine(fixtureRoot, "Beside", "Package"));
            Assert.True(write.Success, string.Join("; ", write.Diagnostics.Select(d => d.Message)));

            var escaping = Path.Combine("..", "Beside", "Package");
            var game = CreateGame(Path.Combine(fixtureRoot, "Source"), userRoot);
            var exception = Assert.Throws<MapImportException>(() => game.LoadMap(escaping, null, GameType.SinglePlayer));

            Assert.Contains(escaping, exception.Message);
            Assert.Null(game.Scene3D);
            Assert.Null(game.MapContent);

            game.Dispose();
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void LoadMap_NameInSourceAndWorkingDirectory_LoadsFromTheSource()
    {
        var scratch = NewScratch(out var userRoot);
        try
        {
            var relativeName = UniqueRelativeName();
            var sourceDirectory = NewSourceWithPackage(scratch, relativeName);

            // The working directory keeps a same-named package whose manifest cannot parse, so the
            // load only succeeds when the source answered. The working directory is process-wide, so
            // the decoy is written into it rather than changing the directory itself.
            Directory.CreateDirectory(relativeName);
            File.WriteAllText(Path.Combine(relativeName, MapPackageFormat.ManifestFileName), "decoy");

            try
            {
                var game = CreateGame(sourceDirectory, userRoot);
                game.LoadMap(relativeName, null, GameType.SinglePlayer);

                Assert.NotNull(game.MapContent);
                Assert.True(game.MapContent!.IsIndependent);

                game.Dispose();
            }
            finally
            {
                Directory.Delete(relativeName, recursive: true);
            }
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
            Directory.Delete(userRoot, recursive: true);
        }
    }

    private static string NewScratch(out string userRoot)
    {
        userRoot = IndependentMapSession.NewSandboxRoot("a6-source-relative-user");
        return IndependentMapSession.NewSandboxRoot("a6-source-relative");
    }

    private static string UniqueRelativeName()
    {
        return Path.Combine("RelPkg-" + Guid.NewGuid().ToString("N"), "pkg");
    }

    private static string NewFixtureSource(string scratch)
    {
        return Path.Combine(SyntheticFlatMapFixture.CopyTo(scratch), "Source");
    }

    private static string NewSourceWithPackage(string scratch, string relativeName)
    {
        var sourceDirectory = NewFixtureSource(scratch);
        var result = SyntheticFlatMap.WritePackage(
            SyntheticFlatMap.Build(new SyntheticFlatMapOptions()),
            Path.Combine(sourceDirectory, relativeName));
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return sourceDirectory;
    }

    private static Game CreateGame(string sourceDirectory, string userRoot)
    {
        var resolution = IndependentMapSession.SessionResolverFor(sourceDirectory, out var provider)
            .Resolve(new ContentSelection(mapProvider: provider.Source, rulesHost: ContentSource.Panopticon));
        Assert.True(resolution.Succeeded);

        var game = IndependentMapSession.CreateSessionGame(resolution, userRoot);
        game.UseContentResolution(resolution);
        return game;
    }
}
