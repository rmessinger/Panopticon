#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Panopticon.Data;

/// <summary>
/// Chooses one installation per content provider. Each provider is evaluated on its own: a failure is
/// reported on that provider's result and never prevents another provider from being discovered.
/// </summary>
public sealed class InstallationDiscovery
{
    private readonly ContentProviderDescriptor[] _catalog;
    private readonly IInstallationLocator[] _locators;
    private readonly Func<string, string?> _getEnvironmentVariable;
    private readonly Dictionary<string, ContentProviderDescriptor> _byId = new(StringComparer.OrdinalIgnoreCase);

    public InstallationDiscovery(IReadOnlyList<ContentProviderDescriptor> catalog, IEnumerable<IInstallationLocator> locators, Func<string, string?> getEnvironmentVariable)
    {
        Ensure.NoNullElements(catalog, "Content provider");
        ArgumentNullException.ThrowIfNull(locators);
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);

        foreach (var provider in catalog)
        {
            if (_byId.ContainsKey(provider.Source.Id))
            {
                throw new ArgumentException($"Content provider id '{provider.Source.Id}' is listed more than once.", nameof(catalog));
            }

            _byId.Add(provider.Source.Id, provider);
        }

        _catalog = catalog.ToArray();
        _locators = locators.ToArray();
        _getEnvironmentVariable = getEnvironmentVariable;
    }

    // Process value first, then the user-scope value. This is the lookup the environment locator has always used.
    public static Func<string, string?> ProcessEnvironment { get; } = ReadProcessEnvironmentVariable;

    public static InstallationDiscovery CreateDefault(IReadOnlyList<ContentProviderDescriptor> catalog)
    {
        return new InstallationDiscovery(catalog, InstallationLocators.GetAllForPlatform(), ProcessEnvironment);
    }

    public IReadOnlyList<ContentProviderDescriptor> Catalog => _catalog;

    public ContentProviderDiscovery Discover(ContentProviderDescriptor provider, IReadOnlyDictionary<string, string>? explicitPaths = null)
    {
        ArgumentNullException.ThrowIfNull(provider);

        return DiscoverProvider(provider, explicitPaths, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
    }

    public IReadOnlyList<ContentProviderDiscovery> DiscoverAll(IReadOnlyDictionary<string, string>? explicitPaths = null)
    {
        return _catalog.Select(provider => Discover(provider, explicitPaths)).ToList();
    }

    private ContentProviderDiscovery DiscoverProvider(ContentProviderDescriptor provider, IReadOnlyDictionary<string, string>? explicitPaths, HashSet<string> inProgress)
    {
        try
        {
            return provider.RequiresInstallation
                ? DiscoverFromPath(provider, explicitPaths, inProgress)
                : DiscoverEngineOwned(provider);
        }
        catch (Exception exception)
        {
            return new ContentProviderDiscovery(provider, ContentProviderAvailability.Error, error: exception.Message);
        }
    }

    private static ContentProviderDiscovery DiscoverEngineOwned(ContentProviderDescriptor provider)
    {
        var definition = provider.Definition ?? throw new InvalidOperationException($"Content provider '{provider.Source.Id}' has no game definition.");
        var fileSystemFactory = provider.FileSystemFactory ?? throw new InvalidOperationException($"Content provider '{provider.Source.Id}' has no file system factory.");

        return new ContentProviderDiscovery(provider, ContentProviderAvailability.Available, new GameInstallation(definition, fileSystemFactory));
    }

    private ContentProviderDiscovery DiscoverFromPath(ContentProviderDescriptor provider, IReadOnlyDictionary<string, string>? explicitPaths, HashSet<string> inProgress)
    {
        var sourceId = provider.Source.Id;
        if (!inProgress.Add(sourceId))
        {
            return new ContentProviderDiscovery(provider, ContentProviderAvailability.Error, error: $"base game dependency cycle through '{sourceId}'");
        }

        try
        {
            // An explicit or environment candidate is authoritative: an auto-discovered one never replaces it.
            var explicitPath = FindExplicitPath(explicitPaths, sourceId);
            if (explicitPath != null)
            {
                return EvaluateCandidate(provider, explicitPath, ContentProviderDiscovery.ExplicitPathOrigin, explicitPaths, inProgress);
            }

            var variable = provider.EnvironmentVariable;
            var environmentPath = variable == null ? null : NonBlank(_getEnvironmentVariable(variable));
            if (environmentPath != null)
            {
                return EvaluateCandidate(provider, environmentPath, variable, explicitPaths, inProgress);
            }

            return DiscoverAutomatically(provider, explicitPaths, inProgress);
        }
        finally
        {
            inProgress.Remove(sourceId);
        }
    }

    private ContentProviderDiscovery EvaluateCandidate(ContentProviderDescriptor provider, string path, string? origin, IReadOnlyDictionary<string, string>? explicitPaths, HashSet<string> inProgress)
    {
        if (!Directory.Exists(path))
        {
            return new ContentProviderDiscovery(provider, ContentProviderAvailability.InvalidPath, path: path, missingItems: new[] { ContentProviderDiscovery.MissingDirectory }, origin: origin);
        }

        var probe = provider.Probe(path);
        if (!probe.IsValid)
        {
            return new ContentProviderDiscovery(provider, ContentProviderAvailability.InvalidPath, path: path, missingItems: probe.Missing, origin: origin);
        }

        return ChooseInstallation(provider, path, origin, explicitPaths, inProgress);
    }

    private ContentProviderDiscovery DiscoverAutomatically(ContentProviderDescriptor provider, IReadOnlyDictionary<string, string>? explicitPaths, HashSet<string> inProgress)
    {
        var candidates = AutoCandidates(provider.Definition);
        if (candidates.Count == 0)
        {
            return new ContentProviderDiscovery(provider, ContentProviderAvailability.NotConfigured);
        }

        var probes = candidates.Select(path => (Path: path, Probe: provider.Probe(path))).ToList();
        var valid = probes.Where(candidate => candidate.Probe.IsValid).Select(candidate => candidate.Path).ToList();

        if (valid.Count > 1)
        {
            return new ContentProviderDiscovery(provider, ContentProviderAvailability.Ambiguous, candidatePaths: valid, origin: ContentProviderDiscovery.AutoDiscoveredOrigin);
        }

        if (valid.Count == 1)
        {
            return ChooseInstallation(provider, valid[0], ContentProviderDiscovery.AutoDiscoveredOrigin, explicitPaths, inProgress);
        }

        return new ContentProviderDiscovery(
            provider,
            ContentProviderAvailability.InvalidPath,
            candidatePaths: probes.Select(candidate => candidate.Path),
            missingItems: probes.Select(candidate => $"{candidate.Path}: missing {string.Join(", ", candidate.Probe.Missing)}"),
            origin: ContentProviderDiscovery.AutoDiscoveredOrigin);
    }

    // Keeps the first-seen spelling of each path. Distinctness is by normalized path.
    private List<string> AutoCandidates(IGameDefinition? definition)
    {
        var result = new List<string>();
        if (definition == null)
        {
            return result;
        }

        var seen = new HashSet<string>(InstallationPath.Comparer);
        foreach (var locator in _locators)
        {
            foreach (var path in locator.FindInstallationPaths(definition))
            {
                if (!string.IsNullOrWhiteSpace(path) && seen.Add(InstallationPath.Normalize(path)))
                {
                    result.Add(path);
                }
            }
        }

        return result;
    }

    private ContentProviderDiscovery ChooseInstallation(ContentProviderDescriptor provider, string path, string? origin, IReadOnlyDictionary<string, string>? explicitPaths, HashSet<string> inProgress)
    {
        var baseSourceId = provider.RequiredBaseSourceId;
        if (baseSourceId == null)
        {
            return BuildAvailable(provider, path, origin, baseInstallation: null);
        }

        if (!_byId.TryGetValue(baseSourceId, out var baseProvider))
        {
            return new ContentProviderDiscovery(provider, ContentProviderAvailability.Error, path: path, origin: origin, error: $"required base '{baseSourceId}' is not in the catalog");
        }

        var baseDiscovery = DiscoverProvider(baseProvider, explicitPaths, inProgress);
        if (baseDiscovery.Availability == ContentProviderAvailability.Available)
        {
            return BuildAvailable(provider, path, origin, baseDiscovery.Installation);
        }

        return new ContentProviderDiscovery(provider, ContentProviderAvailability.MissingBaseDependency, path: path, origin: origin, baseProvider: baseDiscovery);
    }

    // A provider without a game definition (path-only) is available with its path and no installation.
    private static ContentProviderDiscovery BuildAvailable(ContentProviderDescriptor provider, string path, string? origin, GameInstallation? baseInstallation)
    {
        var installation = provider.Definition is { } definition ? new GameInstallation(definition, path, baseInstallation) : null;
        return new ContentProviderDiscovery(provider, ContentProviderAvailability.Available, installation, path, origin: origin);
    }

    // Two explicit values for one provider that differ are an error, so the choice never depends on dictionary order.
    private static string? FindExplicitPath(IReadOnlyDictionary<string, string>? explicitPaths, string sourceId)
    {
        if (explicitPaths == null)
        {
            return null;
        }

        var values = explicitPaths
            .Where(entry => string.Equals(entry.Key, sourceId, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(entry.Value))
            .Select(entry => entry.Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToList();

        if (values.Count > 1)
        {
            throw new InvalidOperationException($"Explicit paths for content provider '{sourceId}' conflict: {string.Join("; ", values)}.");
        }

        return values.Count == 1 ? values[0] : null;
    }

    private static string? NonBlank(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string? ReadProcessEnvironmentVariable(string name)
    {
        return Environment.GetEnvironmentVariable(name) ??
               Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
    }

}
