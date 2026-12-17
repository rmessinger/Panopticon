#nullable enable

using System;
using Panopticon.Content.Importing.Maps;

namespace Panopticon.Simulation.GeneratedBuildings;

/// <summary>
/// Garrison capacity of a generated building, from its footprint area and height. Buildings with no capacity are not garrisonable.
/// </summary>
internal static class GeneratedBuildingGarrisonPolicy
{
    /// <summary>Height of one storey in meters, used to count storeys from the building height.</summary>
    public const double StoreyHeightMeters = 3.5;

    /// <summary>Footprint area that yields one slot per storey.</summary>
    public const double SquareMetersPerSlot = 25.0;

    /// <summary>Footprint area below which a building is a shed and takes no occupants.</summary>
    public const double MinimumFootprintSquareMeters = 40.0;

    public const int MinimumSlots = 3;

    public const int MaximumSlots = 20;

    /// <summary>Slots for a building with the given footprint area (square meters) and height (meters). Zero when not garrisonable.</summary>
    public static int Capacity(double footprintSquareMeters, double heightMeters)
    {
        if (!(footprintSquareMeters >= MinimumFootprintSquareMeters))
        {
            return 0;
        }

        var storeys = Math.Max(1, (int)Math.Floor(heightMeters / StoreyHeightMeters));
        var slots = (int)Math.Floor(footprintSquareMeters * storeys / SquareMetersPerSlot);
        return Math.Clamp(slots, MinimumSlots, MaximumSlots);
    }

    /// <summary>Area of a footprint in square meters: polygons subtract their holes, multi-geometries sum their children.</summary>
    public static double FootprintArea(VectorGeometry geometry) => geometry switch
    {
        VectorPolygonGeometry polygon => RingArea(polygon.OuterRing) - SumOf(polygon.InnerRings, RingArea),
        VectorMultiGeometry multi => SumOf(multi.Geometries, FootprintArea),
        _ => 0.0,
    };

    // Shoelace formula. A closing point that repeats the first position contributes nothing.
    private static double RingArea(VectorRing ring)
    {
        var positions = ring.Positions;
        var twiceArea = 0.0;
        for (var i = 0; i < positions.Count; i++)
        {
            var a = positions[i];
            var b = positions[(i + 1) % positions.Count];
            twiceArea += (a.X * b.Y) - (b.X * a.Y);
        }

        return Math.Abs(twiceArea) * 0.5;
    }

    private static double SumOf<T>(System.Collections.Generic.IEnumerable<T> items, Func<T, double> measure)
    {
        var total = 0.0;
        foreach (var item in items)
        {
            total += measure(item);
        }

        return total;
    }
}
