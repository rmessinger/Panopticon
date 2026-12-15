#nullable enable

using System;
using Panopticon.Content.Importing.Maps;
using Panopticon.Geospatial.Grid;

namespace Panopticon.Geospatial.Preview;

// Storey and cell layout of one generated building. The nominal storey height is rounded to a whole storey count and the
// building height is then divided evenly, so storey heights always span exactly [BaseZ, EaveZ].
internal sealed class BuildingStoreyLayout
{
    internal const double NominalStoreyMeters = 3d;

    internal const double CellSizeGameUnits = BuildingStructure.LatticeCellsPerCellAxis * ChunkLayout.SampleSpacingGameUnits;

    public BuildingStoreyLayout(double baseZ, double eaveZ, double metersPerGameUnit, double verticalExaggeration)
    {
        var nominal = NominalStoreyMeters / metersPerGameUnit * verticalExaggeration;
        BaseZ = baseZ;
        EaveZ = eaveZ;
        StoreyCount = Math.Max(1, (int)Math.Round((eaveZ - baseZ) / nominal));
        StoreyHeight = (eaveZ - baseZ) / StoreyCount;
    }

    public double BaseZ { get; }

    public double EaveZ { get; }

    public int StoreyCount { get; }

    public double StoreyHeight { get; }

    /// <summary>Bottom height of storey s; storey StoreyCount is the roof level at EaveZ.</summary>
    public double LevelZ(int storey) => storey == StoreyCount ? EaveZ : storey == 0 ? BaseZ : BaseZ + (storey * StoreyHeight);

    /// <summary>Storey containing height z, clamped to 0 to StoreyCount - 1.</summary>
    public int StoreyAt(double z) => (int)Math.Clamp(Math.Floor((z - BaseZ) / StoreyHeight), 0d, StoreyCount - 1d);
}
