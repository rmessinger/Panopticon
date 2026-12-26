using System;
using System.Collections.Generic;
using System.IO;
using Panopticon.Data;
using Panopticon.Mods.Bfme;
using Panopticon.Mods.Bfme2;
using Panopticon.Mods.Generals;
using Xunit;

namespace Panopticon.Tests.Data.InstallationLocator;

public sealed class InstallationFileProbeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "InstallationFileProbeTests_" + Guid.NewGuid());

    public InstallationFileProbeTests()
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

    [Fact]
    public void Exists_ExactCase_ReturnsTrue()
    {
        File.Create(Path.Combine(_root, "generals.exe")).Dispose();

        Assert.True(InstallationFileProbe.Exists(_root, "generals.exe"));
    }

    [Fact]
    public void Exists_DifferentCaseOnDisk_ReturnsTrue()
    {
        File.Create(Path.Combine(_root, "Generals.exe")).Dispose();

        Assert.True(InstallationFileProbe.Exists(_root, "generals.exe"));
    }

    [Fact]
    public void Exists_MissingFile_ReturnsFalse()
    {
        File.Create(Path.Combine(_root, "other.exe")).Dispose();

        Assert.False(InstallationFileProbe.Exists(_root, "generals.exe"));
    }

    [Fact]
    public void Exists_MissingDirectory_ReturnsFalse()
    {
        var missing = Path.Combine(_root, "does-not-exist");

        Assert.False(InstallationFileProbe.Exists(missing, "generals.exe"));
    }

    [Fact]
    public void GetMissingFiles_ReturnsMissingNamesInGivenOrder()
    {
        File.Create(Path.Combine(_root, "b.big")).Dispose();

        var missing = InstallationFileProbe.GetMissingFiles(_root, ["c.big", "b.big", "a.big"]);

        Assert.Equal(new[] { "c.big", "a.big" }, missing);
    }

    [Fact]
    public void Exists_NestedFileUnderDifferentCasedDirectoryAndName_ReturnsTrue()
    {
        var zips = Path.Combine(_root, "Zips");
        Directory.CreateDirectory(zips);
        File.Create(Path.Combine(zips, "Graphics.ZIP")).Dispose();

        Assert.True(InstallationFileProbe.Exists(_root, "zips/graphics.zip"));
        Assert.True(InstallationFileProbe.Exists(_root, "zips\\graphics.zip"));
    }

    [Fact]
    public void GetMissingFiles_NestedFileWithAbsentDirectory_ReportsGivenRelativeName()
    {
        var missing = InstallationFileProbe.GetMissingFiles(_root, new[] { "zips/graphics.zip" });

        Assert.Equal(new[] { "zips/graphics.zip" }, missing);
    }

    [Fact]
    public void GeneralsDefinition_Probe_RequiresExecutableAndIni()
    {
        File.Create(Path.Combine(_root, "Generals.exe")).Dispose();
        File.Create(Path.Combine(_root, "INI.big")).Dispose();

        Assert.True(GeneralsDefinition.Instance.Probe(_root));
    }

    [Fact]
    public void GeneralsDefinition_Probe_WithoutIni_ReturnsFalse()
    {
        File.Create(Path.Combine(_root, "Generals.exe")).Dispose();

        Assert.False(GeneralsDefinition.Instance.Probe(_root));
    }

    [Fact]
    public void GeneralsZeroHourDefinition_Probe_RequiresExecutableAndIniZh()
    {
        File.Create(Path.Combine(_root, "Generals.exe")).Dispose();
        File.Create(Path.Combine(_root, "INIZH.big")).Dispose();

        Assert.True(GeneralsZeroHourDefinition.Instance.Probe(_root));
    }

    [Fact]
    public void GeneralsZeroHourDefinition_Probe_WithOnlyBaseIni_ReturnsFalse()
    {
        File.Create(Path.Combine(_root, "Generals.exe")).Dispose();
        File.Create(Path.Combine(_root, "INI.big")).Dispose();

        Assert.False(GeneralsZeroHourDefinition.Instance.Probe(_root));
    }

    [Theory]
    [InlineData("bfme", "LotrBFME.exe", "lotrbfme.exe")]
    [InlineData("bfme2", "LotrBFME2.exe", "lotrbfme2.exe")]
    [InlineData("bfme2_rotwk", "LOTRBFME2EP1.EXE", "lotrbfme2ep1.exe")]
    public void DefaultProbe_InheritingDefinition_MatchesExecutableCaseInsensitively(string identifier, string onDiskName, string expectedExecutable)
    {
        var definition = ResolveInheritingDefinition(identifier);
        File.Create(Path.Combine(_root, onDiskName)).Dispose();

        Assert.Equal(expectedExecutable, definition.LauncherExecutable);
        Assert.True(definition.Probe(_root));
    }

    [Theory]
    [InlineData("bfme", "lotrbfme.exe")]
    [InlineData("bfme2", "lotrbfme2.exe")]
    [InlineData("bfme2_rotwk", "lotrbfme2ep1.exe")]
    public void DefaultProbe_InheritingDefinition_WithoutExecutable_ReturnsFalseAndReportsExecutable(string identifier, string expectedExecutable)
    {
        var definition = ResolveInheritingDefinition(identifier);
        File.Create(Path.Combine(_root, "unrelated.exe")).Dispose();

        Assert.False(definition.Probe(_root));
        Assert.Equal(new[] { expectedExecutable }, InstallationFileProbe.GetMissingFiles(_root, [definition.LauncherExecutable]));
    }

    [Fact]
    public void EnvironmentLocator_Bfme2_ExecutableWithDifferentCase_YieldsInstallationForVariable()
    {
        File.Create(Path.Combine(_root, "LotrBFME2.exe")).Dispose();
        var recorder = new List<string>();
        var locator = new EnvironmentInstallationLocator(name =>
        {
            recorder.Add(name);
            return name == "BFME2_PATH" ? _root : null;
        });

        var installation = Assert.Single(locator.FindInstallations(Bfme2Definition.Instance));

        Assert.Equal(_root, installation.Path);
        Assert.Same(Bfme2Definition.Instance, installation.Game);
        Assert.Equal(new[] { "BFME2_PATH" }, recorder);
    }

    [Fact]
    public void EnvironmentLocator_Bfme2_ValueWithoutExecutable_YieldsNothing()
    {
        File.Create(Path.Combine(_root, "other.exe")).Dispose();
        var locator = new EnvironmentInstallationLocator(name => name == "BFME2_PATH" ? _root : null);

        Assert.Empty(locator.FindInstallations(Bfme2Definition.Instance));
    }

    private static IGameDefinition ResolveInheritingDefinition(string identifier)
    {
        return identifier switch
        {
            "bfme" => BfmeDefinition.Instance,
            "bfme2" => Bfme2Definition.Instance,
            "bfme2_rotwk" => Bfme2RotwkDefinition.Instance,
            _ => throw new ArgumentOutOfRangeException(nameof(identifier), identifier, "Not an inheriting definition."),
        };
    }
}
