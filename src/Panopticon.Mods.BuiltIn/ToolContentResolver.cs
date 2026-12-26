using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;

namespace Panopticon.Mods.BuiltIn;

/// <summary>
/// Content a developer tool asks for. Null fields are unset. A blank GamePath or BaseGamePath is unset; a blank
/// MapSource or model id is a usage error.
/// </summary>
public sealed record ToolContentRequest(
    SageGame? Game = null,
    string? GamePath = null,
    string? BaseGamePath = null,
    string? MapSource = null,
    IReadOnlyList<string>? ModelSources = null);

/// <summary>
/// Outcome of a tool content request. Resolution is null when the request itself is invalid.
/// </summary>
public sealed record ToolContentResult(ContentResolution? Resolution, IReadOnlyList<string> Errors)
{
    public bool Succeeded => Resolution is { Succeeded: true };
}

/// <summary>
/// Resolves a tool's content request with the Launcher's rules. The resolver keeps no state between calls. An inline
/// map declaration is visible to its own call only, and the first match is never chosen when several are found.
/// </summary>
public sealed class ToolContentResolver
{
    private readonly InstallationDiscovery _discovery;
    private readonly SelectionOptionNames _optionNames;

    public ToolContentResolver(InstallationDiscovery discovery, SelectionOptionNames optionNames)
    {
        ArgumentNullException.ThrowIfNull(discovery);
        ArgumentNullException.ThrowIfNull(optionNames);

        _discovery = discovery;
        _optionNames = optionNames;
    }

    private string MapOption => _optionNames.MapSourceOption ?? "the map source option";
    private string ModelOption => _optionNames.ModelSourceOption ?? "the model source option";
    private string PathOption => _optionNames.PathOption ?? "the game path option";
    private string BasePathOption => _optionNames.BasePathOption ?? "the base game path option";

    public ToolContentResult Resolve(ToolContentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var models = request.ModelSources ?? [];
        var gamePath = Blank(request.GamePath) ? null : request.GamePath;
        var basePath = Blank(request.BaseGamePath) ? null : request.BaseGamePath;

        var usageErrors = new List<string>();
        if (request.MapSource is { } mapId && Blank(mapId))
        {
            usageErrors.Add($"{MapOption} needs a provider id, or <id>=<directory> to declare a map root.");
        }

        if (models.Any(Blank))
        {
            usageErrors.Add($"{ModelOption} needs a provider id.");
        }

        if (usageErrors.Count > 0)
        {
            return Usage(usageErrors);
        }

        if (request.MapSource is { } source && source.Contains('='))
        {
            return ResolveInlineMap(request.Game, source, gamePath, basePath, models);
        }

        if (request.Game is { } game)
        {
            return ResolveTitle(game, request.MapSource, gamePath, basePath, models);
        }

        return ResolveProviders(request.MapSource, gamePath, basePath, models);
    }

    // The declared map is a provider for this call only. The title, when given, hosts the rules.
    private ToolContentResult ResolveInlineMap(SageGame? game, string declaration, string? gamePath, string? basePath, IReadOnlyList<string> models)
    {
        if (!MapSourceDeclaration.TryParse(declaration, _discovery.Catalog, _optionNames, out var map, out var directory, out var error))
        {
            return Usage([error]);
        }

        var catalog = _discovery.Catalog.Append(map).ToList();
        var modelSources = SourcesFor(models, catalog);
        ContentSelection selection;
        if (game is { } titleGame)
        {
            if (TitleFor(titleGame, catalog) is not { } title)
            {
                return Usage([NoTitleMessage(titleGame, catalog)]);
            }

            selection = new ContentSelection(map.Source, modelSources, rulesHost: title.Source).WithExplicitPath(map.Source, directory);
            if (gamePath is not null)
            {
                selection = selection.WithExplicitPath(title.Source, gamePath);
            }
        }
        else
        {
            if (gamePath is not null)
            {
                return Usage([$"{PathOption} applies to an installed title. The map directory is part of {MapOption} <id>=<directory>; give a game title to choose the rules host's installation."]);
            }

            selection = new ContentSelection(map.Source, modelSources).WithExplicitPath(map.Source, directory);
        }

        return ApplyBaseAndSolve(selection, catalog, basePath);
    }

    // The title is the rules host. A map id replaces the title's map provider, and model ids follow the title.
    private ToolContentResult ResolveTitle(SageGame game, string? mapId, string? gamePath, string? basePath, IReadOnlyList<string> models)
    {
        var catalog = _discovery.Catalog;
        if (TitleFor(game, catalog) is null)
        {
            return Usage([NoTitleMessage(game, catalog)]);
        }

        var selection = LegacyContentSelection.FromTitle(game, gamePath);
        if (mapId is not null)
        {
            selection = selection.WithMapProvider(SourceFor(mapId, catalog));
        }

        selection = selection.WithModelProviders(selection.ModelProviders.Concat(SourcesFor(models, catalog)));
        return ApplyBaseAndSolve(selection, catalog, basePath);
    }

    private ToolContentResult ResolveProviders(string? mapId, string? gamePath, string? basePath, IReadOnlyList<string> models)
    {
        var catalog = _discovery.Catalog;
        var map = mapId is null ? null : SourceFor(mapId, catalog);
        var modelSources = SourcesFor(models, catalog);
        var selection = new ContentSelection(map, modelSources);

        if (gamePath is not null)
        {
            var distinctModels = modelSources.DistinctBy(source => source.Id, StringComparer.OrdinalIgnoreCase).ToList();
            var owner = map ?? (distinctModels.Count == 1 ? distinctModels[0] : null);
            if (owner is null)
            {
                return Usage([$"{PathOption} applies to one provider. Pass {MapOption}, or give exactly one {ModelOption}."]);
            }

            selection = selection.WithExplicitPath(owner, gamePath);
        }

        return ApplyBaseAndSolve(selection, catalog, basePath);
    }

    private ToolContentResult ApplyBaseAndSolve(ContentSelection selection, IReadOnlyList<ContentProviderDescriptor> catalog, string? basePath)
    {
        if (basePath is not null)
        {
            var applied = false;
            foreach (var source in SelectedSources(selection))
            {
                var baseId = ProviderFor(source.Id, catalog)?.RequiredBaseSourceId;
                if (baseId is null)
                {
                    continue;
                }

                selection = selection.WithExplicitPath(SourceFor(baseId, catalog), basePath);
                applied = true;
            }

            if (!applied)
            {
                return Usage([$"{BasePathOption} does not apply: none of the selected providers requires a base game."]);
            }
        }

        var resolution = new ContentSelectionResolver(_discovery, catalog, _optionNames).Resolve(selection);
        return new ToolContentResult(resolution, resolution.Succeeded ? [] : resolution.Failures.Select(failure => failure.ToString()).ToArray());
    }

    private string NoTitleMessage(SageGame game, IReadOnlyList<ContentProviderDescriptor> catalog)
    {
        var titles = string.Join(", ", catalog
            .Where(IsTitle)
            .Select(provider => provider.Definition!.Game.ToString())
            .OrderBy(name => name, StringComparer.Ordinal));

        return $"No content provider title has the game {game}. Titles: {titles}.";
    }

    private static ToolContentResult Usage(IReadOnlyList<string> errors)
    {
        return new ToolContentResult(null, errors);
    }

    // The title is the one installation-backed provider with a game definition. The engine host also names a game.
    private static ContentProviderDescriptor? TitleFor(SageGame game, IReadOnlyList<ContentProviderDescriptor> catalog)
    {
        return catalog.FirstOrDefault(provider => IsTitle(provider) && provider.Definition!.Game == game);
    }

    private static bool IsTitle(ContentProviderDescriptor provider)
    {
        return provider.RequiresInstallation && provider.Definition is not null;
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

    private static List<ContentSource> SourcesFor(IEnumerable<string> ids, IReadOnlyList<ContentProviderDescriptor> catalog)
    {
        return ids.Select(id => SourceFor(id, catalog)).ToList();
    }

    private static ContentSource SourceFor(string id, IReadOnlyList<ContentProviderDescriptor> catalog)
    {
        return ProviderFor(id, catalog)?.Source ?? new ContentSource(id, caseSensitiveNames: false);
    }

    private static ContentProviderDescriptor? ProviderFor(string id, IReadOnlyList<ContentProviderDescriptor> catalog)
    {
        return catalog.FirstOrDefault(provider => string.Equals(provider.Source.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    private static bool Blank(string? value)
    {
        return string.IsNullOrWhiteSpace(value);
    }
}
