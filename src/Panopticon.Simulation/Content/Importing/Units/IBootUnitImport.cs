#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.Units.Materialization;

namespace Panopticon.Content.Importing.Units;

public interface IBootUnitImport
{
    UnitContentStaging Staging { get; }
    BootUnitImportReport Run(AssetStore store);
}

public sealed record BootUnitImportReport(
    UnitContentSet Set,
    IReadOnlyList<ImportDiagnostic> Diagnostics,
    PublishedUnitContent? Published)
{
    public bool Succeeded => Published is not null && !Diagnostics.Any(d => d.IsError);

    public IEnumerable<ImportDiagnostic> Errors => Diagnostics.Where(d => d.IsError);

    public void ThrowIfFailed()
    {
        if (!Succeeded)
        {
            throw new InvalidOperationException(
                $"Boot unit import from '{Set.Source.Id}' failed with {Errors.Count()} errors:{Environment.NewLine}{string.Join(Environment.NewLine, Errors.Take(20))}");
        }
    }
}
