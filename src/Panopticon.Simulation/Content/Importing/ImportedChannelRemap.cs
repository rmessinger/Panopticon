#nullable enable

namespace Panopticon.Content.Importing;

/// <summary>
/// Channel rewrite applied to decoded RGBA8 texels before upload. Applied by
/// <see cref="ImportedChannelRemapApplier"/>; the source file is never modified.
/// </summary>
public enum ImportedChannelRemap
{
    /// <summary>Texels are uploaded as decoded.</summary>
    None,

    /// <summary>
    /// Normal map with X stored in alpha and Y in green. Z is reconstructed into blue and the result is
    /// written as an RGB tangent-space normal with alpha 255.
    /// </summary>
    NormalXInAlphaYInGreen,

    /// <summary>Occlusion stored in alpha; copied into red for a shader that reads occlusion from R.</summary>
    OcclusionFromAlpha,

    /// <summary>Metalness stored in red; copied into blue for the metallic-roughness shader.</summary>
    MetallicFromRed,
}
