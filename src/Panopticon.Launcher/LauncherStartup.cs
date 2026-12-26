using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Providers;
using Panopticon.Data;
using Panopticon.Logic;
using Panopticon.Mathematics;
using Panopticon.Mods.BuiltIn;

namespace Panopticon.Launcher;

/// <summary>
/// Decides what the Launcher starts from its options and the installed content providers. No decision
/// depends on dictionary or catalog order.
/// </summary>
public sealed class LauncherStartup
{
    private const string GameOption = "--game";
    private const string GamePathOption = "--gamepath";
    private const string BaseGamePathOption = "--basegamepath";
    private const string MapOption = "--map";
    private const string MapSourceOption = "--map-source";
    private const string ModelSourceOption = "--model-source";
    private const string ListSourcesOption = "--list-sources";
    private const string ReplayOption = "--replay";
    private const string SaveOption = "--save";

    // The directory that every independent map package root must contain.
    private const string MapRequiredDirectory = "Data/INI";

    private static readonly Func<string, ContentProviderProbeResult> MapRootProbe = root =>
        Directory.Exists(Path.Combine(root, "Data", "INI"))
            ? ContentProviderProbeResult.Valid
            : ContentProviderProbeResult.Invalid(MapRequiredDirectory);

    private static readonly SelectionOptionNames OptionNames = new(GamePathOption, BaseGamePathOption, MapSourceOption, ModelSourceOption, ListSourcesOption);

    private readonly InstallationDiscovery _discovery;
    private readonly IReadOnlyList<ContentProviderDescriptor> _catalog;
    private readonly ContentSelectionResolver _resolver;

    public LauncherStartup(InstallationDiscovery discovery)
    {
        ArgumentNullException.ThrowIfNull(discovery);

        _discovery = discovery;
        _catalog = discovery.Catalog;
        _resolver = new ContentSelectionResolver(discovery, _catalog, OptionNames);
    }

    // Planning with one declared path-only provider. The shared catalog is never changed.
    private LauncherStartup(InstallationDiscovery discovery, IReadOnlyList<ContentProviderDescriptor> catalog)
    {
        _discovery = discovery;
        _catalog = catalog;
        _resolver = new ContentSelectionResolver(discovery, catalog, OptionNames);
    }

    public int ListSources(TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);

        foreach (var discovery in _discovery.DiscoverAll())
        {
            writer.WriteLine(SourceLine(discovery));
        }

        writer.WriteLine($"Pass {MapSourceOption} or {ModelSourceOption} with a provider id, or {MapSourceOption} <id>=<directory> to declare an independent map package root.");
        writer.WriteLine($"Pass {GameOption} with a title's SageGame name to choose the rules host; with {MapSourceOption} <id>=<directory>, the title hosts the session.");
        return 0;
    }

    public LauncherPlan Plan(Program.Options options, string currentDirectory)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(currentDirectory);

        var models = options.ModelSources.ToList();
        var hasMap = options.MapSource is not null;
        var hasSources = hasMap || models.Count > 0;

        if ((hasMap && string.IsNullOrWhiteSpace(options.MapSource)) || models.Any(string.IsNullOrWhiteSpace))
        {
            return Refuse([], $"{MapSourceOption} and {ModelSourceOption} need a provider id; see {ListSourcesOption}.", ContentSelection.Empty);
        }

        if (hasMap && options.MapSource!.Contains('='))
        {
            return PlanInlineMap(options, models);
        }

        if (options.Game is not null && hasSources)
        {
            return Refuse([], $"{GameOption} cannot be combined with {MapSourceOption} or {ModelSourceOption}. Use {GameOption} to start an installed title, or {MapSourceOption} and {ModelSourceOption} to choose content providers.", ContentSelection.Empty);
        }

        if (options.Game is { } game)
        {
            return PlanNamedTitle(game, options);
        }

        if (hasSources)
        {
            return PlanSources(options, models);
        }

        if (!string.IsNullOrWhiteSpace(options.GamePath))
        {
            var matches = TitlesMatching(options.GamePath);
            if (matches.Count == 0)
            {
                return Refuse([], $"No installed title matches '{options.GamePath}'. Pass {GameOption} <SageGame> to name the title, {MapSourceOption} or {ModelSourceOption} <id> to choose content providers, or see {ListSourcesOption}.", ContentSelection.Empty);
            }

            return PlanMatches(matches, options.GamePath, options);
        }

        if (Directory.Exists(currentDirectory))
        {
            var matches = TitlesMatching(currentDirectory);
            if (matches.Count > 0)
            {
                return PlanMatches(matches, currentDirectory, options);
            }
        }

        return PlanBare(options);
    }

    private static string SourceLine(ContentProviderDiscovery discovery)
    {
        var provider = discovery.Provider;
        var game = provider.RequiresInstallation && provider.Definition is { } definition
            ? $" | (--game {definition.Game})"
            : string.Empty;

        return $"{provider.Source.Id} | {provider.DisplayName} | {CapabilityText(provider.Capabilities)} | {Status(discovery)}{game}";
    }

    private static string CapabilityText(ContentProviderCapabilities capabilities)
    {
        var names = new[]
        {
            (ContentProviderCapabilities.Models, "models"),
            (ContentProviderCapabilities.Maps, "maps"),
            (ContentProviderCapabilities.Rules, "rules"),
        }
        .Where(pair => capabilities.HasFlag(pair.Item1))
        .Select(pair => pair.Item2)
        .ToList();

        return names.Count == 0 ? "none" : string.Join(" ", names);
    }

    // The origin names the variable when the variable chose the path, so the reader sees where the path came from.
    private static string Status(ContentProviderDiscovery discovery)
    {
        var text = discovery.Describe();
        var variable = discovery.Provider.EnvironmentVariable;
        return variable is not null && string.Equals(discovery.Origin, variable, StringComparison.Ordinal)
            ? $"{text} (from {variable})"
            : text;
    }

    private LauncherPlan PlanNamedTitle(SageGame game, Program.Options options)
    {
        if (TitleFor(game) is null)
        {
            return Refuse([], $"No installed title has the game {game}. Pass {GameOption} with one of: {TitleGameNames()}.", ContentSelection.Empty);
        }

        return Finish(LegacyContentSelection.FromTitle(game, options.GamePath, options.BaseGamePath), [], options);
    }

    private LauncherPlan PlanSources(Program.Options options, IReadOnlyList<string> modelIds)
    {
        var map = options.MapSource is { } mapId ? SourceFor(mapId) : null;
        var models = modelIds.Select(SourceFor).ToList();
        var pathOwner = map ?? (models.Count == 1 ? models[0] : null);

        if (!string.IsNullOrWhiteSpace(options.GamePath) && pathOwner is null)
        {
            return Refuse([], $"{GamePathOption} applies to one provider, and several {ModelSourceOption} values were given without {MapSourceOption}: one provider must be selected. Pass {MapSourceOption}, or give exactly one {ModelSourceOption}.", ContentSelection.Empty);
        }

        var selection = new ContentSelection(map, models);
        if (!string.IsNullOrWhiteSpace(options.GamePath) && pathOwner is not null)
        {
            selection = selection.WithExplicitPath(pathOwner, options.GamePath);
        }

        if (!string.IsNullOrWhiteSpace(options.BaseGamePath))
        {
            selection = WithBasePath(selection, options.BaseGamePath);
        }

        return Finish(selection, [], options);
    }

    // <id>=<directory>: an independent map package root. The id is a new provider that only supplies maps.
    private LauncherPlan PlanInlineMap(Program.Options options, IReadOnlyList<string> models)
    {
        var declaration = options.MapSource!;
        var separator = declaration.IndexOf('=');
        var id = declaration[..separator].Trim();
        var directory = declaration[(separator + 1)..].Trim();

        if (id.Length == 0)
        {
            return Refuse([], $"{MapSourceOption} '{declaration}' has no provider id before '='. Pass {MapSourceOption} <id>=<directory> with a non-empty id.", ContentSelection.Empty);
        }

        if (directory.Length == 0)
        {
            return Refuse([], $"{MapSourceOption} {id}= has no directory after '='. Pass {MapSourceOption} {id}=<directory> with the map package root.", ContentSelection.Empty);
        }

        if (_catalog.Any(provider => SameId(provider.Source.Id, id)))
        {
            return Refuse([], $"'{id}' is already a content provider id. Pass {MapSourceOption} {id} without '=' to use that provider, or declare the map with another id (see {ListSourcesOption}).", ContentSelection.Empty);
        }

        if (!Directory.Exists(directory))
        {
            return Refuse([], $"{MapSourceOption} {id}: the directory '{directory}' does not exist. Pass {MapSourceOption} {id}=<directory> with an existing map package root.", ContentSelection.Empty);
        }

        var descriptor = ContentProviderDescriptor.ForPathSource(
            new ContentSource(id, caseSensitiveNames: false),
            $"Map source '{id}'",
            ContentProviderCapabilities.Maps,
            MapRootProbe);

        var probe = descriptor.Probe(directory);
        if (!probe.IsValid)
        {
            return Refuse([], $"{MapSourceOption} {id}: '{directory}' is not a map package root; missing {string.Join(", ", probe.Missing)}. Pass {MapSourceOption} {id}=<directory> with a directory that contains {MapRequiredDirectory}.", ContentSelection.Empty);
        }

        return new LauncherStartup(_discovery, _catalog.Append(descriptor).ToList()).PlanSelectedMap(options, models, descriptor.Source, directory);
    }

    // The declared map is the map provider at its directory. Without --game the engine host hosts the rules.
    private LauncherPlan PlanSelectedMap(Program.Options options, IReadOnlyList<string> models, ContentSource map, string directory)
    {
        if (options.Game is { } game)
        {
            if (models.Count > 0)
            {
                return Refuse([], $"{GameOption} cannot be combined with {ModelSourceOption} when {MapSourceOption} declares a directory. Use {GameOption} with {MapSourceOption} <id>=<directory> alone, or drop {GameOption}.", ContentSelection.Empty);
            }

            if (TitleFor(game) is not { } title)
            {
                return Refuse([], $"No installed title has the game {game}. Pass {GameOption} with one of: {TitleGameNames()}.", ContentSelection.Empty);
            }

            var titleSelection = new ContentSelection(map, rulesHost: title.Source).WithExplicitPath(map, directory);
            if (!string.IsNullOrWhiteSpace(options.GamePath))
            {
                titleSelection = titleSelection.WithExplicitPath(title.Source, options.GamePath);
            }

            if (!string.IsNullOrWhiteSpace(options.BaseGamePath))
            {
                titleSelection = WithBasePath(titleSelection, options.BaseGamePath);
            }

            return Finish(titleSelection, [], options);
        }

        if (!string.IsNullOrWhiteSpace(options.GamePath))
        {
            return Refuse([], $"{GamePathOption} applies to the {GameOption} title. The map directory is part of {MapSourceOption} <id>=<directory>; pass {GameOption} <SageGame> with {GamePathOption} to choose the rules host's installation.", ContentSelection.Empty);
        }

        var selection = new ContentSelection(map, models.Select(SourceFor)).WithExplicitPath(map, directory);
        if (!string.IsNullOrWhiteSpace(options.BaseGamePath))
        {
            selection = WithBasePath(selection, options.BaseGamePath);
        }

        return Finish(selection, [], options);
    }

    public static IReadOnlyList<PlayerSetting> ParsePlayers(IEnumerable<string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);

        return tokens.Select((token, index) => ParsePlayerSetting(token, index + 1)).ToList();
    }

    /// <summary>
    /// Parses a single --players token such as:
    ///   faction:FactionAmerica,owner:Player,color:255.0.0,pos:1,team:0
    /// </summary>
    public static PlayerSetting ParsePlayerSetting(string token, int fallbackPosition)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in token.Split(','))
        {
            var idx = part.IndexOf(':');
            if (idx > 0)
                dict[part[..idx].Trim()] = part[(idx + 1)..].Trim();
        }

        var faction = dict.TryGetValue("faction", out var f) ? f : "FactionAmerica";

        var owner = PlayerOwner.EasyAi;
        if (dict.TryGetValue("owner", out var o))
        {
            owner = o.ToLowerInvariant() switch
            {
                "player" => PlayerOwner.Player,
                "easyai" => PlayerOwner.EasyAi,
                "mediumai" => PlayerOwner.MediumAi,
                "hardai" => PlayerOwner.HardAi,
                _ => PlayerOwner.EasyAi,
            };
        }

        var color = new ColorRgb(255, 255, 255);
        if (dict.TryGetValue("color", out var c))
        {
            var rgb = c.Split('.');
            if (rgb.Length == 3
                && byte.TryParse(rgb[0], out var r)
                && byte.TryParse(rgb[1], out var g)
                && byte.TryParse(rgb[2], out var b))
            {
                color = new ColorRgb(r, g, b);
            }
        }

        int? pos = dict.TryGetValue("pos", out var posStr) && int.TryParse(posStr, out var posVal)
            ? posVal
            : fallbackPosition;

        int team = dict.TryGetValue("team", out var teamStr) && int.TryParse(teamStr, out var teamVal)
            ? teamVal
            : 0;

        return new PlayerSetting(pos, faction, color, team, owner, isLocalForMultiplayer: owner == PlayerOwner.Player);
    }

    private LauncherPlan PlanMatches(IReadOnlyList<ContentProviderDescriptor> matches, string path, Program.Options options)
    {
        var chosen = matches.Count == 1 ? matches[0] : ExpansionOf(matches);
        if (chosen is null)
        {
            var ids = string.Join(", ", matches.Select(provider => provider.Source.Id).OrderBy(id => id, StringComparer.Ordinal));
            return Refuse([], $"Several installed titles match '{path}': {ids}. Catalog order never decides; pass {GameOption} <SageGame> to choose one.", ContentSelection.Empty);
        }

        var discoveries = _discovery.DiscoverAll();
        return Finish(
            LegacyContentSelection.FromTitle(chosen.Definition!.Game, path, options.BaseGamePath),
            UnrelatedNotes(discoveries, chosen.Source.Id),
            options);
    }

    private LauncherPlan PlanBare(Program.Options options)
    {
        var discoveries = _discovery.DiscoverAll();
        var titles = discoveries.Where(discovery => IsTitle(discovery.Provider)).ToList();
        var available = titles.Where(discovery => discovery.Availability == ContentProviderAvailability.Available).ToList();

        if (available.Count == 1)
        {
            var title = available[0];
            var selection = LegacyContentSelection.FromTitle(title.Provider.Definition!.Game, title.Path, options.BaseGamePath);
            return Finish(selection, UnrelatedNotes(discoveries, title.Provider.Source.Id), options);
        }

        if (available.Count > 1)
        {
            var several = new List<string> { "Several installed titles were found; choose one." };
            several.AddRange(available.Select(discovery => $"  {discovery.Provider.Source.Id}: {discovery.Provider.DisplayName} at {discovery.Path}"));
            several.Add($"Pass {GameOption} <SageGame> to choose a title, or {MapSourceOption} <id> to choose a map provider.");
            return LauncherPlan.Stop(ContentSelection.Empty, several);
        }

        // An ambiguous title has its candidates in the resolver's failure, which names the path option.
        var ambiguous = titles.Where(discovery => discovery.Availability == ContentProviderAvailability.Ambiguous).ToList();
        if (ambiguous.Count > 0)
        {
            return ResolveAmbiguous(ambiguous, options);
        }

        var none = new List<string> { "No installed title was found." };
        none.AddRange(discoveries.Select(discovery => $"  {discovery.Provider.Source.Id}: {Status(discovery)}"));
        none.Add($"Pass {GameOption} <SageGame> to choose a title, {MapSourceOption} or {ModelSourceOption} <id> to choose content providers, or see {ListSourcesOption}.");
        return LauncherPlan.Stop(ContentSelection.Empty, none);
    }

    private LauncherPlan ResolveAmbiguous(IEnumerable<ContentProviderDiscovery> ambiguous, Program.Options options)
    {
        var messages = new List<string>();
        ContentSelection? firstSelection = null;
        ContentResolution? firstResolution = null;
        foreach (var title in ambiguous)
        {
            var selection = LegacyContentSelection.FromTitle(title.Provider.Definition!.Game, null, options.BaseGamePath);
            var resolution = _resolver.Resolve(selection);
            firstSelection ??= selection;
            firstResolution ??= resolution;
            messages.AddRange(resolution.Failures.Select(failure => failure.ToString()));
        }

        return LauncherPlan.Stop(firstSelection ?? ContentSelection.Empty, messages, firstResolution);
    }

    // Shared tail of every plan: base-path applicability, resolution, then the support check.
    private LauncherPlan Finish(ContentSelection selection, IReadOnlyList<string> notes, Program.Options options)
    {
        if (!string.IsNullOrWhiteSpace(options.BaseGamePath) && !SelectedSources(selection).Any(RequiresBase))
        {
            return Refuse(notes, $"{BaseGamePathOption} does not apply: none of the selected providers requires a base game.", selection);
        }

        var resolution = _resolver.Resolve(selection);
        if (!resolution.Succeeded)
        {
            return LauncherPlan.Stop(selection, notes.Concat(resolution.Failures.Select(failure => failure.ToString())).ToArray(), resolution);
        }

        var rulesProvider = resolution.RulesHostProvider!;
        var rulesId = rulesProvider.Source.Id;
        var independentMap = resolution.MapProvider is { } declaredMap && declaredMap.Provider.Definition is null;
        var engineHosted = SameId(rulesId, ContentSource.Panopticon.Id);

        // The engine host ships no menu, shell map or control bar, so its session needs an explicit --map and no saved state.
        // A map it does not own (no independent provider, or a Generals map) reaches Game.LoadMap's strict load and reports there.
        if (engineHosted)
        {
            if (options.Map is null)
            {
                return Refuse(notes, $"The Panopticon engine host is the rules host; pass {MapOption} <map or package path> to start a session on it. Declare the map with {MapSourceOption} <id>=<directory>, or start an installed title with {GameOption}.", selection, resolution);
            }

            if (options.ReplayFile is not null || options.SaveFile is not null)
            {
                var option = options.ReplayFile is not null ? ReplayOption : SaveOption;
                return Refuse(notes, $"{option} is not supported on the Panopticon engine host yet. Start the session on an installed title with {GameOption} <SageGame>, or remove {option}.", selection, resolution);
            }
        }

        // A replay or save names its own map, so only a plain start needs --map.
        if (independentMap && !engineHosted && options.Map is null && options.ReplayFile is null && options.SaveFile is null)
        {
            return Refuse(notes, $"A map declared with {MapSourceOption} needs {MapOption} <map or package path> to start a session.", selection, resolution);
        }

        foreach (var model in resolution.ModelProviders)
        {
            var modelId = model.Provider.Source.Id;
            if (SameId(modelId, rulesId)
                || rulesProvider.BaseChainContains(_catalog, modelId)
                || ModelProviderLoaderRegistry.Default.Find(modelId) is not null)
            {
                continue;
            }

            var supported = string.Join(", ", ModelProviderLoaderRegistry.Default.SourceIds);
            return Refuse(notes, $"Loading models from {Label(model.Provider)} into a session hosted by {Label(rulesProvider)} is not supported yet. Supported loader ids: {supported}, plus the rules host's own content.", selection, resolution);
        }

        // The engine host always starts through a direct route. Other hosts use it only for independent maps; installed-title maps keep the map-cache route.
        // --players decides the route: none means the map's own sides, any token means exactly those players.
        if ((engineHosted || independentMap) && options.Map is not null)
        {
            var missingFaction = options.Players.FirstOrDefault(token =>
            {
                var faction = token.Split(',')
                    .Select(part =>
                    {
                        var separator = part.IndexOf(':');
                        return separator >= 0 && string.Equals(part[..separator].Trim(), "faction", StringComparison.OrdinalIgnoreCase)
                            ? part[(separator + 1)..].Trim()
                            : null;
                    })
                    .FirstOrDefault(value => value is not null);
                return string.IsNullOrWhiteSpace(faction);
            });
            if (missingFaction is not null)
            {
                return Refuse(notes, $"Player token '{missingFaction}' needs a faction. Give every player faction:<name> using a faction the map declares, or drop --players to use the map's own sides.", selection, resolution);
            }

            var players = ParsePlayers(options.Players);
            var route = players.Count == 0 ? MapStartRoute.SinglePlayer : MapStartRoute.Skirmish;
            return LauncherPlan.Start(selection, resolution, resolution.RulesHostInstallation!, notes, route, players);
        }

        return LauncherPlan.Start(selection, resolution, resolution.RulesHostInstallation!, notes);
    }

    private static LauncherPlan Refuse(IEnumerable<string> notes, string message, ContentSelection selection, ContentResolution? resolution = null)
    {
        return LauncherPlan.Stop(selection, notes.Append(message).ToArray(), resolution);
    }

    private static IReadOnlyList<string> UnrelatedNotes(IEnumerable<ContentProviderDiscovery> discoveries, string chosenId)
    {
        return discoveries
            .Where(discovery => !SameId(discovery.Provider.Source.Id, chosenId) && discovery.Availability != ContentProviderAvailability.Available)
            .OrderBy(discovery => discovery.Provider.Source.Id, StringComparer.Ordinal)
            .Select(discovery => $"Note: {discovery.Provider.Source.Id}: {Status(discovery)}.")
            .ToList();
    }

    private List<ContentProviderDescriptor> TitlesMatching(string path)
    {
        if (!Directory.Exists(path))
        {
            return [];
        }

        return _catalog.Where(IsTitle).Where(provider => provider.Probe(path).IsValid).ToList();
    }

    // The expansion is the one match whose base chain holds every other match, so the result never depends on order.
    private ContentProviderDescriptor? ExpansionOf(IReadOnlyList<ContentProviderDescriptor> matches)
    {
        var expansions = matches
            .Where(candidate => matches.All(other => ReferenceEquals(other, candidate) || candidate.BaseChainContains(_catalog, other.Source.Id)))
            .ToList();

        return expansions.Count == 1 ? expansions[0] : null;
    }

    private ContentSelection WithBasePath(ContentSelection selection, string basePath)
    {
        var result = selection;
        foreach (var source in SelectedSources(selection))
        {
            var baseId = ProviderFor(source.Id)?.RequiredBaseSourceId;
            if (baseId is not null)
            {
                result = result.WithExplicitPath(SourceFor(baseId), basePath);
            }
        }

        return result;
    }

    private bool RequiresBase(ContentSource source)
    {
        return ProviderFor(source.Id)?.RequiredBaseSourceId is not null;
    }

    private static IEnumerable<ContentSource> SelectedSources(ContentSelection selection)
    {
        var sources = new List<ContentSource>();
        if (selection.MapProvider is { } map)
        {
            sources.Add(map);
        }

        sources.AddRange(selection.ModelProviders);

        if (selection.RulesHost is { } rules)
        {
            sources.Add(rules);
        }

        return sources;
    }

    private ContentProviderDescriptor? TitleFor(SageGame game)
    {
        return _catalog.FirstOrDefault(provider => IsTitle(provider) && provider.Definition?.Game == game);
    }

    private string TitleGameNames()
    {
        return string.Join(", ", _catalog
            .Where(IsTitle)
            .Select(provider => provider.Definition!.Game.ToString())
            .OrderBy(name => name, StringComparer.Ordinal));
    }

    private ContentProviderDescriptor? ProviderFor(string id)
    {
        return _catalog.FirstOrDefault(provider => SameId(provider.Source.Id, id));
    }

    private ContentSource SourceFor(string id)
    {
        return ProviderFor(id)?.Source ?? new ContentSource(id, caseSensitiveNames: false);
    }

    private static bool IsTitle(ContentProviderDescriptor provider)
    {
        return provider.RequiresInstallation && provider.Definition is not null;
    }

    private static bool SameId(string left, string right)
    {
        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    private static string Label(ContentProviderDescriptor provider)
    {
        return $"{provider.DisplayName} ('{provider.Source.Id}')";
    }
}
