#nullable enable

namespace Panopticon.Content.Importing.Maps;

/// <summary>Binds one building material variant to a texture file by name. Tint multipliers are sRGB-authored and applied after lighting; ambient fraction scales ambient response relative to diffuse response.</summary>
public sealed record BuildingTextureBinding(int MaterialVariant, string Texture, double TintRed, double TintGreen, double TintBlue, double AmbientFraction);
