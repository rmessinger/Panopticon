#nullable enable

namespace Panopticon.Content.Importing.Maps;

/// <summary>One building texture-set file. RGBA8 bytes store top-row-first raw pixels; other encodings store opaque UTF-8 data, preserved verbatim for re-save.</summary>
public sealed record BuildingTextureFile(string Name, string Path, string Encoding, int Width, int Height, byte[] Bytes);
