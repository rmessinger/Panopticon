#nullable enable

using Panopticon.Content.Importing.Maps;

namespace Panopticon.Content.Importing.MapSources.Package;

public sealed record MapPackageBuildingTextureBinding(int MaterialVariant, string Texture, double TileSizeMeters)
{
    public static MapPackageBuildingTextureBinding FromModel(BuildingTextureBinding binding) =>
        new(binding.MaterialVariant, binding.Texture, binding.TileSizeMeters);

    public BuildingTextureBinding ToModel() =>
        new(MaterialVariant, Texture, TileSizeMeters);
}
