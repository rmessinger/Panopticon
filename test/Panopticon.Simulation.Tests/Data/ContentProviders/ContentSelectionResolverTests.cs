using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Importing.Units.Packages;
using Panopticon.Data;
using Panopticon.Mods.Bfme;
using Panopticon.Mods.Generals;
using Xunit;

namespace Panopticon.Tests.Data.ContentProviders;

public sealed class ContentSelectionResolverTests : IDisposable
{
    private const ContentProviderCapabilities AllCapabilities = ContentProviderCapabilities.Models | ContentProviderCapabilities.Maps | ContentProviderCapabilities.Rules;

    private static readonly ContentSource ZeroHour = new("generals_zh", caseSensitiveNames: false);
    private static readonly ContentSource Bfme = new("bfme", caseSensitiveNames: false);
    private static readonly SelectionOptionNames LauncherNames = new("--gamepath", "--basegamepath", "--map-source", "--model-source", "--list-sources");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ContentSelectionResolverTests_" + Guid.NewGuid());

    public ContentSelectionResolverTests()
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
    public void Resolve_TitleWithRulesMapsAndModels_SharesMapAndRulesInstallation()
    {
        var generals = GeneralsRoot("title-generals");
        var resolver = CreateResolver(Catalog());

        var result = resolver.Resolve(new ContentSelection(
            ContentSource.Generals,
            [ContentSource.Generals],
            explicitPaths: Paths(("generals", generals))));

        Assert.True(result.Succeeded);
        Assert.Empty(result.Failures);
        Assert.Same(result.RulesHostInstallation, result.MapProvider!.Installation);
        Assert.Equal(generals, result.MapProvider!.Installation!.Path);
        Assert.Single(result.ModelProviders);
    }

    [Fact]
    public void Resolve_ChangingMapOrModels_PreservesTheOther()
    {
        var generals = GeneralsRoot("preserve-generals");
        var zeroHour = ZeroHourRoot("preserve-zh");
        var ee2 = Ee2Root("preserve-ee2");
        var paths = Paths(("generals", generals), ("generals_zh", zeroHour), ("ee2", ee2));
        var resolver = CreateResolver(Catalog());

        var withGenerals = resolver.Resolve(new ContentSelection(ContentSource.Generals, [ContentSource.Ee2], explicitPaths: paths));
        var withZeroHour = resolver.Resolve(new ContentSelection(ZeroHour, [ContentSource.Ee2], explicitPaths: paths));
        var withoutModels = resolver.Resolve(new ContentSelection(ContentSource.Generals, [], explicitPaths: paths));

        Assert.True(withGenerals.Succeeded);
        Assert.True(withZeroHour.Succeeded);
        Assert.True(withoutModels.Succeeded);
        Assert.Equal(ee2, withGenerals.ModelProviders.Single().Path);
        Assert.Equal(ee2, withZeroHour.ModelProviders.Single().Path);
        Assert.Equal(generals, withGenerals.MapProvider!.Installation!.Path);
        Assert.Equal(zeroHour, withZeroHour.MapProvider!.Installation!.Path);
        Assert.NotEqual(withGenerals.MapProvider.Installation.Path, withZeroHour.MapProvider.Installation.Path);
        Assert.Equal(generals, withoutModels.MapProvider!.Installation!.Path);
        Assert.Empty(withoutModels.ModelProviders);
    }

    [Fact]
    public void Resolve_SingleSelfHostingModelWithoutMapOrRulesHost_BecomesTheRulesHost()
    {
        var generals = GeneralsRoot("host-generals");
        var resolver = CreateResolver(Catalog());

        var result = resolver.Resolve(new ContentSelection(modelProviders: [ContentSource.Generals], explicitPaths: Paths(("generals", generals))));

        Assert.True(result.Succeeded);
        Assert.Empty(result.Failures);
        Assert.Equal("generals", result.RulesHostProvider!.Source.Id);
        Assert.Equal(generals, result.RulesHostInstallation!.Path);
        Assert.Single(result.ModelProviders);
    }

    [Fact]
    public void Resolve_BaseAndExpansionModels_ExpansionHostsInBothSelectionOrders()
    {
        var generals = GeneralsRoot("reduce-generals");
        var zeroHour = ZeroHourRoot("reduce-zh");
        var paths = Paths(("generals", generals), ("generals_zh", zeroHour));
        var resolver = CreateResolver(Catalog());

        var zeroHourFirst = resolver.Resolve(new ContentSelection(modelProviders: [ZeroHour, ContentSource.Generals], explicitPaths: paths));
        var generalsFirst = resolver.Resolve(new ContentSelection(modelProviders: [ContentSource.Generals, ZeroHour], explicitPaths: paths));

        foreach (var result in new[] { zeroHourFirst, generalsFirst })
        {
            Assert.True(result.Succeeded);
            Assert.Empty(result.Failures);
            Assert.Equal("generals_zh", result.RulesHostProvider!.Source.Id);
            Assert.Equal(zeroHour, result.RulesHostInstallation!.Path);
        }
    }

    [Fact]
    public void Resolve_TwoUnrelatedTitlesWithoutRulesHost_FailsEachRequirementTheSameInBothOrders()
    {
        var generals = GeneralsRoot("unrelated-generals");
        var bfme = BfmeRoot("unrelated-bfme");
        var paths = Paths(("generals", generals), ("bfme", bfme));
        var resolver = CreateResolver(CatalogWithBfme(), names: LauncherNames);

        var generalsFirst = resolver.Resolve(new ContentSelection(modelProviders: [ContentSource.Generals, Bfme], explicitPaths: paths));
        var bfmeFirst = resolver.Resolve(new ContentSelection(modelProviders: [Bfme, ContentSource.Generals], explicitPaths: paths));

        foreach (var result in new[] { generalsFirst, bfmeFirst })
        {
            Assert.False(result.Succeeded);
            Assert.Empty(result.ModelProviders);
            Assert.Equal(2, result.Failures.Count);
            Assert.All(result.Failures, failure => Assert.Equal(ContentResolutionFailureReason.RulesHostMismatch, failure.Reason));
            Assert.Contains(result.Failures, failure => failure.Provider!.Source.Id == "generals");
            Assert.Contains(result.Failures, failure => failure.Provider!.Source.Id == "bfme");
            Assert.All(result.Failures, failure => Assert.Contains("--map-source", failure.CorrectiveAction));
            Assert.All(result.Failures, failure => Assert.Contains("--model-source", failure.CorrectiveAction));
        }

        Assert.Equal(FailureText(generalsFirst), FailureText(bfmeFirst));
    }

    [Fact]
    public void Resolve_ExplicitRulesHostNotHostingTheModel_FailsAndBaseHostSucceeds()
    {
        var generals = GeneralsRoot("conflict-generals");
        var zeroHour = ZeroHourRoot("conflict-zh");
        var bfme = BfmeRoot("conflict-bfme");
        var paths = Paths(("generals", generals), ("generals_zh", zeroHour), ("bfme", bfme));
        var resolver = CreateResolver(CatalogWithBfme());

        var bfmeHost = resolver.Resolve(new ContentSelection(modelProviders: [ContentSource.Generals], rulesHost: Bfme, explicitPaths: paths));
        var engineHost = resolver.Resolve(new ContentSelection(modelProviders: [ContentSource.Generals], rulesHost: ContentSource.Panopticon, explicitPaths: Paths(("generals", generals))));
        var baseHost = resolver.Resolve(new ContentSelection(modelProviders: [ContentSource.Generals], rulesHost: ZeroHour, explicitPaths: paths));

        var bfmeFailure = Assert.Single(bfmeHost.Failures);
        Assert.Equal(ContentResolutionFailureReason.RulesHostMismatch, bfmeFailure.Reason);
        Assert.Equal("generals", bfmeFailure.Provider!.Source.Id);
        Assert.Contains("bfme", bfmeFailure.Message);
        Assert.Contains("generals", bfmeFailure.Message);

        var engineFailure = Assert.Single(engineHost.Failures);
        Assert.Equal(ContentResolutionFailureReason.RulesHostMismatch, engineFailure.Reason);
        Assert.Contains("panopticon", engineFailure.Message);

        Assert.True(baseHost.Succeeded);
        Assert.Equal("generals_zh", baseHost.RulesHostProvider!.Source.Id);
    }

    [Fact]
    public void Resolve_MapProviderWithRules_StaysHostAndForeignTitleModelFails()
    {
        var generals = GeneralsRoot("map-host-generals");
        var zeroHour = ZeroHourRoot("map-host-zh");
        var bfme = BfmeRoot("map-host-bfme");
        var resolver = CreateResolver(CatalogWithBfme(), names: LauncherNames);

        var failure = Assert.Single(resolver.Resolve(new ContentSelection(
            ContentSource.Generals,
            [Bfme],
            explicitPaths: Paths(("generals", generals), ("bfme", bfme)))).Failures);

        Assert.Equal(ContentResolutionFailureReason.RulesHostMismatch, failure.Reason);
        Assert.Equal("bfme", failure.Provider!.Source.Id);
        Assert.Contains("bfme", failure.Message);
        Assert.Contains("generals", failure.Message);
        Assert.Contains("--map-source", failure.CorrectiveAction);
        Assert.Contains("--model-source", failure.CorrectiveAction);

        var mapHosted = resolver.Resolve(new ContentSelection(ZeroHour, [ContentSource.Generals], explicitPaths: Paths(("generals", generals), ("generals_zh", zeroHour))));
        Assert.True(mapHosted.Succeeded);
        Assert.Equal("generals_zh", mapHosted.RulesHostProvider!.Source.Id);
    }

    [Fact]
    public void Resolve_PathOnlyModelsWithoutMap_EngineHostsRulesAndKeepsModelOrder()
    {
        var ee2 = Ee2Root("mixed-ee2");
        var resolver = CreateResolver(Catalog());

        var result = resolver.Resolve(new ContentSelection(
            modelProviders: [ContentSource.Ee2],
            explicitPaths: Paths(("ee2", ee2))));

        Assert.True(result.Succeeded);
        Assert.Equal(ContentSource.Panopticon.Id, result.RulesHostProvider!.Source.Id);
        Assert.Null(result.RulesHostInstallation!.Path);
        Assert.Null(result.MapProvider);
        Assert.Equal(new[] { ee2 }, result.ModelProviders.Select(provider => provider.Path));
    }

    [Fact]
    public void Resolve_PathOnlyModelsWithATitleModel_TitleHostsRules()
    {
        var generals = GeneralsRoot("mixed-generals");
        var ee2 = Ee2Root("mixed-ee2");
        var resolver = CreateResolver(Catalog());

        var result = resolver.Resolve(new ContentSelection(
            modelProviders: [ContentSource.Ee2, ContentSource.Generals],
            explicitPaths: Paths(("generals", generals), ("ee2", ee2))));

        Assert.True(result.Succeeded);
        Assert.Equal("generals", result.RulesHostProvider!.Source.Id);
        Assert.Equal(new[] { ee2, generals }, result.ModelProviders.Select(provider => provider.Path));
    }

    [Fact]
    public void Resolve_PathOnlyModelProvider_IsAvailableWithPathAndNoInstallation()
    {
        var ee2 = Ee2Root("path-only-ee2");
        var resolver = CreateResolver(Catalog());

        var result = resolver.Resolve(new ContentSelection(
            modelProviders: [ContentSource.Ee2],
            rulesHost: ContentSource.Panopticon,
            explicitPaths: Paths(("ee2", ee2))));

        Assert.True(result.Succeeded);
        var model = Assert.Single(result.ModelProviders);
        Assert.Equal(ContentProviderAvailability.Available, model.Availability);
        Assert.Null(model.Installation);
        Assert.Equal(ee2, model.Path);
    }

    [Fact]
    public void Resolve_PathOnlyRulesHost_FailsBecauseRulesNeedAnInstallation()
    {
        var root = CreateRoot("path-only-rules", "rules.txt");
        var catalog = new[]
        {
            ContentProviderDescriptor.ForPathSource(new ContentSource("rulespath", caseSensitiveNames: false), "Rules path", ContentProviderCapabilities.Rules, "RULESPATH_PATH", ["rules.txt"]),
        };
        var resolver = new ContentSelectionResolver(new InstallationDiscovery(catalog, [], NoEnvironment), catalog);

        var failure = Assert.Single(resolver.Resolve(new ContentSelection(
            rulesHost: new ContentSource("rulespath", caseSensitiveNames: false),
            explicitPaths: Paths(("rulespath", root)))).Failures);

        Assert.Equal(ContentResolutionFailureReason.Error, failure.Reason);
        Assert.Equal("scenario", failure.RequestingContent);
        Assert.Contains("has no game definition", failure.Message);
    }

    [Fact]
    public void Resolve_ZeroHourWithBase_Succeeds()
    {
        var generals = GeneralsRoot("zh-base-generals");
        var zeroHour = ZeroHourRoot("zh-base-zh");
        var resolver = CreateResolver(Catalog());

        var result = resolver.Resolve(new ContentSelection(ZeroHour, explicitPaths: Paths(("generals", generals), ("generals_zh", zeroHour))));

        Assert.True(result.Succeeded);
        Assert.Equal(zeroHour, result.MapProvider!.Installation!.Path);
        Assert.Equal(generals, result.MapProvider.Installation.BaseGame!.Path);
    }

    [Fact]
    public void Resolve_ZeroHourWithoutBase_FailsWithMissingBaseDependency()
    {
        var catalog = Catalog();
        var resolver = CreateResolver(catalog, names: LauncherNames);
        var zeroHour = ZeroHourRoot("zh-no-base");

        var result = resolver.Resolve(new ContentSelection(ZeroHour, explicitPaths: Paths(("generals_zh", zeroHour))));

        Assert.False(result.Succeeded);
        var failure = Assert.Single(result.Failures);
        Assert.Equal(ContentResolutionFailureReason.MissingBaseDependency, failure.Reason);
        Assert.Same(catalog.Single(provider => provider.Source.Id == "generals_zh"), failure.Provider);
        Assert.Equal("generals_zh", failure.RequestingContent);
        Assert.Contains("Command & Conquer (tm): Generals", failure.Message);
        Assert.Contains("CNC_GENERALS_PATH", failure.CorrectiveAction);
        Assert.Contains("--basegamepath", failure.CorrectiveAction);
    }

    [Fact]
    public void Resolve_InvalidMapAndNotConfiguredModel_ReportsBothAndNoInstallations()
    {
        var empty = EmptyRoot("all-or-nothing-generals");
        var resolver = CreateResolver(Catalog(), environment: new EnvironmentValues(("CNC_GENERALS_PATH", empty)).Get, names: LauncherNames);

        var result = resolver.Resolve(new ContentSelection(ContentSource.Generals, [ContentSource.Ee2], rulesHost: ContentSource.Panopticon));

        Assert.False(result.Succeeded);
        Assert.Null(result.MapProvider);
        Assert.Empty(result.ModelProviders);
        Assert.Equal(2, result.Failures.Count);
        Assert.Equal("map", result.Failures[0].RequestingContent);
        Assert.Equal("model", result.Failures[1].RequestingContent);
        Assert.Contains("CNC_GENERALS_PATH", result.Failures[0].CorrectiveAction);
        Assert.Contains("--gamepath", result.Failures[0].CorrectiveAction);
        Assert.Contains("EMPIRE_EARTH_II_PATH", result.Failures[1].CorrectiveAction);
    }

    [Fact]
    public void Resolve_NotConfigured_ActionNamesVariableAndPathOption()
    {
        var resolver = CreateResolver(Catalog(), names: LauncherNames);

        var failure = Assert.Single(resolver.Resolve(new ContentSelection(ContentSource.Generals)).Failures);

        Assert.Equal(ContentResolutionFailureReason.NotConfigured, failure.Reason);
        Assert.Contains("CNC_GENERALS_PATH", failure.CorrectiveAction);
        Assert.Contains("--gamepath", failure.CorrectiveAction);
    }

    [Fact]
    public void Resolve_InvalidPath_MessageListsMissingFiles()
    {
        var empty = EmptyRoot("invalid-generals");
        var resolver = CreateResolver(Catalog());

        var failure = Assert.Single(resolver.Resolve(new ContentSelection(ContentSource.Generals, explicitPaths: Paths(("generals", empty)))).Failures);

        Assert.Equal(ContentResolutionFailureReason.InvalidPath, failure.Reason);
        Assert.Contains("generals.exe", failure.Message);
        Assert.Contains("INI.big", failure.Message);
    }

    [Fact]
    public void Resolve_Ambiguous_MessageListsBothCandidatesAndActionNamesPathOption()
    {
        var first = GeneralsRoot("ambiguous-first");
        var second = GeneralsRoot("ambiguous-second");
        var resolver = CreateResolver(Catalog(), locators: [new FixedPathLocator(first, second)], names: LauncherNames);

        var failure = Assert.Single(resolver.Resolve(new ContentSelection(ContentSource.Generals)).Failures);

        Assert.Equal(ContentResolutionFailureReason.Ambiguous, failure.Reason);
        Assert.Contains(first, failure.Message);
        Assert.Contains(second, failure.Message);
        Assert.Contains("--gamepath", failure.CorrectiveAction);
    }

    [Fact]
    public void Resolve_UnknownMapProvider_ActionNamesMapSourceAndListSources()
    {
        var resolver = CreateResolver(Catalog(), names: LauncherNames);

        var failure = Assert.Single(resolver.Resolve(new ContentSelection(new ContentSource("nowhere", caseSensitiveNames: false), rulesHost: ContentSource.Panopticon)).Failures);

        Assert.Equal(ContentResolutionFailureReason.UnknownProvider, failure.Reason);
        Assert.Equal("map", failure.RequestingContent);
        Assert.Contains("--map-source", failure.CorrectiveAction);
        Assert.Contains("--list-sources", failure.CorrectiveAction);
    }

    [Fact]
    public void Resolve_MapSourceOnEe2_IsCapabilityNotAdvertisedForMap()
    {
        var resolver = CreateResolver(Catalog(), names: LauncherNames);

        var failure = Assert.Single(resolver.Resolve(new ContentSelection(ContentSource.Ee2, rulesHost: ContentSource.Panopticon)).Failures);

        Assert.Equal(ContentResolutionFailureReason.CapabilityNotAdvertised, failure.Reason);
        Assert.Equal("map", failure.RequestingContent);
        Assert.Contains("does not provide maps", failure.Message);
        Assert.Contains("--map-source", failure.CorrectiveAction);
    }

    [Fact]
    public void Resolve_ExplicitRulesHostEe2_IsCapabilityNotAdvertisedForScenario()
    {
        var generals = GeneralsRoot("scenario-generals");
        var resolver = CreateResolver(Catalog(), names: LauncherNames);

        var failure = Assert.Single(resolver.Resolve(new ContentSelection(
            ContentSource.Generals,
            rulesHost: ContentSource.Ee2,
            explicitPaths: Paths(("generals", generals)))).Failures);

        Assert.Equal(ContentResolutionFailureReason.CapabilityNotAdvertised, failure.Reason);
        Assert.Equal("scenario", failure.RequestingContent);
    }

    [Fact]
    public void Resolve_ReversedCatalog_GivesIdenticalOutcomes()
    {
        var generals = GeneralsRoot("order-generals");
        var zeroHour = ZeroHourRoot("order-zh");
        var ee2 = Ee2Root("order-ee2");
        var paths = Paths(("generals", generals), ("generals_zh", zeroHour), ("ee2", ee2));
        var succeeding = new ContentSelection(ZeroHour, [ContentSource.Ee2, ContentSource.Generals], explicitPaths: paths);
        var failing = new ContentSelection(ZeroHour, [ContentSource.Ee2], explicitPaths: Paths(("generals_zh", zeroHour)));

        var forwardCatalog = Catalog();
        var reverseCatalog = Catalog().Reverse().ToList();

        var forwardSuccess = Describe(CreateResolver(forwardCatalog).Resolve(succeeding));
        var reverseSuccess = Describe(CreateResolver(reverseCatalog).Resolve(succeeding));
        var forwardFailure = Describe(CreateResolver(forwardCatalog, names: LauncherNames).Resolve(failing));
        var reverseFailure = Describe(CreateResolver(reverseCatalog, names: LauncherNames).Resolve(failing));

        Assert.Equal(forwardSuccess, reverseSuccess);
        Assert.Equal(forwardFailure, reverseFailure);
        Assert.Contains($"rules=generals_zh:{zeroHour}", forwardSuccess);
        Assert.Contains("needs its base game", forwardFailure);
    }

    [Fact]
    public void Resolve_NoOptionNames_NoFailureTextContainsDoubleDash()
    {
        var resolver = CreateResolver(Catalog(), names: SelectionOptionNames.None);

        var result = resolver.Resolve(new ContentSelection(ContentSource.Generals, [ContentSource.Ee2], rulesHost: ContentSource.Panopticon));

        Assert.Equal(2, result.Failures.Count);
        Assert.All(result.Failures, failure => Assert.DoesNotContain("--", failure.ToString()));
    }

    [Fact]
    public void Resolve_LauncherOptionNames_AppearInCorrespondingActions()
    {
        var zeroHour = ZeroHourRoot("launcher-zh");
        var missingBase = CreateResolver(Catalog(), names: LauncherNames)
            .Resolve(new ContentSelection(ZeroHour, explicitPaths: Paths(("generals_zh", zeroHour))));
        var unknown = CreateResolver(Catalog(), names: LauncherNames)
            .Resolve(new ContentSelection(new ContentSource("nowhere", caseSensitiveNames: false), rulesHost: ContentSource.Panopticon));

        Assert.Contains("--basegamepath", Assert.Single(missingBase.Failures).CorrectiveAction);
        var unknownFailure = Assert.Single(unknown.Failures);
        Assert.Contains("--map-source", unknownFailure.CorrectiveAction);
        Assert.Contains("--list-sources", unknownFailure.CorrectiveAction);
    }

    [Fact]
    public void Resolve_SameProviderInThreeRoles_ReportsOneFailureWithAllRoles()
    {
        var resolver = CreateResolver(Catalog());

        var failure = Assert.Single(resolver.Resolve(new ContentSelection(ContentSource.Generals, [ContentSource.Generals])).Failures);

        Assert.Equal("map, model, scenario", failure.RequestingContent);
        Assert.Equal(ContentResolutionFailureReason.NotConfigured, failure.Reason);
    }

    [Fact]
    public void Constructor_DuplicateSourceId_ThrowsArgumentException()
    {
        var catalog = new[]
        {
            ContentProviderDescriptor.ForPathSource(ContentSource.Ee2, "Empire Earth II", ContentProviderCapabilities.Models, "EMPIRE_EARTH_II_PATH", ["zips/graphics.zip"]),
            ContentProviderDescriptor.ForPathSource(ContentSource.Ee2, "Empire Earth II copy", ContentProviderCapabilities.Models, "EE2_COPY_PATH", ["zips/graphics.zip"]),
        };
        Assert.Throws<ArgumentException>(() => new ContentSelectionResolver(new InstallationDiscovery(catalog, [], _ => null), catalog));
    }

    [Fact]
    public void Resolve_Success_CarriesTheCatalogGivenToTheResolver()
    {
        var generals = GeneralsRoot("catalog-generals");
        var catalog = Catalog();
        var resolver = CreateResolver(catalog);

        var result = resolver.Resolve(new ContentSelection(
            ContentSource.Generals,
            [ContentSource.Generals],
            explicitPaths: Paths(("generals", generals))));

        Assert.True(result.Succeeded);
        Assert.Equal(catalog.Count, result.Catalog.Count);
        for (var i = 0; i < catalog.Count; i++)
        {
            Assert.Same(catalog[i], result.Catalog[i]);
        }
    }

    [Fact]
    public void Resolve_Failure_HasEmptyCatalog()
    {
        var resolver = CreateResolver(Catalog());

        var result = resolver.Resolve(new ContentSelection(
            ContentSource.Generals,
            rulesHost: new ContentSource("nowhere", caseSensitiveNames: false)));

        Assert.False(result.Succeeded);
        Assert.Empty(result.Catalog);
    }

    private static string Describe(ContentResolution resolution)
    {
        if (!resolution.Succeeded)
        {
            return string.Join("\n", resolution.Failures.Select(failure => failure.ToString()));
        }

        var parts = new List<string>
        {
            $"rules={resolution.RulesHostProvider!.Source.Id}:{resolution.RulesHostInstallation!.Path}",
            $"map={resolution.MapProvider?.Provider.Source.Id}:{resolution.MapProvider?.Path}",
        };
        foreach (var model in resolution.ModelProviders)
        {
            parts.Add($"model={model.Provider.Source.Id}:{model.Path}");
        }

        return string.Join(" ", parts);
    }

    private static IReadOnlyList<ContentProviderDescriptor> Catalog()
    {
        return
        [
            ContentProviderDescriptor.ForDefinition(ContentSource.Generals, GeneralsDefinition.Instance, AllCapabilities, GeneralsDefinition.RequiredInstallFiles),
            ContentProviderDescriptor.ForDefinition(ZeroHour, GeneralsZeroHourDefinition.Instance, AllCapabilities, GeneralsZeroHourDefinition.RequiredInstallFiles, "generals"),
            ContentProviderDescriptor.ForPathSource(ContentSource.Ee2, "Empire Earth II", ContentProviderCapabilities.Models, "EMPIRE_EARTH_II_PATH", ["zips/graphics.zip"]),
            ContentProviderDescriptor.ForEngineHost(ContentSource.Panopticon, "Panopticon engine", GeneralsDefinition.Instance, () => new UnitPackageMemoryFileSystem()),
        ];
    }

    private static IReadOnlyList<ContentProviderDescriptor> CatalogWithBfme()
    {
        return Catalog().Append(ContentProviderDescriptor.ForDefinition(
            Bfme,
            BfmeDefinition.Instance,
            AllCapabilities,
            [BfmeDefinition.Instance.LauncherExecutable])).ToArray();
    }

    private static string FailureText(ContentResolution resolution)
    {
        return string.Join("\n", resolution.Failures.Select(failure => failure.ToString()));
    }

    private static ContentSelectionResolver CreateResolver(
        IReadOnlyList<ContentProviderDescriptor> catalog,
        Func<string, string?>? environment = null,
        IEnumerable<IInstallationLocator>? locators = null,
        SelectionOptionNames? names = null)
    {
        var discovery = new InstallationDiscovery(catalog, locators ?? Array.Empty<IInstallationLocator>(), environment ?? NoEnvironment);
        return new ContentSelectionResolver(discovery, catalog, names);
    }

    private static string? NoEnvironment(string name)
    {
        return null;
    }

    private static Dictionary<string, string> Paths(params (string Id, string Path)[] pairs)
    {
        return pairs.ToDictionary(pair => pair.Id, pair => pair.Path, StringComparer.OrdinalIgnoreCase);
    }

    private string GeneralsRoot(string name)
    {
        return CreateRoot(name, "generals.exe", "INI.big");
    }

    private string ZeroHourRoot(string name)
    {
        return CreateRoot(name, "generals.exe", "INIZH.big");
    }

    private string Ee2Root(string name)
    {
        return CreateRoot(name, "zips/graphics.zip");
    }

    private string BfmeRoot(string name)
    {
        return CreateRoot(name, "lotrbfme.exe");
    }

    private string EmptyRoot(string name)
    {
        return CreateRoot(name);
    }

    private string CreateRoot(string name, params string[] files)
    {
        var root = Path.Combine(_root, name);
        Directory.CreateDirectory(root);
        foreach (var file in files)
        {
            var full = Path.Combine(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.Create(full).Dispose();
        }

        return root;
    }

    private sealed class EnvironmentValues(params (string Name, string Value)[] values)
    {
        private readonly Dictionary<string, string> _values = values.ToDictionary(value => value.Name, value => value.Value);

        public string? Get(string name)
        {
            return _values.TryGetValue(name, out var value) ? value : null;
        }
    }

    private sealed class FixedPathLocator(params string[] paths) : IInstallationLocator
    {
        public IEnumerable<GameInstallation> FindInstallations(IGameDefinition game)
        {
            return [];
        }

        public IEnumerable<string> FindInstallationPaths(IGameDefinition game)
        {
            return paths;
        }
    }
}
