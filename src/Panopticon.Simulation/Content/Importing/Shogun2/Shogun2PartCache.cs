#nullable enable

using System;
using System.Collections.Generic;
using System.IO;

namespace Panopticon.Content.Importing.Shogun2;

/// <summary>
/// Imports each VMPF part once per batch of compositions. Entries are keyed by mesh path, texture stem, and faction
/// colours (the faction key and its triples, or none), compared case-insensitively, so one part imported for two
/// factions bakes separately for each. A cache serves one <see cref="AssetImportContext"/>: the first import of a
/// key fixes the result for every later hit. Baked base colours are held in <see cref="TintBakes"/>.
/// </summary>
internal sealed class Shogun2PartCache
{
    private readonly Dictionary<string, ImportedModel> _parts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Requests answered from the cache.</summary>
    public int Hits { get; private set; }

    /// <summary>Parts imported from the packs, one per distinct key.</summary>
    public int Imports { get; private set; }

    /// <summary>Distinct keys held.</summary>
    public int Count => _parts.Count;

    /// <summary>Tinted base colours baked for the parts of this cache, shared across keys with the same texture.</summary>
    public Shogun2TintBakeCache TintBakes { get; } = new();

    public ImportedModel GetOrImport(
        string meshPath,
        string textureStem,
        AssetImportContext context,
        Shogun2FactionColours? factionColours = null)
    {
        ArgumentNullException.ThrowIfNull(meshPath);
        ArgumentNullException.ThrowIfNull(textureStem);
        ArgumentNullException.ThrowIfNull(context);

        var key = meshPath + "|" + textureStem + "|" + (factionColours?.Key ?? "no-faction");
        if (_parts.TryGetValue(key, out var cached))
        {
            Hits++;
            return cached;
        }

        var model = new Rmv2ModelImporter().ImportPart(meshPath, textureStem, context, factionColours, TintBakes)
            ?? throw new FileNotFoundException($"VMPF part '{meshPath}' is not in the packs.", meshPath);
        _parts[key] = model;
        Imports++;
        return model;
    }
}
