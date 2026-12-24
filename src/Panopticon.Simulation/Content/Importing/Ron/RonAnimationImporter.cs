#nullable enable

using System;
using System.IO;
using System.Linq;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Ron;

/// <summary>
/// Rise of Nations BHA animation importer (format <see cref="FormatId"/>) through the C1 seam:
/// converts one resolved <c>CHAR_*</c> slot of a <see cref="RonUnitBinding"/> against the unit's
/// resolved BH3 model. The binding's resolution is trusted and never reopened: a slot or path the
/// catalog left unresolved fails classified, because a case-insensitive re-probe would silently
/// pick one file out of a collision, and the model is never inferred from the clip or slot name.
/// The composite C1 key is <c>&lt;UNIT name&gt;#slot=&lt;slot name&gt;</c> and resolves through
/// <see cref="RonUnitCatalog"/>; slots match by exact name only, with no prefix or pattern
/// inference, and a slot name carried more than once is ambiguous and refused.
/// </summary>
/// <remarks>
/// Conversion runs through <see cref="RonAnimationConverter"/>, which validates the track/bone
/// topology before any channel exists and throws classified instead of returning a partial clip.
/// The clip's ignored records (extra key records, skipped chunks) are reported with the unit and
/// slot attached, and only after conversion succeeds, so a failed conversion never leaves
/// successful-outcome diagnostics behind.
/// </remarks>
internal sealed class RonAnimationImporter : IAnimationImporter
{
    public const string FormatId = "RON_BHA";

    public const string UnitMissingReason = "unit_missing";
    public const string SlotMissingReason = "slot_missing";
    public const string SlotAmbiguousReason = "slot_ambiguous";
    public const string AnimationUnresolvedReason = "animation_unresolved";
    public const string AssetUnresolvedReason = "asset_unresolved";

    private const string SlotFragmentPrefix = "slot=";

    private readonly ExternalImportDiagnostics? _diagnostics;

    public string Id => FormatId;

    public RonAnimationImporter(ExternalImportDiagnostics? diagnostics = null)
    {
        _diagnostics = diagnostics;
    }

    /// <summary>
    /// Imports one slot clip through the composite key <c>&lt;UNIT name&gt;#slot=&lt;slot&gt;</c>:
    /// the UNIT resolves through <see cref="RonUnitCatalog"/> and the named slot imports through
    /// <see cref="ImportSlot"/>. Returns null for a malformed key, an unknown unit, or a UNIT row
    /// too malformed to bind; the resolve result's classified diagnostics are forwarded to this
    /// importer's sink so a refused slot carries its root cause. Unusable catalog XML inputs throw
    /// the catalog's classified <see cref="InvalidDataException"/>.
    /// </summary>
    public ImportedAnimation? ImportAnimation(string name, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(context);

        if (!TryParseSlotKey(name, out var unitKey, out var slot))
        {
            return null;
        }

        var catalog = new RonUnitCatalog(context.FileSystem);
        RonUnitResolveResult resolveResult;
        try
        {
            resolveResult = catalog.ResolveUnit(unitKey);
        }
        catch (InvalidDataException)
        {
            Add(ExternalImportStatus.Failed, UnitMissingReason, RonUnitCatalog.UnitGraphicsPath, unitKey, slot);
            return null;
        }

        Forward(resolveResult.Diagnostics);

        if (resolveResult.Binding is null)
        {
            // The catalog classified the malformed row (invalid_xml); there is no binding to import.
            return null;
        }

        return ImportSlot(resolveResult.Binding, slot, context);
    }

    /// <summary>
    /// Imports one named <c>CHAR_*</c> slot of a resolved binding: opens the binding's resolved
    /// model and the slot's resolved clip, and converts only after topology validation, carrying
    /// the XML unit scale into the conversion. A slot the binding does not carry exactly once and
    /// any unresolved model or clip fail classified before any asset is read and return null; the
    /// clip's ignored records are reported only after conversion succeeds, so a failed conversion
    /// never carries successful-outcome diagnostics; parser and converter failures rethrow
    /// classified with the unit and slot on the diagnostics.
    /// </summary>
    public ImportedAnimation? ImportSlot(RonUnitBinding binding, string slot, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentException.ThrowIfNullOrEmpty(slot);
        ArgumentNullException.ThrowIfNull(context);

        var slotBindings = binding.Animations
            .Where(animation => string.Equals(animation.Slot, slot, StringComparison.Ordinal))
            .ToList();
        if (slotBindings.Count == 0)
        {
            Add(ExternalImportStatus.Failed, SlotMissingReason, binding.ModelPath, binding.UnitKey, slot);
            return null;
        }

        if (slotBindings.Count > 1)
        {
            // Duplicate slot rows make the slot itself ambiguous before any path state matters;
            // refusing here keeps the duplicates from silently choosing an entry.
            Add(ExternalImportStatus.Failed, SlotAmbiguousReason, binding.ModelPath, binding.UnitKey, slot);
            return null;
        }

        var slotBinding = slotBindings[0];

        if (slotBinding.ClipPath is null)
        {
            // The symbolic row was missing or ambiguous at resolve time and the binding keeps no
            // distinction, so the slot stays refused instead of guessing a clip path.
            Add(ExternalImportStatus.Failed, AnimationUnresolvedReason, slotBinding.SymbolicName, binding.UnitKey, slot);
            return null;
        }

        if (binding.ResolvedModelPath is null)
        {
            Add(ExternalImportStatus.Failed, AssetUnresolvedReason, binding.ModelPath, binding.UnitKey, slot);
            return null;
        }

        if (slotBinding.ResolvedClipPath is null)
        {
            Add(ExternalImportStatus.Failed, AssetUnresolvedReason, slotBinding.ClipPath, binding.UnitKey, slot);
            return null;
        }

        var model = ReadFile(binding.ResolvedModelPath, binding, slot, context, Bh3File.Read);
        if (model is null)
        {
            return null;
        }

        var clip = ReadFile(slotBinding.ResolvedClipPath, binding, slot, context, BhaFile.Read);
        if (clip is null)
        {
            return null;
        }

        ImportedAnimation animation;
        try
        {
            animation = RonAnimationConverter.Convert(clip, model, slot, binding.Scale);
        }
        catch (BigHugeGamesChunkException exception)
        {
            Add(ClassificationOf(exception), exception.Reason, slotBinding.ResolvedClipPath, binding.UnitKey, slot);
            throw;
        }

        // The clip imported: only now are its ignored records diagnostics of a successful
        // outcome, never noise beside a failed conversion.
        foreach (var diagnostic in clip.Diagnostics)
        {
            Add(
                ExternalImportStatus.ImportedWithDiagnostics,
                diagnostic.Reason,
                slotBinding.ResolvedClipPath,
                binding.UnitKey,
                slot);
        }

        return animation;
    }

    private T? ReadFile<T>(
        string path,
        RonUnitBinding binding,
        string slot,
        AssetImportContext context,
        Func<Stream, string, T> read)
        where T : class
    {
        var entry = context.FileSystem.GetFile(path);
        if (entry is null)
        {
            Add(ExternalImportStatus.Failed, RonModelImporter.AssetMissingReason, path, binding.UnitKey, slot);
            return null;
        }

        // Install and pack entry streams are not trusted to be seekable; buffer so the reader can
        // take the whole file.
        using var stream = entry.Open();
        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        buffered.Position = 0;

        try
        {
            return read(buffered, path);
        }
        catch (BigHugeGamesChunkException exception)
        {
            Add(ClassificationOf(exception), exception.Reason, path, binding.UnitKey, slot);
            throw;
        }
    }

    private void Forward(ExternalImportDiagnostics diagnostics)
    {
        if (_diagnostics is null)
        {
            return;
        }

        foreach (var diagnostic in diagnostics.Entries)
        {
            _diagnostics.Add(diagnostic);
        }
    }

    private static ExternalImportStatus ClassificationOf(BigHugeGamesChunkException exception)
    {
        return exception is BigHugeGamesUnsupportedException
            ? ExternalImportStatus.Unsupported
            : ExternalImportStatus.Failed;
    }

    /// <summary>
    /// Parses the composite key <c>&lt;UNIT name&gt;#slot=&lt;slot&gt;</c>: exactly one fragment
    /// separator, the fragment prefixed <c>slot=</c>, and both parts non-empty. No other fragment
    /// spelling is accepted.
    /// </summary>
    private static bool TryParseSlotKey(string key, out string unitKey, out string slot)
    {
        unitKey = string.Empty;
        slot = string.Empty;

        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var separator = key.IndexOf('#');
        if (separator <= 0 || key.IndexOf('#', separator + 1) >= 0)
        {
            return false;
        }

        var fragment = key[(separator + 1)..];
        if (!fragment.StartsWith(SlotFragmentPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        unitKey = key[..separator];
        slot = fragment[SlotFragmentPrefix.Length..];
        return unitKey.Length > 0 && slot.Length > 0;
    }

    private void Add(ExternalImportStatus status, string reason, string path, string? unitKey, string? slot)
    {
        _diagnostics?.Add(status, reason, path, unitKey, slot);
    }
}
