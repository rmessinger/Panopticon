using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Data.Map;
using Panopticon.FileFormats;
using Panopticon.Logic.Map;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>One stored property entry of a team: its key name as the reader's names reconstruction assigns it, its type, and its bytes.</summary>
internal sealed record SidesListEntry(string KeyName, AssetPropertyType Type, string ValueText, byte[] RawBytes, byte[] ValueBytes);

/// <summary>One stored team: the entry count and entries as bytes, and the decoded entries in stored order.</summary>
internal sealed record SidesListTeamRaw(byte[] CountAndEntries, IReadOnlyList<SidesListEntry> Entries);

/// <summary>A stored SidesList member decoded with the repository wire format. The players region and the tail are kept as raw bytes.</summary>
internal sealed record SidesListRawForm(ushort Version, byte[] PlayersRegion, IReadOnlyList<SidesListTeamRaw> Teams, byte[] Tail, byte[] Member);

/// <summary>Per-team differences between two stored forms.</summary>
internal sealed record SidesListTeamTransition(int TeamIndex, string TeamName, IReadOnlyList<SidesListEntry> Removed, IReadOnlyList<SidesListEntry> Added, IReadOnlyList<string> Changed);

/// <summary>Result of comparing two stored SidesList forms. Passed only when every check holds; Failures names each violation.</summary>
internal sealed record TeamEntryTransition(
    IReadOnlyList<SidesListTeamTransition> Teams,
    bool HeaderAndPlayersIdentical,
    bool TeamCountAndOrderMatch,
    bool ReplayFaithfulEarlier,
    bool ReplayFaithfulLater,
    IReadOnlyList<string> ByteOffsetDifferences,
    IReadOnlyList<string> ModelDifferences,
    IReadOnlyList<string> Failures,
    bool Passed);

/// <summary>
/// Serialization replay and raw decode of the retained SidesList member, through the repository's own writer, reader,
/// and names reconstruction. Nothing here models an exception: a differing byte or entry is reported as a failure.
/// </summary>
internal static class SedanPackageProofSidesList
{
    private const string Absent = "absent";

    private const string TeamPrefix = "team";

    private const int MaxReportedOffsets = 32;

    private const int HeaderBytes = 6;

    /// <summary>
    /// The SidesList section bytes as a generated-package save stores them: the payload, then the name-table trailer
    /// built from the same name table the payload was written with.
    /// </summary>
    public static byte[] RetainLikeSave(SidesList model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var names = new AssetNameCollection();
        using var stream = new MemoryStream();

        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            model.WriteTo(writer, names, mapHasAssetList: false);
        }

        return RetainedSidesListNames.Append(stream.ToArray(), names);
    }

    /// <summary>
    /// A copy of <paramref name="model"/> with the named team properties set to null: the model a transition's later member
    /// must be the writer's output for. The copy is independent of <paramref name="model"/>; the reader is not involved.
    /// </summary>
    public static SidesList WithoutTeamKeys(SidesList model, IReadOnlyCollection<string> removedKeys)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(removedKeys);

        var clone = CloneModel(model);

        foreach (var team in clone.Teams)
        {
            foreach (var key in removedKeys)
            {
                var property = typeof(Panopticon.Data.Map.Team).GetProperty(key[TeamPrefix.Length..], BindingFlags.Public | BindingFlags.Instance)
                    ?? throw new InvalidOperationException($"{key} names no team property.");

                property.SetValue(team, null);
            }
        }

        return clone;
    }

    /// <summary>Reads a stored member back into a model through the same reader the flow uses.</summary>
    public static SidesList ReadModel(byte[] member)
    {
        ArgumentNullException.ThrowIfNull(member);

        var version = BitConverter.ToUInt16(member, 0);
        var section = new RetainedSection(SidesList.AssetName, version, member, Convert.ToHexStringLower(SHA256.HashData(member)));

        return MapBackendReaders.ReadSidesList(section, mapHasAssetList: false);
    }

    /// <summary>
    /// Decodes one stored member. Key names come from the name table the repository writer builds while writing
    /// <paramref name="namesModel"/>, not from the reader's positional names heuristic, so the decode does not depend
    /// on the reader. The name-table trailer, when present, lies outside the declared size and is not decoded.
    /// Any byte that cannot be interpreted throws <see cref="InvalidDataException"/>.
    /// </summary>
    public static SidesListRawForm Decode(ReadOnlySpan<byte> member, SidesList namesModel)
    {
        ArgumentNullException.ThrowIfNull(namesModel);

        var bytes = member.ToArray();

        try
        {
            return DecodeBytes(bytes, NamesOf(namesModel));
        }
        catch (Exception exception) when (exception is EndOfStreamException or ArgumentException or IOException or InvalidOperationException)
        {
            throw new InvalidDataException($"The SidesList member could not be decoded: {exception.Message}", exception);
        }
    }

    /// <summary>One line per team listing key(type)=value in stored order, then the byte length.</summary>
    public static string Describe(SidesListRawForm form)
    {
        ArgumentNullException.ThrowIfNull(form);

        var lines = form.Teams.Select((team, index) =>
            $"team {index}: " + string.Join("; ", team.Entries.Select(entry => $"{entry.KeyName}({entry.Type})={entry.ValueText}")));

        return string.Join("\n", lines.Append($"bytes={form.Member.Length}"));
    }

    /// <summary>Human-readable list of the first differing offsets of two byte arrays; empty when they are equal.</summary>
    public static string DescribeDifferences(byte[] expected, byte[] actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);

        if (expected.AsSpan().SequenceEqual(actual))
        {
            return string.Empty;
        }

        var shared = Math.Min(expected.Length, actual.Length);
        var reported = new List<string>();

        for (var offset = 0; offset < shared && reported.Count < MaxReportedOffsets; offset++)
        {
            if (expected[offset] != actual[offset])
            {
                reported.Add($"offset {offset}: expected {expected[offset]:X2}, actual {actual[offset]:X2}");
            }
        }

        if (expected.Length != actual.Length)
        {
            reported.Add($"length expected {expected.Length}, actual {actual.Length}");
        }

        return string.Join("; ", reported);
    }

    /// <summary>
    /// Compares two stored forms with the models they were written from or read into. Passes only when the header and
    /// players are identical, the teams match in count and order, the removed keys are exactly the permitted ones with
    /// the expected earlier values and writer bytes, nothing is added or changed, the parsed models differ only by the
    /// permitted removals, every decoded entry agrees with its model, and both members are the writer's output for their models.
    /// The models passed here come from the writer, never from a read-back.
    /// </summary>
    public static TeamEntryTransition Compare(SidesListRawForm earlier, SidesListRawForm later, SidesList earlierModel, SidesList laterModel, IReadOnlySet<string> permittedRemovalKeys)
    {
        ArgumentNullException.ThrowIfNull(earlier);
        ArgumentNullException.ThrowIfNull(later);
        ArgumentNullException.ThrowIfNull(earlierModel);
        ArgumentNullException.ThrowIfNull(laterModel);
        ArgumentNullException.ThrowIfNull(permittedRemovalKeys);

        var failures = new List<string>();
        var modelDifferences = new List<string>();
        var offsets = new List<string>();

        var headerIdentical = earlier.Version == later.Version && earlier.PlayersRegion.AsSpan().SequenceEqual(later.PlayersRegion);

        if (!headerIdentical)
        {
            failures.Add("the version or the players region differs between the two forms");
        }

        var teamCountOk = earlier.Teams.Count == later.Teams.Count
            && earlierModel.Teams.Count == laterModel.Teams.Count
            && earlier.Teams.Count == earlierModel.Teams.Count;

        if (!teamCountOk)
        {
            failures.Add($"the team count changed: {earlier.Teams.Count} -> {later.Teams.Count}");
        }

        var transitions = new List<SidesListTeamTransition>();
        var shared = Math.Min(Math.Min(earlier.Teams.Count, later.Teams.Count), Math.Min(earlierModel.Teams.Count, laterModel.Teams.Count));

        for (var index = 0; index < shared; index++)
        {
            var beforeModel = earlierModel.Teams[index];
            var afterModel = laterModel.Teams[index];
            var teamName = beforeModel.Name;

            if (beforeModel.Name != afterModel.Name || beforeModel.Owner != afterModel.Owner || beforeModel.IsSingleton != afterModel.IsSingleton)
            {
                var text = $"team {index} ({teamName}): Name, Owner, or IsSingleton differs ({beforeModel.Name}/{beforeModel.Owner}/{beforeModel.IsSingleton} -> {afterModel.Name}/{afterModel.Owner}/{afterModel.IsSingleton})";
                modelDifferences.Add(text);
                failures.Add(text);
            }

            var before = earlier.Teams[index].Entries;
            var after = later.Teams[index].Entries;
            var beforeByKey = before.ToDictionary(entry => entry.KeyName, StringComparer.Ordinal);
            var afterByKey = after.ToDictionary(entry => entry.KeyName, StringComparer.Ordinal);

            var removed = before.Where(entry => !afterByKey.ContainsKey(entry.KeyName)).ToList();
            var added = after.Where(entry => !beforeByKey.ContainsKey(entry.KeyName)).ToList();
            var changed = new List<string>();

            foreach (var entry in before)
            {
                if (afterByKey.TryGetValue(entry.KeyName, out var counterpart)
                    && (counterpart.Type != entry.Type || !entry.ValueBytes.AsSpan().SequenceEqual(counterpart.ValueBytes)))
                {
                    changed.Add($"{entry.KeyName}({entry.Type}) {entry.ValueText} -> {counterpart.ValueText}");
                }
            }

            foreach (var entry in added)
            {
                failures.Add($"team {index} ({teamName}): added entry {entry.KeyName}({entry.Type})={entry.ValueText}");
            }

            foreach (var description in changed)
            {
                failures.Add($"team {index} ({teamName}): changed entry {description}");
            }

            var removedKeys = removed.Select(entry => entry.KeyName).ToHashSet(StringComparer.Ordinal);

            if (!removedKeys.SetEquals(permittedRemovalKeys))
            {
                failures.Add($"team {index} ({teamName}): removed keys [{string.Join(", ", removedKeys.OrderBy(key => key, StringComparer.Ordinal))}] differ from the permitted set [{string.Join(", ", permittedRemovalKeys.OrderBy(key => key, StringComparer.Ordinal))}]");
            }

            foreach (var entry in removed)
            {
                var reason = CheckRemoval(index, teamName, entry, beforeModel, afterModel, permittedRemovalKeys);

                if (reason is not null)
                {
                    failures.Add(reason);
                }
            }

            var beforeFields = ScalarFields(beforeModel);
            var afterFields = ScalarFields(afterModel);

            foreach (var (property, valueBefore, valueAfter) in FieldPairs(beforeFields, afterFields))
            {
                if (string.Equals(valueBefore, valueAfter, StringComparison.Ordinal))
                {
                    continue;
                }

                if (removedKeys.Contains(TeamPrefix + property) && valueAfter == Absent)
                {
                    continue;
                }

                var text = $"team {index} ({teamName}): {property} {valueBefore} -> {valueAfter}";
                modelDifferences.Add(text);
                failures.Add(text);
            }

            AddAgreementFailures(index, teamName, before, beforeFields, "earlier", failures);
            AddAgreementFailures(index, teamName, after, afterFields, "later", failures);

            transitions.Add(new SidesListTeamTransition(index, teamName, removed, added, changed));
        }

        var sharedPlayers = Math.Min(earlierModel.Players.Count, laterModel.Players.Count);

        if (earlierModel.Players.Count != laterModel.Players.Count)
        {
            var text = $"player count {earlierModel.Players.Count} -> {laterModel.Players.Count}";
            modelDifferences.Add(text);
            failures.Add(text);
        }

        for (var index = 0; index < sharedPlayers; index++)
        {
            var playerName = earlierModel.Players[index].Name;

            foreach (var (property, valueBefore, valueAfter) in FieldPairs(PlayerFields(earlierModel.Players[index]), PlayerFields(laterModel.Players[index])))
            {
                if (!string.Equals(valueBefore, valueAfter, StringComparison.Ordinal))
                {
                    var text = $"player {index} ({playerName}): {property} {valueBefore} -> {valueAfter}";
                    modelDifferences.Add(text);
                    failures.Add(text);
                }
            }
        }

        var replayEarlier = CheckReplay(RetainLikeSave(earlierModel), earlier.Member, "earlier", offsets, failures);
        var replayLater = CheckReplay(RetainLikeSave(laterModel), later.Member, "later", offsets, failures);

        return new TeamEntryTransition(
            transitions,
            headerIdentical,
            teamCountOk,
            replayEarlier,
            replayLater,
            offsets,
            modelDifferences,
            failures,
            failures.Count == 0);
    }

    private static readonly MethodInfo MemberwiseCloneMethod = typeof(object).GetMethod("MemberwiseClone", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("object.MemberwiseClone is missing.");

    /// <summary>A structural copy of the model: new player and team objects in new lists; the serialized state is copied, not shared.</summary>
    private static SidesList CloneModel(SidesList model)
    {
        var clone = (SidesList)MemberwiseCloneMethod.Invoke(model, null)!;
        var players = model.Players.Select(player => (Panopticon.Data.Map.Player)MemberwiseCloneMethod.Invoke(player, null)!).ToList();
        var teams = model.Teams.Select(team => (Panopticon.Data.Map.Team)MemberwiseCloneMethod.Invoke(team, null)!).ToList();

        typeof(SidesList).GetField("_players", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(clone, players);
        typeof(SidesList).GetField("_teams", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(clone, teams);

        return clone;
    }

    /// <summary>The name table the writer assigns while serializing the model: the same index-to-name mapping the stored member uses.</summary>
    private static AssetNameCollection NamesOf(SidesList model)
    {
        var names = new AssetNameCollection();

        using var stream = new MemoryStream();

        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            model.WriteTo(writer, names, mapHasAssetList: false);
        }

        return names;
    }

    private static SidesListRawForm DecodeBytes(byte[] member, AssetNameCollection names)
    {
        // The name-table trailer lies outside the asset's declared size and is not decoded here.
        var bytes = RetainedSidesListNames.PayloadOf(member);
        var payload = bytes;
        using var stream = new MemoryStream(payload);
        using var reader = new BinaryReader(stream);

        var version = reader.ReadUInt16();
        var dataSize = reader.ReadUInt32();

        if (version < 2 || version >= 5)
        {
            throw new InvalidDataException($"SidesList version {version} is outside the teams-in-section range this decoder interprets.");
        }

        if (dataSize != payload.Length - HeaderBytes)
        {
            throw new InvalidDataException($"the declared data size {dataSize} does not match the {payload.Length - HeaderBytes} bytes after the header.");
        }

        var playersStart = (int)stream.Position;
        var numPlayers = reader.ReadInt32();

        for (var player = 0; player < numPlayers; player++)
        {
            var numProperties = reader.ReadUInt16();

            for (var property = 0; property < numProperties; property++)
            {
                ReadEntry(reader, bytes, names: null);
            }

            if (reader.ReadUInt32() != 0)
            {
                throw new InvalidDataException("BuildList entries are not interpreted by this decoder.");
            }
        }

        var playersRegion = bytes[playersStart..(int)stream.Position];

        var numTeams = reader.ReadInt32();
        var teams = new List<SidesListTeamRaw>(numTeams);

        for (var team = 0; team < numTeams; team++)
        {
            teams.Add(ReadTeam(reader, bytes, names));
        }

        var tail = bytes[(int)stream.Position..];

        return new SidesListRawForm(version, playersRegion, teams, tail, member);
    }

    private static SidesListTeamRaw ReadTeam(BinaryReader reader, byte[] bytes, AssetNameCollection names)
    {
        var start = (int)reader.BaseStream.Position;
        var numProperties = reader.ReadUInt16();
        var entries = new List<SidesListEntry>(numProperties);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (var property = 0; property < numProperties; property++)
        {
            var entry = ReadEntry(reader, bytes, names);

            if (!seen.Add(entry.KeyName))
            {
                throw new InvalidDataException($"the team stores {entry.KeyName} twice (second entry bytes {Convert.ToHexString(entry.RawBytes)}).");
            }

            entries.Add(entry);
        }

        return new SidesListTeamRaw(bytes[start..(int)reader.BaseStream.Position], entries);
    }

    private static SidesListEntry ReadEntry(BinaryReader reader, byte[] bytes, AssetNameCollection? names)
    {
        var start = (int)reader.BaseStream.Position;
        var typeByte = reader.ReadByte();

        if (!Enum.IsDefined(typeof(AssetPropertyType), typeByte))
        {
            throw new InvalidDataException($"the property type byte {typeByte} is not defined.");
        }

        var type = (AssetPropertyType)typeByte;
        var index = reader.ReadUInt24();
        var valueStart = (int)reader.BaseStream.Position;
        var valueText = ReadValue(reader, type);
        var end = (int)reader.BaseStream.Position;

        var name = names is null ? string.Empty : ResolveName(names, index);

        return new SidesListEntry(name, type, valueText, bytes[start..end], bytes[valueStart..end]);
    }

    private static string ReadValue(BinaryReader reader, AssetPropertyType type)
    {
        return type switch
        {
            AssetPropertyType.Boolean => reader.ReadBooleanChecked() ? "true" : "false",
            AssetPropertyType.Integer => reader.ReadInt32().ToString(CultureInfo.InvariantCulture),
            AssetPropertyType.RealNumber => reader.ReadSingle().ToString("R", CultureInfo.InvariantCulture),
            AssetPropertyType.AsciiString => reader.ReadUInt16PrefixedAsciiString(),
            AssetPropertyType.Unknown => reader.ReadUInt16PrefixedAsciiString(),
            AssetPropertyType.UnicodeString => reader.ReadUInt16PrefixedUnicodeString(),
            _ => throw new InvalidDataException($"the property type {type} is not interpreted."),
        };
    }

    private static string ResolveName(AssetNameCollection names, uint index)
    {
        try
        {
            return names.GetAssetName(index);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException($"the names reconstruction has no name for asset index {index}.", exception);
        }
    }

    private static bool CheckReplay(byte[] replay, byte[] stored, string label, List<string> offsets, List<string> failures)
    {
        var differences = DescribeDifferences(replay, stored);

        if (differences.Length == 0)
        {
            return true;
        }

        offsets.Add($"{label} member: {differences}");
        failures.Add($"the {label} member is not the writer's output for its model ({differences})");

        return false;
    }

    private static string? CheckRemoval(int index, string teamName, SidesListEntry entry, Panopticon.Data.Map.Team beforeModel, Panopticon.Data.Map.Team afterModel, IReadOnlySet<string> permittedRemovalKeys)
    {
        var prefix = $"team {index} ({teamName}): removed {entry.KeyName}({entry.Type})={entry.ValueText}";

        if (!permittedRemovalKeys.Contains(entry.KeyName))
        {
            return $"{prefix} is not a permitted removal";
        }

        var expectedText = entry.Type switch
        {
            AssetPropertyType.AsciiString => string.Empty,
            AssetPropertyType.Integer => "0",
            _ => null,
        };

        if (expectedText is null)
        {
            return $"{prefix} has a type that has no permitted removal value";
        }

        if (entry.ValueText != expectedText)
        {
            return $"{prefix} has a stored value that is not the permitted {expectedText}";
        }

        var property = entry.KeyName[TeamPrefix.Length..];
        var earlierValue = ScalarFields(beforeModel).FirstOrDefault(field => field.Key == property).Value ?? "missing";

        if (earlierValue != expectedText)
        {
            return $"{prefix}: the earlier model value of {property} is {earlierValue}, not the permitted {expectedText}";
        }

        var laterValue = ScalarFields(afterModel).FirstOrDefault(field => field.Key == property).Value ?? "missing";

        if (laterValue != Absent)
        {
            return $"{prefix}: the later model keeps {property} = {laterValue}";
        }

        var probe = entry.Type == AssetPropertyType.Integer
            ? new AssetProperty(entry.KeyName, entry.Type, int.Parse(expectedText, CultureInfo.InvariantCulture))
            : new AssetProperty(entry.KeyName, entry.Type, expectedText);

        using var stream = new MemoryStream();

        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            probe.WriteTo(writer, new AssetNameCollection());
        }

        var writerBytes = stream.ToArray()[4..];

        if (!writerBytes.AsSpan().SequenceEqual(entry.ValueBytes))
        {
            return $"{prefix}: the stored value bytes differ from the writer's bytes for that property ({DescribeDifferences(writerBytes, entry.ValueBytes)})";
        }

        return null;
    }

    private static void AddAgreementFailures(int index, string teamName, IReadOnlyList<SidesListEntry> entries, IReadOnlyList<(string Key, string Value)> fields, string side, List<string> failures)
    {
        var fieldByKey = fields.ToDictionary(field => TeamPrefix + field.Key, field => field.Value, StringComparer.Ordinal);

        foreach (var entry in entries)
        {
            if (!fieldByKey.TryGetValue(entry.KeyName, out var modelValue))
            {
                failures.Add($"{side} team {index} ({teamName}): stored {entry.KeyName} has no parsed field");
                continue;
            }

            if (modelValue == Absent || !string.Equals(modelValue, entry.ValueText, StringComparison.Ordinal))
            {
                failures.Add($"{side} team {index} ({teamName}): stored {entry.KeyName}={entry.ValueText} disagrees with the parsed model value {modelValue}");
            }
        }

        foreach (var (key, value) in fieldByKey)
        {
            if (value != Absent && !entries.Any(entry => entry.KeyName == key))
            {
                failures.Add($"{side} team {index} ({teamName}): parsed {key}={value} has no stored entry");
            }
        }
    }

    private static IReadOnlyList<(string Key, string Value)> PlayerFields(Panopticon.Data.Map.Player player)
    {
        var fields = new List<(string Key, string Value)>(ScalarFields(player))
        {
            ("BuildListCount", player.BuildList.Length.ToString(CultureInfo.InvariantCulture)),
            ("ScriptCount", player.Scripts.Scripts.Length.ToString(CultureInfo.InvariantCulture)),
        };

        return fields;
    }

    /// <summary>Pairs two field lists by key; a key present on one side only pairs with "missing" on the other.</summary>
    private static IReadOnlyList<(string Key, string Before, string After)> FieldPairs(IReadOnlyList<(string Key, string Value)> before, IReadOnlyList<(string Key, string Value)> after)
    {
        var beforeByKey = before.ToDictionary(field => field.Key, field => field.Value, StringComparer.Ordinal);
        var afterByKey = after.ToDictionary(field => field.Key, field => field.Value, StringComparer.Ordinal);

        return beforeByKey.Keys
            .Union(afterByKey.Keys, StringComparer.Ordinal)
            .Select(key => (key, beforeByKey.GetValueOrDefault(key, "missing"), afterByKey.GetValueOrDefault(key, "missing")))
            .ToArray();
    }

    /// <summary>Scalar public instance properties (primitive, enum, string, and their nullable forms), in declaration order.</summary>
    private static IReadOnlyList<(string Key, string Value)> ScalarFields(object instance)
    {
        var fields = new List<(string Key, string Value)>();

        foreach (var property in instance.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0)
            {
                continue;
            }

            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;

            if (!(type.IsPrimitive || type.IsEnum || type == typeof(string)))
            {
                continue;
            }

            fields.Add((property.Name, ScalarText(property.GetValue(instance))));
        }

        return fields;
    }

    private static string ScalarText(object? value)
    {
        return value switch
        {
            null => Absent,
            bool flag => flag ? "true" : "false",
            IFormattable formattable => formattable.ToString("R", CultureInfo.InvariantCulture),
            _ => value.ToString() ?? Absent,
        };
    }
}
