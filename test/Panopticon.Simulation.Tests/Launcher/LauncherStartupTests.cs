using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CommandLine;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;
using Panopticon.Launcher;
using Panopticon.Logic;
using Panopticon.Mods.Bfme;
using Panopticon.Mods.BuiltIn;
using Panopticon.Mods.Generals;
using Xunit;

namespace Panopticon.Tests.Launcher;

public sealed class LauncherStartupTests : IDisposable
{
    private const ContentProviderCapabilities TitleCapabilities = ContentProviderCapabilities.Models | ContentProviderCapabilities.Maps | ContentProviderCapabilities.Rules;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "LauncherStartupTests_" + Guid.NewGuid());

    public LauncherStartupTests()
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
    public void ListSources_NothingInstalled_ListsEveryProviderWithCapabilitiesAndStatus()
    {
        var writer = new StringWriter();

        var exitCode = new LauncherStartup(Discovery()).ListSources(writer);

        Assert.Equal(0, exitCode);
        var lines = Lines(writer.ToString());
        foreach (var provider in ContentProviderCatalog.All)
        {
            Assert.Contains(lines, line => line.StartsWith(provider.Source.Id + " | ", StringComparison.Ordinal));
        }

        Assert.Contains(lines, line => line.StartsWith("panopticon | ", StringComparison.Ordinal) && line.Contains(" | rules | ") && line.Contains("available"));
        Assert.Contains(lines, line => line.StartsWith("generals | ", StringComparison.Ordinal) && line.Contains(" | models maps rules | ") && line.Contains("not configured"));
        Assert.Contains(lines, line => line.StartsWith("ee2 | ", StringComparison.Ordinal) && line.Contains(" | models | ") && line.Contains("not configured"));
        Assert.Contains(lines, line => line.StartsWith("bfme | ", StringComparison.Ordinal) && line.Contains("(--game Bfme)"));
    }

    [Fact]
    public void ListSources_GeneralsVariableWithoutFiles_ReportsMissingItemsAndEe2Variable()
    {
        var empty = CreateRoot("list-invalid-generals");
        var writer = new StringWriter();

        new LauncherStartup(Discovery(values: ("CNC_GENERALS_PATH", empty))).ListSources(writer);

        var lines = Lines(writer.ToString());
        var generals = Assert.Single(lines, line => line.StartsWith("generals | ", StringComparison.Ordinal));
        Assert.Contains("invalid path", generals);
        Assert.Contains("INI.big", generals);
        var ee2 = Assert.Single(lines, line => line.StartsWith("ee2 | ", StringComparison.Ordinal));
        Assert.Contains("EMPIRE_EARTH_II_PATH", ee2);
    }

    [Fact]
    public void Plan_BareCommandNothingInstalled_StopsWithStatusLinesAndHints()
    {
        var plan = Plan(new Program.Options(), EmptyDirectory(), Discovery());

        Assert.False(plan.CanStart);
        Assert.Equal(2, plan.ExitCode);
        Assert.Null(plan.Installation);
        var text = Text(plan);
        Assert.Contains("--game", text);
        Assert.Contains("--map-source", text);
        Assert.Contains("--model-source", text);
        Assert.Contains("--list-sources", text);
        foreach (var discovery in Discovery().DiscoverAll())
        {
            var expected = $"{discovery.Provider.Source.Id}: {discovery.Describe()}";
            Assert.Contains(plan.Messages, message => message.Trim() == expected);
        }
    }

    [Fact]
    public void Plan_BareCommandOneGeneralsRoot_StartsOnGenerals()
    {
        var generals = GeneralsRoot("bare-generals");

        var plan = Plan(new Program.Options(), EmptyDirectory(), Discovery(values: ("CNC_GENERALS_PATH", generals)));

        Assert.True(plan.CanStart);
        Assert.Equal(generals, plan.Installation!.Path);
        Assert.Equal("generals", plan.Selection.MapProvider?.Id);
        Assert.Equal("generals", Assert.Single(plan.Selection.ModelProviders).Id);
        Assert.Equal("generals", plan.Selection.RulesHost?.Id);
    }

    [Fact]
    public void Plan_BareCommandGeneralsAndBfme_StopsNamingBothTitlesAndGame()
    {
        var generals = GeneralsRoot("two-generals");
        var bfme = BfmeRoot("two-bfme");

        var plan = Plan(new Program.Options(), EmptyDirectory(), Discovery(values: [("CNC_GENERALS_PATH", generals), ("BFME_PATH", bfme)]));

        Assert.False(plan.CanStart);
        var text = Text(plan);
        Assert.Contains(ContentProviderCatalog.All.Single(provider => provider.Source.Id == "generals").DisplayName, text);
        Assert.Contains(ContentProviderCatalog.All.Single(provider => provider.Source.Id == "bfme").DisplayName, text);
        Assert.Contains(generals, text);
        Assert.Contains(bfme, text);
        Assert.Contains("--game", text);
    }

    [Fact]
    public void Plan_BareCommandInvalidGeneralsAndValidBfme_StartsOnBfmeWithNamedNote()
    {
        var invalid = CreateRoot("bare-invalid-generals");
        var bfme = BfmeRoot("bare-bfme");

        var plan = Plan(new Program.Options(), EmptyDirectory(), Discovery(values: [("CNC_GENERALS_PATH", invalid), ("BFME_PATH", bfme)]));

        Assert.True(plan.CanStart);
        Assert.Equal(bfme, plan.Installation!.Path);
        Assert.Contains(plan.Messages, message => message.StartsWith("Note:", StringComparison.Ordinal) && message.Contains("CNC_GENERALS_PATH"));
    }

    [Fact]
    public void Plan_BareCommandTwoSteamLibraries_StopsListingBothPathsAndNamingGamePath()
    {
        var libraryOne = Path.Combine(_root, "steam-library-one");
        var libraryTwo = Path.Combine(_root, "steam-library-two");
        var first = SteamGeneralsRoot(libraryOne);
        var second = SteamGeneralsRoot(libraryTwo);
        var vdf = Path.Combine(_root, "libraryfolders.vdf");
        File.WriteAllText(vdf, $"\"libraryfolders\"\n{{\n    \"0\"\n    {{\n        \"path\"\t\t\"{libraryOne}\"\n    }}\n    \"1\"\n    {{\n        \"path\"\t\t\"{libraryTwo}\"\n    }}\n}}\n");
        var discovery = Discovery(locators: [new SteamInstallationLocator(vdf)]);

        var plan = Plan(new Program.Options(), EmptyDirectory(), discovery);

        Assert.False(plan.CanStart);
        var text = Text(plan);
        Assert.Contains(first, text);
        Assert.Contains(second, text);
        Assert.Contains("--gamepath", text);
    }

    [Fact]
    public void Plan_GamePathWithZeroHourFiles_ChoosesExpansionInEitherCatalogOrder()
    {
        var zeroHour = CreateRoot("zh-both-files", "generals.exe", "INI.big", "INIZH.big");
        var options = new Program.Options { GamePath = zeroHour };

        var forward = Plan(options, EmptyDirectory(), Discovery());
        var reversed = Plan(options, EmptyDirectory(), Discovery(catalog: ContentProviderCatalog.All.Reverse().ToList()));

        foreach (var plan in new[] { forward, reversed })
        {
            Assert.False(plan.CanStart);
            Assert.Equal(ContentProviderCatalog.GeneralsZeroHour.Id, plan.Selection.MapProvider?.Id);
            var text = Text(plan);
            Assert.Contains("Command & Conquer (tm): Generals", text);
            Assert.Contains("CNC_GENERALS_PATH", text);
            Assert.Contains("--basegamepath", text);
        }

        Assert.Equal(forward.Messages, reversed.Messages);
    }

    [Fact]
    public void Plan_GamePathWithZeroHourFilesAndGeneralsVariable_StartsWithBaseGame()
    {
        var generals = GeneralsRoot("zh-start-generals");
        var zeroHour = CreateRoot("zh-start-zh", "generals.exe", "INI.big", "INIZH.big");

        var plan = Plan(new Program.Options { GamePath = zeroHour }, EmptyDirectory(), Discovery(values: ("CNC_GENERALS_PATH", generals)));

        Assert.True(plan.CanStart);
        Assert.Same(GeneralsZeroHourDefinition.Instance, plan.Installation!.Game);
        Assert.Equal(generals, plan.Installation.BaseGame!.Path);
    }

    [Fact]
    public void Plan_GamePathNamingBfmeAndGenerals_StopsNamingBothIdsAndGame()
    {
        var both = CreateRoot("bfme-and-generals", "lotrbfme.exe", "generals.exe", "INI.big");

        var plan = Plan(new Program.Options { GamePath = both }, EmptyDirectory(), Discovery());

        Assert.False(plan.CanStart);
        var text = Text(plan);
        Assert.Contains("bfme", text);
        Assert.Contains("generals", text);
        Assert.Contains("--game", text);
    }

    [Fact]
    public void Plan_GamePathWithoutInstallFiles_StopsNamingPathAndGame()
    {
        var empty = EmptyDirectory();

        var plan = Plan(new Program.Options { GamePath = empty }, EmptyDirectory(), Discovery());

        Assert.False(plan.CanStart);
        var text = Text(plan);
        Assert.Contains(empty, text);
        Assert.Contains("--game", text);
    }

    [Fact]
    public void Plan_GameGeneralsWithVariable_StartsWithExplicitGeneralsRulesHost()
    {
        var generals = GeneralsRoot("game-generals");

        var plan = Plan(new Program.Options { Game = SageGame.CncGenerals }, EmptyDirectory(), Discovery(values: ("CNC_GENERALS_PATH", generals)));

        Assert.True(plan.CanStart);
        Assert.Equal("generals", plan.Selection.RulesHost?.Id);
    }

    [Fact]
    public void Plan_GameGeneralsWithMapSource_StopsNamingGameAndMapSource()
    {
        var plan = Plan(new Program.Options { Game = SageGame.CncGenerals, MapSource = "generals" }, EmptyDirectory(), Discovery());

        Assert.False(plan.CanStart);
        var text = Text(plan);
        Assert.Contains("--game", text);
        Assert.Contains("--map-source", text);
    }

    [Fact]
    public void Plan_GameCnc3_StopsListingTheTitleNames()
    {
        var plan = Plan(new Program.Options { Game = SageGame.Cnc3 }, EmptyDirectory(), Discovery());

        Assert.False(plan.CanStart);
        var text = Text(plan);
        Assert.Contains("CncGenerals", text);
        Assert.Contains("CncGeneralsZeroHour", text);
    }

    [Fact]
    public void Plan_MapAndModelGenerals_StartsOnGenerals()
    {
        var generals = GeneralsRoot("map-model-generals");

        var plan = Plan(
            new Program.Options { MapSource = "generals", ModelSources = ["generals"] },
            EmptyDirectory(),
            Discovery(values: ("CNC_GENERALS_PATH", generals)));

        Assert.True(plan.CanStart);
        Assert.Equal(generals, plan.Installation!.Path);
    }

    [Fact]
    public void Plan_MapGeneralsModelEe2_StartsWithEe2ModelsOnTheGeneralsHost()
    {
        var generals = GeneralsRoot("mixed-generals");
        var ee2 = Ee2Root("mixed-ee2");

        var plan = Plan(
            new Program.Options { MapSource = "generals", ModelSources = ["ee2"] },
            EmptyDirectory(),
            Discovery(values: [("CNC_GENERALS_PATH", generals), ("EMPIRE_EARTH_II_PATH", ee2)]));

        Assert.True(plan.Resolution!.Succeeded);
        Assert.True(plan.CanStart);
        Assert.Equal("generals", plan.Resolution.RulesHostProvider!.Source.Id);
        Assert.Equal("ee2", Assert.Single(plan.Resolution.ModelProviders).Provider.Source.Id);
        Assert.DoesNotContain("#1297", Text(plan));
    }

    [Fact]
    public void Plan_ModelWithoutLoaderOnTitleHost_RefusesNamingProviderHostAndLoaderIds()
    {
        var generals = GeneralsRoot("loader-generals");
        var custom = CreateRoot("loader-custom", "mods/models.zip");
        var catalog = new List<ContentProviderDescriptor>
        {
            ContentProviderCatalog.PanopticonEngine,
            ContentProviderDescriptor.ForDefinition(ContentSource.Generals, GeneralsDefinition.Instance, TitleCapabilities, GeneralsDefinition.RequiredInstallFiles),
            ContentProviderDescriptor.ForPathSource(new ContentSource("custom", caseSensitiveNames: false), "Custom models", ContentProviderCapabilities.Models, "CUSTOM_MODELS_PATH", ["mods/models.zip"]),
        };

        var plan = Plan(
            new Program.Options { MapSource = "generals", ModelSources = ["custom"] },
            EmptyDirectory(),
            Discovery(catalog: catalog, values: [("CNC_GENERALS_PATH", generals), ("CUSTOM_MODELS_PATH", custom)]));

        Assert.True(plan.Resolution!.Succeeded);
        Assert.False(plan.CanStart);
        Assert.Equal(2, plan.ExitCode);
        var text = Text(plan);
        Assert.Contains("Custom models ('custom')", text);
        Assert.Contains("Command & Conquer (tm): Generals ('generals')", text);
        Assert.Contains("ee2", text);
        Assert.Contains("plus the rules host's own content", text);
        Assert.DoesNotContain("#1297", text);
    }

    [Fact]
    public void Plan_ModelEe2Only_StopsOnEngineHost()
    {
        var ee2 = Ee2Root("ee2-only");

        var plan = Plan(
            new Program.Options { ModelSources = ["ee2"] },
            EmptyDirectory(),
            Discovery(values: ("EMPIRE_EARTH_II_PATH", ee2)));

        Assert.False(plan.CanStart);
        var text = Text(plan);
        Assert.Contains("engine host", text);
        Assert.Contains("--map <map or package path>", text);
    }

    [Fact]
    public void Plan_MapSourceWithGamePath_UsesGamePathForTheMapProvider()
    {
        var generals = GeneralsRoot("gamepath-map-generals");

        var plan = Plan(new Program.Options { MapSource = "generals", GamePath = generals }, EmptyDirectory(), Discovery());

        Assert.True(plan.CanStart);
        Assert.Equal(generals, plan.Installation!.Path);
    }

    [Fact]
    public void Plan_ModelEe2WithGamePath_ResolvesThenStopsOnEngineHost()
    {
        var ee2 = Ee2Root("gamepath-ee2");

        var plan = Plan(new Program.Options { ModelSources = ["ee2"], GamePath = ee2 }, EmptyDirectory(), Discovery());

        Assert.True(plan.Resolution!.Succeeded);
        Assert.False(plan.CanStart);
        Assert.Contains("engine host", Text(plan));
    }

    [Fact]
    public void Plan_SeveralModelSourcesWithGamePath_StopsBeforeResolution()
    {
        var generals = GeneralsRoot("several-generals");
        var ee2 = Ee2Root("several-ee2");

        var plan = Plan(
            new Program.Options { ModelSources = ["generals", "ee2"], GamePath = generals },
            EmptyDirectory(),
            Discovery());

        Assert.False(plan.CanStart);
        Assert.Null(plan.Resolution);
        Assert.Contains("one provider must be selected", Text(plan));
    }

    [Fact]
    public void Plan_ZeroHourWithBaseGamePath_StartsWithBaseGame()
    {
        var zeroHour = CreateRoot("zh-base-ok", "generals.exe", "INIZH.big");
        var generals = GeneralsRoot("zh-base-ok-generals");

        var plan = Plan(
            new Program.Options { Game = SageGame.CncGeneralsZeroHour, GamePath = zeroHour, BaseGamePath = generals },
            EmptyDirectory(),
            Discovery());

        Assert.True(plan.CanStart);
        Assert.Equal(generals, plan.Installation!.BaseGame!.Path);
    }

    [Fact]
    public void Plan_ZeroHourWithoutBaseGamePath_StopsNamingBaseVariableAndOption()
    {
        var zeroHour = CreateRoot("zh-base-missing", "generals.exe", "INIZH.big");

        var plan = Plan(
            new Program.Options { Game = SageGame.CncGeneralsZeroHour, GamePath = zeroHour },
            EmptyDirectory(),
            Discovery());

        Assert.False(plan.CanStart);
        var text = Text(plan);
        Assert.Contains("CNC_GENERALS_PATH", text);
        Assert.Contains("--basegamepath", text);
    }

    [Fact]
    public void Plan_GameGeneralsWithoutVariables_StopsNamingRequestingRolesAndGamePath()
    {
        var plan = Plan(new Program.Options { Game = SageGame.CncGenerals }, EmptyDirectory(), Discovery());

        Assert.False(plan.CanStart);
        Assert.Contains(plan.Messages, message => message.Contains("map, model, scenario") && message.Contains("CNC_GENERALS_PATH") && message.Contains("--gamepath"));
    }

    [Fact]
    public void Plan_GameGeneralsWithBaseGamePath_StopsBecauseNoSelectedProviderNeedsBase()
    {
        var generals = GeneralsRoot("game-generals-base");

        var plan = Plan(
            new Program.Options { Game = SageGame.CncGenerals, BaseGamePath = generals },
            EmptyDirectory(),
            Discovery());

        Assert.False(plan.CanStart);
        Assert.Contains("none of the selected providers requires a base game", Text(plan));
    }

    [Fact]
    public void ListSources_FooterDescribesDeclaredMapRootAndGameRulesHost()
    {
        var writer = new StringWriter();

        new LauncherStartup(Discovery()).ListSources(writer);

        var text = writer.ToString();
        Assert.Contains("--map-source <id>=<directory>", text);
        Assert.Contains("--game", text);
    }

    [Fact]
    public void Plan_InlineMapOnEngineHost_StartsSinglePlayerWithoutPlayersAndNoGeneralsFactions()
    {
        var map = MapRoot("inline-single");

        var plan = Plan(new Program.Options { MapSource = "pack=" + map, Map = "Flat" }, EmptyDirectory(), Discovery());

        Assert.True(plan.CanStart);
        Assert.Equal("panopticon", plan.Resolution!.RulesHostProvider!.Source.Id);
        Assert.Equal("pack", plan.Resolution.MapProvider!.Provider.Source.Id);
        Assert.Equal(map, plan.Resolution.MapProvider.Path);
        Assert.Equal(MapStartRoute.SinglePlayer, plan.MapRoute);
        Assert.Empty(plan.MapPlayers);
    }

    [Fact]
    public void Plan_InlineMapWithPlayers_StartsSkirmishWithExactlyTheParsedPlayers()
    {
        var map = MapRoot("inline-players");
        var options = new Program.Options
        {
            MapSource = "pack=" + map,
            Map = "Flat",
            Players = ["faction:FactionAmerica,owner:Player,pos:1,team:0", "faction:FactionChina,owner:EasyAi,pos:2,team:1"],
        };

        var plan = Plan(options, EmptyDirectory(), Discovery());

        Assert.True(plan.CanStart);
        Assert.Equal(MapStartRoute.Skirmish, plan.MapRoute);
        Assert.Equal(new[] { "FactionAmerica", "FactionChina" }, plan.MapPlayers.Select(player => player.SideName).ToArray());
        Assert.Equal(new[] { PlayerOwner.Player, PlayerOwner.EasyAi }, plan.MapPlayers.Select(player => player.Owner).ToArray());
    }

    [Theory]
    [InlineData(false, "owner:Player")]
    [InlineData(true, "owner:Player")]
    [InlineData(false, "faction:")]
    [InlineData(true, "faction:")]
    public void Plan_DirectMapWithoutPlayerFaction_RefusesWithCorrection(bool titleHost, string token)
    {
        var map = MapRoot(titleHost ? "title-missing-player-faction" : "engine-missing-player-faction");
        var options = new Program.Options
        {
            Game = titleHost ? SageGame.CncGenerals : null,
            MapSource = "pack=" + map,
            Map = "Flat",
            Players = [token],
        };
        var discovery = titleHost
            ? Discovery(values: ("CNC_GENERALS_PATH", GeneralsRoot("missing-player-faction-generals")))
            : Discovery();

        var plan = Plan(options, EmptyDirectory(), discovery);

        Assert.False(plan.CanStart);
        Assert.Contains(token, Text(plan));
        Assert.Contains("faction:<name>", Text(plan));
        Assert.Contains("drop --players", Text(plan));
    }

    [Fact]
    public void ParsePlayerSetting_WithoutFaction_KeepsInstalledTitleDefault()
    {
        var player = LauncherStartup.ParsePlayerSetting("owner:Player", 1);

        Assert.Equal("FactionAmerica", player.SideName);
    }

    [Fact]
    public void Plan_InstalledTitleInlineMapSourceWithoutMap_RefusesWithMapOption()
    {
        var map = MapRoot("title-inline-source-no-map");
        var plan = Plan(
            new Program.Options { Game = SageGame.CncGenerals, MapSource = "pack=" + map },
            EmptyDirectory(),
            Discovery(values: ("CNC_GENERALS_PATH", GeneralsRoot("title-inline-source-no-map-generals"))));

        Assert.False(plan.CanStart);
        Assert.Contains("--map <map or package path>", Text(plan));
    }

    [Fact]
    public void Plan_InlineMapId_IsCaseInsensitiveAndKeepsItsSpelling()
    {
        var map = MapRoot("inline-case");

        var plan = Plan(new Program.Options { MapSource = "MyPack=" + map, Map = "Flat" }, EmptyDirectory(), Discovery());

        Assert.True(plan.CanStart);
        Assert.Equal("MyPack", plan.Resolution!.MapProvider!.Provider.Source.Id);
        Assert.False(plan.Selection.MapProvider!.CaseSensitiveNames);
    }

    [Fact]
    public void Plan_InlineMapWithGame_UsesTheTitleAsRulesHostAndTheDirectoryAsMap()
    {
        var generals = GeneralsRoot("inline-game-generals");
        var map = MapRoot("inline-game-map");

        var plan = Plan(
            new Program.Options { Game = SageGame.CncGenerals, MapSource = "pack=" + map, Map = "Flat" },
            EmptyDirectory(),
            Discovery(values: ("CNC_GENERALS_PATH", generals)));

        Assert.True(plan.CanStart);
        Assert.Equal("generals", plan.Selection.RulesHost?.Id);
        Assert.Equal(generals, plan.Installation!.Path);
        Assert.Equal(map, plan.Resolution!.MapProvider!.Path);
        Assert.Equal(MapStartRoute.SinglePlayer, plan.MapRoute);
    }

    [Fact]
    public void Plan_InlineMapWithGameGamePath_GamePathNamesTheTitleNotTheMap()
    {
        var generals = GeneralsRoot("inline-gamepath-generals");
        var map = MapRoot("inline-gamepath-map");

        var plan = Plan(
            new Program.Options { Game = SageGame.CncGenerals, MapSource = "pack=" + map, GamePath = generals, Map = "Flat" },
            EmptyDirectory(),
            Discovery());

        Assert.True(plan.CanStart);
        Assert.Equal(generals, plan.Installation!.Path);
        Assert.Equal(map, plan.Resolution!.MapProvider!.Path);
    }

    [Fact]
    public void Plan_InlineMapWithGamePathAndNoGame_RefusesNamingGameOption()
    {
        var map = MapRoot("inline-gamepath-nogame-map");
        var generals = GeneralsRoot("inline-gamepath-nogame-generals");

        var plan = Plan(new Program.Options { MapSource = "pack=" + map, GamePath = generals, Map = "Flat" }, EmptyDirectory(), Discovery());

        Assert.False(plan.CanStart);
        var text = Text(plan);
        Assert.Contains("--gamepath", text);
        Assert.Contains("--game", text);
    }

    [Fact]
    public void Plan_InlineMapWithGameAndModelSource_StartsWithTitleRulesHostAndModel()
    {
        var generals = GeneralsRoot("inline-game-models-generals");
        var ee2 = Ee2Root("inline-game-models-ee2");
        var map = MapRoot("inline-game-models-map");

        var plan = Plan(
            new Program.Options { Game = SageGame.CncGenerals, MapSource = "pack=" + map, Map = "Flat", ModelSources = ["ee2"] },
            EmptyDirectory(),
            Discovery(values: [("CNC_GENERALS_PATH", generals), ("EMPIRE_EARTH_II_PATH", ee2)]));

        Assert.True(plan.CanStart);
        Assert.Equal("generals", plan.Selection.RulesHost?.Id);
        Assert.Equal("ee2", Assert.Single(plan.Selection.ModelProviders).Id);
    }

    [Fact]
    public void ParseErrors_UnknownGame_ExitsWithTwo()
    {
        Assert.Equal(2, Program.ExitCodeForParseErrors(ParseErrors("--game", "notagame")));
    }

    [Fact]
    public void ParseErrors_UnknownOption_ExitsWithTwo()
    {
        Assert.Equal(2, Program.ExitCodeForParseErrors(ParseErrors("--no-such-option")));
    }

    [Fact]
    public void ParseErrors_Help_ExitsWithZero()
    {
        Assert.Equal(0, Program.ExitCodeForParseErrors(ParseErrors("--help")));
    }

    [Fact]
    public void ParseErrors_Version_ExitsWithZero()
    {
        Assert.Equal(0, Program.ExitCodeForParseErrors(ParseErrors("--version")));
    }

    [Fact]
    public void Plan_GameWithModelSourceAndGamePath_StartsWithTitleRulesHostAndGamePathOnTitle()
    {
        var generals = GeneralsRoot("game-model-generals");
        var ee2 = Ee2Root("game-model-ee2");

        var plan = Plan(
            new Program.Options { Game = SageGame.CncGenerals, GamePath = generals, ModelSources = ["ee2"] },
            EmptyDirectory(),
            Discovery(values: ("EMPIRE_EARTH_II_PATH", ee2)));

        Assert.True(plan.CanStart);
        Assert.Equal("generals", plan.Selection.RulesHost?.Id);
        Assert.Equal(generals, plan.Installation!.Path);
        Assert.Contains(plan.Selection.ModelProviders, model => model.Id == "ee2");
    }

    [Fact]
    public void Plan_InlineMapWithGameModelSourceAndGamePath_StartsWithTitleRulesHostAndGamePathOnTitle()
    {
        var generals = GeneralsRoot("inline-game-model-gamepath-generals");
        var ee2 = Ee2Root("inline-game-model-gamepath-ee2");
        var map = MapRoot("inline-game-model-gamepath-map");

        var plan = Plan(
            new Program.Options { Game = SageGame.CncGenerals, GamePath = generals, MapSource = "pack=" + map, Map = "Flat", ModelSources = ["ee2"] },
            EmptyDirectory(),
            Discovery(values: ("EMPIRE_EARTH_II_PATH", ee2)));

        Assert.True(plan.CanStart);
        Assert.Equal("generals", plan.Selection.RulesHost?.Id);
        Assert.Equal(generals, plan.Installation!.Path);
        Assert.Equal(map, plan.Resolution!.MapProvider!.Path);
        Assert.Contains(plan.Selection.ModelProviders, model => model.Id == "ee2");
        Assert.Equal(MapStartRoute.SinglePlayer, plan.MapRoute);
    }

    [Fact]
    public void Plan_GameBfmeWithGeneralsModelSource_RefusedByResolverRulesHostMismatch()
    {
        var bfme = BfmeRoot("bfme-generals-model-bfme");
        var generals = GeneralsRoot("bfme-generals-model-generals");

        var plan = Plan(
            new Program.Options { Game = SageGame.Bfme, ModelSources = ["generals"] },
            EmptyDirectory(),
            Discovery(values: [("BFME_PATH", bfme), ("CNC_GENERALS_PATH", generals)]));

        Assert.False(plan.CanStart);
        Assert.NotNull(plan.Resolution);
        Assert.False(plan.Resolution.Succeeded);
        Assert.Contains(plan.Resolution.Failures, failure => failure.Reason == ContentResolutionFailureReason.RulesHostMismatch);
    }

    [Fact]
    public void Plan_InlineMapWithEmptyIdOrPath_RefusesWithCorrectiveAction()
    {
        var emptyId = Plan(new Program.Options { MapSource = "=" + MapRoot("empty-id-map") }, EmptyDirectory(), Discovery());
        var emptyPath = Plan(new Program.Options { MapSource = "pack=" }, EmptyDirectory(), Discovery());

        foreach (var plan in new[] { emptyId, emptyPath })
        {
            Assert.False(plan.CanStart);
            var text = Text(plan);
            Assert.Contains("--map-source", text);
            Assert.Contains("<directory>", text);
        }
    }

    [Fact]
    public void Plan_InlineMapMissingDirectory_RefusesNamingPathAndCorrectiveAction()
    {
        var missing = Path.Combine(_root, "no-such-map-root");

        var plan = Plan(new Program.Options { MapSource = "pack=" + missing }, EmptyDirectory(), Discovery());

        Assert.False(plan.CanStart);
        var text = Text(plan);
        Assert.Contains(missing, text);
        Assert.Contains("does not exist", text);
        Assert.Contains("Pass --map-source pack=<directory>", text);
    }

    [Theory]
    [InlineData("generals")]
    [InlineData("GENERALS")]
    [InlineData("panopticon")]
    public void Plan_InlineMapIdAlreadyInCatalog_RefusesCaseInsensitively(string id)
    {
        var map = MapRoot("collision-" + id);

        var plan = Plan(new Program.Options { MapSource = id + "=" + map }, EmptyDirectory(), Discovery());

        Assert.False(plan.CanStart);
        var text = Text(plan);
        Assert.Contains("already a content provider id", text);
        Assert.Contains("without '='", text);
    }

    [Fact]
    public void Plan_InlineMapWithoutDataIni_RefusesNamingTheMissingDirectory()
    {
        var withoutIni = CreateRoot("map-without-ini", "Data/readme.txt");
        var withoutData = EmptyDirectory();
        var iniIsFile = CreateRoot("map-ini-is-file", "Data/INI");

        foreach (var root in new[] { withoutIni, withoutData, iniIsFile })
        {
            var plan = Plan(new Program.Options { MapSource = "pack=" + root }, EmptyDirectory(), Discovery());

            Assert.False(plan.CanStart);
            var text = Text(plan);
            Assert.Contains("Data/INI", text);
            Assert.Contains("Pass --map-source pack=<directory>", text);
        }
    }

    // The route is decided from the plan, not a MapCache entry: a Generals-style name and a package path both
    // take the independent route, so Game.LoadMap's strict load (and its MapImportException) is what reports a miss.
    [Fact]
    public void Plan_EngineHostGeneralsStyleMapName_RoutesToIndependentSinglePlayerWithoutCacheLookup()
    {
        var map = MapRoot("engine-generals-name");

        var plan = Plan(new Program.Options { MapSource = "pack=" + map, Map = "Maps/Flat/Flat.map" }, EmptyDirectory(), Discovery());

        Assert.True(plan.CanStart);
        Assert.Equal("panopticon", plan.Resolution!.RulesHostProvider!.Source.Id);
        Assert.Equal(MapStartRoute.SinglePlayer, plan.MapRoute);
        Assert.Empty(plan.MapPlayers);
    }

    [Fact]
    public void Plan_EngineHostPackagePath_RoutesToIndependentMapAddressedByItsDirectory()
    {
        var map = MapRoot("engine-package-path");

        var plan = Plan(new Program.Options { MapSource = "pack=" + map, Map = map }, EmptyDirectory(), Discovery());

        Assert.True(plan.CanStart);
        Assert.Equal(map, plan.Resolution!.MapProvider!.Path);
        Assert.Equal(MapStartRoute.SinglePlayer, plan.MapRoute);
    }

    // No independent map provider: the engine host still starts on the direct route, and Game.LoadMap reports a miss.
    [Fact]
    public void Plan_EngineHostModelOnlyWithMap_StartsOnDirectSinglePlayerRouteWithoutMapProvider()
    {
        var ee2 = Ee2Root("engine-direct-ee2");

        var plan = Plan(
            new Program.Options { ModelSources = ["ee2"], Map = "Maps/Flat/Flat.map" },
            EmptyDirectory(),
            Discovery(values: ("EMPIRE_EARTH_II_PATH", ee2)));

        Assert.True(plan.Resolution!.Succeeded);
        Assert.True(plan.CanStart);
        Assert.Equal("panopticon", plan.Resolution.RulesHostProvider!.Source.Id);
        Assert.Null(plan.Resolution.MapProvider);
        Assert.Equal(MapStartRoute.SinglePlayer, plan.MapRoute);
        Assert.Empty(plan.MapPlayers);
    }

    [Fact]
    public void Plan_EngineHostModelOnlyWithMapAndPlayers_StartsSkirmishWithExactlyThosePlayers()
    {
        var ee2 = Ee2Root("engine-direct-players-ee2");

        var plan = Plan(
            new Program.Options { ModelSources = ["ee2"], Map = "Maps/Flat/Flat.map", Players = ["faction:FactionAmerica,owner:Player,pos:1,team:0"] },
            EmptyDirectory(),
            Discovery(values: ("EMPIRE_EARTH_II_PATH", ee2)));

        Assert.True(plan.CanStart);
        Assert.Equal(MapStartRoute.Skirmish, plan.MapRoute);
        Assert.Equal(new[] { "FactionAmerica" }, plan.MapPlayers.Select(player => player.SideName).ToArray());
    }

    [Fact]
    public void Plan_EngineHostWithoutMap_StopsBeforeStartNamingMapOption()
    {
        var map = MapRoot("engine-no-map");

        var plan = Plan(new Program.Options { MapSource = "pack=" + map }, EmptyDirectory(), Discovery());

        Assert.False(plan.CanStart);
        Assert.Null(plan.Installation);
        Assert.Contains("--map <map or package path>", Text(plan));
    }

    [Fact]
    public void Plan_EngineHostWithReplay_RefusesAsUnsupported()
    {
        var map = MapRoot("engine-replay");

        var plan = Plan(new Program.Options { MapSource = "pack=" + map, Map = "Flat", ReplayFile = "match.rep" }, EmptyDirectory(), Discovery());

        Assert.False(plan.CanStart);
        Assert.Null(plan.Installation);
        Assert.Contains("--replay", Text(plan));
    }

    [Fact]
    public void Plan_EngineHostWithSave_RefusesAsUnsupported()
    {
        var map = MapRoot("engine-save");

        var plan = Plan(new Program.Options { MapSource = "pack=" + map, Map = "Flat", SaveFile = "game.sav" }, EmptyDirectory(), Discovery());

        Assert.False(plan.CanStart);
        Assert.Null(plan.Installation);
        Assert.Contains("--save", Text(plan));
    }

    [Fact]
    public void Plan_TitleHostWithReplayAndIndependentMap_IsNotRefused()
    {
        var generals = GeneralsRoot("replay-title");
        var map = MapRoot("replay-title-map");

        var plan = Plan(
            new Program.Options { Game = SageGame.CncGenerals, MapSource = "pack=" + map, ReplayFile = "match.rep" },
            EmptyDirectory(),
            Discovery(values: ("CNC_GENERALS_PATH", generals)));

        Assert.True(plan.CanStart);
    }

    [Fact]
    public void Plan_GeneralsMapCacheWithoutPlayers_StartsOnTheDefaultSkirmishSides()
    {
        var generals = GeneralsRoot("cache-defaults-generals");

        var plan = Plan(new Program.Options { Game = SageGame.CncGenerals, Map = "Flat" }, EmptyDirectory(), Discovery(values: ("CNC_GENERALS_PATH", generals)));

        Assert.True(plan.CanStart);
        Assert.Equal(MapStartRoute.None, plan.MapRoute);
        Assert.Equal(new[] { "FactionAmerica", "FactionGLA" }, Program.DefaultSkirmishPlayers.Select(side => side.SideName).ToArray());
        Assert.Equal(new int?[] { 1, 2 }, Program.DefaultSkirmishPlayers.Select(side => side.StartPosition).ToArray());
        Assert.Equal(new[] { (255, 0, 0), (0, 255, 0) }, Program.DefaultSkirmishPlayers.Select(side => ((int)side.Color.R, (int)side.Color.G, (int)side.Color.B)).ToArray());
        Assert.Equal(new[] { PlayerOwner.Player, PlayerOwner.EasyAi }, Program.DefaultSkirmishPlayers.Select(side => side.Owner).ToArray());
        Assert.Equal(new[] { 0, 0 }, Program.DefaultSkirmishPlayers.Select(side => side.Team).ToArray());
        Assert.Equal(new[] { true, false }, Program.DefaultSkirmishPlayers.Select(side => side.IsLocalForMultiplayer).ToArray());
    }

    [Fact]
    public void Plan_ZeroHourMapCacheWithoutPlayers_StartsWithoutRefusal()
    {
        var zeroHour = CreateRoot("zh-cache-defaults", "generals.exe", "INIZH.big");
        var generals = GeneralsRoot("zh-cache-defaults-generals");

        var plan = Plan(
            new Program.Options { Game = SageGame.CncGeneralsZeroHour, GamePath = zeroHour, BaseGamePath = generals, Map = "Flat" },
            EmptyDirectory(),
            Discovery());

        Assert.True(plan.CanStart);
        Assert.Equal(MapStartRoute.None, plan.MapRoute);
    }

    [Fact]
    public void Plan_OtherTitleMapCacheWithoutPlayers_StartsWithoutRefusal()
    {
        var bfme = BfmeRoot("cache-bfme-no-players");

        var plan = Plan(new Program.Options { Game = SageGame.Bfme, Map = "Flat" }, EmptyDirectory(), Discovery(values: ("BFME_PATH", bfme)));

        Assert.True(plan.CanStart);
        Assert.Equal(MapStartRoute.None, plan.MapRoute);
    }

    [Fact]
    public void Plan_OtherTitleMapCacheTokenWithoutFaction_StartsWithoutRefusal()
    {
        var bfme = BfmeRoot("cache-bfme-faction-less");

        var plan = Plan(
            new Program.Options { Game = SageGame.Bfme, Map = "Flat", Players = ["owner:Player,pos:1"] },
            EmptyDirectory(),
            Discovery(values: ("BFME_PATH", bfme)));

        Assert.True(plan.CanStart);
        Assert.Equal(MapStartRoute.None, plan.MapRoute);
    }

    [Fact]
    public void TryGetSkirmishPlayers_GeneralsWithoutTokens_ReturnsDefaultSides()
    {
        var accepted = LauncherStartup.TryGetSkirmishPlayers(GeneralsDefinition.Instance, [], out var players, out var refusal);

        Assert.True(accepted);
        Assert.Null(refusal);
        Assert.Equal(new[] { "FactionAmerica", "FactionGLA" }, players.Select(player => player.SideName).ToArray());
    }

    [Fact]
    public void TryGetSkirmishPlayers_ZeroHourWithoutTokens_ReturnsDefaultSides()
    {
        var accepted = LauncherStartup.TryGetSkirmishPlayers(GeneralsZeroHourDefinition.Instance, [], out var players, out var refusal);

        Assert.True(accepted);
        Assert.Null(refusal);
        Assert.Equal(new[] { "FactionAmerica", "FactionGLA" }, players.Select(player => player.SideName).ToArray());
    }

    [Fact]
    public void TryGetSkirmishPlayers_GeneralsTokenWithoutFaction_KeepsFactionAmerica()
    {
        var accepted = LauncherStartup.TryGetSkirmishPlayers(GeneralsDefinition.Instance, ["owner:Player,pos:1"], out var players, out var refusal);

        Assert.True(accepted);
        Assert.Null(refusal);
        var player = Assert.Single(players);
        Assert.Equal("FactionAmerica", player.SideName);
        Assert.Equal(PlayerOwner.Player, player.Owner);
    }

    [Fact]
    public void TryGetSkirmishPlayers_OtherTitleWithoutTokens_RefusesNamingTitlePlayersAndFaction()
    {
        var accepted = LauncherStartup.TryGetSkirmishPlayers(BfmeDefinition.Instance, [], out var players, out var refusal);

        Assert.False(accepted);
        Assert.Empty(players);
        Assert.NotNull(refusal);
        Assert.Contains(BfmeDefinition.Instance.DisplayName, refusal);
        Assert.Contains("--players", refusal);
        Assert.Contains("faction:<name>", refusal);
    }

    [Fact]
    public void TryGetSkirmishPlayers_OtherTitleTokenWithoutFaction_RefusesNamingTitlePlayersAndFaction()
    {
        var accepted = LauncherStartup.TryGetSkirmishPlayers(BfmeDefinition.Instance, ["owner:Player,pos:1"], out var players, out var refusal);

        Assert.False(accepted);
        Assert.Empty(players);
        Assert.NotNull(refusal);
        Assert.Contains(BfmeDefinition.Instance.DisplayName, refusal);
        Assert.Contains("--players", refusal);
        Assert.Contains("faction:<name>", refusal);
    }

    [Fact]
    public void TryGetSkirmishPlayers_OtherTitleWithFactions_ReturnsThemInOrder()
    {
        var accepted = LauncherStartup.TryGetSkirmishPlayers(
            BfmeDefinition.Instance,
            ["faction:Rohan,owner:Player,pos:1", "faction:Mordor,owner:EasyAi,pos:2"],
            out var players,
            out var refusal);

        Assert.True(accepted);
        Assert.Null(refusal);
        Assert.Equal(new[] { "Rohan", "Mordor" }, players.Select(player => player.SideName).ToArray());
        Assert.Equal(new[] { PlayerOwner.Player, PlayerOwner.EasyAi }, players.Select(player => player.Owner).ToArray());
    }

    [Fact]
    public void Plan_OtherTitleMapCacheWithExplicitFactions_IsAccepted()
    {
        var bfme = BfmeRoot("cache-bfme-explicit");

        var plan = Plan(
            new Program.Options { Game = SageGame.Bfme, Map = "Flat", Players = ["faction:Rohan,owner:Player,pos:1", "faction:Mordor,owner:EasyAi,pos:2"] },
            EmptyDirectory(),
            Discovery(values: ("BFME_PATH", bfme)));

        Assert.True(plan.CanStart);
        Assert.Equal(MapStartRoute.None, plan.MapRoute);
    }

    [Fact]
    public void Plan_InstalledTitleMap_HasNoIndependentRoute()
    {
        var generals = GeneralsRoot("installed-route");

        var plan = Plan(
            new Program.Options { Game = SageGame.CncGenerals, Map = "Flat", Players = ["faction:FactionAmerica,owner:Player"] },
            EmptyDirectory(),
            Discovery(values: ("CNC_GENERALS_PATH", generals)));

        Assert.True(plan.CanStart);
        Assert.Equal(MapStartRoute.None, plan.MapRoute);
        Assert.Empty(plan.MapPlayers);
    }

    private static LauncherPlan Plan(Program.Options options, string currentDirectory, InstallationDiscovery discovery)
    {
        return new LauncherStartup(discovery).Plan(options, currentDirectory);
    }

    private static IEnumerable<CommandLine.Error> ParseErrors(params string[] args)
    {
        var errors = new List<CommandLine.Error>();
        CommandLine.Parser.Default.ParseArguments<Program.Options>(args)
            .WithNotParsed(found => errors.AddRange(found));
        return errors;
    }

    private static InstallationDiscovery Discovery(
        IReadOnlyList<ContentProviderDescriptor>? catalog = null,
        IEnumerable<IInstallationLocator>? locators = null,
        params (string Name, string Value)[] values)
    {
        var environment = values.ToDictionary(value => value.Name, value => value.Value, StringComparer.Ordinal);
        return new InstallationDiscovery(
            catalog ?? ContentProviderCatalog.All,
            locators ?? Array.Empty<IInstallationLocator>(),
            name => environment.TryGetValue(name, out var value) ? value : null);
    }

    private static string Text(LauncherPlan plan)
    {
        return string.Join("\n", plan.Messages);
    }

    private static string[] Lines(string text)
    {
        return text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private string EmptyDirectory()
    {
        return CreateRoot("empty-" + Guid.NewGuid().ToString("N"));
    }

    private string GeneralsRoot(string name)
    {
        return CreateRoot(name, "generals.exe", "INI.big");
    }

    private string BfmeRoot(string name)
    {
        return CreateRoot(name, "lotrbfme.exe");
    }

    // A map package root: a directory that contains Data/INI.
    private string MapRoot(string name)
    {
        return CreateRoot(name, "Data/INI/flat.ini");
    }

    private string Ee2Root(string name)
    {
        return CreateRoot(name, "zips/graphics.zip");
    }

    // A Steam library layout: <library>/steamapps/common/Command and Conquer Generals/.
    private static string SteamGeneralsRoot(string library)
    {
        var root = Path.Combine(library, "steamapps", "common", "Command and Conquer Generals");
        Directory.CreateDirectory(root);
        File.Create(Path.Combine(root, "generals.exe")).Dispose();
        File.Create(Path.Combine(root, "INI.big")).Dispose();
        return root;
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
}
