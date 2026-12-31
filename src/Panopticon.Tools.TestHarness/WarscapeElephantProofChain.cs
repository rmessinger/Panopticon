using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.Content.Importing.Warscape;
using Panopticon.IO;

namespace Panopticon.Tools.TestHarness;

/// <summary>One <c>warscape_animated_lod</c> row of a chain's animated keys, in table order.</summary>
internal sealed record ElephantLodRow(string Key, string File, float Range);

/// <summary>
/// The unit a proof draws its mount from: the unit row, its mount model and animation table, the animated keys (model and
/// variants), and the LOD rows of those keys in table order.
/// </summary>
internal sealed record ElephantChain(string UnitKey, string MountModel, string MountTable, string Skeleton, IReadOnlyList<ElephantLodRow> LodRows)
{
    /// <summary>Distinct LOD filenames of the chain, sorted ordinal.</summary>
    public IReadOnlyList<string> LodFiles => LodRows.Select(row => row.File).Distinct(StringComparer.Ordinal).OrderBy(file => file, StringComparer.Ordinal).ToList();

    /// <summary>The first LOD by filename.</summary>
    public string LodPath => LodFiles[0];
}

/// <summary>Finds the first EMPIRE unit whose mount table has the given skeleton and an animated LOD.</summary>
internal static class WarscapeElephantProofChain
{
    /// <summary>Returns null when no unit qualifies.</summary>
    public static ElephantChain? Find(FileSystem packs, string skeleton)
    {
        var tables = WarscapeTables.Load(packs, WarscapeSchemas.For(WarscapeTitle.Empire));
        var binder = new WarscapeAnimationBinder(packs);
        var variants = ReadMountVariants(packs);
        var lodRows = tables.WarscapeAnimatedLod.Rows
            .Select(row => (Key: row.Get<string>("animated"), File: row.Get<string>("filename"), Range: row.Get<float>("range")))
            .ToList();
        foreach (var unit in tables.UnitStatsLand.Rows)
        {
            string? model = unit.Get<string?>("mount_model");
            string? table = unit.Get<string?>("mount_animations_table");
            if (string.IsNullOrEmpty(model) || string.IsNullOrEmpty(table))
            {
                continue;
            }

            var animationTable = binder.FindTable(table);
            if (animationTable is null || !string.Equals(animationTable.SkeletonType, skeleton, StringComparison.Ordinal))
            {
                continue;
            }

            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { model };
            if (variants.TryGetValue(model, out List<string>? names))
            {
                keys.UnionWith(names);
            }

            List<ElephantLodRow> rows = lodRows
                .Where(row => keys.Contains(row.Key))
                .Select(row => new ElephantLodRow(row.Key, row.File, row.Range))
                .ToList();
            if (rows.Count > 0)
            {
                return new ElephantChain(unit.Get<string>("key"), model, table, skeleton, rows);
            }
        }

        return null;
    }

    /// <summary>Mount model to variant names, from <c>mount_variants_tables</c> (string, string, f32 rows).</summary>
    private static Dictionary<string, List<string>> ReadMountVariants(FileSystem packs)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var entries = packs.GetFilesInDirectory(@"db\mount_variants_tables").ToList();
        if (entries.Count == 0)
        {
            return result;
        }

        if (entries.Count != 1)
        {
            throw new InvalidDataException($"Expected one mount_variants table file, found {entries.Count}.");
        }

        byte[] data;
        using (Stream stream = entries[0].Open())
        using (var buffer = new MemoryStream())
        {
            stream.CopyTo(buffer);
            data = buffer.ToArray();
        }

        int offset = data.Length >= 4 && data[0] == 0xFC && data[1] == 0xFD && data[2] == 0xFE && data[3] == 0xFF ? 9 : 1;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
        offset += 4;
        for (uint index = 0; index < count; index++)
        {
            string mountModel = ReadString(data, ref offset);
            string file = ReadString(data, ref offset);
            offset += 4;
            if (!result.TryGetValue(mountModel, out List<string>? files))
            {
                files = new List<string>();
                result[mountModel] = files;
            }

            files.Add(file.Replace('\\', '/').Trim().ToLowerInvariant());
        }

        if (offset != data.Length)
        {
            throw new InvalidDataException($"mount_variants table has {data.Length - offset} unread bytes.");
        }

        return result;
    }

    private static string ReadString(byte[] data, ref int offset)
    {
        int length = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));
        offset += 2;
        string text = Encoding.Unicode.GetString(data, offset, length * 2);
        offset += length * 2;
        return text;
    }
}
