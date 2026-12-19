namespace Panopticon.Terrain;

/// <summary>Decides whether a lattice vertex may receive ejecta from a stamp. A rejected vertex leaves the deposit normalisation, so its share goes to the remaining vertices.</summary>
public interface ITerrainDepositFilter
{
    bool CanDeposit(int x, int y);
}
