#nullable enable

namespace Panopticon.Content.Importing.MapSources.Package;

/// <summary>Reference from buildings.json to the building structure sidecar: its package path, byte length, and SHA-256.</summary>
public sealed record MapPackageBuildingStructureReference(string Path, long ByteLength, string Sha256);
