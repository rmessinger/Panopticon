#nullable enable

using Veldrid;

namespace Panopticon.Content.Importing.Units.Materialization;

/// <summary>
/// Supplies the fixed-function textures an imported source's models name by their bare source name.
/// Each supplied texture is registered under its source namespace, so two sources that name a texture
/// the same way never share one. A name the provider cannot supply leaves the material untextured.
/// </summary>
internal interface IImportedTextureProvider
{
    /// <summary>True when <see cref="Create"/> can supply the texture for this bare source name.</summary>
    bool Exists(string name);

    /// <summary>Creates the GPU texture. The caller owns the result through its texture asset.</summary>
    Texture Create(GraphicsDevice device, string name);
}
