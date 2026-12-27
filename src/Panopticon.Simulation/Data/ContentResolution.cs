#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;

namespace Panopticon.Data;

public enum ContentResolutionFailureReason
{
    UnknownProvider,
    CapabilityNotAdvertised,
    NotConfigured,
    InvalidPath,
    Ambiguous,
    MissingBaseDependency,
    Error,
    RulesHostMismatch,
}

public sealed record ContentResolutionFailure(ContentProviderDescriptor? Provider, string RequestingContent, ContentResolutionFailureReason Reason, string Message, string CorrectiveAction)
{
    public override string ToString() => $"{Message} {CorrectiveAction}";
}

// Launcher option names used in corrective actions. A null name omits its part of the text.
public sealed record SelectionOptionNames(string? PathOption, string? BasePathOption, string? MapSourceOption, string? ModelSourceOption, string? ListSourcesOption)
{
    public static SelectionOptionNames None { get; } = new(null, null, null, null, null);
}

/// <summary>
/// Result of resolving a selection. Resolution is all-or-nothing: when Succeeded is false, every
/// provider property is null or empty and Failures lists every problem.
/// </summary>
public sealed class ContentResolution
{
    internal ContentResolution(IReadOnlyList<ContentResolutionFailure> failures)
    {
        Failures = failures.ToArray();
        ModelProviders = [];
        Catalog = [];
    }

    internal ContentResolution(
        GameInstallation rulesHostInstallation,
        ContentProviderDescriptor rulesHostProvider,
        ContentProviderDiscovery? mapProvider,
        IReadOnlyList<ContentProviderDiscovery> modelProviders,
        IReadOnlyList<ContentProviderDescriptor> catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        Failures = [];
        RulesHostInstallation = rulesHostInstallation;
        RulesHostProvider = rulesHostProvider;
        MapProvider = mapProvider;
        ModelProviders = modelProviders;
        Catalog = catalog.ToArray();
    }

    /// <summary>
    /// A session hosted by one installation with no separate map or model providers. The host and its base chain are the catalog. An installed title requires its installation; a host that supplies its own file system does not.
    /// Each host is known by the provider identity its definition declares.
    /// </summary>
    public static ContentResolution ForInstallation(GameInstallation installation)
    {
        ArgumentNullException.ThrowIfNull(installation);

        var chain = new List<GameInstallation>();
        for (var current = installation; current is not null; current = current.BaseGame)
        {
            chain.Add(current);
        }

        chain.Reverse();
        var catalog = new List<ContentProviderDescriptor>(chain.Count);
        ContentProviderDescriptor? previous = null;
        foreach (var current in chain)
        {
            var descriptor = ContentProviderDescriptor.ForSessionHost(
                current.Game.ProviderSource,
                current.Game,
                previous?.Source.Id,
                requiresInstallation: current.Game.RequiresInstallation);
            catalog.Add(descriptor);
            previous = descriptor;
        }

        return new ContentResolution(installation, previous!, mapProvider: null, modelProviders: [], catalog);
    }

    public bool Succeeded => Failures.Count == 0;

    // Non-null when Succeeded. Same instance as MapProvider.Installation when one provider fills both roles.
    public GameInstallation? RulesHostInstallation { get; }
    public ContentProviderDescriptor? RulesHostProvider { get; }

    // Null when no map provider was selected.
    public ContentProviderDiscovery? MapProvider { get; }

    // In selection order, one entry per distinct model provider.
    public IReadOnlyList<ContentProviderDiscovery> ModelProviders { get; }

    public IReadOnlyList<ContentResolutionFailure> Failures { get; }

    /// <summary>
    /// Every provider the resolver knew about. The rules host's base chain is walked through it.
    /// </summary>
    public IReadOnlyList<ContentProviderDescriptor> Catalog { get; }
}
