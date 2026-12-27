using System;
using System.Collections.Generic;
using System.Linq;

namespace Panopticon.Tests.Guards;

/// <summary>Compares observed hits with the allowlist. Reports new uses, count changes in either direction, and stale entries.</summary>
public static class GeneralsDependencyComparison
{
    public static IReadOnlyList<string> Compare(IReadOnlyList<GeneralsDependencyHit> hits, IReadOnlyList<GeneralsAllowlistEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(hits);
        ArgumentNullException.ThrowIfNull(entries);

        var failures = new List<string>();
        var allowed = new Dictionary<(string, GeneralsDependencyRule), GeneralsAllowlistEntry>();
        foreach (var entry in entries)
        {
            var key = (entry.RelativePath, entry.Rule);
            if (allowed.ContainsKey(key))
            {
                failures.Add($"Duplicate allowlist entry: {entry.RelativePath} [{GeneralsRuleCatalog.Code(entry.Rule)}].");
            }
            else
            {
                allowed.Add(key, entry);
            }
        }

        var observed = hits
            .GroupBy(hit => (hit.RelativePath, hit.Rule))
            .ToDictionary(group => group.Key, group => group.OrderBy(hit => hit.Line).ToList());

        foreach (var (key, groupHits) in observed)
        {
            var label = $"{key.Item1} [{GeneralsRuleCatalog.Code(key.Item2)}]";
            if (!allowed.TryGetValue(key, out var entry))
            {
                failures.AddRange(groupHits.Select(hit => $"New use: {Describe(hit)}"));
            }
            else if (entry.Count != groupHits.Count)
            {
                failures.Add($"Count changed for {label}: allowlist expects {entry.Count}, found {groupHits.Count}.");
                failures.AddRange(groupHits.Select(hit => $"    {Describe(hit)}"));
            }
        }

        foreach (var (key, entry) in allowed)
        {
            if (!observed.ContainsKey(key))
            {
                failures.Add($"Stale allowlist entry: {key.Item1} [{GeneralsRuleCatalog.Code(key.Item2)}] expects {entry.Count}, found 0. Remove it or restore the source.");
            }
        }

        return failures;
    }

    private static string Describe(GeneralsDependencyHit hit)
    {
        return $"{hit.RelativePath}:{hit.Line} [{GeneralsRuleCatalog.Code(hit.Rule)}] {hit.Text}";
    }
}
