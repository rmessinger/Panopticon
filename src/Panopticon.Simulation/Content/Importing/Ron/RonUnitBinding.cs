#nullable enable

using System.Collections.Generic;

namespace Panopticon.Content.Importing.Ron;

/// <summary>
/// Immutable binding of one UNIT row from <c>unit_graphics.xml</c>: normalized XML paths plus the
/// actual install-relative paths where the asset index found them (null while unresolved),
/// invariant scale, the referenced skeleton record, every <c>CHAR_*</c> animation slot, the
/// parsed bounding volumes, and the parsed event elements.
/// </summary>
/// <param name="UnitKey">UNIT name from the XML.</param>
/// <param name="ModelPath">Normalized model path from the XML.</param>
/// <param name="ResolvedModelPath">Actual install path of the model, null while unresolved.</param>
/// <param name="TexturePath">Normalized texture path from the XML.</param>
/// <param name="ResolvedTexturePath">Actual install path of the texture, null while unresolved.</param>
/// <param name="Scale">Scale parsed with <see cref="System.Globalization.CultureInfo.InvariantCulture"/>.</param>
/// <param name="Skeleton">Referenced <c>&lt;SKELETON&gt;</c> record, null for units without a skeleton attribute.</param>
/// <param name="Animations">Every <c>CHAR_*</c> slot in XML order, resolved or not.</param>
/// <param name="BoundingVolumes">Parsed <c>&lt;BOUNDINGVOLUMES&gt;</c>, null when the unit has none.</param>
/// <param name="Events">Direct <c>*EVENT</c> children in XML order, preserved but never played.</param>
internal sealed record RonUnitBinding(
    string UnitKey,
    string ModelPath,
    string? ResolvedModelPath,
    string TexturePath,
    string? ResolvedTexturePath,
    float Scale,
    RonSkeletonDefinition? Skeleton,
    IReadOnlyList<RonAnimSlotBinding> Animations,
    RonBoundingVolumes? BoundingVolumes,
    IReadOnlyList<RonEventDefinition> Events);

/// <summary>
/// One parsed <c>&lt;SKELETON&gt;</c> record. Paths stay normalized and are never resolved or
/// opened; C14 loads no skeleton payloads.
/// </summary>
internal sealed record RonSkeletonDefinition(string Name, string ModelPath, string TexturePath);

/// <summary>
/// One direct UNIT <c>&lt;ANIM name="CHAR_*" file="Symbolic Name"&gt;</c> slot.
/// </summary>
/// <param name="Slot">Slot name from the UNIT row (for example <c>CHAR_SLOG</c>).</param>
/// <param name="SymbolicName">Symbolic animation name naming an <c>anim_graphics.xml</c> row.</param>
/// <param name="ClipPath">Normalized clip path of the symbolic row, null while the row is missing or ambiguous.</param>
/// <param name="ResolvedClipPath">Actual install path of the clip, null while unresolved.</param>
internal sealed record RonAnimSlotBinding(
    string Slot,
    string SymbolicName,
    string? ClipPath,
    string? ResolvedClipPath);

/// <summary>
/// Parsed <c>&lt;BOUNDINGVOLUMES&gt;</c> children: every SPHERE and BOX child in document order.
/// An empty container yields empty lists, retaining its presence. Preservation only, no semantics.
/// </summary>
internal sealed record RonBoundingVolumes(
    IReadOnlyList<RonBoundingSphere> Spheres,
    IReadOnlyList<RonBoundingBox> Boxes);

/// <summary>Parsed <c>&lt;SPHERE x y z rad&gt;</c> values, invariant culture.</summary>
internal sealed record RonBoundingSphere(float X, float Y, float Z, float Radius);

/// <summary>Parsed <c>&lt;BOX x y z x_width y_width z_width&gt;</c> values, invariant culture.</summary>
internal sealed record RonBoundingBox(float X, float Y, float Z, float XWidth, float YWidth, float ZWidth);

/// <summary>
/// One direct UNIT <c>*EVENT</c> child: its kind (the source element name), every source
/// attribute verbatim, and starttime/endtime as invariant numbers where present. Events are
/// retained for later use and are never played.
/// </summary>
internal sealed record RonEventDefinition(
    string Kind,
    float? StartTime,
    float? EndTime,
    IReadOnlyDictionary<string, string> Attributes);

/// <summary>
/// Result of resolving one UNIT: the binding (null only when the unit row itself is malformed),
/// plus the classified diagnostics raised while resolving it.
/// </summary>
internal sealed record RonUnitResolveResult(
    string UnitKey,
    RonUnitBinding? Binding,
    ExternalImportDiagnostics Diagnostics);
