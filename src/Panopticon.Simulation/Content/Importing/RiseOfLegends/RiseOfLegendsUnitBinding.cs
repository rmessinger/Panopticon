#nullable enable

using System.Collections.Generic;
using System.IO;
using System.Linq;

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
/// an install-relative path. The binding also carries every parsed LOD level
/// with its own model, material, textures, skeleton name, and EXISTREF
/// resources, plus the stances joined from <c>unit_skeletons.xml</c> by the
/// LOD 0 skeleton name. ModelPath, MaterialName, Textures, and ExistRefs view
/// LOD 0 until <see cref="SelectLod"/> switches them. Existence is not checked
/// here; a missing file surfaces as a texture_missing diagnostic at import.
/// </summary>
/// <param name="UnitKey">UNIT type from the XML; identity is the key, not the display form.</param>
/// <param name="ModelPath">Normalized LOD 0 model path from the XML.</param>
/// <param name="MaterialName">Referenced unit_materials.xml material, null when the UNIT has no PATH material.</param>
/// <param name="Scale">Scale parsed with CultureInfo.InvariantCulture, 1 when the attribute is absent.</param>
/// <param name="Textures">Kept LOD 0 texture roles in XML order, empty when the material is missing.</param>
internal sealed record RiseOfLegendsUnitBinding(
    string UnitKey,
    string ModelPath,
    string? MaterialName,
    float Scale,
    IReadOnlyList<RiseOfLegendsUnitTexture> Textures)
{
    /// <summary>The LOD 0 SKELETON name from unit_graphics.xml, null when the UNIT names none.</summary>
    public string? SkeletonName { get; init; }

    /// <summary>EXISTREF resources of the viewed LOD level, empty when it declares none.</summary>
    public IReadOnlyList<RiseOfLegendsExistRef> ExistRefs { get; init; } = [];

    /// <summary>Every parsed LOD level in XML order, LOD 0 first.</summary>
    public IReadOnlyList<RiseOfLegendsUnitLod> Lods { get; init; } = [];

    /// <summary>Stances joined from unit_skeletons.xml by the LOD 0 skeleton name, XML order.</summary>
    public IReadOnlyList<RiseOfLegendsStance> Stances { get; init; } = [];

    /// <summary>
    /// Returns an equivalent binding viewing the named LOD level: the model
    /// path, material name, textures, and EXISTREF resources come from that
    /// level while the unit key, scale, skeleton name, all LODs, and stances
    /// are retained. Throws <see cref="InvalidDataException"/> naming the unit
    /// for a level the UNIT does not declare.
    /// </summary>
    public RiseOfLegendsUnitBinding SelectLod(int level)
    {
        var lod = Lods.FirstOrDefault(candidate => candidate.Level == level)
            ?? throw new InvalidDataException($"Rise of Legends unit '{UnitKey}' declares no LOD level {level}.");
        return this with
        {
            ModelPath = lod.ModelPath,
            MaterialName = lod.MaterialName,
            Textures = lod.Textures,
            ExistRefs = lod.ExistRefs,
        };
    }
}

/// <summary>
/// Result of resolving one UNIT: the binding (null only when the unit row
/// itself is unusable), plus the classified diagnostics raised while resolving
/// it.
/// </summary>
internal sealed record RiseOfLegendsUnitResolveResult(
    string UnitKey,
    RiseOfLegendsUnitBinding? Binding,
    ExternalImportDiagnostics Diagnostics);
