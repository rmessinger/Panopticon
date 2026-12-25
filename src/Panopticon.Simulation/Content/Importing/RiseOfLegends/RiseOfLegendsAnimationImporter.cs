#nullable enable

using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Linq;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.IO;

namespace Panopticon.Content.Importing.RiseOfLegends;

/// <summary>
/// Rise of Legends BHA animation importer (format <see cref="FormatId"/>) through the C1 seam:
/// the composite key <c>&lt;UNIT&gt;#stance=&lt;stance&gt;&amp;seed=&lt;int&gt;&amp;lod=&lt;int&gt;</c>
/// (seed and lod optional, defaulting to 0; duplicate or unknown fragments refused) resolves the
/// UNIT directly by its UNIT type through <see cref="RiseOfLegendsUnitCatalog"/> over the strict
/// text XML copies, applies the optional LOD through
/// <see cref="RiseOfLegendsUnitBinding.SelectLod"/>, and imports the stance clip
/// <see cref="RiseOfLegendsStanceSelector.SelectClip"/> picked, never a substitute.
/// The source model is the target BH3 itself when its exact topology matches the clip; otherwise
/// the same-directory <c>*.bh3</c> files whose leaf starts with the clip leaf's first
/// underscore-delimited token and carries a <c>_lod</c> token (case-insensitive, sorted
/// OrdinalIgnoreCase then Ordinal, target path excluded) are probed for the first exact source
/// topology, the measured Imp_Musk / jaguarknight candidate-family convention. A source with a
/// different topology is never imported, and no match rethrows the target's
/// <see cref="RiseOfLegendsTopologyValidator.TopologyMismatchReason"/> instead of diagnosing the
/// rejected candidates.
/// </summary>
/// <remarks>
/// Conversion runs through <see cref="RiseOfLegendsAnimationConverter"/>, which validates the
/// source topology before any channel exists and retargets by name onto the target skeleton; a
/// matched source with <c>target_missing</c> or <c>target_ambiguous</c> is propagated, never
/// retried against another source. The clip's and the models' bounded-skip records are reported
/// with the unit and stance only after conversion succeeds; classified read and conversion
/// failures add their status, reason, path, unit, and stance, then rethrow. Missing assets,
/// unknown or empty stances, and unknown LOD levels fail classified and return null without any
/// substitution.
/// </remarks>
internal sealed class RiseOfLegendsAnimationImporter : IAnimationImporter
{
    public const string FormatId = "ROL_BHA";

    public const string UnitMissingReason = "unit_missing";
    public const string StanceMissingReason = "stance_missing";
    public const string AssetMissingReason = RiseOfLegendsModelImporter.AssetMissingReason;
    public const string LodInvalidReason = "lod_invalid";
    public const string TopologyMismatchReason = RiseOfLegendsTopologyValidator.TopologyMismatchReason;
    public const string ModelChunkSkippedReason = RiseOfLegendsModelImporter.UnknownChunkSkippedReason;

    private const string StanceFragment = "stance";
    private const string SeedFragment = "seed";
    private const string LodFragment = "lod";
    private const string ModelExtension = ".bh3";
    private const string LodToken = "_lod";

    private readonly ExternalImportDiagnostics? _diagnostics;
    private readonly RiseOfLegendsUnitCatalog? _catalog;

    public string Id => FormatId;

    public RiseOfLegendsAnimationImporter(ExternalImportDiagnostics? diagnostics = null, RiseOfLegendsUnitCatalog? catalog = null)
    {
        _diagnostics = diagnostics;
        _catalog = catalog;
    }

    /// <summary>
    /// Imports one stance clip through the composite key
    /// <c>&lt;UNIT&gt;#stance=&lt;stance&gt;[&amp;seed=&lt;int&gt;][&amp;lod=&lt;int&gt;]</c>.
    /// A malformed, duplicate-fragment, or unknown-fragment key returns null without diagnostics;
    /// the fragment grammar accepts a signed seed and a non-negative lod. The UNIT resolves
    /// through <see cref="RiseOfLegendsUnitCatalog"/> (an injected catalog wins; otherwise the
    /// catalog loads from <paramref name="context"/>'s file system, keeping the strict text-only
    /// behavior). An unknown or unusable unit fails classified
    /// (<see cref="UnitMissingReason"/>, or the forwarded catalog diagnostics) and returns null;
    /// a present lod is applied through <see cref="RiseOfLegendsUnitBinding.SelectLod"/> before
    /// the import.
    /// </summary>
    public ImportedAnimation? ImportAnimation(string name, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(context);

        if (!TryParseStanceKey(name, out var unitKey, out var stance, out var seed, out var lod, out var hasLod))
        {
            return null;
        }

        var catalog = _catalog ?? RiseOfLegendsUnitCatalog.LoadFromFileSystem(context.FileSystem);
        RiseOfLegendsUnitResolveResult resolveResult;
        try
        {
            resolveResult = catalog.ResolveUnit(unitKey);
        }
        catch (InvalidDataException)
        {
            Add(ExternalImportStatus.Failed, UnitMissingReason, RiseOfLegendsUnitCatalog.UnitGraphicsPath, unitKey, stance);
            return null;
        }

        Forward(resolveResult.Diagnostics);

        if (resolveResult.Binding is null)
        {
            // The catalog classified the unusable row (invalid_xml); there is no binding to import.
            return null;
        }

        var binding = resolveResult.Binding;
        if (hasLod)
        {
            try
            {
                binding = binding.SelectLod(lod);
            }
            catch (InvalidDataException)
            {
                Add(ExternalImportStatus.Failed, LodInvalidReason, binding.ModelPath, binding.UnitKey, stance);
                return null;
            }
        }

        return ImportStance(binding, stance, seed, context);
    }

    /// <summary>
    /// Imports one stance of a resolved (and optionally LOD-selected) binding: the
    /// <see cref="RiseOfLegendsStanceSelector.SelectClip"/> choice is the import, and an unknown,
    /// empty, or all-zero stance fails classified (<see cref="StanceMissingReason"/>) and returns
    /// null. An absent selected clip fails <see cref="AssetMissingReason"/> and returns null
    /// before any model is probed, never falling back to a sibling clip. The target BH3 is the
    /// source when its topology matches exactly; otherwise the same-directory candidate family is
    /// probed for the first exact source topology, which is retargeted onto the target by name.
    /// The animation is named <c>&lt;UNIT&gt;#&lt;canonical stance&gt;</c>.
    /// </summary>
    public ImportedAnimation? ImportStance(RiseOfLegendsUnitBinding binding, string stanceName, int seed, AssetImportContext context)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentException.ThrowIfNullOrEmpty(stanceName);
        ArgumentNullException.ThrowIfNull(context);

        RiseOfLegendsStanceChoice choice;
        try
        {
            choice = RiseOfLegendsStanceSelector.SelectClip(binding, stanceName, seed);
        }
        catch (InvalidOperationException)
        {
            Add(ExternalImportStatus.Failed, StanceMissingReason, binding.ModelPath, binding.UnitKey, stanceName);
            return null;
        }

        var clipPath = choice.AnimationPath;
        if (context.FileSystem.GetFile(clipPath) is null)
        {
            // The selected record is the import: a missing clip is refused instead of
            // substituting a sibling choice or probing any model.
            Add(ExternalImportStatus.Failed, AssetMissingReason, clipPath, binding.UnitKey, stanceName);
            return null;
        }

        var target = ReadBh3(binding.ModelPath, binding.UnitKey, stanceName, context);
        if (target is null)
        {
            return null;
        }

        // Right after reading the target, before any clip topology or source work: a
        // static-only target can never play the result, so the stance is refused classified with
        // no fallback LOD and no approximation. The measured blend limit comes from the same
        // shared computation the model importer uses.
        var maximumTargetInfluences = RiseOfLegendsSkinInfluences.MaximumDistinctBones(target);
        if (maximumTargetInfluences > RiseOfLegendsSkinInfluences.MaximumBoneInfluences)
        {
            Add(
                ExternalImportStatus.Unsupported,
                RiseOfLegendsModelImporter.SkinInfluenceLimitReason,
                binding.ModelPath,
                binding.UnitKey,
                stanceName);
            throw new BigHugeGamesUnsupportedException(
                RiseOfLegendsModelImporter.SkinInfluenceLimitReason,
                $"The target skeleton '{binding.ModelPath}' of stance '{stanceName}' (unit '{binding.UnitKey}') imports static only ({maximumTargetInfluences} distinct bones on one render vertex exceed the {RiseOfLegendsSkinInfluences.MaximumBoneInfluences}-bone blend limit); the clip is not converted ({RiseOfLegendsModelImporter.SkinInfluenceLimitReason}).");
        }

        var clip = ReadBha(clipPath, binding.UnitKey, stanceName, context);
        if (clip is null)
        {
            return null;
        }

        Bh3LegendsFile source;
        string sourcePath;
        if (TryValidateTopology(clip, target, out var mismatch))
        {
            source = target;
            sourcePath = binding.ModelPath;
        }
        else
        {
            source = FindExactSource(clip, binding.ModelPath, clipPath, context, out sourcePath);
            if (source is null)
            {
                // No candidate carries the clip's exact topology: the target's mismatch is the
                // diagnosis, never a per-candidate report.
                Add(ExternalImportStatus.Failed, TopologyMismatchReason, clipPath, binding.UnitKey, stanceName);
                throw mismatch;
            }
        }

        // The selector matched the stance case-insensitively, so the canonical spelling exists.
        var canonicalStance = binding.Stances
            .First(candidate => candidate.Name.Equals(stanceName, StringComparison.OrdinalIgnoreCase))
            .Name;

        ImportedAnimation animation;
        try
        {
            animation = RiseOfLegendsAnimationConverter.Convert(clip, source, target, $"{binding.UnitKey}#{canonicalStance}", binding.Scale);
        }
        catch (BigHugeGamesChunkException exception)
        {
            Add(ClassificationOf(exception), exception.Reason, clipPath, binding.UnitKey, stanceName);
            throw;
        }

        // The clip imported: only now are its and the models' bounded-skip records diagnostics
        // of a successful outcome, never noise beside a failed conversion.
        foreach (var diagnostic in clip.Diagnostics)
        {
            Add(ExternalImportStatus.ImportedWithDiagnostics, diagnostic.Reason, clipPath, binding.UnitKey, stanceName);
        }

        foreach (var diagnostic in source.Diagnostics)
        {
            Add(ExternalImportStatus.ImportedWithDiagnostics, ModelChunkSkippedReason, sourcePath, binding.UnitKey, stanceName);
        }

        if (!ReferenceEquals(source, target))
        {
            foreach (var diagnostic in target.Diagnostics)
            {
                Add(ExternalImportStatus.ImportedWithDiagnostics, ModelChunkSkippedReason, binding.ModelPath, binding.UnitKey, stanceName);
            }
        }

        return animation;
    }

    /// <summary>
    /// Validates the target as the clip's source. Returns false only for the classified
    /// <see cref="RiseOfLegendsTopologyValidator.TopologyMismatchReason"/> mismatch, which the
    /// caller keeps as the failure of last resort; any other classified exception propagates.
    /// </summary>
    private static bool TryValidateTopology(BhaLegendsFile clip, Bh3LegendsFile model, [NotNullWhen(false)] out BigHugeGamesChunkException? mismatch)
    {
        try
        {
            RiseOfLegendsTopologyValidator.Validate(clip, model);
            mismatch = null;
            return true;
        }
        catch (BigHugeGamesChunkException exception) when (exception.Reason == TopologyMismatchReason)
        {
            mismatch = exception;
            return false;
        }
    }

    /// <summary>
    /// Probes the target directory's candidate family for the first exact source topology: files
    /// in the target's directory, not the target path itself, with a <c>.bh3</c> leaf that starts
    /// with the clip leaf's text before its first underscore and carries a <c>_lod</c> token
    /// (case-insensitive), sorted OrdinalIgnoreCase then Ordinal. A candidate that fails to read
    /// or mismatches is skipped without diagnosis; a malformed or mismatched source is never
    /// imported.
    /// </summary>
    private Bh3LegendsFile? FindExactSource(
        BhaLegendsFile clip,
        string targetPath,
        string clipPath,
        AssetImportContext context,
        [NotNullWhen(true)] out string? sourcePath)
    {
        var directory = DirectoryOf(targetPath);
        var clipLeaf = LeafWithoutExtension(LeafName(clipPath));
        var underscore = clipLeaf.IndexOf('_');
        var familyPrefix = underscore >= 0 ? clipLeaf[..underscore] : clipLeaf;

        var candidates = context.FileSystem
            .GetFilesInDirectory(directory, "*", SearchOption.TopDirectoryOnly)
            .Select(entry => entry.FilePath)
            .Where(path => string.Equals(DirectoryOf(path), directory, StringComparison.OrdinalIgnoreCase))
            .Where(path => !string.Equals(path, targetPath, StringComparison.OrdinalIgnoreCase))
            .Where(path =>
            {
                var leaf = LeafName(path);
                return leaf.EndsWith(ModelExtension, StringComparison.OrdinalIgnoreCase)
                    && leaf.StartsWith(familyPrefix, StringComparison.OrdinalIgnoreCase)
                    && leaf.Contains(LodToken, StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => path, StringComparer.Ordinal);

        foreach (var candidatePath in candidates)
        {
            var candidate = TryReadCandidate(candidatePath, context);
            if (candidate is null)
            {
                continue;
            }

            try
            {
                RiseOfLegendsTopologyValidator.Validate(clip, candidate);
            }
            catch (BigHugeGamesChunkException)
            {
                continue;
            }

            sourcePath = candidatePath;
            return candidate;
        }

        sourcePath = null;
        return null;
    }

    private Bh3LegendsFile? ReadBh3(string path, string unitKey, string stance, AssetImportContext context)
    {
        var entry = context.FileSystem.GetFile(path);
        if (entry is null)
        {
            Add(ExternalImportStatus.Failed, AssetMissingReason, path, unitKey, stance);
            return null;
        }

        return ReadBuffered(entry, path, unitKey, stance, data => Bh3LegendsFile.Read(data, path));
    }

    private BhaLegendsFile? ReadBha(string path, string unitKey, string stance, AssetImportContext context)
    {
        var entry = context.FileSystem.GetFile(path);
        if (entry is null)
        {
            Add(ExternalImportStatus.Failed, AssetMissingReason, path, unitKey, stance);
            return null;
        }

        return ReadBuffered(entry, path, unitKey, stance, data => BhaLegendsFile.Read(data, path));
    }

    /// <summary>
    /// Parses a candidate family member; a classified read failure skips the candidate instead of
    /// diagnosing it, because only the exact source's fitness decides the import.
    /// </summary>
    private static Bh3LegendsFile? TryReadCandidate(string path, AssetImportContext context)
    {
        var entry = context.FileSystem.GetFile(path);
        if (entry is null)
        {
            return null;
        }

        using var stream = entry.Open();
        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        buffered.Position = 0;

        try
        {
            return Bh3LegendsFile.Read(buffered.ToArray(), path);
        }
        catch (BigHugeGamesChunkException)
        {
            return null;
        }
    }

    private T? ReadBuffered<T>(
        FileSystemEntry entry,
        string path,
        string unitKey,
        string stance,
        Func<byte[], T> read)
        where T : class
    {
        // Install and pack entry streams are not trusted to be seekable; buffer so the reader can
        // take the whole file.
        using var stream = entry.Open();
        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        buffered.Position = 0;

        try
        {
            return read(buffered.ToArray());
        }
        catch (BigHugeGamesChunkException exception)
        {
            Add(ClassificationOf(exception), exception.Reason, path, unitKey, stance);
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
    /// Parses the composite key: exactly one <c>#</c>, a non-empty UNIT part, and <c>&amp;</c>
    /// fragments keyed <c>stance</c> (required, non-empty), <c>seed</c> (signed invariant int),
    /// and <c>lod</c> (non-negative invariant int), each at most once. Any other spelling is
    /// refused.
    /// </summary>
    private static bool TryParseStanceKey(string key, out string unitKey, out string stance, out int seed, out int lod, out bool hasLod)
    {
        unitKey = string.Empty;
        stance = string.Empty;
        seed = 0;
        lod = 0;
        hasLod = false;

        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var separator = key.IndexOf('#');
        if (separator <= 0 || key.IndexOf('#', separator + 1) >= 0)
        {
            return false;
        }

        var hasStance = false;
        var hasSeed = false;
        foreach (var fragment in key[(separator + 1)..].Split('&'))
        {
            var equals = fragment.IndexOf('=');
            if (equals <= 0)
            {
                return false;
            }

            var name = fragment[..equals];
            var value = fragment[(equals + 1)..];
            if (name == StanceFragment && !hasStance && value.Length > 0)
            {
                stance = value;
                hasStance = true;
            }
            else if (name == SeedFragment && !hasSeed && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out seed))
            {
                hasSeed = true;
            }
            else if (name == LodFragment && !hasLod && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out lod) && lod >= 0)
            {
                hasLod = true;
            }
            else
            {
                return false;
            }
        }

        unitKey = key[..separator];
        return hasStance;
    }

    private static string LeafName(string path)
    {
        var index = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        return index >= 0 ? path[(index + 1)..] : path;
    }

    private static string DirectoryOf(string path)
    {
        var index = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        return index >= 0 ? path[..index] : string.Empty;
    }

    private static string LeafWithoutExtension(string leaf)
    {
        var dot = leaf.LastIndexOf('.');
        return dot > 0 ? leaf[..dot] : leaf;
    }

    private void Add(ExternalImportStatus status, string reason, string path, string? unitKey, string? stance)
    {
        _diagnostics?.Add(status, reason, path, unitKey, stance);
    }
}
