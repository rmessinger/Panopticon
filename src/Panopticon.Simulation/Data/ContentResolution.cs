#nullable enable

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
    }

    internal ContentResolution(
        GameInstallation rulesHostInstallation,
        ContentProviderDescriptor rulesHostProvider,
        ContentProviderDiscovery? mapProvider,
        IReadOnlyList<ContentProviderDiscovery> modelProviders)
    {
        Failures = [];
        RulesHostInstallation = rulesHostInstallation;
        RulesHostProvider = rulesHostProvider;
        MapProvider = mapProvider;
        ModelProviders = modelProviders;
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
}
