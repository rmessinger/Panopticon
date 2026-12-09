#nullable enable

using Panopticon.Content.Importing.Maps;

namespace Panopticon.Content.Importing.MapSources.Package;

public sealed record MapPackageBuildingTextureBinding(int MaterialVariant, string Texture, double TintRed, double TintGreen, double TintBlue, double AmbientFraction)
{
    public static MapPackageBuildingTextureBinding FromModel(BuildingTextureBinding binding) =>
        new(binding.MaterialVariant, binding.Texture, binding.TintRed, binding.TintGreen, binding.TintBlue, binding.AmbientFraction);

    public BuildingTextureBinding ToModel() =>
        new(MaterialVariant, Texture, TintRed, TintGreen, TintBlue, AmbientFraction);
}
