namespace Panopticon.FileFormats.Pack;

/// <summary>
/// Storage type of a Total War DB table column. All multi-byte values are little-endian.
/// </summary>
public enum DbColumnType
{
    /// <summary>One byte: 0 is false, 1 is true. Any other value is invalid.</summary>
    Boolean,

    /// <summary>Four bytes, signed 32-bit integer.</summary>
    Int32,

    /// <summary>Four bytes, IEEE 754 single-precision float.</summary>
    Single,

    /// <summary>Two-byte little-endian byte count, then that many UTF-8 bytes.</summary>
    StringU8,

    /// <summary>Two-byte length (character count), then that many UTF-16 code units.</summary>
    StringU16,

    /// <summary>One flag byte (0 is null, 1 is present), then a <see cref="StringU8"/> when present. Any other flag is invalid.</summary>
    OptionalStringU8,

    /// <summary>One flag byte (0 is null, 1 is present), then a <see cref="StringU16"/> when present. Any other flag is invalid.</summary>
    OptionalStringU16,

    /// <summary>Eight bytes, signed 64-bit integer.</summary>
    Int64,
}
