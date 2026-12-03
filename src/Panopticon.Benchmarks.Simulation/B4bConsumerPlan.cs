using System.Collections.Generic;
using Panopticon.Geospatial.Preview;

namespace Panopticon.Benchmarks.Simulation;

/// <summary>
/// Plan for one b1.b4b-import consumer run: the import manifest plus the package options
/// forwarded to every repeat. At least two repeats are required so stage summaries can report
/// a sample variance.
/// </summary>
/// <param name="ManifestPath">Path to the geospatial import manifest; must not be blank.</param>
/// <param name="MapName">Optional map name forwarded to each import.</param>
/// <param name="TextureMap">Optional texture map forwarded to each import.</param>
/// <param name="SkirmishSlots">Optional skirmish slots forwarded to each import.</param>
/// <param name="Repeats">Number of end-to-end import repeats; at least 2.</param>
public sealed record B4bConsumerPlan(
    string ManifestPath,
    string? MapName = null,
    PreviewTextureMap? TextureMap = null,
    IReadOnlyList<GeneratedMapSkirmishSlot>? SkirmishSlots = null,
    int Repeats = 3);
