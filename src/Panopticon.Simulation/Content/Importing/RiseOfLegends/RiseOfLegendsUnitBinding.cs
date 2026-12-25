#nullable enable

using System.Collections.Generic;

namespace Panopticon.Content.Importing.RiseOfLegends;

/// <summary>
/// One texture reference of a resolved UNIT: the unit_materials.xml role
/// (diffusemap, normalmap, or teamcolormap; other roles are ignored) and the
/// resolved install-relative path per the catalog's art/units rule.
/// </summary>
/// <param name="Role">Lowercase unit_materials.xml role.</param>
/// <param name="Path">Resolved install-relative path with forward slashes.</param>
internal sealed record RiseOfLegendsUnitTexture(string Role, string Path);

/// <summary>
/// Immutable binding of one UNIT row from <c>unit_graphics.xml</c>: the LOD 0
/// model path (normalized from the doubled-backslash XML form), the referenced
/// material name, the invariant scale, and every kept texture role resolved to
/// an install-relative path. Existence is not checked here; a missing file
/// surfaces as a texture_missing diagnostic at import.
/// </summary>
/// <param name="UnitKey">UNIT type from the XML; identity is the key, not the display form.</param>
/// <param name="ModelPath">Normalized LOD 0 model path from the XML.</param>
/// <param name="MaterialName">Referenced unit_materials.xml material, null when the UNIT has no PATH material.</param>
/// <param name="Scale">Scale parsed with CultureInfo.InvariantCulture, 1 when the attribute is absent.</param>
/// <param name="Textures">Kept texture roles in XML order, empty when the material is missing.</param>
internal sealed record RiseOfLegendsUnitBinding(
    string UnitKey,
    string ModelPath,
    string? MaterialName,
    float Scale,
    IReadOnlyList<RiseOfLegendsUnitTexture> Textures);

/// <summary>
/// Result of resolving one UNIT: the binding (null only when the unit row
/// itself is unusable), plus the classified diagnostics raised while resolving
/// it.
/// </summary>
internal sealed record RiseOfLegendsUnitResolveResult(
    string UnitKey,
    RiseOfLegendsUnitBinding? Binding,
    ExternalImportDiagnostics Diagnostics);
