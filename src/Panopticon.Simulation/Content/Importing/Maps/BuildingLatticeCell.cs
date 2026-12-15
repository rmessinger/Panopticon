#nullable enable

namespace Panopticon.Content.Importing.Maps;

/// <summary>Global terrain lattice cell index: the square [X * spacing, (X + 1) * spacing] by [Y * spacing, (Y + 1) * spacing] in game units.</summary>
public sealed record BuildingLatticeCell(int X, int Y);
