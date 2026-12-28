using System.Collections.Generic;
using System.Numerics;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// One synthetic weighted vertex. <see cref="InfluenceCountField"/> overrides the written influence count, and
/// <see cref="Tail"/> is the 16 bytes after the influences (zero in the installed files).
/// </summary>
internal sealed class WarscapeWeightedVertexSpec
{
    public Vector2 TextureCoordinates { get; init; } = Vector2.Zero;

    public Vector3 VectorA { get; init; } = new(0.1f, 0.2f, 0.3f);

    public Vector3 VectorB { get; init; } = new(0.4f, 0.5f, 0.6f);

    public IReadOnlyList<WarscapeWeightedInfluenceSpec> Influences { get; init; } =
        [new WarscapeWeightedInfluenceSpec(0, Vector3.Zero, Vector3.UnitZ, 1f)];

    public uint? InfluenceCountField { get; init; }

    public byte[] Tail { get; init; } = new byte[16];
}

/// <summary>One synthetic influence record: joint, local position, local normal, weight.</summary>
internal sealed record WarscapeWeightedInfluenceSpec(uint Joint, Vector3 Position, Vector3 Normal, float Weight);
