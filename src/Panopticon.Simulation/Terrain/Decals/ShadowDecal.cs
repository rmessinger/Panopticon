using System.Numerics;

namespace Panopticon.Terrain.Decals;

public sealed record ShadowDecal(int Id, string Texture, Vector2 Center, Vector2 HalfExtents);
