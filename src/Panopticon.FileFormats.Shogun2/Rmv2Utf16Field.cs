#nullable enable

using System;
using System.Text;

namespace Panopticon.FileFormats.Shogun2;

/// <summary>
/// Decodes a fixed-width, NUL-padded UTF-16LE field. Text ends at the first aligned NUL.
/// </summary>
internal static class Rmv2Utf16Field
{
    public static string Read(ReadOnlySpan<byte> field)
    {
        var length = field.Length - (field.Length % 2);
        for (var i = 0; i < length; i += 2)
        {
            if (field[i] == 0 && field[i + 1] == 0)
            {
                return Encoding.Unicode.GetString(field[..i]);
            }
        }

        return Encoding.Unicode.GetString(field[..length]);
    }
}
