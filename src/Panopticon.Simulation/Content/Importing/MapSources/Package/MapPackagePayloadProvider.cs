#nullable enable

using System;

namespace Panopticon.Content.Importing.MapSources.Package;

/// <summary>
/// Source of the layer and retained-section payloads staged by
/// <see cref="MapPackageDirectoryWriter"/>. Provided data must match the manifest
/// entries' declared byte lengths and digests; the writer verifies both after staging.
/// </summary>
public interface IMapPackagePayloadProvider
{
    /// <summary>Height samples for one heights layer entry, apron included.</summary>
    float[] GetHeights(MapPackageLayerEntry entry);

    /// <summary>Palette index bytes for one materials layer entry.</summary>
    byte[] GetMaterials(MapPackageLayerEntry entry);

    /// <summary>Raw flag bytes for one masks layer entry.</summary>
    byte[] GetMasks(MapPackageLayerEntry entry);

    /// <summary>Raw flag bytes for one baseline masks layer entry. Providers without baseline data cannot write such entries.</summary>
    byte[] GetBaselineMasks(MapPackageLayerEntry entry) => throw new NotSupportedException("This payload provider carries no baseline masks.");

    /// <summary>Raw RGBA8 pixel bytes for one imagery layer entry.</summary>
    byte[] GetImagery(MapPackageLayerEntry entry);

    /// <summary>Opaque bytes for one retained section entry.</summary>
    byte[] GetRetainedSection(MapPackageRetainedEntry entry);

    /// <summary>Raw UTF-8 text bytes for one companion member entry.</summary>
    byte[] GetCompanion(MapPackageCompanionEntry entry) => [];

    /// <summary>Canonical UTF-8 JSON bytes for the vector layer entry.</summary>
    byte[] GetVectorLayer(MapPackageVectorLayerEntry entry) => [];

    /// <summary>Canonical UTF-8 JSON bytes for the building metadata entry.</summary>
    byte[] GetBuildingMetadata(MapPackageBuildingsEntry entry) => [];

    /// <summary>PBM1 binary bytes for one building mesh chunk entry.</summary>
    byte[] GetBuildingMesh(MapPackageBuildingMeshEntry entry) => [];

    /// <summary>Binary PBS1 bytes of the building structure sidecar; empty when no building carries structure.</summary>
    byte[] GetBuildingStructure() => [];

    /// <summary>Returns the bytes for a building texture member.</summary>
    byte[] GetBuildingTexture(MapPackageBuildingTextureEntry entry) => [];
}
