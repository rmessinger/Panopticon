#nullable enable

using System.Collections.Generic;

namespace Panopticon.Content.Importing.RiseOfLegends;

/// <summary>
/// One SKELETON <c>EXISTREF</c> resource of a UNIT LOD row from
/// <c>unit_graphics.xml</c>: the attachment point and the referenced resource.
/// The join to <c>unit_skeletons.xml</c> Exist events happens by name later;
/// the catalog records both sides.
/// </summary>
/// <param name="Type">EXISTREF type attribute (shipped rows carry Ammo).</param>
/// <param name="Name">Attachment point name matched by Exist event ref values.</param>
/// <param name="RefName">Referenced model resource name; existence is not checked.</param>
internal sealed record RiseOfLegendsExistRef(string Type, string Name, string RefName);

/// <summary>
/// One <c>unit_skeletons.xml</c> EVENT with <c>event_type="Exist"</c>: the
/// named node the referenced EXISTREF resource attaches to and the start/end
/// window. Other EVENT and GAMEEVENT types stay deferred and never become
/// attachments.
/// </summary>
/// <param name="Node">Attachment node name from the XML (for example "grip0 $$$").</param>
/// <param name="Ref">EXISTREF name joined by name, not validated here.</param>
/// <param name="Start">Start of the attachment window.</param>
/// <param name="End">End of the attachment window.</param>
internal sealed record RiseOfLegendsExistAttachment(string Node, string Ref, int Start, int End);

/// <summary>
/// One weighted ANIM choice of a STANCEANIM: the normalized clip path, the
/// selection weight (default 1), the loop count (default 1), and the Exist
/// attachments carried by the ANIM's events. The path is recorded as parsed;
/// existence is never probed and a missing clip stays the selected record.
/// </summary>
/// <param name="AnimationPath">Normalized install-relative .bha path with forward slashes.</param>
/// <param name="Weight">Invariant-culture parsed weight; non-negative and finite.</param>
/// <param name="Loops">Loop count parsed with CultureInfo.InvariantCulture.</param>
/// <param name="Attachments">Exist event attachments in XML order.</param>
internal sealed record RiseOfLegendsStanceChoice(
    string AnimationPath,
    double Weight,
    int Loops,
    IReadOnlyList<RiseOfLegendsExistAttachment> Attachments);

/// <summary>
/// One STANCEANIM row of a <c>unit_skeletons.xml</c> skeleton: the stance name
/// and its weighted ANIM choices in XML order. An empty choice list or an
/// all-zero weight total fails explicitly at selection.
/// </summary>
/// <param name="Name">Stance anim attribute (Idle, Walk, ...); matched case-insensitively.</param>
/// <param name="Choices">ANIM choices in XML order, including zero-weight entries.</param>
internal sealed record RiseOfLegendsStance(string Name, IReadOnlyList<RiseOfLegendsStanceChoice> Choices);

/// <summary>
/// One LOD level of a UNIT row: the normalized model path, the referenced
/// material name, that material's resolved textures, and the LOD's own
/// SKELETON name with its EXISTREF resources.
/// </summary>
/// <param name="Level">LOD level; direct UNIT children are level 0.</param>
/// <param name="ModelPath">Normalized model path from the XML.</param>
/// <param name="MaterialName">Referenced unit_materials.xml material, null when absent.</param>
/// <param name="Textures">Kept texture roles in XML order, resolved for this LOD's model directory.</param>
/// <param name="SkeletonName">SKELETON name attribute, null when the LOD names none.</param>
/// <param name="ExistRefs">EXISTREF resources in XML order.</param>
internal sealed record RiseOfLegendsUnitLod(
    int Level,
    string ModelPath,
    string? MaterialName,
    IReadOnlyList<RiseOfLegendsUnitTexture> Textures,
    string? SkeletonName,
    IReadOnlyList<RiseOfLegendsExistRef> ExistRefs);
