using Panopticon.Graphics.Shaders;

namespace Panopticon.Terrain.Overlays;

internal sealed record TerrainOverlayMesh(RoadShaderResources.RoadVertex[] Vertices, uint[] Indices);
