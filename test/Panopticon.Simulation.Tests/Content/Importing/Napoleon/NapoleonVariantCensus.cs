using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>One census line: the file (or texture stem) and its outcome with the reason.</summary>
internal sealed record NapoleonCensusLine(string Path, string Outcome, string Reason);

/// <summary>
/// Classifies every NAPOLEON <c>.unit_variant</c>, <c>.variant_part_mesh</c>, and <c>.atlas</c> in one install. Each file gets
/// exactly one outcome. The counters are taken from the same parsing and loading the composer uses.
/// </summary>
internal sealed class NapoleonVariantCensus
{
    private const string TposePath = "animations/reference/tpose.anim";
    private const string HatSlot = "Hats";
    private static readonly char[] PathSeparators = { '/', '\\' };
    private static readonly Regex IndexedDiffuse = new(@"^(.+?)(\[\d+\])?_diffuse\.dds$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly FileSystem _fileSystem;
    private readonly Dictionary<string, HashSet<string>> _directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly NapoleonVariantPartLoader _loader;
    private readonly List<NapoleonCensusLine> _unitVariantLines = [];
    private readonly List<NapoleonCensusLine> _partMeshLines = [];
    private readonly List<NapoleonCensusLine> _atlasLines = [];
    private readonly List<NapoleonCensusLine> _stemLines = [];
    private readonly List<NapoleonCensusLine> _placementLines = [];
    private readonly List<double> _p99 = [];

    private NapoleonVariantCensus(FileSystem fileSystem)
    {
        _fileSystem = fileSystem;
        _loader = new NapoleonVariantPartLoader(fileSystem);
    }

    public IReadOnlyList<NapoleonCensusLine> UnitVariantLines => _unitVariantLines;

    public IReadOnlyList<NapoleonCensusLine> PartMeshLines => _partMeshLines;

    public IReadOnlyList<NapoleonCensusLine> AtlasLines => _atlasLines;

    public IReadOnlyList<NapoleonCensusLine> StemLines => _stemLines;

    /// <summary>Rigid-placement findings: one line per hat choice without the required attachment.</summary>
    public IReadOnlyList<NapoleonCensusLine> PlacementLines => _placementLines;

    public int UnitVariantFiles { get; private set; }

    public int UnitVariantParsed { get; private set; }

    public int PartChoices { get; private set; }

    public int EquipmentChoices { get; private set; }

    public int UnresolvedPartMeshes { get; private set; }

    public int PartStemsWithoutDiffuse { get; private set; }

    public int DistinctPartStems { get; private set; }

    public int PartStemsOnlyIndexed { get; private set; }

    public int PartStemsWithoutColourMask { get; private set; }

    public int PartMeshFiles { get; private set; }

    public int PartMeshSkinned { get; private set; }

    public int PartMeshRigid { get; private set; }

    public int PartMeshFormat2 { get; private set; }

    public int PartMeshLoaded { get; private set; }

    public int JointFitPassed { get; private set; }

    public int JointFitNoTwoInfluence { get; private set; }

    public int JointFitFailed { get; private set; }

    public double MedianP99 { get; private set; }

    public double MaxP99 { get; private set; }

    public int AtlasFiles { get; private set; }

    public int AtlasParsed { get; private set; }

    public int AtlasEntries { get; private set; }

    public int AtlasUnresolvedEntries { get; private set; }

    public int AtlasUnresolvedPaths { get; private set; }

    public int AtlasUnresolvedNonColourMask { get; private set; }

    public int VariantsWithRigidPart { get; private set; }

    public int HatChoicesChecked { get; private set; }

    public int HatChoicesWithoutAttachment { get; private set; }

    public int VariantsWithPlumesSlot { get; private set; }

    public static NapoleonVariantCensus Run(FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        var census = new NapoleonVariantCensus(fileSystem);
        var variants = census.RunUnitVariants();
        census.RunPartMeshes();
        census.RunRigidPlacement(variants);
        census.RunAtlases();
        return census;
    }

    /// <summary>Summary lines: counts and one example per unresolved class.</summary>
    public IReadOnlyList<string> SummaryLines()
    {
        return
        [
            $"unit_variant: files {UnitVariantFiles}, parsed {UnitVariantParsed}; part choices {PartChoices}, equipment choices {EquipmentChoices}",
            $"unit_variant: unresolved part meshes {UnresolvedPartMeshes}; part stems {DistinctPartStems} distinct, {PartStemsOnlyIndexed} only indexed, {PartStemsWithoutColourMask} without colour mask, {PartStemsWithoutDiffuse} without diffuse",
            $"variant_part_mesh: files {PartMeshFiles}: skinned {PartMeshSkinned}, rigid {PartMeshRigid}, format 2 {PartMeshFormat2}; loaded {PartMeshLoaded}",
            $"joint fit (parts[0] vs tpose): passed {JointFitPassed}, failed {JointFitFailed}, no two-influence vertex {JointFitNoTwoInfluence}; median p99 {MedianP99:F4} m, max p99 {MaxP99:F4} m",
            $"atlas: files {AtlasFiles}, parsed {AtlasParsed}; entries {AtlasEntries}; unresolved entries {AtlasUnresolvedEntries} over {AtlasUnresolvedPaths} paths ({AtlasUnresolvedNonColourMask} not colour masks)",
            $"rigid placement: variants with a rigid part {VariantsWithRigidPart}, variants with a Plumes slot {VariantsWithPlumesSlot}; hat part choices checked {HatChoicesChecked}, without attachment {HatChoicesWithoutAttachment}",
            ExampleLine("unit_variant unresolved", _unitVariantLines),
            ExampleLine("variant_part_mesh outcome", _partMeshLines.Where(l => l.Outcome != "rigid" && l.Outcome != "skinned").ToList()),
            ExampleLine("atlas unresolved", _atlasLines.Where(l => l.Outcome == "parsed, unresolved references").ToList()),
        ];
    }

    /// <summary>Every per-file line, one per file, for the full census file.</summary>
    public IEnumerable<string> FullLines()
    {
        foreach (var line in _unitVariantLines.Concat(_partMeshLines).Concat(_atlasLines).Concat(_stemLines).Concat(_placementLines))
        {
            yield return $"{line.Path}\t{line.Outcome}\t{line.Reason}";
        }
    }

    private static string ExampleLine(string label, IReadOnlyList<NapoleonCensusLine> lines)
    {
        var example = lines.FirstOrDefault(l => l.Outcome != "resolved" && l.Outcome != "parsed, resolved");
        return example is null
            ? $"{label}: no unresolved example"
            : $"{label} example: {example.Path} | {example.Outcome} | {example.Reason}";
    }

    private List<(string Path, VrntFile File)> RunUnitVariants()
    {
        var parsed = new List<(string Path, VrntFile File)>();
        var stems = new Dictionary<string, (bool Indexed, bool Plain, bool Mask)>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Files(".unit_variant"))
        {
            UnitVariantFiles++;
            var path = Normalize(entry.FilePath);
            VrntFile file;
            try
            {
                using var stream = entry.Open();
                file = VrntFile.Read(stream, path);
            }
            catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
            {
                _unitVariantLines.Add(new NapoleonCensusLine(path, "parse failed", exception.Message));
                continue;
            }

            UnitVariantParsed++;
            parsed.Add((path, file));
            var unresolvedMesh = string.Empty;
            var noDiffuse = string.Empty;
            foreach (var slot in file.Slots)
            {
                foreach (var choice in slot.Choices)
                {
                    if (choice.MeshPath.IndexOfAny(PathSeparators) < 0)
                    {
                        EquipmentChoices++;
                        continue;
                    }

                    PartChoices++;
                    var mesh = Normalize(choice.MeshPath) + ".variant_part_mesh";
                    if (_fileSystem.GetFile(mesh) is null && unresolvedMesh.Length == 0)
                    {
                        unresolvedMesh = $"slot '{slot.Name}' mesh '{mesh}' is not in the packs";
                    }

                    var textureStem = Normalize(choice.TextureStem);
                    var (indexed, plain, mask) = TextureKinds(textureStem);
                    if (!indexed && !plain && noDiffuse.Length == 0)
                    {
                        noDiffuse = $"slot '{slot.Name}' stem '{textureStem}' has no diffuse";
                    }

                    stems[textureStem.ToLowerInvariant()] = (
                        indexed || (stems.TryGetValue(textureStem.ToLowerInvariant(), out var old) && old.Indexed),
                        plain || (stems.TryGetValue(textureStem.ToLowerInvariant(), out var old2) && old2.Plain),
                        mask || (stems.TryGetValue(textureStem.ToLowerInvariant(), out var old3) && old3.Mask));
                }
            }

            if (unresolvedMesh.Length > 0)
            {
                UnresolvedPartMeshes++;
                _unitVariantLines.Add(new NapoleonCensusLine(path, "unresolved part mesh", unresolvedMesh));
            }
            else if (noDiffuse.Length > 0)
            {
                _unitVariantLines.Add(new NapoleonCensusLine(path, "no diffuse", noDiffuse));
            }
            else
            {
                _unitVariantLines.Add(new NapoleonCensusLine(path, "resolved", "every part mesh and diffuse exists"));
            }
        }

        DistinctPartStems = stems.Count;
        PartStemsOnlyIndexed = stems.Count(s => s.Value.Indexed && !s.Value.Plain);
        PartStemsWithoutDiffuse = stems.Count(s => !s.Value.Indexed && !s.Value.Plain);
        PartStemsWithoutColourMask = stems.Count(s => !s.Value.Mask);
        foreach (var (stem, kinds) in stems.OrderBy(s => s.Key, StringComparer.Ordinal))
        {
            _stemLines.Add(new NapoleonCensusLine(
                stem,
                kinds.Plain ? "plain diffuse" : kinds.Indexed ? "indexed diffuse only" : "no diffuse",
                kinds.Mask ? "colour mask present" : "no colour mask"));
        }

        return parsed;
    }

    /// <summary>Indexed diffuse, plain diffuse, and colour mask presence for one texture stem (plain or indexed).</summary>
    private (bool Indexed, bool Plain, bool Mask) TextureKinds(string stem)
    {
        var separator = stem.LastIndexOf('/');
        var directory = separator < 0 ? string.Empty : stem[..separator];
        var name = separator < 0 ? stem : stem[(separator + 1)..];
        var names = DirectoryNames(directory);
        var indexed = false;
        var plain = false;
        var mask = false;
        foreach (var file in names)
        {
            var match = IndexedDiffuse.Match(file);
            if (match.Success && string.Equals(match.Groups[1].Value, name, StringComparison.OrdinalIgnoreCase))
            {
                if (match.Groups[2].Success)
                {
                    indexed = true;
                }
                else
                {
                    plain = true;
                }
            }

            const string maskSuffix = "_colour_mask.dds";
            if (file.Length >= name.Length + maskSuffix.Length
                && file.StartsWith(name, StringComparison.OrdinalIgnoreCase)
                && file.EndsWith(maskSuffix, StringComparison.OrdinalIgnoreCase))
            {
                var middle = file[name.Length..^maskSuffix.Length];
                if (middle.Length == 0 || Regex.IsMatch(middle, @"^\[\d+\]$"))
                {
                    mask = true;
                }
            }
        }

        return (indexed, plain, mask);
    }

    private void RunPartMeshes()
    {
        var tpose = ReadTpose();
        var rigidFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Files(".variant_part_mesh"))
        {
            PartMeshFiles++;
            var path = Normalize(entry.FilePath);
            var format = HeaderFormat(entry);
            if (format == 2)
            {
                PartMeshFormat2++;
                _partMeshLines.Add(new NapoleonCensusLine(path, "unsupported format 2", "equipment library; OP #1205"));
                continue;
            }

            VmpfFile file;
            try
            {
                file = _loader.Read(path);
            }
            catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
            {
                _partMeshLines.Add(new NapoleonCensusLine(path, "load failed", exception.Message));
                continue;
            }

            PartMeshLoaded++;
            var part = file.Parts[0];
            if (part.VertexFormat == 0)
            {
                PartMeshRigid++;
                rigidFiles.Add(path);
                _partMeshLines.Add(new NapoleonCensusLine(path, "rigid", $"{file.Parts.Count} parts"));
                continue;
            }

            PartMeshSkinned++;
            try
            {
                NapoleonVariantPartLoader.SkinnedInfluences(path, part, tpose);
            }
            catch (InvalidDataException exception)
            {
                JointFitFailed++;
                _partMeshLines.Add(new NapoleonCensusLine(path, "joint fit failed", exception.Message));
                continue;
            }

            var p99 = Percentile99(part, tpose);
            if (p99 is null)
            {
                JointFitNoTwoInfluence++;
                _partMeshLines.Add(new NapoleonCensusLine(path, "skinned, no two-influence vertex", "joint fit trivially passes"));
                continue;
            }

            JointFitPassed++;
            _p99.Add(p99.Value);
            _partMeshLines.Add(new NapoleonCensusLine(path, "skinned", $"p99 {p99.Value:F4} m"));
        }

        if (_p99.Count > 0)
        {
            var sorted = _p99.OrderBy(v => v).ToList();
            MedianP99 = sorted[sorted.Count / 2];
            MaxP99 = sorted[^1];
        }
    }

    private void RunRigidPlacement(List<(string Path, VrntFile File)> variants)
    {
        foreach (var (path, file) in variants)
        {
            var rigidSlots = new List<string>();
            var hasPlumesSlot = false;
            foreach (var slot in file.Slots)
            {
                if (string.Equals(slot.Name, "Plumes", StringComparison.OrdinalIgnoreCase))
                {
                    hasPlumesSlot = true;
                }

                if (slot.Choices.Any(c => IsPartChoice(c) && FormatOf(c) == 0))
                {
                    rigidSlots.Add(slot.Name);
                }
            }

            if (hasPlumesSlot)
            {
                VariantsWithPlumesSlot++;
            }

            if (rigidSlots.Count == 0)
            {
                continue;
            }

            VariantsWithRigidPart++;
            var hat = file.Slots.FirstOrDefault(s => string.Equals(s.Name, HatSlot, StringComparison.OrdinalIgnoreCase));
            foreach (var slotName in rigidSlots)
            {
                foreach (var choice in hat?.Choices ?? [])
                {
                    if (!IsPartChoice(choice))
                    {
                        continue;
                    }

                    HatChoicesChecked++;
                    var attachment = AttachmentOf(choice);
                    if (!string.Equals(attachment, slotName, StringComparison.OrdinalIgnoreCase))
                    {
                        HatChoicesWithoutAttachment++;
                        _placementLines.Add(new NapoleonCensusLine(
                            path,
                            "hat choice without attachment",
                            $"hat '{choice.MeshPath}' attachment '{attachment ?? "none"}' for rigid slot '{slotName}'"));
                    }
                }
            }
        }
    }

    private void RunAtlases()
    {
        var unresolvedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Files(".atlas"))
        {
            AtlasFiles++;
            var path = Normalize(entry.FilePath);
            WarscapeAtlasFile atlas;
            try
            {
                using var stream = entry.Open();
                atlas = WarscapeAtlasFile.Read(stream, path);
            }
            catch (InvalidDataException exception)
            {
                _atlasLines.Add(new NapoleonCensusLine(path, "parse failed", exception.Message));
                continue;
            }

            AtlasParsed++;
            var unresolved = 0;
            foreach (var record in atlas.Entries)
            {
                AtlasEntries++;
                if (record.SourceFile is null)
                {
                    continue;
                }

                var source = Normalize(record.SourceFile);
                if (_fileSystem.GetFile(source) is not null)
                {
                    continue;
                }

                unresolved++;
                AtlasUnresolvedEntries++;
                unresolvedPaths.Add(source);
                if (!source.EndsWith("_colour_mask.dds", StringComparison.OrdinalIgnoreCase))
                {
                    AtlasUnresolvedNonColourMask++;
                }
            }

            _atlasLines.Add(unresolved == 0
                ? new NapoleonCensusLine(path, "parsed, resolved", $"{atlas.Entries.Count} entries")
                : new NapoleonCensusLine(path, "parsed, unresolved references", $"{unresolved} of {atlas.Entries.Count} entries"));
        }

        AtlasUnresolvedPaths = unresolvedPaths.Count;
    }

    private bool IsPartChoice(VrntChoice choice)
    {
        return choice.MeshPath.IndexOfAny(PathSeparators) >= 0;
    }

    private int FormatOf(VrntChoice choice)
    {
        try
        {
            return _loader.Read(Normalize(choice.MeshPath) + ".variant_part_mesh").Parts[0].VertexFormat == 0 ? 0 : 1;
        }
        catch (NotSupportedException)
        {
            return 2;
        }
        catch (InvalidDataException)
        {
            return -1;
        }
    }

    private string? AttachmentOf(VrntChoice choice)
    {
        try
        {
            return _loader.Read(Normalize(choice.MeshPath) + ".variant_part_mesh").Attachment?.Name;
        }
        catch (Exception exception) when (exception is InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }

    private IReadOnlyList<Matrix4x4> ReadTpose()
    {
        var entry = _fileSystem.GetFile(TposePath) ?? throw new InvalidDataException($"'{TposePath}' is not in the packs.");
        using var stream = entry.Open();
        return WarscapeWeightedReferences.SourceWorlds(AnimFile.Read(stream, TposePath));
    }

    /// <summary>99th percentile (sorted, index (int)(n*0.99)) of the two-influence distances in the reference pose; null when none.</summary>
    private static double? Percentile99(VmpfPart part, IReadOnlyList<Matrix4x4> worlds)
    {
        var distances = new List<float>();
        foreach (var v in part.Vertices)
        {
            if (v.Weight0 >= byte.MaxValue)
            {
                continue;
            }

            distances.Add(Vector3.Distance(
                Vector3.Transform(v.Position0, worlds[v.BoneIndex0]),
                Vector3.Transform(v.Position1, worlds[v.BoneIndex1])));
        }

        if (distances.Count == 0)
        {
            return null;
        }

        distances.Sort();
        return distances[(int)(distances.Count * 0.99)];
    }

    private static int HeaderFormat(FileSystemEntry entry)
    {
        using var stream = entry.Open();
        var header = new byte[12];
        if (stream.Read(header, 0, header.Length) < header.Length)
        {
            return -1;
        }

        return (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
    }

    private IEnumerable<FileSystemEntry> Files(string extension)
    {
        return _fileSystem.GetFilesInDirectory(string.Empty, "*" + extension, SearchOption.AllDirectories)
            .Where(e => e.FilePath.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => Normalize(e.FilePath), StringComparer.Ordinal)
            .ToList();
    }

    private HashSet<string> DirectoryNames(string directory)
    {
        if (!_directories.TryGetValue(directory, out var names))
        {
            names = _fileSystem.GetFilesInDirectory(directory)
                .Select(e => Normalize(e.FilePath)[(Normalize(e.FilePath).LastIndexOf('/') + 1)..])
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            _directories[directory] = names;
        }

        return names;
    }

    private static string Normalize(string path)
    {
        return path.Replace('\\', '/');
    }
}
