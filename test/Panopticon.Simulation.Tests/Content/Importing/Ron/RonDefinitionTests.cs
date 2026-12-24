using System;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Ron;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Ron;

/// <summary>
/// Install-free locator tests over a synthetic temp directory: definition identity (identifier,
/// game, no base game, no registry/Steam/BuiltIn registration), case-insensitive probing of the
/// version marker and art directory with classified missing and collision diagnostics,
/// unsupported runtime and UI members, and EnvironmentInstallationLocator resolving RON_PATH.
/// The RON_PATH mutation is serialized through the shared "Ron install" collection.
/// </summary>
[Collection("Ron install")]
public sealed class RonDefinitionTests : IDisposable
{
    private const string EnvironmentVariableName = "RON_PATH";

    private readonly string _root;

    public RonDefinitionTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "panopticon-ron-definition-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Definition_IsLocatorOnlyWithRonIdentity()
    {
        var definition = RonDefinition.Instance;

        Assert.Equal("ron", definition.Identifier);
        Assert.Equal(SageGame.RiseOfNations, definition.Game);
        Assert.Equal("Rise of Nations", definition.DisplayName);
        Assert.Null(definition.BaseGame);
        Assert.Null(definition.Steam);
        Assert.Null(definition.ControlBar);
        Assert.Null(definition.CommandListOverlay);
        Assert.Empty(definition.RegistryKeys);
        Assert.Empty(definition.LanguageRegistryKeys);
        Assert.Equal("riseofnations.exe", definition.LauncherExecutable);
    }

    [Fact]
    public void NoBuiltInDefinition_UsesTheRonIdentifier()
    {
        Assert.DoesNotContain(GameDefinition.All, definition => definition.Identifier == "ron");
    }

    [Fact]
    public void UnsupportedRuntimeAndUiMembers_ThrowNotSupportedException()
    {
        var definition = RonDefinition.Instance;

        Assert.Throws<NotSupportedException>(() => definition.MainMenu);
        Assert.Throws<NotSupportedException>(() => definition.LauncherImagePrefixLang);
        Assert.Throws<NotSupportedException>(() => definition.LauncherImagePath);
        Assert.Throws<NotSupportedException>(() => definition.ScriptingTicksPerSecond);
        Assert.Throws<NotSupportedException>(() => definition.GetLocalizedStringsPath("english"));
        Assert.Throws<NotSupportedException>(definition.CreateAssetLoadStrategy);
        Assert.Throws<NotSupportedException>(() => definition.CreateScene25D(null!, null!));
    }

    [Fact]
    public void Probe_AcceptsMixedCaseMarkersWithoutExecutableOrPayloadDecoding()
    {
        Write("data/current_version.XML", "9.09.0107.1300");
        CreateDirectory("ART/empty");

        var definition = RonDefinition.Instance;
        var diagnostics = new ExternalImportDiagnostics();

        Assert.True(definition.Probe(_root));
        Assert.True(definition.Probe(_root, diagnostics));
        Assert.Empty(diagnostics.Entries);
    }

    [Fact]
    public void Probe_MissingVersionMarker_FailsWithAssetMissingDiagnostic()
    {
        CreateDirectory("ART");

        var diagnostics = new ExternalImportDiagnostics();

        Assert.False(RonDefinition.Instance.Probe(_root));
        Assert.False(RonDefinition.Instance.Probe(_root, diagnostics));

        var diagnostic = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, diagnostic.Status);
        Assert.Equal(RonUnitCatalog.AssetMissingReason, diagnostic.Reason);
        Assert.Equal(RonDefinition.VersionMarkerPath, diagnostic.Path);
    }

    [Fact]
    public void Probe_MissingArtDirectory_FailsWithAssetMissingDiagnostic()
    {
        Write("Data/current_version.xml", "9.09.0107.1300");

        var diagnostics = new ExternalImportDiagnostics();

        Assert.False(RonDefinition.Instance.Probe(_root, diagnostics));

        var diagnostic = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.Failed, diagnostic.Status);
        Assert.Equal(RonUnitCatalog.AssetMissingReason, diagnostic.Reason);
        Assert.Equal(RonDefinition.ArtDirectoryPath, diagnostic.Path);
    }

    [Fact]
    public void Probe_MissingBothMarkers_FailsNamingBothPaths()
    {
        var diagnostics = new ExternalImportDiagnostics();

        Assert.False(RonDefinition.Instance.Probe(_root, diagnostics));

        Assert.Equal(2, diagnostics.Entries.Count);
        Assert.All(diagnostics.Entries, entry => Assert.Equal(ExternalImportStatus.Failed, entry.Status));
        Assert.All(diagnostics.Entries, entry => Assert.Equal(RonUnitCatalog.AssetMissingReason, entry.Reason));
        Assert.Contains(RonDefinition.VersionMarkerPath, diagnostics.Entries.Select(entry => entry.Path));
        Assert.Contains(RonDefinition.ArtDirectoryPath, diagnostics.Entries.Select(entry => entry.Path));
    }

    [Fact]
    public void Probe_CaseFoldedMarkerCollision_FailsNamingBothActualPaths()
    {
        Write("Data/current_version.xml", "one");
        Write("Data/CURRENT_VERSION.XML", "two");
        CreateDirectory("art");

        var diagnostics = new ExternalImportDiagnostics();

        Assert.False(RonDefinition.Instance.Probe(_root, diagnostics));

        var collisions = diagnostics.Entries
            .Where(entry => entry.Reason == RonUnitCatalog.CaseCollisionReason)
            .ToList();
        Assert.Equal(2, collisions.Count);
        Assert.All(collisions, entry => Assert.Equal(ExternalImportStatus.Failed, entry.Status));
        Assert.Contains("Data/current_version.xml", collisions.Select(entry => entry.Path));
        Assert.Contains("Data/CURRENT_VERSION.XML", collisions.Select(entry => entry.Path));
    }

    [Fact]
    public void Probe_CaseFoldedArtCollision_FailsNamingBothActualDirectories()
    {
        Write("Data/current_version.xml", "9.09.0107.1300");
        CreateDirectory("Art");
        CreateDirectory("ART");

        var diagnostics = new ExternalImportDiagnostics();

        Assert.False(RonDefinition.Instance.Probe(_root, diagnostics));

        var collisions = diagnostics.Entries
            .Where(entry => entry.Reason == RonUnitCatalog.CaseCollisionReason)
            .ToList();
        Assert.Equal(2, collisions.Count);
        Assert.All(collisions, entry => Assert.Equal(ExternalImportStatus.Failed, entry.Status));
        Assert.Contains("Art", collisions.Select(entry => entry.Path));
        Assert.Contains("ART", collisions.Select(entry => entry.Path));
    }

    [Fact]
    public void Probe_MissingRoot_FailsWithoutDiagnostics()
    {
        var missing = Path.Combine(_root, "absent");
        var diagnostics = new ExternalImportDiagnostics();

        Assert.False(RonDefinition.Instance.Probe(missing, diagnostics));

        Assert.Empty(diagnostics.Entries);
    }

    [Fact]
    public void EnvironmentLocator_ResolvesRonPathToTheDefinition()
    {
        Write("data/current_version.XML", "9.09.0107.1300");
        CreateDirectory("ART");
        var priorValue = Environment.GetEnvironmentVariable(EnvironmentVariableName);

        try
        {
            Environment.SetEnvironmentVariable(EnvironmentVariableName, _root);

            var installations = new EnvironmentInstallationLocator()
                .FindInstallations(RonDefinition.Instance)
                .ToList();

            var installation = Assert.Single(installations);
            Assert.Same(RonDefinition.Instance, installation.Game);
            Assert.Equal(_root, installation.Path);
        }
        finally
        {
            Environment.SetEnvironmentVariable(EnvironmentVariableName, priorValue);
        }
    }

    private void Write(string relativePath, string content)
    {
        var fullPath = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
    }

    private void CreateDirectory(string relativePath)
    {
        Directory.CreateDirectory(Path.Combine(_root, relativePath));
    }
}
