using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Panopticon.FileFormats.Shogun2;

/// <summary>
/// Parsed <c>animations\matched_combat\*.txt</c>. Each <c>matched_combat</c> block lists the entries of one synchronized
/// pair (for example an attacker and a victim). Entries are kept as written; nothing in the importer reads them yet.
/// </summary>
public sealed class MatchedCombatFile
{
    private static readonly string[] EntryKeys = { "alliance", "start", "end", "equipment_usage", "filename" };

    private MatchedCombatFile(string path, IReadOnlyList<MatchedCombatBlock> blocks)
    {
        Path = path;
        Blocks = blocks;
    }

    /// <summary>Path used in error messages.</summary>
    public string Path { get; }

    /// <summary>Blocks in file order.</summary>
    public IReadOnlyList<MatchedCombatBlock> Blocks { get; }

    /// <summary>Parses a matched-combat file. Unknown keys, missing keys, and malformed lines throw <see cref="InvalidDataException"/> naming the path and line.</summary>
    public static MatchedCombatFile Parse(string text, string path)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrEmpty(path);

        var cursor = AnimationTextSyntax.Tokenize(text, path);
        AnimationTextSyntax.ExpectVersion(cursor);
        var blocks = new List<MatchedCombatBlock>();
        while (!cursor.AtEnd)
        {
            var keyword = cursor.Next();
            if (!AnimationTextSyntax.IsWord(keyword, "matched_combat"))
            {
                throw cursor.Error(keyword, $"unknown keyword {AnimationTextSyntax.Describe(keyword)}; expected matched_combat");
            }

            var open = cursor.ExpectSymbol("{");
            var entries = new List<MatchedCombatEntry>();
            while (!cursor.TryTake("}"))
            {
                if (cursor.AtEnd)
                {
                    throw cursor.Error(open, "unterminated matched_combat block");
                }

                var entryKeyword = cursor.Next();
                if (!AnimationTextSyntax.IsWord(entryKeyword, "entry"))
                {
                    throw cursor.Error(entryKeyword, $"unknown keyword {AnimationTextSyntax.Describe(entryKeyword)} in matched_combat; expected entry");
                }

                entries.Add(ParseEntry(cursor, entryKeyword));
            }

            blocks.Add(new MatchedCombatBlock(entries));
        }

        return new MatchedCombatFile(path, blocks);
    }

    private static MatchedCombatEntry ParseEntry(AnimationTextSyntax.Cursor cursor, AnimationTextSyntax.Token keyword)
    {
        var values = new Dictionary<string, AnimationTextSyntax.Token>(StringComparer.Ordinal);
        while (true)
        {
            var keyToken = cursor.Next();
            var key = cursor.Identifier(keyToken, "entry key");
            if (Array.IndexOf(EntryKeys, key) < 0)
            {
                throw cursor.Error(keyToken, $"unknown entry key '{key}'");
            }

            if (values.ContainsKey(key))
            {
                throw cursor.Error(keyToken, $"duplicate entry key '{key}'");
            }

            cursor.ExpectSymbol("=");
            values.Add(key, cursor.Next());

            // The data ends some entries with a comma before the closing brace or the next entry.
            if (!cursor.TryTake(",") || !cursor.NextIsWordOnLine(cursor.LastConsumedLine))
            {
                break;
            }
        }

        foreach (var key in EntryKeys)
        {
            if (!values.ContainsKey(key))
            {
                throw cursor.Error(keyword, $"entry is missing '{key}'");
            }
        }

        var allianceToken = values["alliance"];
        if (allianceToken.Kind != AnimationTextSyntax.TokenKind.Word
            || !int.TryParse(allianceToken.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var alliance))
        {
            throw cursor.Error(allianceToken, $"expected an alliance number but found {AnimationTextSyntax.Describe(allianceToken)}");
        }

        var path = AnimationTextSyntax.ParseClipPath(cursor, values["filename"]);

        return new MatchedCombatEntry(
            alliance,
            cursor.Identifier(values["start"], "start state"),
            cursor.Identifier(values["end"], "end state"),
            cursor.Identifier(values["equipment_usage"], "equipment_usage value"),
            path,
            AnimationTextSyntax.NormalizePackPath(path));
    }
}

/// <summary>One <c>matched_combat</c> block.</summary>
public sealed record MatchedCombatBlock(IReadOnlyList<MatchedCombatEntry> Entries);

/// <summary>One <c>entry</c> line. <see cref="Path"/> is as written; <see cref="PackPath"/> is lowercase with forward slashes.</summary>
public sealed record MatchedCombatEntry(
    int Alliance,
    string Start,
    string End,
    string EquipmentUsage,
    string Path,
    string PackPath);
