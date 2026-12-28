using System;
using System.Collections.Generic;
using System.IO;

namespace Panopticon.FileFormats.Shogun2;

/// <summary>
/// Parsed flat slot file (<c>*_fragment.txt</c> and the engine slot files). Each line is
/// <c>SLOT filename = "path.anim"[, attr = value]*</c> or <c>SLOT cancel</c>. Repeated lines with the same slot name
/// in one file are variants of that slot. Only <c>filename</c> is quoted in the data, and paths may use either
/// separator and any case.
/// </summary>
public sealed class FragmentFile
{
    private static readonly string[] FlagNames = { "primary_weapon", "secondary_weapon", "defensive", "ambient", "personal" };

    private FragmentFile(string path, IReadOnlyDictionary<string, FragmentSlot> slots)
    {
        Path = path;
        Slots = slots;
    }

    /// <summary>Path used in error messages.</summary>
    public string Path { get; }

    /// <summary>Slots by name, compared case-insensitively. Each slot holds its variants in file order.</summary>
    public IReadOnlyDictionary<string, FragmentSlot> Slots { get; }

    /// <summary>Parses a SHOGUN 2 fragment file. Equivalent to <see cref="Parse(string, string, AnimationTextDialect)"/> with <see cref="AnimationTextDialect.Shogun2"/>.</summary>
    public static FragmentFile Parse(string text, string path)
    {
        return Parse(text, path, AnimationTextDialect.Shogun2);
    }

    /// <summary>Parses a fragment file in the given dialect. Unknown slot attributes and malformed lines throw <see cref="InvalidDataException"/> naming the path and line.</summary>
    public static FragmentFile Parse(string text, string path, AnimationTextDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrEmpty(path);

        var cursor = AnimationTextSyntax.Tokenize(text, path);
        AnimationTextSyntax.ExpectVersion(cursor);
        var clips = new Dictionary<string, List<FragmentClip>>(StringComparer.OrdinalIgnoreCase);
        var cancelled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (!cursor.AtEnd)
        {
            var slotToken = cursor.Next();
            var slot = cursor.Identifier(slotToken, "slot name");
            if (cursor.NextIs("cancel", AnimationTextSyntax.TokenKind.Word))
            {
                cursor.Next();
                if (clips.ContainsKey(slot))
                {
                    throw cursor.Error(slotToken, $"slot '{slot}' is cancelled after clip lines in the same file");
                }

                cancelled.Add(slot);
                continue;
            }

            var clip = ParseClip(cursor, slotToken, slot, dialect);
            if (cancelled.Contains(slot))
            {
                throw cursor.Error(slotToken, $"slot '{slot}' has a clip line after cancel in the same file");
            }

            if (!clips.TryGetValue(slot, out var variants))
            {
                variants = new List<FragmentClip>();
                clips.Add(slot, variants);
            }

            variants.Add(clip);
        }

        var slots = new Dictionary<string, FragmentSlot>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, variants) in clips)
        {
            slots.Add(name, new FragmentSlot(name, false, variants));
        }

        foreach (var name in cancelled)
        {
            slots.Add(name, new FragmentSlot(name, true, Array.Empty<FragmentClip>()));
        }

        return new FragmentFile(path, slots);
    }

    private static FragmentClip ParseClip(AnimationTextSyntax.Cursor cursor, AnimationTextSyntax.Token slotToken, string slot, AnimationTextDialect dialect)
    {
        var keyword = cursor.Next();
        if (!AnimationTextSyntax.IsWord(keyword, "filename"))
        {
            throw cursor.Error(keyword, $"unknown keyword {AnimationTextSyntax.Describe(keyword)} in slot '{slot}'; expected filename or cancel");
        }

        cursor.ExpectSymbol("=");
        var pathToken = cursor.Next();
        var path = AnimationTextSyntax.ParseClipPath(cursor, pathToken);

        float? blendInTime = null;
        float? selectionWeight = null;
        string? equipmentUsage = null;
        var specials = new List<string>();
        var flags = new Dictionary<string, bool>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var attributes = 0;
        while (TakeAttributeSeparator(cursor, pathToken.Line, attributes == 0, dialect))
        {
            attributes++;
            var nameToken = cursor.Next();
            var attribute = cursor.Identifier(nameToken, "attribute name");
            if (attribute != "special" && !seen.Add(attribute))
            {
                throw cursor.Error(nameToken, $"duplicate attribute '{attribute}' on slot '{slot}'");
            }

            cursor.ExpectSymbol("=");
            var value = cursor.Next();
            switch (attribute)
            {
                case "blend_in_time":
                    blendInTime = AnimationTextSyntax.ParseNumber(cursor, value);
                    break;
                case "selection_weight":
                    selectionWeight = AnimationTextSyntax.ParseNumber(cursor, value);
                    break;
                case "equipment_usage":
                    equipmentUsage = cursor.Identifier(value, "equipment_usage value");
                    break;
                case "special":
                    specials.Add(cursor.Identifier(value, "special value"));
                    break;
                default:
                    if (Array.IndexOf(FlagNames, attribute) < 0)
                    {
                        throw cursor.Error(nameToken, $"unknown attribute '{attribute}' on slot '{slot}'");
                    }

                    flags[attribute] = ParseFlag(cursor, value);
                    break;
            }
        }

        return new FragmentClip(
            path,
            AnimationTextSyntax.NormalizePackPath(path),
            blendInTime,
            selectionWeight,
            equipmentUsage,
            specials,
            flags);
    }

    /// <summary>
    /// SHOGUN 2: the first attribute after the path follows with whitespace only; later attributes follow a comma. A comma
    /// that ends its line is also in the data, and it ends the clip: the next line starts the next slot.
    /// Empire and Napoleon: each attribute may follow the previous value with whitespace, a comma, or both, and a clip
    /// continues only while the next word is on the same line.
    /// </summary>
    private static bool TakeAttributeSeparator(AnimationTextSyntax.Cursor cursor, int pathLine, bool first, AnimationTextDialect dialect)
    {
        if (dialect == AnimationTextDialect.Empire)
        {
            cursor.TryTake(",");
            return cursor.NextIsWordOnLine(cursor.LastConsumedLine);
        }

        if (first && cursor.NextIsWordOnLine(pathLine))
        {
            return true;
        }

        return cursor.TryTake(",") && cursor.NextIsWordOnLine(cursor.LastConsumedLine);
    }

    private static bool ParseFlag(AnimationTextSyntax.Cursor cursor, AnimationTextSyntax.Token value)
    {
        if (AnimationTextSyntax.IsWord(value, "on"))
        {
            return true;
        }

        if (AnimationTextSyntax.IsWord(value, "off"))
        {
            return false;
        }

        throw cursor.Error(value, $"expected on or off but found {AnimationTextSyntax.Describe(value)}");
    }
}

/// <summary>
/// One slot of a fragment file. <see cref="Cancelled"/> is true for <c>SLOT cancel</c>, which carries no clips.
/// </summary>
public sealed record FragmentSlot(string Name, bool Cancelled, IReadOnlyList<FragmentClip> Clips);

/// <summary>
/// One variant line of a slot. <see cref="Path"/> is as written; <see cref="PackPath"/> is lowercase with forward slashes.
/// <see cref="Flags"/> holds the on/off attributes that were present on the line.
/// </summary>
public sealed record FragmentClip(
    string Path,
    string PackPath,
    float? BlendInTime,
    float? SelectionWeight,
    string? EquipmentUsage,
    IReadOnlyList<string> Specials,
    IReadOnlyDictionary<string, bool> Flags);
