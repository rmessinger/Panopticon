#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using static Panopticon.FileFormats.Pack.ThreeKingdomsAnimationJson;

namespace Panopticon.FileFormats.Pack;

/// <summary>Reads THREE KINGDOMS animation fragment JSON (UTF-8, BOM-free): slots with config and weighted variants.</summary>
public sealed class ThreeKingdomsAnimationFragment
{
    private const string PropertiesContext = "root.Properties";

    private ThreeKingdomsAnimationFragment(bool combined, string fragmentName, string skeletonName, IReadOnlyList<Slot> slots)
    {
        Combined = combined;
        FragmentName = fragmentName;
        SkeletonName = skeletonName;
        Slots = slots;
    }

    /// <summary>Combined flag.</summary>
    public bool Combined { get; }

    /// <summary>Fragment name.</summary>
    public string FragmentName { get; }

    /// <summary>Skeleton name.</summary>
    public string SkeletonName { get; }

    /// <summary>Slots in document order. A slot without variants is kept with an empty variant list.</summary>
    public IReadOnlyList<Slot> Slots { get; }

    /// <summary>Reads a fragment from a stream. Malformed content throws <see cref="InvalidDataException"/> naming the path and JSON location.</summary>
    public static ThreeKingdomsAnimationFragment Read(Stream stream, string path)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(path);
        using JsonDocument document = Parse(stream, path);
        JsonElement root = RequireObject(document.RootElement, path, "root");
        RequireVersion(root, 1, path);

        JsonElement properties = ReadObject(root, "Properties", path, "root");
        bool combined = ReadBool(properties, "Combined", path, PropertiesContext);
        string fragmentName = ReadNonEmptyString(properties, "FragmentName", path, PropertiesContext);
        string skeletonName = ReadNonEmptyString(properties, "SkeletonName", path, PropertiesContext);

        JsonElement slotData = ReadObject(root, "SlotData", path, "root");
        var slots = new List<Slot>();
        foreach (JsonProperty slotProperty in slotData.EnumerateObject())
        {
            if (slotProperty.Name.Trim().Length == 0)
            {
                throw Invalid(path, "root.SlotData", "has an empty slot name");
            }

            string slotContext = $"root.SlotData['{slotProperty.Name}']";
            JsonElement slot = RequireObject(slotProperty.Value, path, slotContext);
            SlotConfig config = ReadConfig(slot, path, slotContext);
            IReadOnlyList<Variant> variants = ReadVariants(slot, path, slotContext);
            slots.Add(new Slot(slotProperty.Name, config, variants));
        }

        return new ThreeKingdomsAnimationFragment(combined, fragmentName, skeletonName, slots);
    }

    private static SlotConfig ReadConfig(JsonElement slot, string path, string slotContext)
    {
        JsonElement config = ReadObject(slot, "Config", path, slotContext);
        string context = Child(slotContext, "Config");
        return new SlotConfig(
            ReadNonNegativeFinite(config, "BlendInTime", path, context),
            ReadString(config, "Comment", path, context),
            ReadBool(config, "Disable", path, context),
            ReadInt32(config, "EquipmentDisplay", path, context),
            ReadBool(config, "Ignore", path, context),
            ReadNonNegativeFinite(config, "SelectionWeight", path, context),
            ReadBool(config, "SingleFrameVariant", path, context));
    }

    private static IReadOnlyList<Variant> ReadVariants(JsonElement slot, string path, string slotContext)
    {
        JsonElement entries = ReadObject(slot, "Entries", path, slotContext);
        string entriesContext = Child(slotContext, "Entries");
        var variants = new List<Variant>();
        foreach (JsonProperty entry in entries.EnumerateObject())
        {
            string entryContext = $"{entriesContext}['{entry.Name}']";
            int key = ParseVariantKey(entry.Name, path, entryContext);
            JsonElement variant = RequireObject(entry.Value, path, entryContext);
            string animation = ReadNonEmptyString(variant, "animation", path, entryContext).Replace('\\', '/');
            JsonElement metadataJson = ReadArray(variant, "metadata", path, entryContext);
            string metadataContext = Child(entryContext, "metadata");
            IReadOnlyList<string> metadata = RequireStringArray(metadataJson, path, metadataContext);
            if (metadata.Count != 2)
            {
                throw Invalid(path, metadataContext, $"must contain exactly two strings, found {metadata.Count}");
            }

            variants.Add(new Variant(key, animation, metadata));
        }

        variants.Sort(static (left, right) => left.Key.CompareTo(right.Key));
        return variants;
    }

    private static int ParseVariantKey(string name, string path, string entryContext)
    {
        ReadOnlySpan<char> digits = name.Length > 0 && name[0] == '#' ? name.AsSpan(1) : ReadOnlySpan<char>.Empty;
        bool canonical = digits.Length > 0 && (digits.Length == 1 || digits[0] != '0');
        foreach (char digit in digits)
        {
            if (digit < '0' || digit > '9')
            {
                canonical = false;
            }
        }

        if (!canonical || !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int key))
        {
            throw Invalid(path, entryContext, "has an invalid variant key; expected '#' followed by a decimal number without leading zeros");
        }

        return key;
    }

    /// <summary>One slot: its config and variants in ascending key order.</summary>
    public sealed record Slot(string Name, SlotConfig Config, IReadOnlyList<Variant> Variants);

    /// <summary>Per-slot config fields.</summary>
    public sealed record SlotConfig(
        double BlendInTime,
        string Comment,
        bool Disable,
        int EquipmentDisplay,
        bool Ignore,
        double SelectionWeight,
        bool SingleFrameVariant);

    /// <summary>One variant, keyed by its <c>#N</c> number. Animation paths use forward slashes and keep their case.</summary>
    public sealed record Variant(int Key, string Animation, IReadOnlyList<string> Metadata);
}
