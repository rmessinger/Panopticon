using System;

namespace Panopticon.Geospatial.Pipeline.GenerationPlanning;

/// <summary>
/// Thresholds for edge extension. Both values are positive and finite.
/// </summary>
public sealed record EdgeExtensionOptions
{
    /// <summary>Default <see cref="VeryLargeAreaSquareMeters"/>.</summary>
    public const double DefaultVeryLargeAreaSquareMeters = 1000d;

    /// <summary>Default <see cref="MaxExtensionMeters"/>.</summary>
    public const double DefaultMaxExtensionMeters = 150d;

    /// <summary>
    /// Constructs the options, rejecting any value that is not a positive finite number.
    /// </summary>
    public EdgeExtensionOptions(
        double veryLargeAreaSquareMeters = DefaultVeryLargeAreaSquareMeters,
        double maxExtensionMeters = DefaultMaxExtensionMeters)
    {
        if (!IsPositiveFinite(veryLargeAreaSquareMeters))
        {
            throw new ArgumentOutOfRangeException(
                nameof(veryLargeAreaSquareMeters),
                veryLargeAreaSquareMeters,
                "The very-large area threshold must be a positive finite number of square meters.");
        }

        if (!IsPositiveFinite(maxExtensionMeters))
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxExtensionMeters),
                maxExtensionMeters,
                "The maximum edge extension must be a positive finite number of meters.");
        }

        VeryLargeAreaSquareMeters = veryLargeAreaSquareMeters;
        MaxExtensionMeters = maxExtensionMeters;
    }

    /// <summary>A building is very large when its unclipped projected area is at least this value.</summary>
    public double VeryLargeAreaSquareMeters { get; }

    /// <summary>Largest outward offset searched per edge. Offsets are whole lattice steps not exceeding this value.</summary>
    public double MaxExtensionMeters { get; }

    private static bool IsPositiveFinite(double value) => double.IsFinite(value) && value > 0d;
}
