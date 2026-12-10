using System.Collections.Generic;

namespace Panopticon.Geospatial.Preview;

/// <summary>Counts of placed kit details and placement skips.</summary>
public sealed record GeneratedBuildingKitPlacementSummary(int Doors, int Windows, int Chimneys, int Triangles, IReadOnlyDictionary<string, int> DoorSkips, IReadOnlyDictionary<string, int> WindowSkips, IReadOnlyDictionary<string, int> ChimneySkips);
