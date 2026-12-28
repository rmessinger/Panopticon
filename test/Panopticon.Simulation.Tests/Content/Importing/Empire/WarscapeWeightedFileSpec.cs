using System;
using System.Collections.Generic;
using System.Numerics;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// One synthetic <c>.variant_weighted_mesh</c>. The count and trailing-byte fields write values the file does not hold
/// so corrupt-input tests can state a defect directly.
/// </summary>
internal sealed class WarscapeWeightedFileSpec
{
    /// <summary>False writes the headerless layout: no signature, version, or parameter tables.</summary>
    public bool Magic { get; init; } = true;

    public uint Version { get; init; } = 1;

    public IReadOnlyList<(string Name, float Value)> FloatParameters { get; init; } = Array.Empty<(string, float)>();

    public IReadOnlyList<(string Name, Vector4 Value)> VectorParameters { get; init; } = Array.Empty<(string, Vector4)>();

    public IReadOnlyList<WarscapeWeightedPartSpec> Parts { get; init; } = Array.Empty<WarscapeWeightedPartSpec>();

    public IReadOnlyList<WarscapeWeightedEquipmentSpec> Equipment { get; init; } = Array.Empty<WarscapeWeightedEquipmentSpec>();

    /// <summary>Written as the float parameter count when set.</summary>
    public uint? FloatCountField { get; init; }

    /// <summary>Written as the part count when set.</summary>
    public uint? PartCountField { get; init; }

    /// <summary>Appended after the equipment records.</summary>
    public byte[] TrailingBytes { get; init; } = Array.Empty<byte>();
}
