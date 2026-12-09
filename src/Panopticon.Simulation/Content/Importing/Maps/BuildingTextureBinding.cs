#nullable enable

namespace Panopticon.Content.Importing.Maps;

/// <summary>Binds one building material variant to a texture file by name; TileSizeMeters is the world size of one tile along U, and the V size follows the image aspect.</summary>
public sealed record BuildingTextureBinding(int MaterialVariant, string Texture, double TileSizeMeters);
