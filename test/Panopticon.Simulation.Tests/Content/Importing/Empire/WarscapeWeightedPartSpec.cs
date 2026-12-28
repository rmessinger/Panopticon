using System;
using System.Collections.Generic;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// One synthetic part. The table overrides write the part-table counts, and the field overrides write the counts that
/// precede the vertex and index blocks. Either can differ from the data that follows.
/// </summary>
internal sealed record WarscapeWeightedPartSpec
{
    public string Name { get; init; } = "part";

    public IReadOnlyList<WarscapeWeightedVertexSpec> Vertices { get; init; } = Array.Empty<WarscapeWeightedVertexSpec>();

    public IReadOnlyList<uint> Indices { get; init; } = Array.Empty<uint>();

    public uint? TableVertexCount { get; init; }

    public uint? TableIndexCount { get; init; }

    public uint? VertexCountField { get; init; }

    public uint? IndexCountField { get; init; }
}
