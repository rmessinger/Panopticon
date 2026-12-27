#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Simulation.Tests.Content.Importing.ThreeKingdoms;

public sealed class ThreeKingdomsAnimationJsonTests
{
    private const string TablePath = "cavalry_2h250.txt";
    private const string FragmentPath = "combat_fragment.txt";

    private const string TableProperties = """{"IsComplete":true,"IsNewCavalryTech":false,"IsSimpleFlight":false,"MountTableName":"horse_2h250","SkeletonName":"male01","SlotTemplateName":"cavalry_2h250_slots","TableName":"cavalry_2h250","Tags":["cavalry","2h250"],"UnMountTableName":"infantry_2h250"}""";
    private const string CavalryEntries = """[{"Export":true,"Type":"Fragment","Value":"cavalry_2h250_idle"},{"Export":false,"Type":"Fragment","Value":"cavalry_2h250_charge"},{"Export":true,"Type":"Fragment","Value":"cavalry_2h250_melee"}]""";

    private const string FragmentProperties = """{"Combined":false,"FragmentName":"cavalry_2h250_idle","SkeletonName":"male01"}""";
    private const string ValidConfig = """{"BlendInTime":0.25,"Comment":"","Disable":false,"EquipmentDisplay":0,"Ignore":false,"SelectionWeight":1.0,"SingleFrameVariant":false}""";
    private const string VariantOne = "\"#1\":{\"animation\":\"anim/idle.anim\",\"metadata\":[\"a\",\"b\"]}";
    private const string ValidEntries = "{" + VariantOne + "}";

    [Fact]
    public void ParsesCavalryTableWithOrderedFragments()
    {
        ThreeKingdomsAnimationTable table = ReadTable(TableDocument());

        Assert.Equal("cavalry_2h250", table.TableName);
        Assert.Equal("male01", table.SkeletonName);
        Assert.Equal("horse_2h250", table.MountTableName);
        Assert.Equal("infantry_2h250", table.UnMountTableName);
        Assert.Equal("cavalry_2h250_slots", table.SlotTemplateName);
        Assert.True(table.IsComplete);
        Assert.False(table.IsNewCavalryTech);
        Assert.False(table.IsSimpleFlight);
        Assert.Equal(new[] { "cavalry", "2h250" }, table.Tags);
        Assert.Equal(
            new[]
            {
                (true, ThreeKingdomsAnimationTable.EntryType.Fragment, "cavalry_2h250_idle"),
                (false, ThreeKingdomsAnimationTable.EntryType.Fragment, "cavalry_2h250_charge"),
                (true, ThreeKingdomsAnimationTable.EntryType.Fragment, "cavalry_2h250_melee"),
            },
            table.Entries.Select(entry => (entry.Export, entry.Type, entry.Value)).ToArray());
    }

    [Fact]
    public void ParsesTableEntryTypeInDocumentOrder()
    {
        const string entries = """[{"Export":true,"Type":"Table","Value":"horse_2h250"},{"Export":false,"Type":"Fragment","Value":"horse_idle"}]""";

        ThreeKingdomsAnimationTable table = ReadTable(TableDocument(entries: entries));

        Assert.Equal(
            new[] { ThreeKingdomsAnimationTable.EntryType.Table, ThreeKingdomsAnimationTable.EntryType.Fragment },
            table.Entries.Select(entry => entry.Type).ToArray());
        Assert.Equal("horse_2h250", table.Entries[0].Value);
        Assert.False(table.Entries[1].Export);
    }

    [Fact]
    public void ParsesCombatIdleAndChargeSlots()
    {
        const string idleConfig = """{"BlendInTime":0.125,"Comment":"idle","Disable":true,"EquipmentDisplay":2,"Ignore":true,"SelectionWeight":2.5,"SingleFrameVariant":false}""";
        const string chargeConfig = """{"BlendInTime":1.5,"Comment":"","Disable":false,"EquipmentDisplay":-1,"Ignore":false,"SelectionWeight":0,"SingleFrameVariant":true}""";
        const string idleEntries = """{"#3":{"animation":"Animations\\Man\\Idle_C.anim","metadata":["m3a","m3b"]},"#1":{"animation":"Animations/Man/Idle_A.anim","metadata":["m1a","m1b"]},"#2":{"animation":"Animations\\Man\\Idle_B.anim","metadata":["m2a","m2b"]}}""";
        string json = FragmentDocument(Slots(SlotJson("COMBAT_IDLE_1", idleConfig, idleEntries), SlotJson("CHARGE", chargeConfig, "{}")));

        ThreeKingdomsAnimationFragment fragment = ReadFragment(json);

        Assert.False(fragment.Combined);
        Assert.Equal("cavalry_2h250_idle", fragment.FragmentName);
        Assert.Equal("male01", fragment.SkeletonName);
        Assert.Equal(new[] { "COMBAT_IDLE_1", "CHARGE" }, fragment.Slots.Select(slot => slot.Name).ToArray());

        ThreeKingdomsAnimationFragment.Slot idle = fragment.Slots[0];
        Assert.Equal(0.125, idle.Config.BlendInTime);
        Assert.Equal("idle", idle.Config.Comment);
        Assert.True(idle.Config.Disable);
        Assert.Equal(2, idle.Config.EquipmentDisplay);
        Assert.True(idle.Config.Ignore);
        Assert.Equal(2.5, idle.Config.SelectionWeight);
        Assert.False(idle.Config.SingleFrameVariant);
        Assert.Equal(new[] { 1, 2, 3 }, idle.Variants.Select(variant => variant.Key).ToArray());
        Assert.Equal(
            new[] { "Animations/Man/Idle_A.anim", "Animations/Man/Idle_B.anim", "Animations/Man/Idle_C.anim" },
            idle.Variants.Select(variant => variant.Animation).ToArray());
        Assert.Equal(new[] { "m1a", "m1b" }, idle.Variants[0].Metadata);
    }

    [Fact]
    public void ZeroVariantSlotAndZeroWeightSlotRemainRepresented()
    {
        const string zeroWeightConfig = """{"BlendInTime":0.5,"Comment":"","Disable":false,"EquipmentDisplay":0,"Ignore":false,"SelectionWeight":0.0,"SingleFrameVariant":false}""";
        string json = FragmentDocument(Slots(
            SlotJson("ZERO_WEIGHT", zeroWeightConfig, ValidEntries),
            SlotJson("EMPTY_SLOT", ValidConfig, "{}")));

        ThreeKingdomsAnimationFragment fragment = ReadFragment(json);

        Assert.Equal(2, fragment.Slots.Count);
        Assert.Equal("ZERO_WEIGHT", fragment.Slots[0].Name);
        Assert.Equal(0.0, fragment.Slots[0].Config.SelectionWeight);
        Assert.Single(fragment.Slots[0].Variants);
        Assert.Equal("EMPTY_SLOT", fragment.Slots[1].Name);
        Assert.Empty(fragment.Slots[1].Variants);
    }

    [Fact]
    public void AcceptsFragmentWithNoSlots()
    {
        ThreeKingdomsAnimationFragment fragment = ReadFragment(FragmentDocument("{}", Mutate(FragmentProperties, "\"Combined\":false", "\"Combined\":true")));

        Assert.True(fragment.Combined);
        Assert.Empty(fragment.Slots);
    }

    [Fact]
    public void RejectsUtf8ByteOrderMarkInTable()
    {
        byte[] bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(TableDocument())).ToArray();

        var exception = Assert.Throws<InvalidDataException>(() => ThreeKingdomsAnimationTable.Read(new MemoryStream(bytes), TablePath));

        Assert.Contains(TablePath, exception.Message, StringComparison.Ordinal);
        Assert.Contains("byte order mark", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsInvalidUtf8InTable()
    {
        byte[] bytes = InvalidUtf8Bytes(TableDocument(), "\"SkeletonName\":\"");

        var exception = Assert.Throws<InvalidDataException>(() => ThreeKingdomsAnimationTable.Read(new MemoryStream(bytes), TablePath));

        Assert.Contains("not valid UTF-8", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsUtf8ByteOrderMarkInFragment()
    {
        byte[] bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(FragmentDocument(Slots()))).ToArray();

        var exception = Assert.Throws<InvalidDataException>(() => ThreeKingdomsAnimationFragment.Read(new MemoryStream(bytes), FragmentPath));

        Assert.Contains("byte order mark", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsInvalidUtf8InFragment()
    {
        byte[] bytes = InvalidUtf8Bytes(FragmentDocument(Slots()), "\"FragmentName\":\"");

        var exception = Assert.Throws<InvalidDataException>(() => ThreeKingdomsAnimationFragment.Read(new MemoryStream(bytes), FragmentPath));

        Assert.Contains("not valid UTF-8", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(MalformedTables))]
    public void RejectsMalformedTables(string label, string json)
    {
        var exception = Assert.Throws<InvalidDataException>(() => ReadTable(json));

        Assert.True(exception.Message.Contains(TablePath, StringComparison.Ordinal), $"{label}: {exception.Message}");
    }

    [Theory]
    [MemberData(nameof(MalformedFragments))]
    public void RejectsMalformedFragments(string label, string json)
    {
        var exception = Assert.Throws<InvalidDataException>(() => ReadFragment(json));

        Assert.True(exception.Message.Contains(FragmentPath, StringComparison.Ordinal), $"{label}: {exception.Message}");
    }

    [Fact]
    public void RejectionMessageNamesSlotAndEntry()
    {
        string json = FragmentDocument(Slots(SlotJson(
            "CHARGE",
            Mutate(ValidConfig, "\"SelectionWeight\":1.0", "\"SelectionWeight\":-1"),
            ValidEntries)));

        var exception = Assert.Throws<InvalidDataException>(() => ReadFragment(json));

        Assert.Contains("root.SlotData['CHARGE'].Config.SelectionWeight", exception.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string, string> MalformedTables()
    {
        var data = new TheoryData<string, string>
        {
            { "malformed JSON", "{\"Entries\":[" },
            { "empty document", string.Empty },
            { "version 1", TableDocument(version: "1") },
            { "version as string", TableDocument(version: "\"2\"") },
            { "missing version", Mutate(TableDocument(), ",\"Version\":2", string.Empty) },
            { "missing TableName", Mutate(TableDocument(), "\"TableName\":\"cavalry_2h250\",", string.Empty) },
            { "IsComplete as string", Mutate(TableDocument(), "\"IsComplete\":true", "\"IsComplete\":\"true\"") },
            { "duplicate TableName", Mutate(TableDocument(), "\"TableName\":\"cavalry_2h250\"", "\"TableName\":\"cavalry_2h250\",\"TableName\":\"cavalry_2h250\"") },
            { "empty TableName", Mutate(TableDocument(), "\"TableName\":\"cavalry_2h250\"", "\"TableName\":\" \"") },
            { "empty SkeletonName", Mutate(TableDocument(), "\"SkeletonName\":\"male01\"", "\"SkeletonName\":\"\"") },
            { "Tags not strings", Mutate(TableDocument(), "\"Tags\":[\"cavalry\",\"2h250\"]", "\"Tags\":[1]") },
            { "Tags not array", Mutate(TableDocument(), "\"Tags\":[\"cavalry\",\"2h250\"]", "\"Tags\":\"cavalry\"") },
            { "Entries not array", TableDocument(entries: "{}") },
            { "entry not object", TableDocument(entries: "[\"cavalry_2h250_idle\"]") },
            { "entry Type unknown", Mutate(TableDocument(), "\"Type\":\"Fragment\"", "\"Type\":\"Unit\"") },
            { "entry Export as string", Mutate(TableDocument(), "\"Export\":true", "\"Export\":\"yes\"") },
            { "entry missing Value", Mutate(TableDocument(), "\"Value\":\"cavalry_2h250_melee\"", "\"Other\":\"cavalry_2h250_melee\"") },
            { "entry empty Value", Mutate(TableDocument(), "\"Value\":\"cavalry_2h250_melee\"", "\"Value\":\"\"") },
            { "entry Value as number", Mutate(TableDocument(), "\"Value\":\"cavalry_2h250_melee\"", "\"Value\":7") },
        };
        return data;
    }

    public static TheoryData<string, string> MalformedFragments()
    {
        string oneSlot(string config, string entries) => FragmentDocument(Slots(SlotJson("CHARGE", config, entries)));
        string oneEntry(string variant) => FragmentDocument(Slots(SlotJson("CHARGE", ValidConfig, "{" + variant + "}")));

        var data = new TheoryData<string, string>
        {
            { "malformed JSON", "{\"Properties\":" },
            { "version 2", FragmentDocument(Slots(), version: "2") },
            { "version as string", FragmentDocument(Slots(), version: "\"1\"") },
            { "missing FragmentName", Mutate(FragmentDocument(Slots()), "\"FragmentName\":\"cavalry_2h250_idle\",", string.Empty) },
            { "Combined as number", Mutate(FragmentDocument(Slots()), "\"Combined\":false", "\"Combined\":0") },
            { "empty SkeletonName", Mutate(FragmentDocument(Slots()), "\"SkeletonName\":\"male01\"", "\"SkeletonName\":\"\"") },
            { "empty slot name", FragmentDocument(Slots(SlotJson(" ", ValidConfig, "{}"))) },
            { "slot is not object", FragmentDocument("{\"CHARGE\":[]}") },
            { "SlotData is array", FragmentDocument("[]") },
            { "duplicate slot", FragmentDocument(Slots(SlotJson("CHARGE", ValidConfig, "{}"), SlotJson("CHARGE", ValidConfig, "{}"))) },
            { "config missing", FragmentDocument(Slots(SlotJson("CHARGE", "{}", "{}"))) },
            { "BlendInTime negative", oneSlot(Mutate(ValidConfig, "\"BlendInTime\":0.25", "\"BlendInTime\":-0.5"), "{}") },
            { "BlendInTime overflow", oneSlot(Mutate(ValidConfig, "\"BlendInTime\":0.25", "\"BlendInTime\":1e400"), "{}") },
            { "BlendInTime as string", oneSlot(Mutate(ValidConfig, "\"BlendInTime\":0.25", "\"BlendInTime\":\"0.25\""), "{}") },
            { "BlendInTime missing", oneSlot(Mutate(ValidConfig, "\"BlendInTime\":0.25,", string.Empty), "{}") },
            { "SelectionWeight negative", oneSlot(Mutate(ValidConfig, "\"SelectionWeight\":1.0", "\"SelectionWeight\":-1"), "{}") },
            { "SelectionWeight overflow", oneSlot(Mutate(ValidConfig, "\"SelectionWeight\":1.0", "\"SelectionWeight\":1e400"), "{}") },
            { "SelectionWeight missing", oneSlot(Mutate(ValidConfig, "\"SelectionWeight\":1.0,", string.Empty), "{}") },
            { "Comment as number", oneSlot(Mutate(ValidConfig, "\"Comment\":\"\"", "\"Comment\":1"), "{}") },
            { "Disable as string", oneSlot(Mutate(ValidConfig, "\"Disable\":false", "\"Disable\":\"no\""), "{}") },
            { "Ignore missing", oneSlot(Mutate(ValidConfig, "\"Ignore\":false,", string.Empty), "{}") },
            { "EquipmentDisplay fractional", oneSlot(Mutate(ValidConfig, "\"EquipmentDisplay\":0", "\"EquipmentDisplay\":1.5"), "{}") },
            { "SingleFrameVariant as number", oneSlot(Mutate(ValidConfig, "\"SingleFrameVariant\":false", "\"SingleFrameVariant\":1"), "{}") },
            { "animation empty", oneEntry(Mutate(VariantOne, "\"anim/idle.anim\"", "\"\"")) },
            { "animation whitespace", oneEntry(Mutate(VariantOne, "\"anim/idle.anim\"", "\"   \"")) },
            { "animation as number", oneEntry(Mutate(VariantOne, "\"anim/idle.anim\"", "5")) },
            { "animation missing", oneEntry(Mutate(VariantOne, "\"animation\":\"anim/idle.anim\",", string.Empty)) },
            { "metadata length 1", oneEntry(Mutate(VariantOne, "[\"a\",\"b\"]", "[\"a\"]")) },
            { "metadata length 3", oneEntry(Mutate(VariantOne, "[\"a\",\"b\"]", "[\"a\",\"b\",\"c\"]")) },
            { "metadata item number", oneEntry(Mutate(VariantOne, "[\"a\",\"b\"]", "[\"a\",2]")) },
            { "metadata not array", oneEntry(Mutate(VariantOne, "[\"a\",\"b\"]", "\"ab\"")) },
            { "key without hash", oneEntry(Mutate(VariantOne, "\"#1\"", "\"1\"")) },
            { "key bare hash", oneEntry(Mutate(VariantOne, "\"#1\"", "\"#\"")) },
            { "key leading zero", oneEntry(Mutate(VariantOne, "\"#1\"", "\"#01\"")) },
            { "key negative", oneEntry(Mutate(VariantOne, "\"#1\"", "\"#-1\"")) },
            { "key non-digit", oneEntry(Mutate(VariantOne, "\"#1\"", "\"#1a\"")) },
            { "key overflow", oneEntry(Mutate(VariantOne, "\"#1\"", "\"#99999999999\"")) },
            { "duplicate variant key", oneEntry(VariantOne + "," + VariantOne) },
            { "duplicate config key", oneSlot(Mutate(ValidConfig, "\"BlendInTime\":0.25", "\"BlendInTime\":0.25,\"BlendInTime\":0.25"), "{}") },
            { "entries not object", FragmentDocument(Slots(SlotJson("CHARGE", ValidConfig, "[]"))) },
        };
        return data;
    }

    private static string TableDocument(string entries = CavalryEntries, string properties = TableProperties, string version = "2")
    {
        return "{\"Entries\":" + entries + ",\"Properties\":" + properties + ",\"Version\":" + version + "}";
    }

    private static string FragmentDocument(string slotData, string properties = FragmentProperties, string version = "1")
    {
        return "{\"Properties\":" + properties + ",\"SlotData\":" + slotData + ",\"Version\":" + version + "}";
    }

    private static string SlotJson(string name, string config, string entries)
    {
        return "\"" + name + "\":{\"Config\":" + config + ",\"Entries\":" + entries + "}";
    }

    private static string Slots(params string[] slots)
    {
        return "{" + string.Join(",", slots) + "}";
    }

    private static string Mutate(string source, string from, string to)
    {
        Assert.Contains(from, source, StringComparison.Ordinal);
        return source.Replace(from, to, StringComparison.Ordinal);
    }

    private static byte[] InvalidUtf8Bytes(string json, string marker)
    {
        string[] parts = json.Split(marker, 2);
        Assert.Equal(2, parts.Length);
        return Encoding.UTF8.GetBytes(parts[0] + marker).Concat(new byte[] { 0xFF }).Concat(Encoding.UTF8.GetBytes(parts[1])).ToArray();
    }

    private static ThreeKingdomsAnimationTable ReadTable(string json)
    {
        return ThreeKingdomsAnimationTable.Read(Utf8(json), TablePath);
    }

    private static ThreeKingdomsAnimationFragment ReadFragment(string json)
    {
        return ThreeKingdomsAnimationFragment.Read(Utf8(json), FragmentPath);
    }

    private static MemoryStream Utf8(string json)
    {
        return new MemoryStream(Encoding.UTF8.GetBytes(json));
    }
}
