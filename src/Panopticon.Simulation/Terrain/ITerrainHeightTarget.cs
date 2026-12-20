namespace Panopticon.Terrain;

/// <summary>Lattice height storage that terrain deformation writes composed heights into.</summary>
public interface ITerrainHeightTarget
{
    float GetHeight(int x, int y);

    void SetHeight(int x, int y, float value);
}
