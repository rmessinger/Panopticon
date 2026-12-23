using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Panopticon.Geospatial.Pipeline.GenerationPlanning;

namespace Panopticon.Geospatial.Pipeline;

/// <summary>
/// Options for one import run. Defaults preserve existing outputs (no force) and use the
/// standard <see cref="GeospatialImportLimits"/>. The staged validator list is copied in
/// declared order; validators run in that order during staged validation.
/// </summary>
public sealed record GeoImportOptions
{
    public GeoImportOptions(
        bool force = false,
        GeospatialImportLimits? limits = null,
        IEnumerable<IStagedPayloadValidator>? stagedValidators = null,
        string? imageryCacheDirectory = null,
        EdgeExtensionOptions? edgeExtension = null)
    {
        Limits = limits ?? new GeospatialImportLimits();
        if (imageryCacheDirectory is not null)
        {
            ArgumentException.ThrowIfNullOrEmpty(imageryCacheDirectory);
        }

        List<IStagedPayloadValidator> copiedValidators;
        if (stagedValidators is null)
        {
            copiedValidators = [];
        }
        else
        {
            copiedValidators = new List<IStagedPayloadValidator>();

            foreach (var validator in stagedValidators)
            {
                if (validator is null)
                {
                    throw new ArgumentException("Staged validators must not be null.", nameof(stagedValidators));
                }

                copiedValidators.Add(validator);
            }
        }

        Force = force;
        ImageryCacheDirectory = imageryCacheDirectory;
        EdgeExtension = edgeExtension;
        StagedValidators = new ReadOnlyCollection<IStagedPayloadValidator>(copiedValidators);
    }

    /// <summary>
    /// When true, an existing destination is retained as a unique sibling backup after a
    /// successful replacement. Without force, an existing destination is an error that
    /// leaves the destination unchanged.
    /// </summary>
    public bool Force { get; }

    public GeospatialImportLimits Limits { get; }

    /// <summary>Optional directory for input-keyed encoded imagery chunks.</summary>
    public string? ImageryCacheDirectory { get; }

    /// <summary>
    /// Opt-in large-building edge extension. Null, the default, leaves the grid and its
    /// diagnostics unchanged.
    /// </summary>
    public EdgeExtensionOptions? EdgeExtension { get; }

    /// <summary>Copied ordered staged validators; empty when none are declared.</summary>
    public IReadOnlyList<IStagedPayloadValidator> StagedValidators { get; }
}
