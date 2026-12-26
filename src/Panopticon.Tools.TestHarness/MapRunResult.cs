using System.Collections.Generic;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Result of one <c>--run-map</c> run: what ran, which providers hosted it, and what the session
/// reached. Serialized to stdout and to the <c>--output</c> file with camelCase property names.
/// </summary>
internal sealed record MapRunResult(
    string Map,
    string RulesHost,
    string? MapSource,
    IReadOnlyList<string> ModelSources,
    int Frames,
    uint FinalFrame,
    int ObjectCount,
    string? Capture);
