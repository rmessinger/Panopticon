using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Providers;
using Panopticon.Data;

namespace Panopticon.Mods.BuiltIn;

/// <summary>
/// Parses an inline map declaration <c>&lt;id&gt;=&lt;directory&gt;</c>. The declaration names an independent map
/// package root, which must contain Data/INI. The result is a path-only map provider for that root.
/// </summary>
public static class MapSourceDeclaration
{
    private const string MapRequiredDirectory = "Data/INI";

    private static readonly Func<string, ContentProviderProbeResult> MapRootProbe = root =>
        Directory.Exists(Path.Combine(root, "Data", "INI"))
            ? ContentProviderProbeResult.Valid
            : ContentProviderProbeResult.Invalid(MapRequiredDirectory);

    public static bool TryParse(
        string declaration,
        IReadOnlyList<ContentProviderDescriptor> catalog,
        SelectionOptionNames names,
        [NotNullWhen(true)] out ContentProviderDescriptor? provider,
        [NotNullWhen(true)] out string? directory,
        [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(names);

        provider = null;
        directory = null;
        error = null;

        var mapOption = names.MapSourceOption ?? "the map source option";
        var separator = declaration.IndexOf('=');
        if (separator < 0)
        {
            error = $"{mapOption} '{declaration}' needs the form <id>=<directory>.";
            return false;
        }

        var id = declaration[..separator].Trim();
        var path = declaration[(separator + 1)..].Trim();

        if (id.Length == 0)
        {
            error = $"{mapOption} '{declaration}' has no provider id before '='. Pass {mapOption} <id>=<directory> with a non-empty id.";
            return false;
        }

        if (path.Length == 0)
        {
            error = $"{mapOption} {id}= has no directory after '='. Pass {mapOption} {id}=<directory> with the map package root.";
            return false;
        }

        if (catalog.Any(existing => string.Equals(existing.Source.Id, id, StringComparison.OrdinalIgnoreCase)))
        {
            var see = IsPresent(names.ListSourcesOption) ? $" (see {names.ListSourcesOption})" : string.Empty;
            error = $"'{id}' is already a content provider id. Pass {mapOption} {id} without '=' to use that provider, or declare the map with another id{see}.";
            return false;
        }

        if (!Directory.Exists(path))
        {
            error = $"{mapOption} {id}: the directory '{path}' does not exist. Pass {mapOption} {id}=<directory> with an existing map package root.";
            return false;
        }

        var descriptor = ContentProviderDescriptor.ForPathSource(
            new ContentSource(id, caseSensitiveNames: false),
            $"Map source '{id}'",
            ContentProviderCapabilities.Maps,
            MapRootProbe);

        var probe = descriptor.Probe(path);
        if (!probe.IsValid)
        {
            error = $"{mapOption} {id}: '{path}' is not a map package root; missing {string.Join(", ", probe.Missing)}. Pass {mapOption} {id}=<directory> with a directory that contains {MapRequiredDirectory}.";
            return false;
        }

        provider = descriptor;
        directory = path;
        return true;
    }

    private static bool IsPresent(string? value)
    {
        return !string.IsNullOrWhiteSpace(value);
    }
}
