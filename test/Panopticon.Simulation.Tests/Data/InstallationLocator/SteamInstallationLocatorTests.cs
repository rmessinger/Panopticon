using System;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.Data;
using Panopticon.Mods.Generals;
using Xunit;

namespace Panopticon.Tests.Data.InstallationLocator;

public sealed class SteamInstallationLocatorTests : IDisposable
{
    private const string GeneralsFolder = "Command and Conquer Generals";
    private const string ZeroHourFolder = "Command & Conquer Generals - Zero Hour";
    private const uint GeneralsAppId = 2229870;
    private const uint ZeroHourAppId = 2732960;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "SteamInstallationLocatorTests_" + Guid.NewGuid());

    public SteamInstallationLocatorTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private string CreateLibrary(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    // Creates steamapps/common/<folder> under the library with the given files, and returns the game directory.
    private static string CreateGameDirectory(string libraryPath, string folder, params string[] files)
    {
        var gamePath = Path.Combine(libraryPath, "steamapps", "common", folder);
        Directory.CreateDirectory(gamePath);
        foreach (var file in files)
        {
            File.Create(Path.Combine(gamePath, file)).Dispose();
        }

        return gamePath;
    }

    private string WriteManifest(params (string LibraryPath, uint[] AppIds)[] libraries)
    {
        var builder = new StringBuilder();
        builder.AppendLine("\"libraryfolders\"");
        builder.AppendLine("{");
        for (var i = 0; i < libraries.Length; i++)
        {
            var (libraryPath, appIds) = libraries[i];
            builder.AppendLine($"\t\"{i}\"");
            builder.AppendLine("\t{");
            builder.AppendLine($"\t\t\"path\"\t\t\"{Escape(libraryPath)}\"");
            builder.AppendLine("\t\t\"apps\"");
            builder.AppendLine("\t\t{");
            foreach (var appId in appIds)
            {
                builder.AppendLine($"\t\t\t\"{appId}\"\t\t\"0\"");
            }

            builder.AppendLine("\t\t}");
            builder.AppendLine("\t}");
        }

        builder.AppendLine("}");

        var manifestPath = Path.Combine(_root, "libraryfolders_" + Guid.NewGuid() + ".vdf");
        File.WriteAllText(manifestPath, builder.ToString(), Encoding.UTF8);
        return manifestPath;
    }

    private static string Escape(string path)
    {
        return path.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    private static SteamInstallationLocator CreateLocator(string manifestPath)
    {
        return new SteamInstallationLocator(manifestPath);
    }

    [Fact]
    public void FindInstallations_FolderInSecondLibraryOnly_ReturnsOnlySecondPath()
    {
        var first = CreateLibrary("lib0");
        var second = CreateLibrary("lib1");
        var expected = CreateGameDirectory(second, GeneralsFolder, "generals.exe", "INI.big");
        var manifest = WriteManifest((first, [GeneralsAppId]), (second, [GeneralsAppId]));

        var installation = Assert.Single(CreateLocator(manifest).FindInstallations(GeneralsDefinition.Instance));

        Assert.Equal(expected, installation.Path);
    }

    [Fact]
    public void FindInstallations_FolderInTwoLibraries_ReturnsBothPathsInFileOrder()
    {
        var first = CreateLibrary("lib0");
        var second = CreateLibrary("lib1");
        var firstGame = CreateGameDirectory(first, GeneralsFolder, "generals.exe", "INI.big");
        var secondGame = CreateGameDirectory(second, GeneralsFolder, "generals.exe", "INI.big");
        var manifest = WriteManifest((first, [GeneralsAppId]), (second, [GeneralsAppId]));

        var paths = CreateLocator(manifest).FindInstallations(GeneralsDefinition.Instance)
            .Select(installation => installation.Path)
            .ToList();

        Assert.Equal(new[] { firstGame, secondGame }, paths);
    }

    [Fact]
    public void FindInstallations_AppListedButDirectoryMissing_ReturnsNothingWithoutThrowing()
    {
        var library = CreateLibrary("lib0");
        var manifest = WriteManifest((library, [GeneralsAppId]));

        Assert.Empty(CreateLocator(manifest).FindInstallations(GeneralsDefinition.Instance));
    }

    [Fact]
    public void FindInstallations_DirectoryPresentButAppNotListed_ReturnsInstallation()
    {
        var library = CreateLibrary("lib0");
        var expected = CreateGameDirectory(library, GeneralsFolder, "generals.exe", "INI.big");
        var manifest = WriteManifest((library, [ZeroHourAppId]));

        var installation = Assert.Single(CreateLocator(manifest).FindInstallations(GeneralsDefinition.Instance));

        Assert.Equal(expected, installation.Path);
    }

    [Fact]
    public void FindInstallations_ZeroHourFoundButBaseMissing_ReturnsNothing()
    {
        var library = CreateLibrary("lib0");
        CreateGameDirectory(library, ZeroHourFolder, "generals.exe", "INIZH.big");
        var manifest = WriteManifest((library, [GeneralsAppId, ZeroHourAppId]));

        Assert.Empty(CreateLocator(manifest).FindInstallations(GeneralsZeroHourDefinition.Instance));
    }

    [Fact]
    public void FindInstallations_ZeroHourAndBaseFound_ReturnsInstallationWithBaseGame()
    {
        var library = CreateLibrary("lib0");
        var zeroHourPath = CreateGameDirectory(library, ZeroHourFolder, "generals.exe", "INIZH.big");
        var basePath = CreateGameDirectory(library, GeneralsFolder, "generals.exe", "INI.big");
        var manifest = WriteManifest((library, [GeneralsAppId, ZeroHourAppId]));

        var installation = Assert.Single(CreateLocator(manifest).FindInstallations(GeneralsZeroHourDefinition.Instance));

        Assert.Equal(zeroHourPath, installation.Path);
        Assert.NotNull(installation.BaseGame);
        Assert.Equal(basePath, installation.BaseGame!.Path);
    }

    [Fact]
    public void FindInstallations_ZeroHourWithTwoDistinctBases_ReturnsNothing()
    {
        var first = CreateLibrary("lib0");
        var second = CreateLibrary("lib1");
        var zeroHourLibrary = CreateLibrary("lib2");
        CreateGameDirectory(first, GeneralsFolder, "generals.exe", "INI.big");
        CreateGameDirectory(second, GeneralsFolder, "generals.exe", "INI.big");
        CreateGameDirectory(zeroHourLibrary, ZeroHourFolder, "generals.exe", "INIZH.big");
        var manifest = WriteManifest((first, [GeneralsAppId]), (second, [GeneralsAppId]), (zeroHourLibrary, [ZeroHourAppId]));

        Assert.Empty(CreateLocator(manifest).FindInstallations(GeneralsZeroHourDefinition.Instance));
    }

    [Fact]
    public void FindInstallations_ZeroHourWithBaseListedTwice_ReturnsZeroHourWithThatBase()
    {
        var baseLibrary = CreateLibrary("lib0");
        var zeroHourLibrary = CreateLibrary("lib1");
        var zeroHourPath = CreateGameDirectory(zeroHourLibrary, ZeroHourFolder, "generals.exe", "INIZH.big");
        var basePath = CreateGameDirectory(baseLibrary, GeneralsFolder, "generals.exe", "INI.big");
        var manifest = WriteManifest((baseLibrary, [GeneralsAppId]), (baseLibrary, [GeneralsAppId]), (zeroHourLibrary, [ZeroHourAppId]));

        var installation = Assert.Single(CreateLocator(manifest).FindInstallations(GeneralsZeroHourDefinition.Instance));

        Assert.Equal(zeroHourPath, installation.Path);
        Assert.Equal(basePath, installation.BaseGame!.Path);
    }
}
