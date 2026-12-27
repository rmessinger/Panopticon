#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Panopticon.FileFormats.Pack;

/// <summary>Strict UTF-8 JSON helpers shared by the THREE KINGDOMS animation readers.</summary>
internal static class ThreeKingdomsAnimationJson
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    internal static JsonDocument Parse(Stream stream, string path)
    {
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        byte[] bytes = buffer.ToArray();
        if (bytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()))
        {
            throw new InvalidDataException($"'{path}' starts with a UTF-8 byte order mark; expected BOM-free UTF-8.");
        }

        string text;
        try
        {
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException($"'{path}' is not valid UTF-8.", exception);
        }

        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"'{path}' has malformed JSON: {exception.Message}", exception);
        }
    }

    internal static InvalidDataException Invalid(string path, string context, string detail)
    {
        return new InvalidDataException($"'{path}' {context} {detail}.");
    }

    internal static string Child(string context, string name)
    {
        return $"{context}.{name}";
    }

    internal static void RequireVersion(JsonElement root, int expected, string path)
    {
        JsonElement version = Member(root, "Version", path, "root");
        if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int value) || value != expected)
        {
            throw Invalid(path, "root.Version", $"must be {expected}");
        }
    }

    internal static JsonElement RequireObject(JsonElement value, string path, string context)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw Invalid(path, context, "must be an object");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty property in value.EnumerateObject())
        {
            if (!names.Add(property.Name))
            {
                throw Invalid(path, context, $"has duplicate key '{property.Name}'");
            }
        }

        return value;
    }

    internal static JsonElement RequireArray(JsonElement value, string path, string context)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw Invalid(path, context, "must be an array");
        }

        return value;
    }

    internal static string RequireString(JsonElement value, string path, string context)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            throw Invalid(path, context, "must be a string");
        }

        return value.GetString()!;
    }

    internal static string RequireNonEmptyString(JsonElement value, string path, string context)
    {
        string text = RequireString(value, path, context);
        if (text.Trim().Length == 0)
        {
            throw Invalid(path, context, "must not be empty");
        }

        return text;
    }

    internal static bool RequireBool(JsonElement value, string path, string context)
    {
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw Invalid(path, context, "must be a boolean"),
        };
    }

    internal static int RequireInt32(JsonElement value, string path, string context)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int result))
        {
            throw Invalid(path, context, "must be a 32-bit integer");
        }

        return result;
    }

    internal static double RequireNonNegativeFinite(JsonElement value, string path, string context)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out double result) || !double.IsFinite(result) || result < 0)
        {
            throw Invalid(path, context, "must be a finite, non-negative number");
        }

        return result;
    }

    internal static IReadOnlyList<string> RequireStringArray(JsonElement array, string path, string context)
    {
        RequireArray(array, path, context);
        var values = new List<string>();
        int index = 0;
        foreach (JsonElement item in array.EnumerateArray())
        {
            values.Add(RequireString(item, path, $"{context}[{index}]"));
            index++;
        }

        return values;
    }

    internal static JsonElement Member(JsonElement obj, string name, string path, string context)
    {
        if (!obj.TryGetProperty(name, out JsonElement value))
        {
            throw Invalid(path, Child(context, name), "is missing");
        }

        return value;
    }

    internal static JsonElement ReadObject(JsonElement obj, string name, string path, string context)
    {
        return RequireObject(Member(obj, name, path, context), path, Child(context, name));
    }

    internal static JsonElement ReadArray(JsonElement obj, string name, string path, string context)
    {
        return RequireArray(Member(obj, name, path, context), path, Child(context, name));
    }

    internal static string ReadString(JsonElement obj, string name, string path, string context)
    {
        return RequireString(Member(obj, name, path, context), path, Child(context, name));
    }

    internal static string ReadNonEmptyString(JsonElement obj, string name, string path, string context)
    {
        return RequireNonEmptyString(Member(obj, name, path, context), path, Child(context, name));
    }

    internal static bool ReadBool(JsonElement obj, string name, string path, string context)
    {
        return RequireBool(Member(obj, name, path, context), path, Child(context, name));
    }

    internal static int ReadInt32(JsonElement obj, string name, string path, string context)
    {
        return RequireInt32(Member(obj, name, path, context), path, Child(context, name));
    }

    internal static double ReadNonNegativeFinite(JsonElement obj, string name, string path, string context)
    {
        return RequireNonNegativeFinite(Member(obj, name, path, context), path, Child(context, name));
    }
}
