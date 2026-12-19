using System.Numerics;
using Panopticon.Mathematics;

namespace Panopticon.Terrain;

/// <summary>Paraboloid crater in world metres. Center is in world XY.</summary>
public readonly record struct TerrainDeformationStamp(Vector2 Center, float Radius, float Depth);

/// <summary>Lattice rectangle covering the changed vertices, and how many vertices changed.</summary>
public readonly record struct TerrainDeformationResult(Rectangle LatticeBounds, int ChangedVertices);

/// <summary>Tile coordinate in units of <see cref="TerrainDeltaTile.PointsPerAxis"/> lattice points.</summary>
public readonly record struct TerrainDeltaTileKey(int Tx, int Ty);
