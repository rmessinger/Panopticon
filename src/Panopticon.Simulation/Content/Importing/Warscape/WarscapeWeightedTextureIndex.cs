#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Texture base of each weighted LOD file, from <c>warscape_animated_lod</c> (file to key) and
/// <c>warscape_animated</c> (key to <c>texture_filename_base</c>). Read once per <see cref="FileSystem"/>. Both tables
/// have the same schema in EMPIRE and NAPOLEON, so the EMPIRE schemas serve both titles.
/// </summary>
internal sealed class WarscapeWeightedTextureIndex
{
    internal const string TextureDirectory = "unitmodels/textures/";

    private static readonly Regex LodSuffix = new(@"_lod\d+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly ConditionalWeakTable<FileSystem, WarscapeWeightedTextureIndex> Cache = new();

    private readonly Dictionary<string, List<string>> _keysByLod = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<string>> _basesByKey = new(StringComparer.OrdinalIgnoreCase);

    private WarscapeWeightedTextureIndex()
    {
    }

    public static WarscapeWeightedTextureIndex For(FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        return Cache.GetValue(fileSystem, Load);
    }

    /// <summary>
    /// Texture base for a LOD file. One named base is used as is. Several: the convention base when one of them matches
    /// it (ignoring case), else the first in ordinal order. The LOD not in the table, or no key naming a base: the
    /// convention base.
    /// </summary>
    public string BaseFor(string lodPath)
    {
        ArgumentNullException.ThrowIfNull(lodPath);

        string convention = ConventionBase(lodPath);
        if (!_keysByLod.TryGetValue(Normalize(lodPath), out List<string>? keys))
        {
            return convention;
        }

        var bases = keys
            .Where(_basesByKey.ContainsKey)
            .SelectMany(key => _basesByKey[key])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToList();
        if (bases.Count == 0)
        {
            return convention;
        }

        if (bases.Count == 1)
        {
            return bases[0];
        }

        string? matching = bases.FirstOrDefault(value => string.Equals(value, convention, StringComparison.OrdinalIgnoreCase));
        return matching ?? bases[0];
    }

    /// <summary>The naming convention base: <c>unitmodels/textures/</c> plus the file stem without its <c>_lodN</c> suffix.</summary>
    public static string ConventionBase(string lodPath)
    {
        string fileName = Normalize(lodPath);
        int slash = fileName.LastIndexOf('/');
        if (slash >= 0)
        {
            fileName = fileName[(slash + 1)..];
        }

        int dot = fileName.LastIndexOf('.');
        string stem = dot > 0 ? fileName[..dot] : fileName;
        return TextureDirectory + LodSuffix.Replace(stem, string.Empty);
    }

    private static string Normalize(string path)
    {
        return path.Replace('\\', '/').Trim();
    }

    private static WarscapeWeightedTextureIndex Load(FileSystem fileSystem)
    {
        var index = new WarscapeWeightedTextureIndex();
        DbTable? lods = ReadOptional(fileSystem, EmpireDbSchema.WarscapeAnimatedLod);
        DbTable? animated = ReadOptional(fileSystem, EmpireDbSchema.WarscapeAnimated);
        if (lods is not null)
        {
            foreach (DbRow row in lods.Rows)
            {
                AddTo(index._keysByLod, Normalize(row.Get<string>("filename")), row.Get<string>("animated"));
            }
        }

        if (animated is not null)
        {
            foreach (DbRow row in animated.Rows)
            {
                AddTo(index._basesByKey, row.Get<string>("key"), Normalize(row.Get<string>("texture_filename_base")));
            }
        }

        return index;
    }

    private static void AddTo(Dictionary<string, List<string>> map, string key, string value)
    {
        if (!map.TryGetValue(key, out List<string>? values))
        {
            values = new List<string>();
            map[key] = values;
        }

        if (!values.Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            values.Add(value);
        }
    }

    /// <summary>Null when the table is absent. Throws when the directory holds more than one table file.</summary>
    private static DbTable? ReadOptional(FileSystem fileSystem, DbSchema schema)
    {
        string directory = @"db\" + schema.TableName;
        var entries = fileSystem.GetFilesInDirectory(directory).ToList();
        if (entries.Count == 0)
        {
            return null;
        }

        if (entries.Count > 1)
        {
            throw new InvalidDataException($"Expected one table file in '{directory}', found {entries.Count}.");
        }

        using var stream = entries[0].Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        buffer.Position = 0;
        return DbTable.Read(buffer, entries[0].FilePath, schema);
    }
}
