using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Importing.Units.Packages;
using Panopticon.Data;
using Panopticon.Mods.Generals;
using Xunit;

namespace Panopticon.Tests.Data.ContentProviders;

public sealed class InstallationDiscoveryTests : IDisposable
{
    private const ContentProviderCapabilities AllCapabilities = ContentProviderCapabilities.Models | ContentProviderCapabilities.Maps | ContentProviderCapabilities.Rules;
    private const string GeneralsFolder = "Command and Conquer Generals";
    private const uint GeneralsAppId = 2229870;

    private static readonly ContentSource ZeroHourSource = new("generals_zh", caseSensitiveNames: false);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "InstallationDiscoveryTests_" + Guid.NewGuid());

    public InstallationDiscoveryTests()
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
    public void Discover_NoVariablesAndNoLocators_GeneralsAndZeroHourAreNotConfigured()
    {
        var discovery = new InstallationDiscovery([Generals(), ZeroHour()], [], new EnvironmentRecorder().Get);

        var results = discovery.DiscoverAll();

        Assert.All(results, result => Assert.Equal(ContentProviderAvailability.NotConfigured, result.Availability));
    }

    [Fact]
    public void Discover_EnvironmentRootValid_ReturnsAvailableWithoutBase()
    {
        var root = CreateRoot("generals", "generals.exe", "INI.big");
        var discovery = new InstallationDiscovery([Generals()], [], new EnvironmentRecorder(("CNC_GENERALS_PATH", root)).Get);

        var result = discovery.Discover(Generals());

        Assert.Equal(ContentProviderAvailability.Available, result.Availability);
        Assert.Equal(root, result.Installation!.Path);
        Assert.Null(result.Installation.BaseGame);
        Assert.Equal("CNC_GENERALS_PATH", result.Origin);
    }

    [Fact]
    public void Discover_PathOnlyProvider_IsAvailableWithPathAndNoInstallation()
    {
        var root = CreateRoot("path-only-bfme", "lotrbfme.exe");
        var discovery = new InstallationDiscovery([Bfme()], [], new EnvironmentRecorder(("BFME_PATH", root)).Get);

        var result = discovery.Discover(Bfme());

        Assert.Equal(ContentProviderAvailability.Available, result.Availability);
        Assert.Equal(root, result.Path);
        Assert.Null(result.Installation);
        Assert.Equal("BFME_PATH", result.Origin);
    }

    [Fact]
    public void Discover_CapitalisedGeneralsFiles_AreAvailable()
    {
        var root = CreateRoot("capital", "Generals.exe", "INI.big");
        var discovery = new InstallationDiscovery([Generals()], [], new EnvironmentRecorder(("CNC_GENERALS_PATH", root)).Get);

        var result = discovery.Discover(Generals());

        Assert.Equal(ContentProviderAvailability.Available, result.Availability);
    }

    [Fact]
    public void Discover_ExistingDirectoryWithoutFiles_ReportsMissingFiles()
    {
        var root = CreateRoot("empty");
        var discovery = new InstallationDiscovery([Generals()], [], new EnvironmentRecorder(("CNC_GENERALS_PATH", root)).Get);

        var result = discovery.Discover(Generals());

        Assert.Equal(ContentProviderAvailability.InvalidPath, result.Availability);
        Assert.Equal(new[] { "generals.exe", "INI.big" }, result.MissingItems);
    }

    [Fact]
    public void Discover_MissingDirectory_ReportsDirectoryDoesNotExist()
    {
        var missing = Path.Combine(_root, "missing");
        var discovery = new InstallationDiscovery([Generals()], [], new EnvironmentRecorder(("CNC_GENERALS_PATH", missing)).Get);

        var result = discovery.Discover(Generals());

        Assert.Equal(ContentProviderAvailability.InvalidPath, result.Availability);
        Assert.Equal(new[] { "directory does not exist" }, result.MissingItems);
    }

    [Fact]
    public void DiscoverAll_InvalidGeneralsPath_DoesNotBlockBfme()
    {
        var generalsMissing = Path.Combine(_root, "missing");
        var bfmeRoot = CreateRoot("bfme", "lotrbfme.exe");
        var catalog = new[] { Generals(), Bfme() };
        var discovery = new InstallationDiscovery(catalog, [], new EnvironmentRecorder(
            ("CNC_GENERALS_PATH", generalsMissing),
            ("BFME_PATH", bfmeRoot)).Get);

        var results = discovery.DiscoverAll().ToDictionary(result => result.Provider.Source.Id);

        Assert.Equal(ContentProviderAvailability.InvalidPath, results["generals"].Availability);
        Assert.Equal(ContentProviderAvailability.Available, results["bfme"].Availability);
        Assert.Equal(bfmeRoot, results["bfme"].Path);
        Assert.Null(results["bfme"].Installation);
    }

    [Fact]
    public void Discover_ExplicitPathValidWithInvalidVariable_IsAvailableFromExplicitPath()
    {
        var explicitRoot = CreateRoot("explicit", "generals.exe", "INI.big");
        var invalidRoot = CreateRoot("invalid");
        var discovery = new InstallationDiscovery([Generals()], [], new EnvironmentRecorder(("CNC_GENERALS_PATH", invalidRoot)).Get);
        var explicitPaths = new Dictionary<string, string> { ["generals"] = explicitRoot };

        var result = discovery.Discover(Generals(), explicitPaths);

        Assert.Equal(ContentProviderAvailability.Available, result.Availability);
        Assert.Equal("explicit path", result.Origin);
        Assert.Equal(explicitRoot, result.Installation!.Path);
    }

    [Fact]
    public void Discover_InvalidExplicitPathWithValidVariable_IsInvalidBecauseExplicitPathIsAuthoritative()
    {
        var validRoot = CreateRoot("valid", "generals.exe", "INI.big");
        var invalidExplicit = CreateRoot("explicit-invalid");
        var discovery = new InstallationDiscovery([Generals()], [], new EnvironmentRecorder(("CNC_GENERALS_PATH", validRoot)).Get);
        var explicitPaths = new Dictionary<string, string> { ["GENERALS"] = invalidExplicit };

        var result = discovery.Discover(Generals(), explicitPaths);

        Assert.Equal(ContentProviderAvailability.InvalidPath, result.Availability);
        Assert.Equal(invalidExplicit, result.Path);
        Assert.Null(result.Installation);
    }

    [Fact]
    public void Discover_TwoSteamLibrariesBothPresent_IsAmbiguousWithoutInstallation()
    {
        var first = CreateLibrary("lib0");
        var second = CreateLibrary("lib1");
        var firstGame = CreateGameDirectory(first, GeneralsFolder, "generals.exe", "INI.big");
        var secondGame = CreateGameDirectory(second, GeneralsFolder, "generals.exe", "INI.big");
        var manifest = WriteManifest((first, [GeneralsAppId]), (second, [GeneralsAppId]));
        var discovery = new InstallationDiscovery([Generals()], [new SteamInstallationLocator(manifest)], new EnvironmentRecorder().Get);

        var result = discovery.Discover(Generals());

        Assert.Equal(ContentProviderAvailability.Ambiguous, result.Availability);
        Assert.Equal(new[] { firstGame, secondGame }, result.CandidatePaths);
        Assert.Null(result.Installation);
    }

    [Fact]
    public void Discover_TwoSteamLibrariesOnePresent_IsAvailableAutoDiscovered()
    {
        var first = CreateLibrary("lib0");
        var second = CreateLibrary("lib1");
        var onlyGame = CreateGameDirectory(second, GeneralsFolder, "generals.exe", "INI.big");
        var manifest = WriteManifest((first, [GeneralsAppId]), (second, [GeneralsAppId]));
        var discovery = new InstallationDiscovery([Generals()], [new SteamInstallationLocator(manifest)], new EnvironmentRecorder().Get);

        var result = discovery.Discover(Generals());

        Assert.Equal(ContentProviderAvailability.Available, result.Availability);
        Assert.Equal(onlyGame, result.Installation!.Path);
        Assert.Equal("auto-discovered", result.Origin);
    }

    [Fact]
    public void Discover_ZeroHourWithValidBase_ReturnsInstallationWithBaseGame()
    {
        var zeroHourRoot = CreateRoot("zh", "generals.exe", "INIZH.big");
        var generalsRoot = CreateRoot("generals", "generals.exe", "INI.big");
        var discovery = CreateZeroHourDiscovery(new EnvironmentRecorder(
            ("CNC_GENERALS_ZH_PATH", zeroHourRoot),
            ("CNC_GENERALS_PATH", generalsRoot)).Get);

        var result = discovery.Discover(ZeroHour());

        Assert.Equal(ContentProviderAvailability.Available, result.Availability);
        Assert.Equal(zeroHourRoot, result.Installation!.Path);
        Assert.Equal(generalsRoot, result.Installation.BaseGame!.Path);
    }

    [Fact]
    public void Discover_ZeroHourBaseVariableUnset_IsMissingBaseNotConfigured()
    {
        var zeroHourRoot = CreateRoot("zh", "generals.exe", "INIZH.big");
        var discovery = CreateZeroHourDiscovery(new EnvironmentRecorder(("CNC_GENERALS_ZH_PATH", zeroHourRoot)).Get);

        var result = discovery.Discover(ZeroHour());

        Assert.Equal(ContentProviderAvailability.MissingBaseDependency, result.Availability);
        Assert.Equal(zeroHourRoot, result.Path);
        Assert.Equal(ContentProviderAvailability.NotConfigured, result.BaseProvider!.Availability);
    }

    [Fact]
    public void Discover_ZeroHourBaseInvalid_IsMissingBaseInvalidPath()
    {
        var zeroHourRoot = CreateRoot("zh", "generals.exe", "INIZH.big");
        var invalidBase = CreateRoot("base-invalid");
        var discovery = CreateZeroHourDiscovery(new EnvironmentRecorder(
            ("CNC_GENERALS_ZH_PATH", zeroHourRoot),
            ("CNC_GENERALS_PATH", invalidBase)).Get);

        var result = discovery.Discover(ZeroHour());

        Assert.Equal(ContentProviderAvailability.MissingBaseDependency, result.Availability);
        Assert.Equal(ContentProviderAvailability.InvalidPath, result.BaseProvider!.Availability);
    }

    [Fact]
    public void Discover_ZeroHourBaseUnsetButExplicitGeneralsPath_IsAvailable()
    {
        var zeroHourRoot = CreateRoot("zh", "generals.exe", "INIZH.big");
        var generalsRoot = CreateRoot("generals", "generals.exe", "INI.big");
        var discovery = CreateZeroHourDiscovery(new EnvironmentRecorder(("CNC_GENERALS_ZH_PATH", zeroHourRoot)).Get);
        var explicitPaths = new Dictionary<string, string> { ["generals"] = generalsRoot };

        var result = discovery.Discover(ZeroHour(), explicitPaths);

        Assert.Equal(ContentProviderAvailability.Available, result.Availability);
        Assert.Equal(generalsRoot, result.Installation!.BaseGame!.Path);
    }

    [Fact]
    public void DiscoverAll_ReversedCatalog_GivesSameAvailabilityAndPathPerSourceId()
    {
        var zeroHourRoot = CreateRoot("zh", "generals.exe", "INIZH.big");
        var generalsRoot = CreateRoot("generals", "generals.exe", "INI.big");
        var bfmeMissing = Path.Combine(_root, "bfme-missing");
        var environment = new EnvironmentRecorder(
            ("CNC_GENERALS_ZH_PATH", zeroHourRoot),
            ("CNC_GENERALS_PATH", generalsRoot),
            ("BFME_PATH", bfmeMissing)).Get;

        var forward = new InstallationDiscovery([Generals(), ZeroHour(), Bfme()], [], environment).DiscoverAll();
        var reverse = new InstallationDiscovery([Bfme(), ZeroHour(), Generals()], [], environment).DiscoverAll();

        var forwardById = forward.ToDictionary(result => result.Provider.Source.Id);
        var reverseById = reverse.ToDictionary(result => result.Provider.Source.Id);
        Assert.Equal(3, reverseById.Count);
        foreach (var (id, result) in forwardById)
        {
            Assert.Equal(result.Availability, reverseById[id].Availability);
            Assert.Equal(result.Path, reverseById[id].Path);
        }
    }

    [Fact]
    public void DiscoverAll_LocatorThrows_GeneralsIsErrorAndEngineHostIsAvailable()
    {
        var fileSystem = new UnitPackageMemoryFileSystem();
        var engineHost = ContentProviderDescriptor.ForEngineHost(ContentSource.Panopticon, "Panopticon engine", GeneralsDefinition.Instance, () => fileSystem);
        var discovery = new InstallationDiscovery([Generals(), engineHost], [new ThrowingLocator("locator failed")], new EnvironmentRecorder().Get);

        var results = discovery.DiscoverAll().ToDictionary(result => result.Provider.Source.Id);

        Assert.Equal(ContentProviderAvailability.Error, results["generals"].Availability);
        Assert.Equal("locator failed", results["generals"].Error);
        Assert.Equal(ContentProviderAvailability.Available, results["panopticon"].Availability);
        Assert.Null(results["panopticon"].Installation!.Path);
        Assert.Same(fileSystem, results["panopticon"].Installation!.CreateFileSystem());
    }

    [Fact]
    public void Discover_ProbeThrows_IsErrorWithExceptionMessage()
    {
        var root = CreateRoot("probe");
        var probing = ContentProviderDescriptor.ForProbe(
            new ContentSource("probing", caseSensitiveNames: false),
            "Probing provider",
            ContentProviderCapabilities.Models,
            "PROBING_PATH",
            _ => throw new InvalidOperationException("probe failed"));
        var discovery = new InstallationDiscovery([probing], [], new EnvironmentRecorder(("PROBING_PATH", root)).Get);

        var result = discovery.Discover(probing);

        Assert.Equal(ContentProviderAvailability.Error, result.Availability);
        Assert.Equal("probe failed", result.Error);
    }

    [Fact]
    public void DiscoverAll_EnvironmentRead_OnlyForProvidersThatDeclareVariable()
    {
        var fileSystem = new UnitPackageMemoryFileSystem();
        var engineHost = ContentProviderDescriptor.ForEngineHost(ContentSource.Panopticon, "Panopticon engine", GeneralsDefinition.Instance, () => fileSystem);
        var ee2 = ContentProviderDescriptor.ForPathSource(ContentSource.Ee2, "Empire Earth II", ContentProviderCapabilities.Models, "EMPIRE_EARTH_II_PATH", ["zips/graphics.zip"]);
        var recorder = new EnvironmentRecorder();
        var discovery = new InstallationDiscovery([engineHost, ee2], [], recorder.Get);

        discovery.DiscoverAll();

        Assert.Equal(new[] { "EMPIRE_EARTH_II_PATH" }, recorder.Requested);
    }

    [Fact]
    public void ForDefinition_ExposesVariableBaseAndFiles()
    {
        var generals = Generals();
        var zeroHour = ZeroHour();

        Assert.Equal("CNC_GENERALS_PATH", generals.EnvironmentVariable);
        Assert.Equal("CNC_GENERALS_ZH_PATH", zeroHour.EnvironmentVariable);
        Assert.Equal("generals", zeroHour.RequiredBaseSourceId);
        Assert.Null(generals.RequiredBaseSourceId);
        Assert.Equal(GeneralsDefinition.RequiredInstallFiles, generals.RequiredInstallFiles);
        Assert.Equal(GeneralsZeroHourDefinition.RequiredInstallFiles, zeroHour.RequiredInstallFiles);
        Assert.True(generals.RequiresInstallation);
    }

    [Fact]
    public void ForDefinition_ProbeAgreesWithDefinitionProbe()
    {
        var descriptor = Generals();
        var files = GeneralsDefinition.RequiredInstallFiles;

        var complete = CreateRoot("complete", files);
        Assert.Equal(GeneralsDefinition.Instance.Probe(complete), descriptor.Probe(complete).IsValid);
        Assert.True(descriptor.Probe(complete).IsValid);

        for (var missingIndex = 0; missingIndex < files.Length; missingIndex++)
        {
            var present = files.Where((_, index) => index != missingIndex).ToArray();
            var root = CreateRoot("missing-" + missingIndex, present);

            Assert.Equal(GeneralsDefinition.Instance.Probe(root), descriptor.Probe(root).IsValid);
            Assert.False(descriptor.Probe(root).IsValid);
            Assert.Equal(new[] { files[missingIndex] }, descriptor.Probe(root).Missing);
        }
    }

    [Fact]
    public void Describe_Available_ContainsPath()
    {
        var root = CreateRoot("describe-available", "generals.exe", "INI.big");
        var result = new InstallationDiscovery([Generals()], [], new EnvironmentRecorder(("CNC_GENERALS_PATH", root)).Get).Discover(Generals());

        Assert.Equal($"available: {root}", result.Describe());
    }

    [Fact]
    public void Describe_EngineOwned_SaysEngineOwnedContent()
    {
        var engineHost = ContentProviderDescriptor.ForEngineHost(ContentSource.Panopticon, "Panopticon engine", GeneralsDefinition.Instance, () => new UnitPackageMemoryFileSystem());
        var result = new InstallationDiscovery([engineHost], [], new EnvironmentRecorder().Get).Discover(engineHost);

        Assert.Equal("available: engine-owned content", result.Describe());
    }

    [Fact]
    public void Describe_NotConfigured_NamesVariable()
    {
        var result = new InstallationDiscovery([Generals()], [], new EnvironmentRecorder().Get).Discover(Generals());

        Assert.Equal("not configured: set CNC_GENERALS_PATH=<installation path>", result.Describe());
    }

    [Fact]
    public void Describe_InvalidPathWithMissingFiles_ListsFiles()
    {
        var root = CreateRoot("describe-missing");
        var result = new InstallationDiscovery([Generals()], [], new EnvironmentRecorder(("CNC_GENERALS_PATH", root)).Get).Discover(Generals());

        Assert.Equal($"invalid path: {root} is missing generals.exe, INI.big", result.Describe());
    }

    [Fact]
    public void Describe_InvalidPathDirectoryMissing_SaysDoesNotExist()
    {
        var missing = Path.Combine(_root, "describe-absent");
        var result = new InstallationDiscovery([Generals()], [], new EnvironmentRecorder(("CNC_GENERALS_PATH", missing)).Get).Discover(Generals());

        Assert.Equal($"invalid path: {missing} does not exist", result.Describe());
    }

    [Fact]
    public void Describe_MissingBase_NamesBaseDisplayName()
    {
        var zeroHourRoot = CreateRoot("describe-zh", "generals.exe", "INIZH.big");
        var result = CreateZeroHourDiscovery(new EnvironmentRecorder(("CNC_GENERALS_ZH_PATH", zeroHourRoot)).Get).Discover(ZeroHour());

        Assert.Equal("missing base game: Command & Conquer (tm): Generals is not configured", result.Describe());
    }

    [Fact]
    public void Describe_Ambiguous_ListsCandidatePaths()
    {
        var first = CreateLibrary("describe-lib0");
        var second = CreateLibrary("describe-lib1");
        var firstGame = CreateGameDirectory(first, GeneralsFolder, "generals.exe", "INI.big");
        var secondGame = CreateGameDirectory(second, GeneralsFolder, "generals.exe", "INI.big");
        var manifest = WriteManifest((first, [GeneralsAppId]), (second, [GeneralsAppId]));
        var result = new InstallationDiscovery([Generals()], [new SteamInstallationLocator(manifest)], new EnvironmentRecorder().Get).Discover(Generals());

        Assert.Equal($"ambiguous: {firstGame}; {secondGame}", result.Describe());
    }

    [Fact]
    public void Describe_Error_ContainsMessage()
    {
        var result = new InstallationDiscovery([Generals()], [new ThrowingLocator("describe locator failed")], new EnvironmentRecorder().Get).Discover(Generals());

        Assert.Equal("error: describe locator failed", result.Describe());
    }

    private static ContentProviderDescriptor Generals()
    {
        return ContentProviderDescriptor.ForDefinition(ContentSource.Generals, GeneralsDefinition.Instance, AllCapabilities, GeneralsDefinition.RequiredInstallFiles);
    }

    private static ContentProviderDescriptor ZeroHour()
    {
        return ContentProviderDescriptor.ForDefinition(ZeroHourSource, GeneralsZeroHourDefinition.Instance, AllCapabilities, GeneralsZeroHourDefinition.RequiredInstallFiles, "generals");
    }

    private static ContentProviderDescriptor Bfme()
    {
        return ContentProviderDescriptor.ForPathSource(
            new ContentSource("bfme", caseSensitiveNames: false),
            "Battle for Middle-earth",
            ContentProviderCapabilities.Models,
            "BFME_PATH",
            ["lotrbfme.exe"]);
    }

    private static InstallationDiscovery CreateZeroHourDiscovery(Func<string, string?> environment)
    {
        return new InstallationDiscovery([Generals(), ZeroHour()], [], environment);
    }

    private string CreateRoot(string name, params string[] files)
    {
        var root = Path.Combine(_root, name);
        Directory.CreateDirectory(root);
        foreach (var file in files)
        {
            File.Create(Path.Combine(root, file)).Dispose();
        }

        return root;
    }

    private string CreateLibrary(string name)
    {
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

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
            builder.AppendLine($"\t\t\"path\"\t\t\"{libraryPath.Replace("\\", "\\\\")}\"");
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

    private sealed class EnvironmentRecorder(params (string Name, string Value)[] values)
    {
        private readonly Dictionary<string, string> _values = values.ToDictionary(v => v.Name, v => v.Value);

        public List<string> Requested { get; } = [];

        public string? Get(string name)
        {
            Requested.Add(name);
            return _values.TryGetValue(name, out var value) ? value : null;
        }
    }

    private sealed class ThrowingLocator(string message) : IInstallationLocator
    {
        public IEnumerable<GameInstallation> FindInstallations(IGameDefinition game)
        {
            throw new InvalidOperationException(message);
        }

        public IEnumerable<string> FindInstallationPaths(IGameDefinition game)
        {
            throw new InvalidOperationException(message);
        }
    }
}
