#nullable enable

namespace Panopticon.Content.Importing.MapSources.Package;

public sealed record MapPackageBuildingTextureEntry(string Name, string Path, string Encoding, int Width, int Height, long ByteLength, string Sha256);
