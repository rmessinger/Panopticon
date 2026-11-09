#nullable enable

using System.Collections.Generic;
using Panopticon.Content.Importing.Maps;
using Panopticon.Data.Map;

namespace Panopticon.Content.Importing.MapSources;

/// <summary>
/// The waypoints a package save derives from the editor model: the starred waypoint objects of
/// ObjectsList, with positional stable IDs over the enumeration order. Manifest waypoints equal
/// to an object-derived waypoint are the package's own re-emissions, not retained content.
/// </summary>
internal static class ObjectDerivedWaypoints
{
    private const string StableIdPrefix = "wp-";

    private const string NameProperty = "waypointName";

    public static IReadOnlyList<Waypoint> FromMapFile(MapFile mapFile)
    {
        // Named waypoints are the starred waypoint objects in ObjectsList; the WaypointsList section
        // itself carries only path start and end IDs and is retained opaque. Legacy waypoint names are
        // not unique, so stable IDs are positional over the waypoint enumeration order.
        var waypoints = new List<Waypoint>();

        foreach (var mapObject in mapFile.ObjectsList?.Objects ?? [])
        {
            if (mapObject.TypeName != Panopticon.Scripting.Waypoint.ObjectTypeName)
            {
                continue;
            }

            if (mapObject.Properties.GetPropOrNull(NameProperty)?.Value is not string name)
            {
                continue;
            }

            var legacyPosition = mapObject.LegacyPosition;
            waypoints.Add(new Waypoint(
                $"{StableIdPrefix}{waypoints.Count}",
                name,
                new MapQuantity(legacyPosition.X, MapQuantityUnit.GameUnit, MapQuantityFrame.LegacyEngineXy),
                new MapQuantity(legacyPosition.Y, MapQuantityUnit.GameUnit, MapQuantityFrame.LegacyEngineXy),
                new MapQuantity(legacyPosition.Z, MapQuantityUnit.GameUnit, MapQuantityFrame.LegacyEngineZ)));
        }

        return waypoints;
    }
}
