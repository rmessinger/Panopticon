using System;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Xunit;

namespace Panopticon.Tests.Data.WarBuilder;

[Collection("Rise of Legends install")]
public sealed class WarBuilderRiseOfLegendsDefinitionTests
{
    [Fact]
    public void DefinitionHasLocatorOnlyIdentityAndIsNotBuiltIn()
    {
        var definition = RiseOfLegendsDefinition.Instance;

        Assert.Equal("rise_of_legends", definition.Identifier);
        Assert.Equal(SageGame.RiseOfLegends, definition.Game);
        Assert.Equal("Rise of Legends", definition.DisplayName);
        Assert.Null(definition.BaseGame);
        Assert.Null(definition.Steam);
        Assert.Null(definition.ControlBar);
        Assert.Null(definition.CommandListOverlay);
        Assert.Empty(definition.RegistryKeys);
        Assert.Empty(definition.LanguageRegistryKeys);
        Assert.DoesNotContain(GameDefinition.All, game => game.Game == SageGame.RiseOfLegends);
        Assert.Throws<NotSupportedException>(() => definition.MainMenu);
        Assert.Throws<NotSupportedException>(() => definition.LauncherImagePrefixLang);
        Assert.Throws<NotSupportedException>(() => definition.LauncherImagePath);
        Assert.Throws<NotSupportedException>(() => definition.LauncherExecutable);
        Assert.Throws<NotSupportedException>(() => definition.ScriptingTicksPerSecond);
        Assert.Throws<NotSupportedException>(() => definition.GetLocalizedStringsPath("en"));
        Assert.Throws<NotSupportedException>(() => definition.CreateAssetLoadStrategy());
        Assert.Throws<NotSupportedException>(() => definition.CreateScene25D(null!, null!));
    }

    [Fact]
    public void ProbeAcceptsCaseInsensitiveTopLevelBigsWithArchive()
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        var bigs = Directory.CreateDirectory(Path.Combine(temporary.Path, "bIgS"));
        File.WriteAllBytes(Path.Combine(bigs.FullName, "content.BIG"), [1]);

        Assert.True(RiseOfLegendsDefinition.Instance.Probe(temporary.Path));
    }

    [Fact]
    public void ProbeRejectsMissingEmptyAndInstallerOnlyRootsWithActionableDiagnostics()
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        var missing = Path.Combine(temporary.Path, "missing");
        var empty = Directory.CreateDirectory(Path.Combine(temporary.Path, "empty"));
        var installerOnly = Directory.CreateDirectory(Path.Combine(temporary.Path, "installer"));
        Directory.CreateDirectory(Path.Combine(installerOnly.FullName, "BIGS", "repack"));

        AssertDiagnostic(missing, "BIGS", RiseOfLegendsDefinition.Instance);
        AssertDiagnostic(empty.FullName, "BIGS", RiseOfLegendsDefinition.Instance);
        AssertDiagnostic(installerOnly.FullName, "installed game tree", RiseOfLegendsDefinition.Instance);
    }

    [Fact]
    public void ProbeRejectsCaseFoldDuplicateTopLevelBigsDirectories()
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        Directory.CreateDirectory(Path.Combine(temporary.Path, "BIGS"));
        Directory.CreateDirectory(Path.Combine(temporary.Path, "bigs"));
        var diagnostics = new ExternalImportDiagnostics();

        Assert.False(RiseOfLegendsDefinition.Instance.Probe(temporary.Path, diagnostics));
        Assert.Contains(diagnostics.Entries, entry => entry.Reason == "case_collision" && entry.Path.Contains("BIGS"));
    }

    [Fact]
    public void EnvironmentLocatorResolvesSyntheticRootUsingIdentifierPath()
    {
        using var temporary = new SyntheticWarBuilderBigBuilder.TempDirectory();
        // The environment locator probes the directory; an empty directory is not an installation.
        var bigs = Directory.CreateDirectory(Path.Combine(temporary.Path, "BIGS"));
        File.Create(Path.Combine(bigs.FullName, "Synthetic.big")).Dispose();
        var variable = "RISE_OF_LEGENDS_PATH";
        var previous = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, temporary.Path);
            var installation = new EnvironmentInstallationLocator()
                .FindInstallations(RiseOfLegendsDefinition.Instance).Single();
            Assert.Equal(temporary.Path, installation.Path);
            Assert.Same(RiseOfLegendsDefinition.Instance, installation.Game);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    private static void AssertDiagnostic(string root, string pathText, RiseOfLegendsDefinition definition)
    {
        var diagnostics = new ExternalImportDiagnostics();
        Assert.False(definition.Probe(root, diagnostics));
        var diagnostic = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, diagnostic.Status);
        Assert.Equal("asset_missing", diagnostic.Reason);
        Assert.Contains("BIGS", diagnostic.Path, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("installed game tree", diagnostic.Path, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(pathText, diagnostic.Path, StringComparison.OrdinalIgnoreCase);
    }
}
