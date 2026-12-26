#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using static Panopticon.FileFormats.Pack.ThreeKingdomsAnimationJson;

namespace Panopticon.FileFormats.Pack;

/// <summary>Reads THREE KINGDOMS animation table JSON (UTF-8, BOM-free, <c>animations/database/battle/tables/*.txt</c>).</summary>
public sealed class ThreeKingdomsAnimationTable
{
    private const string PropertiesContext = "root.Properties";

    private ThreeKingdomsAnimationTable(
        string tableName,
        string skeletonName,
        string mountTableName,
        string unMountTableName,
        string slotTemplateName,
        bool isComplete,
        bool isNewCavalryTech,
        bool isSimpleFlight,
        IReadOnlyList<string> tags,
        IReadOnlyList<Entry> entries)
    {
        TableName = tableName;
        SkeletonName = skeletonName;
        MountTableName = mountTableName;
        UnMountTableName = unMountTableName;
        SlotTemplateName = slotTemplateName;
        IsComplete = isComplete;
        IsNewCavalryTech = isNewCavalryTech;
        IsSimpleFlight = isSimpleFlight;
        Tags = tags;
        Entries = entries;
    }

    /// <summary>Table name.</summary>
    public string TableName { get; }

    /// <summary>Skeleton name.</summary>
    public string SkeletonName { get; }

    /// <summary>Mounted table name. Empty when the table defines none.</summary>
    public string MountTableName { get; }

    /// <summary>Unmounted table name. Empty when the table defines none.</summary>
    public string UnMountTableName { get; }

    /// <summary>Slot template name. Empty when the table defines none.</summary>
    public string SlotTemplateName { get; }

    /// <summary>Completion flag.</summary>
    public bool IsComplete { get; }

    /// <summary>New cavalry technology flag.</summary>
    public bool IsNewCavalryTech { get; }

    /// <summary>Simple flight flag.</summary>
    public bool IsSimpleFlight { get; }

    /// <summary>Tags in document order.</summary>
    public IReadOnlyList<string> Tags { get; }

    /// <summary>Entries in document order. Fragment and Table references are not resolved here.</summary>
    public IReadOnlyList<Entry> Entries { get; }

    /// <summary>Reads a table from a stream. Malformed content throws <see cref="InvalidDataException"/> naming the path and JSON location.</summary>
    public static ThreeKingdomsAnimationTable Read(Stream stream, string path)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(path);
        using JsonDocument document = Parse(stream, path);
        JsonElement root = RequireObject(document.RootElement, path, "root");
        RequireVersion(root, 2, path);

        JsonElement properties = ReadObject(root, "Properties", path, "root");
        string tableName = ReadNonEmptyString(properties, "TableName", path, PropertiesContext);
        string skeletonName = ReadNonEmptyString(properties, "SkeletonName", path, PropertiesContext);
        string mountTableName = ReadString(properties, "MountTableName", path, PropertiesContext);
        string unMountTableName = ReadString(properties, "UnMountTableName", path, PropertiesContext);
        string slotTemplateName = ReadString(properties, "SlotTemplateName", path, PropertiesContext);
        bool isComplete = ReadBool(properties, "IsComplete", path, PropertiesContext);
        bool isNewCavalryTech = ReadBool(properties, "IsNewCavalryTech", path, PropertiesContext);
        bool isSimpleFlight = ReadBool(properties, "IsSimpleFlight", path, PropertiesContext);
        IReadOnlyList<string> tags = RequireStringArray(
            ReadArray(properties, "Tags", path, PropertiesContext),
            path,
            Child(PropertiesContext, "Tags"));

        JsonElement entriesJson = ReadArray(root, "Entries", path, "root");
        var entries = new List<Entry>();
        int index = 0;
        foreach (JsonElement item in entriesJson.EnumerateArray())
        {
            string entryContext = $"root.Entries[{index}]";
            JsonElement entry = RequireObject(item, path, entryContext);
            bool export = ReadBool(entry, "Export", path, entryContext);
            string typeText = ReadString(entry, "Type", path, entryContext);
            EntryType type = typeText switch
            {
                "Fragment" => EntryType.Fragment,
                "Table" => EntryType.Table,
                _ => throw Invalid(path, Child(entryContext, "Type"), $"must be 'Fragment' or 'Table', found '{typeText}'"),
            };
            string value = ReadNonEmptyString(entry, "Value", path, entryContext);
            entries.Add(new Entry(export, type, value));
            index++;
        }

        return new ThreeKingdomsAnimationTable(
            tableName,
            skeletonName,
            mountTableName,
            unMountTableName,
            slotTemplateName,
            isComplete,
            isNewCavalryTech,
            isSimpleFlight,
            tags,
            entries);
    }

    /// <summary>Entry reference kind.</summary>
    public enum EntryType
    {
        /// <summary>Reference to an animation fragment.</summary>
        Fragment,

        /// <summary>Reference to another animation table.</summary>
        Table,
    }

    /// <summary>One ordered table entry.</summary>
    public sealed record Entry(bool Export, EntryType Type, string Value);
}
