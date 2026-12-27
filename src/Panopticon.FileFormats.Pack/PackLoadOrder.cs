using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// Orders packs that are already sorted by base type and then file name. Within one base type, a PFH0 pack
/// moves after the PFH0 packs it names. Dependencies never cross base types, and only PFH0 packs
/// contribute dependency edges, so the order of every other pack is unchanged.
/// </summary>
public static class PackLoadOrder
{
    public static (IReadOnlyList<PackFile> Packs, IReadOnlyList<PackDiagnostic> Diagnostics) Order(IReadOnlyList<PackFile> sortedPacks)
    {
        ArgumentNullException.ThrowIfNull(sortedPacks);

        var diagnostics = new List<PackDiagnostic>();
        AddMissingDependencyDiagnostics(sortedPacks, diagnostics);

        var ordered = new List<PackFile>(sortedPacks.Count);
        var groupStart = 0;
        while (groupStart < sortedPacks.Count)
        {
            var groupEnd = groupStart + 1;
            while (groupEnd < sortedPacks.Count && sortedPacks[groupEnd].BaseType == sortedPacks[groupStart].BaseType)
            {
                groupEnd++;
            }

            var group = sortedPacks.Skip(groupStart).Take(groupEnd - groupStart).ToList();
            OrderGroup(group, ordered, diagnostics);
            groupStart = groupEnd;
        }

        return (ordered, diagnostics);
    }

    private static void AddMissingDependencyDiagnostics(IReadOnlyList<PackFile> packs, List<PackDiagnostic> diagnostics)
    {
        var fileNames = new HashSet<string>(packs.Select(FileNameOf), StringComparer.OrdinalIgnoreCase);
        foreach (var pack in packs)
        {
            if (pack.Variant != PackVariant.Pfh0)
            {
                continue;
            }

            foreach (var reference in pack.References.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (fileNames.Contains(reference))
                {
                    continue;
                }

                var packName = FileNameOf(pack);
                diagnostics.Add(new PackDiagnostic(
                    PackDiagnosticKind.MissingDependency,
                    packName,
                    new[] { reference },
                    $"Pack '{packName}' depends on '{reference}', which is not in the data directory."));
            }
        }
    }

    private static void OrderGroup(List<PackFile> group, List<PackFile> ordered, List<PackDiagnostic> diagnostics)
    {
        var count = group.Count;
        var indexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < count; i++)
        {
            indexByName.TryAdd(FileNameOf(group[i]), i);
        }

        var dependencies = new List<int>[count];
        for (var i = 0; i < count; i++)
        {
            dependencies[i] = new List<int>();
            if (group[i].Variant != PackVariant.Pfh0)
            {
                continue;
            }

            foreach (var reference in group[i].References)
            {
                if (indexByName.TryGetValue(reference, out var target)
                    && group[target].Variant == PackVariant.Pfh0
                    && !dependencies[i].Contains(target))
                {
                    dependencies[i].Add(target);
                }
            }
        }

        // reach[i][j]: j is reachable from i through dependency edges (including i itself).
        // An edge i -> j lies on a cycle exactly when i is reachable from j.
        var reach = new bool[count][];
        for (var i = 0; i < count; i++)
        {
            reach[i] = Reachable(i, dependencies);
        }

        var pendingDependencies = new int[count];
        var dependents = new List<int>[count];
        for (var i = 0; i < count; i++)
        {
            dependents[i] = new List<int>();
        }

        for (var i = 0; i < count; i++)
        {
            foreach (var target in dependencies[i])
            {
                if (reach[target][i])
                {
                    continue;
                }

                pendingDependencies[i]++;
                dependents[target].Add(i);
            }
        }

        // Kahn's algorithm, always taking the earliest name that is ready: packs that need no move keep their place.
        var ready = new SortedSet<int>();
        for (var i = 0; i < count; i++)
        {
            if (pendingDependencies[i] == 0)
            {
                ready.Add(i);
            }
        }

        while (ready.Count > 0)
        {
            var next = ready.Min;
            ready.Remove(next);
            ordered.Add(group[next]);
            foreach (var dependent in dependents[next])
            {
                pendingDependencies[dependent]--;
                if (pendingDependencies[dependent] == 0)
                {
                    ready.Add(dependent);
                }
            }
        }

        AddCycleDiagnostics(group, dependencies, reach, diagnostics);
    }

    private static void AddCycleDiagnostics(
        List<PackFile> group,
        List<int>[] dependencies,
        bool[][] reach,
        List<PackDiagnostic> diagnostics)
    {
        var reported = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < group.Count; i++)
        {
            if (!dependencies[i].Any(target => reach[target][i]))
            {
                continue;
            }

            var members = Enumerable.Range(0, group.Count)
                .Where(k => reach[i][k] && reach[k][i])
                .Select(k => FileNameOf(group[k]))
                .ToList();

            if (!reported.Add(string.Join('\n', members)))
            {
                continue;
            }

            var message = members.Count == 1
                ? $"Pack '{members[0]}' names itself as a dependency."
                : $"Packs {string.Join(", ", members.Select(name => $"'{name}'"))} form a dependency cycle; their mutual edges are ignored.";
            diagnostics.Add(new PackDiagnostic(PackDiagnosticKind.DependencyCycle, members[0], members, message));
        }
    }

    private static bool[] Reachable(int start, IReadOnlyList<int>[] dependencies)
    {
        var visited = new bool[dependencies.Length];
        var pending = new Stack<int>();
        visited[start] = true;
        pending.Push(start);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var next in dependencies[current])
            {
                if (!visited[next])
                {
                    visited[next] = true;
                    pending.Push(next);
                }
            }
        }

        return visited;
    }

    private static string FileNameOf(PackFile pack)
    {
        return Path.GetFileName(pack.Path);
    }
}
