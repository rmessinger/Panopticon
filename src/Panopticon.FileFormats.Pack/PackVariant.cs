using System;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// Pack header layouts keyed by their 4-byte magic. Only <see cref="Pfhs"/> is parsed;
/// <see cref="Pfh0"/> and <see cref="Pfh5"/> are reserved slots for later layouts.
/// </summary>
public enum PackVariant
{
    Pfhs,
    Pfh0,
    Pfh5,
}

internal static class PackVariantMagic
{
    public static bool TryIdentify(ReadOnlySpan<byte> magic, out PackVariant variant)
    {
        if (magic.SequenceEqual("PFHs"u8))
        {
            variant = PackVariant.Pfhs;
            return true;
        }

        if (magic.SequenceEqual("PFH0"u8))
        {
            variant = PackVariant.Pfh0;
            return true;
        }

        if (magic.SequenceEqual("PFH5"u8))
        {
            variant = PackVariant.Pfh5;
            return true;
        }

        variant = default;
        return false;
    }
}
