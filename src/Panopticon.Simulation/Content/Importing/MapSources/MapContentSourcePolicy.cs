#nullable enable

using System;
using System.Collections.Generic;
using Panopticon.Content.Importing.Units;

namespace Panopticon.Content.Importing.MapSources;

/// <summary>
/// Resolves the content source named by a map asset scope. Pure: no file system access and no
/// availability check. Whether the resolved source is installed is the later resolver's concern.
/// </summary>
/// <remarks>
/// Rules, applied in order:
/// <list type="number">
/// <item>
/// Legacy rule: an empty scope or an observed kind label (<c>legacy</c>, <c>terrain</c>, <c>units</c>,
/// <c>custom</c>) resolves to the caller's legacy SAGE source. These labels are reserved and never
/// match a declared source id.
/// </item>
/// <item>
/// Known-source rule: <c>generals</c>, <c>generals_zh</c>, <c>ee2</c>, and <c>panopticon</c> resolve
/// to their canonical source instance, whatever legacy source the caller supplies.
/// </item>
/// <item>
/// Declared-source rule: a scope matching a declared source id resolves to that declared instance.
/// </item>
/// <item>
/// Any other nonempty scope is a source id. It resolves to a new <see cref="ContentSource"/> with
/// that exact id and case-insensitive names. It never falls back to the legacy source; a later
/// resolver reports it unavailable when no source of that id is installed.
/// </item>
/// </list>
/// Source ids match case-insensitively for every rule.
/// </remarks>
internal static class MapContentSourcePolicy
{
    private static readonly ContentSource GeneralsZeroHour = new("generals_zh", caseSensitiveNames: false);

    private static readonly ContentSource[] KnownSources =
    [
        ContentSource.Generals,
        GeneralsZeroHour,
        ContentSource.Ee2,
        ContentSource.Panopticon,
    ];

    private static readonly string[] LegacyLabels = ["legacy", "terrain", "units", "custom"];

    /// <summary>Resolves a map asset scope to its content source. Rules are listed on the type.</summary>
    /// <param name="scope">The <c>AssetReference.Scope</c> of a placed type.</param>
    /// <param name="legacySource">The SAGE title that the legacy rule resolves to.</param>
    /// <param name="declaredSources">Additional source ids declared by the host, map, or providers.</param>
    internal static ContentSource ResolveSource(string? scope, ContentSource legacySource, IEnumerable<ContentSource>? declaredSources = null)
    {
        ArgumentNullException.ThrowIfNull(legacySource);

        if (string.IsNullOrEmpty(scope) || IsLegacyLabel(scope))
        {
            return legacySource;
        }

        foreach (var known in KnownSources)
        {
            if (MatchesId(known, scope))
            {
                return known;
            }
        }

        if (declaredSources is not null)
        {
            foreach (var declared in declaredSources)
            {
                if (MatchesId(declared, scope))
                {
                    return declared;
                }
            }
        }

        return new ContentSource(scope, caseSensitiveNames: false);
    }

    private static bool IsLegacyLabel(string scope)
    {
        foreach (var label in LegacyLabels)
        {
            if (string.Equals(label, scope, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MatchesId(ContentSource source, string scope) =>
        string.Equals(source.Id, scope, StringComparison.OrdinalIgnoreCase);
}
