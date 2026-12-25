#nullable enable

using System;
using System.Linq;

namespace Panopticon.Content.Importing.RiseOfLegends;

/// <summary>
/// Resolves one <c>unit_skeletons.xml</c> Exist attachment of a stance choice
/// into its production record: the LOD binding's Ammo EXISTREF entry joined by
/// the event's ref, the AMMO row joined by the EXISTREF's ref_name, and the
/// millisecond window classification. Every failure is a classified
/// diagnostic and returns null: never a substitute resource, never more than
/// one reason per attachment.
/// </summary>
/// <remarks>
/// Window rule (inferred from the corpus: 13100 of 13150 other events start
/// within their clip's millisecond duration, and the musket events span
/// 0..5000 ms over 4.367 s and 0.700 s clips): Exist windows are
/// milliseconds, and an attachment is drawn only when it covers the whole
/// clip, that is start == 0 and end at or past the clip duration in ms. Any
/// other window is unresolved and never guessed into a partial gate.
/// </remarks>
internal static class RiseOfLegendsAttachmentResolver
{
    public const string ExistRefMissingReason = "existref_missing";
    public const string WindowUnresolvedReason = "attachment_window_unresolved";

    private const string AmmoRefType = "Ammo";

    /// <summary>
    /// Resolves one attachment of a resolved unit binding. A ref with no Ammo
    /// EXISTREF entry diagnoses <see cref="ExistRefMissingReason"/>; a
    /// ref_name with no AMMO row is diagnosed by the catalog; a window that
    /// does not cover the clip diagnoses <see cref="WindowUnresolvedReason"/>.
    /// The path and unit key flow into the diagnostics entries unchanged.
    /// </summary>
    public static RiseOfLegendsResolvedAttachment? ResolveAttachment(
        RiseOfLegendsUnitBinding binding,
        RiseOfLegendsExistAttachment attachment,
        RiseOfLegendsAmmoCatalog ammoCatalog,
        double clipDurationSeconds,
        ExternalImportDiagnostics? diagnostics = null,
        string? path = null,
        string? unitKey = null)
    {
        ArgumentNullException.ThrowIfNull(binding);

        ArgumentNullException.ThrowIfNull(attachment);

        ArgumentNullException.ThrowIfNull(ammoCatalog);

        path ??= binding.ModelPath;
        unitKey ??= binding.UnitKey;

        var existRef = binding.ExistRefs.FirstOrDefault(candidate =>
            candidate.Type.Equals(AmmoRefType, StringComparison.OrdinalIgnoreCase)
            && candidate.Name.Equals(attachment.Ref, StringComparison.OrdinalIgnoreCase));
        if (existRef is null)
        {
            diagnostics?.Add(
                ExternalImportStatus.ImportedWithDiagnostics,
                ExistRefMissingReason,
                path,
                unitKey,
                attachment.Ref);
            return null;
        }

        var ammo = ammoCatalog.TryResolve(existRef.RefName, diagnostics, unitKey);
        if (ammo is null)
        {
            // The catalog already reported ammo_row_missing for this ref_name.
            return null;
        }

        if (!IsFullClipWindow(attachment.Start, attachment.End, clipDurationSeconds))
        {
            diagnostics?.Add(
                ExternalImportStatus.ImportedWithDiagnostics,
                WindowUnresolvedReason,
                path,
                unitKey,
                attachment.Node);
            return null;
        }

        return new RiseOfLegendsResolvedAttachment(
            attachment.Node,
            attachment.Ref,
            ammo,
            attachment.Start,
            attachment.End);
    }

    /// <summary>
    /// Full-clip window classification: start == 0 and end at or past the
    /// clip duration in milliseconds. Partial windows are unresolved.
    /// </summary>
    public static bool IsFullClipWindow(int startMilliseconds, int endMilliseconds, double clipDurationSeconds)
    {
        return startMilliseconds == 0 && endMilliseconds >= clipDurationSeconds * 1000.0;
    }
}

/// <summary>
/// One resolved Exist attachment: the named node it binds to, the EXISTREF
/// ref that selected it, the resolved AMMO resource, and the millisecond
/// window (classified full-clip by the resolver before this record exists).
/// </summary>
/// <param name="Node">Attachment node name on the skeleton (for example "grip0 $$$").</param>
/// <param name="Ref">EXISTREF name joined by the event ref.</param>
/// <param name="Ammo">Resolved AMMO row: model path and texture roles.</param>
/// <param name="StartMilliseconds">Window start as parsed from the XML.</param>
/// <param name="EndMilliseconds">Window end as parsed from the XML.</param>
internal sealed record RiseOfLegendsResolvedAttachment(
    string Node,
    string Ref,
    RiseOfLegendsAmmoBinding Ammo,
    int StartMilliseconds,
    int EndMilliseconds);
