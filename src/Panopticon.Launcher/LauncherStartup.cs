using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;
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
    private const string MapSourceOption = "--map-source";
    private const string ModelSourceOption = "--model-source";
    private const string ListSourcesOption = "--list-sources";

    private static readonly SelectionOptionNames OptionNames = new(GamePathOption, BaseGamePathOption, MapSourceOption, ModelSourceOption, ListSourcesOption);

    private readonly InstallationDiscovery _discovery;
    private readonly ContentSelectionResolver _resolver;

    public LauncherStartup(InstallationDiscovery discovery)
    {
        ArgumentNullException.ThrowIfNull(discovery);

        _discovery = discovery;
        _resolver = new ContentSelectionResolver(discovery, discovery.Catalog, OptionNames);
    }

    public int ListSources(TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);

        foreach (var discovery in _discovery.DiscoverAll())
        {
            writer.WriteLine(SourceLine(discovery));
        }

        writer.WriteLine($"Pass {MapSourceOption} or {ModelSourceOption} with a provider id, or {GameOption} with a title's SageGame name.");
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
        if (SameId(rulesId, ContentSource.Panopticon.Id))
        {
            return Refuse(notes, $"The Panopticon engine host is the rules host, and the Launcher cannot start a session on it yet because it ships no map, menu or scene content (OP #1301). Start an installed title with {GameOption} instead.", selection, resolution);
        }

        foreach (var model in resolution.ModelProviders)
        {
            if (!SameId(model.Provider.Source.Id, rulesId))
            {
                return Refuse(notes, $"Loading models from {Label(model.Provider)} into a session hosted by {Label(rulesProvider)} is not supported yet (OP #1297 unit and model resolution).", selection, resolution);
            }
        }

        if (resolution.MapProvider is { } map && !SameId(map.Provider.Source.Id, rulesId))
        {
            return Refuse(notes, $"Loading a map from {Label(map.Provider)} is not supported yet (OP #1301 maps and scene defaults).", selection, resolution);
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

        return _discovery.Catalog.Where(IsTitle).Where(provider => provider.Probe(path).IsValid).ToList();
    }

    // The expansion is the one match whose base chain holds every other match, so the result never depends on order.
    private ContentProviderDescriptor? ExpansionOf(IReadOnlyList<ContentProviderDescriptor> matches)
    {
        var expansions = matches
            .Where(candidate => matches.All(other => ReferenceEquals(other, candidate) || InBaseChain(candidate, other.Source.Id)))
            .ToList();

        return expansions.Count == 1 ? expansions[0] : null;
    }

    private bool InBaseChain(ContentProviderDescriptor title, string id)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var current = title.RequiredBaseSourceId;
        while (current is not null && seen.Add(current))
        {
            if (SameId(current, id))
            {
                return true;
            }

            current = ProviderFor(current)?.RequiredBaseSourceId;
        }

        return false;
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
        return _discovery.Catalog.FirstOrDefault(provider => IsTitle(provider) && provider.Definition?.Game == game);
    }

    private string TitleGameNames()
    {
        return string.Join(", ", _discovery.Catalog
            .Where(IsTitle)
            .Select(provider => provider.Definition!.Game.ToString())
            .OrderBy(name => name, StringComparer.Ordinal));
    }

    private ContentProviderDescriptor? ProviderFor(string id)
    {
        return _discovery.Catalog.FirstOrDefault(provider => SameId(provider.Source.Id, id));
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
