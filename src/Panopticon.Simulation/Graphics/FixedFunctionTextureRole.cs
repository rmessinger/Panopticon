using Panopticon.Content.Loaders;

namespace Panopticon.Graphics;

/// <summary>
/// Chooses the texture role used to load a fixed-function material texture. Cutout variants
/// rebuild mips to preserve alpha coverage; opaque variants keep RGB intact in mips when the
/// authored alpha is unused data; everything else uses the plain role.
/// </summary>
internal static class FixedFunctionTextureRole
{
    /// <summary>
    /// Returns <see cref="OnDemandTextureLoader.CutoutRole"/> for alpha-tested materials in coverage
    /// mode (regardless of blend), <see cref="OnDemandTextureLoader.OpaqueRole"/> for materials that
    /// neither alpha-test nor blend, and <see cref="string.Empty"/> otherwise.
    /// </summary>
    internal static string Select(bool alphaTest, bool blendEnabled, bool coverageMode)
    {
        if (alphaTest && coverageMode)
        {
            return OnDemandTextureLoader.CutoutRole;
        }

        if (!alphaTest && !blendEnabled)
        {
            return OnDemandTextureLoader.OpaqueRole;
        }

        return string.Empty;
    }
}
