#nullable enable

using System.Collections.Generic;
using System.Linq;

namespace Panopticon.Data;

public enum ContentProviderAvailability
{
    Available,
    NotConfigured,
    InvalidPath,
    MissingBaseDependency,
    Ambiguous,
    Error,
}

/// <summary>
/// Outcome of discovering one content provider. Only the members that apply to the availability are set.
/// </summary>
public sealed class ContentProviderDiscovery
{
    internal const string ExplicitPathOrigin = "explicit path";
    internal const string AutoDiscoveredOrigin = "auto-discovered";
    internal const string MissingDirectory = "directory does not exist";

    internal ContentProviderDiscovery(
        ContentProviderDescriptor provider,
        ContentProviderAvailability availability,
        GameInstallation? installation = null,
        string? path = null,
        IEnumerable<string>? missingItems = null,
        IEnumerable<string>? candidatePaths = null,
        string? origin = null,
        ContentProviderDiscovery? baseProvider = null,
        string? error = null)
    {
        Provider = provider;
        Availability = availability;
        Installation = installation;
        Path = path;
        MissingItems = missingItems?.ToArray() ?? [];
        CandidatePaths = candidatePaths?.ToArray() ?? [];
        Origin = origin;
        BaseProvider = baseProvider;
        Error = error;
    }

    public ContentProviderDescriptor Provider { get; }
    public ContentProviderAvailability Availability { get; }

    // Set when the provider is available and has a game definition. A path-only provider carries only Path.
    public GameInstallation? Installation { get; }

    // The path examined. Null for engine-owned content and for auto-discovered candidates.
    public string? Path { get; }

    // InvalidPath: what the probe found missing.
    public IReadOnlyList<string> MissingItems { get; }

    // Ambiguous: the valid candidates. InvalidPath: the rejected candidates.
    public IReadOnlyList<string> CandidatePaths { get; }

    // "explicit path", the environment variable name, or "auto-discovered".
    public string? Origin { get; }

    // MissingBaseDependency: the evaluated base dependency.
    public ContentProviderDiscovery? BaseProvider { get; }

    // Error only.
    public string? Error { get; }

    public string Describe()
    {
        return Availability switch
        {
            ContentProviderAvailability.Available => Path is null ? "available: engine-owned content" : $"available: {Path}",
            ContentProviderAvailability.NotConfigured => $"not configured: {ConfigurationHint()}",
            ContentProviderAvailability.InvalidPath => DescribeInvalidPath(),
            ContentProviderAvailability.MissingBaseDependency => $"missing base game: {BaseDisplayName()} is {BaseProvider?.StatusPhrase() ?? "not configured"}",
            ContentProviderAvailability.Ambiguous => $"ambiguous: {string.Join("; ", CandidatePaths)}",
            _ => $"error: {Error}",
        };
    }

    internal string StatusPhrase()
    {
        return Availability switch
        {
            ContentProviderAvailability.Available => "available",
            ContentProviderAvailability.NotConfigured => "not configured",
            ContentProviderAvailability.InvalidPath => "at an invalid path",
            ContentProviderAvailability.MissingBaseDependency => "missing its own base game",
            ContentProviderAvailability.Ambiguous => "ambiguous",
            _ => "in error",
        };
    }

    private string ConfigurationHint()
    {
        return Provider.EnvironmentVariable is { } variable
            ? $"set {variable}=<installation path>"
            : "pass an installation path";
    }

    private string BaseDisplayName()
    {
        return BaseProvider?.Provider.DisplayName ?? "base game";
    }

    private string DescribeInvalidPath()
    {
        if (Path is null)
        {
            return $"invalid path: {string.Join("; ", MissingItems)}";
        }

        if (MissingItems.Count == 1 && MissingItems[0] == MissingDirectory)
        {
            return $"invalid path: {Path} does not exist";
        }

        return MissingItems.Count == 0
            ? $"invalid path: {Path} is not valid"
            : $"invalid path: {Path} is missing {string.Join(", ", MissingItems)}";
    }
}
