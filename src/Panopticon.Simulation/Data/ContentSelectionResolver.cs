#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.Units;

namespace Panopticon.Data;

/// <summary>
/// Resolves a content selection to installations. Every needed provider is discovered once, and any
/// failure fails the whole resolution. Outcomes do not depend on the order of the catalog.
/// </summary>
public sealed class ContentSelectionResolver
{
    private const string MapRole = "map";
    private const string ModelRole = "model";
    private const string ScenarioRole = "scenario";

    private readonly InstallationDiscovery _discovery;
    private readonly ContentProviderDescriptor[] _catalog;
    private readonly Dictionary<string, ContentProviderDescriptor> _byId = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _catalogIds;
    private readonly SelectionOptionNames _optionNames;

    public ContentSelectionResolver(InstallationDiscovery discovery, IReadOnlyList<ContentProviderDescriptor> catalog, SelectionOptionNames? optionNames = null)
    {
        ArgumentNullException.ThrowIfNull(discovery);
        Ensure.NoNullElements(catalog, "Content provider");

        foreach (var provider in catalog)
        {
            if (_byId.ContainsKey(provider.Source.Id))
            {
                throw new ArgumentException($"Content provider id '{provider.Source.Id}' is listed more than once.", nameof(catalog));
            }

            _byId.Add(provider.Source.Id, provider);
        }

        _discovery = discovery;
        _catalog = catalog.ToArray();
        _catalogIds = string.Join(", ", _catalog.Select(provider => provider.Source.Id).OrderBy(id => id, StringComparer.Ordinal));
        _optionNames = optionNames ?? SelectionOptionNames.None;
    }

    public ContentResolution Resolve(ContentSelection selection)
    {
        ArgumentNullException.ThrowIfNull(selection);

        var rulesSource = selection.ResolveRulesHost(_catalog);
        var requests = new List<(string Role, ContentSource Source)>();
        if (selection.MapProvider is { } mapSource)
        {
            requests.Add((MapRole, mapSource));
        }

        requests.AddRange(selection.ModelProviders.Select(model => (ModelRole, model)));
        requests.Add((ScenarioRole, rulesSource));

        var failures = new List<ContentResolutionFailure>();
        var neededProviders = new List<ContentProviderDescriptor>();
        var rolesByProvider = new Dictionary<ContentProviderDescriptor, List<string>>();
        var seenRoles = new HashSet<(string Role, ContentProviderDescriptor Provider)>();
        var seenUnknown = new HashSet<(string Role, string Id)>();

        foreach (var (role, source) in requests)
        {
            if (!_byId.TryGetValue(source.Id, out var provider))
            {
                if (seenUnknown.Add((role, source.Id.ToLowerInvariant())))
                {
                    failures.Add(UnknownProviderFailure(role, source));
                }

                continue;
            }

            if (!seenRoles.Add((role, provider)))
            {
                continue;
            }

            if (!provider.Capabilities.HasFlag(RequiredCapability(role)))
            {
                failures.Add(CapabilityFailure(provider, role));
                continue;
            }

            if (!rolesByProvider.TryGetValue(provider, out var roles))
            {
                roles = [];
                rolesByProvider.Add(provider, roles);
                neededProviders.Add(provider);
            }

            roles.Add(role);
        }

        var discoveries = new Dictionary<ContentProviderDescriptor, ContentProviderDiscovery>();
        foreach (var provider in neededProviders)
        {
            discoveries.Add(provider, _discovery.Discover(provider, selection.ExplicitPaths));
        }

        foreach (var provider in neededProviders)
        {
            var discovery = discoveries[provider];
            if (discovery.Availability != ContentProviderAvailability.Available)
            {
                failures.Add(DiscoveryFailure(provider, discovery, rolesByProvider[provider]));
            }
        }

        // The rules host is the one role that needs a game installation, so a path-only host fails here.
        if (_byId.TryGetValue(rulesSource.Id, out var rulesCandidate)
            && discoveries.TryGetValue(rulesCandidate, out var rulesDiscovery)
            && rulesDiscovery.Availability == ContentProviderAvailability.Available
            && rulesDiscovery.Installation is null)
        {
            failures.Add(NoGameDefinitionFailure(rulesCandidate, string.Join(", ", rolesByProvider[rulesCandidate])));
        }

        // A model provider that needs its own title's rules must be the rules host or one of its bases.
        // Providers that already failed above are not reported twice, and the check runs in source-id
        // order so the failures never depend on the selection or catalog order.
        if (_byId.TryGetValue(rulesSource.Id, out var resolvedRulesHost))
        {
            var failedProviders = failures
                .Select(failure => failure.Provider)
                .Where(provider => provider is not null)
                .ToHashSet();

            foreach (var provider in neededProviders
                .Where(provider => rolesByProvider[provider].Contains(ModelRole) && provider.ModelsRequireOwnRulesHost)
                .OrderBy(provider => provider.Source.Id, StringComparer.Ordinal))
            {
                if (failedProviders.Contains(provider))
                {
                    continue;
                }

                if (!SameId(provider.Source.Id, resolvedRulesHost.Source.Id)
                    && !resolvedRulesHost.BaseChainContains(_catalog, provider.Source.Id))
                {
                    failures.Add(RulesHostRequirementFailure(provider, resolvedRulesHost));
                }
            }
        }

        if (failures.Count > 0)
        {
            return new ContentResolution(failures);
        }

        var rulesProvider = _byId[rulesSource.Id];
        var mapDiscovery = selection.MapProvider is { } map ? discoveries[_byId[map.Id]] : null;
        var modelDiscoveries = selection.ModelProviders
            .Select(model => _byId[model.Id])
            .Distinct()
            .Select(provider => discoveries[provider])
            .ToList();

        return new ContentResolution(InstallationOf(discoveries[rulesProvider]), rulesProvider, mapDiscovery, modelDiscoveries, _catalog);
    }

    private static ContentResolutionFailure NoGameDefinitionFailure(ContentProviderDescriptor provider, string requesting)
    {
        return new ContentResolutionFailure(
            provider,
            requesting,
            ContentResolutionFailureReason.Error,
            $"{Label(provider)} has no game definition, so it cannot host rules for {requesting}.",
            "Choose a rules host that has a game definition.");
    }

    private ContentResolutionFailure RulesHostRequirementFailure(ContentProviderDescriptor provider, ContentProviderDescriptor rulesHost)
    {
        var hostOption = IsPresent(_optionNames.MapSourceOption)
            ? $" with {_optionNames.MapSourceOption} {provider.Source.Id}"
            : string.Empty;
        var dropModels = IsPresent(_optionNames.ModelSourceOption)
            ? $"pass {_optionNames.ModelSourceOption} without it"
            : "remove it from the model providers";

        return new ContentResolutionFailure(
            provider,
            ModelRole,
            ContentResolutionFailureReason.RulesHostMismatch,
            $"{Label(provider)} models need their own title as the rules host, but the session is hosted by {Label(rulesHost)}.",
            $"Host the session on it{hostOption}, or {dropModels}.");
    }

    private static bool SameId(string left, string right)
    {
        return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    private static GameInstallation InstallationOf(ContentProviderDiscovery discovery)
    {
        return discovery.Installation ?? throw new InvalidOperationException($"Content provider '{discovery.Provider.Source.Id}' is available without an installation.");
    }

    private static ContentProviderCapabilities RequiredCapability(string role)
    {
        return role switch
        {
            MapRole => ContentProviderCapabilities.Maps,
            ModelRole => ContentProviderCapabilities.Models,
            _ => ContentProviderCapabilities.Rules,
        };
    }

    private static string CapabilityWord(ContentProviderCapabilities capability)
    {
        return capability switch
        {
            ContentProviderCapabilities.Maps => "maps",
            ContentProviderCapabilities.Models => "models",
            _ => "rules",
        };
    }

    // Fixed order, so the text does not depend on flag or catalog order.
    private static string AdvertisedText(ContentProviderCapabilities capabilities)
    {
        var names = new List<string>();
        foreach (var capability in new[] { ContentProviderCapabilities.Maps, ContentProviderCapabilities.Models, ContentProviderCapabilities.Rules })
        {
            if (capabilities.HasFlag(capability))
            {
                names.Add(CapabilityWord(capability));
            }
        }

        return names.Count == 0 ? "nothing" : string.Join(", ", names);
    }

    private static bool IsPresent(string? value)
    {
        return !string.IsNullOrWhiteSpace(value);
    }

    private static string Or(string? option)
    {
        return IsPresent(option) ? $" or pass {option} <path>" : string.Empty;
    }

    private static string Label(ContentProviderDescriptor provider)
    {
        return $"{provider.DisplayName} ('{provider.Source.Id}')";
    }

    private static string PathInstruction(string? variable, string displayName, string? pathOption)
    {
        if (variable != null)
        {
            return $"Set {variable} to the {displayName} installation path{Or(pathOption)}.";
        }

        if (IsPresent(pathOption))
        {
            return $"Pass {pathOption} <path>.";
        }

        return $"Provide a {displayName} installation path.";
    }

    private ContentResolutionFailure UnknownProviderFailure(string role, ContentSource source)
    {
        return new ContentResolutionFailure(
            null,
            role,
            ContentResolutionFailureReason.UnknownProvider,
            $"No content provider is named '{source.Id}'.",
            UnknownProviderAction());
    }

    private string UnknownProviderAction()
    {
        var options = new[] { _optionNames.MapSourceOption, _optionNames.ModelSourceOption }.Where(IsPresent).ToList();
        var action = options.Count > 0
            ? $"Pass {string.Join(" or ", options)} one of: {_catalogIds}."
            : $"Choose one of: {_catalogIds}.";

        return IsPresent(_optionNames.ListSourcesOption) ? $"{action} See {_optionNames.ListSourcesOption}." : action;
    }

    private ContentResolutionFailure CapabilityFailure(ContentProviderDescriptor provider, string role)
    {
        var word = CapabilityWord(RequiredCapability(role));
        var option = role switch
        {
            MapRole => _optionNames.MapSourceOption,
            ModelRole => _optionNames.ModelSourceOption,
            _ => null,
        };

        var action = IsPresent(option)
            ? $"Use {option} for a content provider that provides {word}."
            : $"Choose a content provider that provides {word}.";

        return new ContentResolutionFailure(
            provider,
            role,
            ContentResolutionFailureReason.CapabilityNotAdvertised,
            $"{Label(provider)} does not provide {word}: it provides {AdvertisedText(provider.Capabilities)}.",
            action);
    }

    private ContentResolutionFailure DiscoveryFailure(ContentProviderDescriptor provider, ContentProviderDiscovery discovery, IReadOnlyList<string> roles)
    {
        var requesting = string.Join(", ", roles);
        var label = Label(provider);

        return discovery.Availability switch
        {
            ContentProviderAvailability.NotConfigured => new ContentResolutionFailure(
                provider,
                requesting,
                ContentResolutionFailureReason.NotConfigured,
                $"{label} is not configured; it is needed for {requesting}.",
                PathInstruction(provider.EnvironmentVariable, provider.DisplayName, _optionNames.PathOption)),
            ContentProviderAvailability.InvalidPath => InvalidPathFailure(provider, discovery, requesting),
            ContentProviderAvailability.Ambiguous => AmbiguousFailure(provider, discovery, requesting),
            ContentProviderAvailability.MissingBaseDependency => MissingBaseFailure(provider, discovery),
            _ => new ContentResolutionFailure(
                provider,
                requesting,
                ContentResolutionFailureReason.Error,
                $"{label} could not be discovered for {requesting}: {discovery.Error ?? "unknown error"}.",
                "See the log for details."),
        };
    }

    private ContentResolutionFailure InvalidPathFailure(ContentProviderDescriptor provider, ContentProviderDiscovery discovery, string requesting)
    {
        var path = discovery.Path ?? string.Join("; ", discovery.CandidatePaths);
        var missing = string.Join(", ", discovery.MissingItems);
        var origin = discovery.Origin == ContentProviderDiscovery.ExplicitPathOrigin
            ? "the explicit path"
            : provider.EnvironmentVariable ?? "the installation path";

        return new ContentResolutionFailure(
            provider,
            requesting,
            ContentResolutionFailureReason.InvalidPath,
            $"{Label(provider)} at '{path}' is missing: {missing}; it is needed for {requesting}.",
            $"Point {origin} at a valid {provider.DisplayName} installation{Or(_optionNames.PathOption)}.");
    }

    private ContentResolutionFailure AmbiguousFailure(ContentProviderDescriptor provider, ContentProviderDiscovery discovery, string requesting)
    {
        var candidates = string.Join("; ", discovery.CandidatePaths);
        string action;
        if (provider.EnvironmentVariable is { } variable)
        {
            action = $"Set {variable} to one of: {candidates}{Or(_optionNames.PathOption)}.";
        }
        else if (IsPresent(_optionNames.PathOption))
        {
            action = $"Pass {_optionNames.PathOption} one of: {candidates}.";
        }
        else
        {
            action = $"Choose one of: {candidates}.";
        }

        return new ContentResolutionFailure(
            provider,
            requesting,
            ContentResolutionFailureReason.Ambiguous,
            $"Several {provider.DisplayName} installations were found and none was chosen for {requesting}: {candidates}.",
            action);
    }

    // The failure belongs to the provider that needs the base, and its requesting content is that provider's id.
    private ContentResolutionFailure MissingBaseFailure(ContentProviderDescriptor provider, ContentProviderDiscovery discovery)
    {
        var baseDiscovery = discovery.BaseProvider ?? throw new InvalidOperationException($"Content provider '{provider.Source.Id}' is missing its base without a base result.");
        var baseProvider = baseDiscovery.Provider;

        return new ContentResolutionFailure(
            provider,
            provider.Source.Id,
            ContentResolutionFailureReason.MissingBaseDependency,
            $"{Label(provider)} at '{discovery.Path}' needs its base game {baseProvider.DisplayName} ('{baseProvider.Source.Id}'), which is {baseDiscovery.StatusPhrase()}.",
            PathInstruction(baseProvider.EnvironmentVariable, baseProvider.DisplayName, _optionNames.BasePathOption));
    }
}
