using System.Collections.Generic;

namespace Panopticon.FileFormats.Pack;

public enum PackDiagnosticKind
{
    MissingDependency,
    DependencyCycle,
}

/// <summary>
/// A load-order problem found while ordering PFH0 dependencies. <see cref="PackName"/> is the file name of
/// the pack that reports it; <see cref="DependencyNames"/> lists the missing dependency or the cycle members
/// in name order.
/// </summary>
public sealed record PackDiagnostic(
    PackDiagnosticKind Kind,
    string PackName,
    IReadOnlyList<string> DependencyNames,
    string Message);
