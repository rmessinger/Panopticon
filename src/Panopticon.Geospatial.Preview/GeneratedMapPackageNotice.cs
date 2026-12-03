using System;
using System.Collections.Generic;
using System.Linq;

namespace Panopticon.Geospatial.Preview;

/// <summary>
/// One converter diagnostic together with the source stable IDs it concerns; the list is
/// empty when the diagnostic concerns no specific feature. The converter produces notices
/// structurally, without parsing diagnostic text. <see cref="Message"/> is the same text
/// the CLI prints after the code.
/// </summary>
public sealed record GeneratedMapPackageNotice(string Code, string Message, IReadOnlyList<string>? SourceStableIds = null)
{
    public string Code { get; } = RequireNonEmpty(Code);

    public string Message { get; } = RequireNonEmpty(Message);

    public IReadOnlyList<string> SourceStableIds { get; } = SourceStableIds?.ToArray() ?? [];

    private static string RequireNonEmpty(string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        return value;
    }
}
