using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Imports every <c>.variant_weighted_mesh</c> in one install and classifies each file. Categories: skinned and
/// drawable; drawable with hidden equipment; equipment only; unsupported (by reason); failed (with the message).
/// The statistics are measured on the same parsed files the importer used.
/// </summary>
internal sealed class WarscapeWeightedCensus
{
    private const string ShipObservation = "ship content is out of scope";
    private const string HighEntropyObservation = "high-entropy payload";
    private const string UnrecognisedObservation = "unrecognised payload";

    private readonly Dictionary<string, int> _unsupported = new(StringComparer.Ordinal);
    private readonly List<string> _failures = [];
    private readonly Dictionary<string, int> _families = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _diagnostics = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _normalSources = new(StringComparer.Ordinal);
    private readonly List<string> _emptyParts = [];

    /// <summary>Every part with no vertices or no indices, with its file, index, name, and counts.</summary>
    public IReadOnlyList<string> EmptyParts => _emptyParts;

    private WarscapeWeightedCensus(string title)
    {
        Title = title;
    }

    public string Title { get; }

    public int Total { get; private set; }

    public int SkinnedDrawable { get; private set; }

    public int DrawableWithHiddenEquipment { get; private set; }

    public int EquipmentOnly { get; private set; }

    public int Headerless { get; private set; }

    public int EquipmentRecords { get; private set; }

    public int ReducedVertices { get; private set; }

    public int VerticesWithRepeatedJoint { get; private set; }

    public float MaxDroppedWeight { get; private set; }

    public int TotalVertices { get; private set; }

    public IReadOnlyDictionary<string, int> Unsupported => _unsupported;

    public IReadOnlyList<string> Failures => _failures;

    public IReadOnlyDictionary<string, int> Families => _families;

    public IReadOnlyDictionary<string, int> Diagnostics => _diagnostics;

    public IReadOnlyDictionary<string, int> NormalSources => _normalSources;

    /// <summary>Family of each drawable file, keyed by its normalized pack path. Files without a family are absent.</summary>
    public Dictionary<string, string> FamilyByPath { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static WarscapeWeightedCensus Run(string title, FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(fileSystem);

        var census = new WarscapeWeightedCensus(title);
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new WarscapeWeightedModelImporter(diagnostics);
        var context = new AssetImportContext(fileSystem, null);
        var references = WarscapeWeightedReferences.For(fileSystem);
        List<string> paths = fileSystem
            .GetFilesInDirectory(string.Empty, "*.variant_weighted_mesh", SearchOption.AllDirectories)
            .Select(entry => entry.FilePath)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (string path in paths)
        {
            census.Total++;
            census.Classify(path, fileSystem, importer, context, references);
        }

        foreach (var entry in diagnostics.Entries)
        {
            census._diagnostics[entry.Reason] = census._diagnostics.GetValueOrDefault(entry.Reason) + 1;
        }

        return census;
    }

    /// <summary>Writes the category counts and statistics, one line each, to <paramref name="write"/>.</summary>
    public void Report(Action<string> write)
    {
        write($"[{Title}] weighted census: total {Total}");
        write($"[{Title}] skinned and drawable {SkinnedDrawable}; drawable with hidden equipment {DrawableWithHiddenEquipment}; equipment only {EquipmentOnly}");
        write($"[{Title}] unsupported {_unsupported.Values.Sum()} ({string.Join(", ", _unsupported.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key} {pair.Value}"))}); failed {_failures.Count}");
        write($"[{Title}] families {string.Join(", ", _families.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key} {pair.Value}"))}; headerless {Headerless}");
        write($"[{Title}] vertices {TotalVertices}; equipment records {EquipmentRecords}");
        write($"[{Title}] vertices with more than 4 joints {ReducedVertices}; max dropped weight {MaxDroppedWeight:F4}; vertices repeating a joint {VerticesWithRepeatedJoint}");
        write($"[{Title}] normal sources {string.Join(", ", _normalSources.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key} {pair.Value}"))}");
        write($"[{Title}] diagnostics {string.Join(", ", _diagnostics.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key} {pair.Value}"))}");
        foreach (string failure in _failures)
        {
            write($"[{Title}] failed: {failure}");
        }

        foreach (string empty in _emptyParts)
        {
            write($"[{Title}] empty part: {empty}");
        }
    }

    private void Classify(
        string path,
        FileSystem fileSystem,
        WarscapeWeightedModelImporter importer,
        AssetImportContext context,
        IReadOnlyList<WarscapeWeightedReference> references)
    {
        byte[] bytes = ReadBytes(fileSystem, path);
        WarscapeWeightedMeshFile parsed;
        try
        {
            parsed = WarscapeWeightedMeshFile.Read(bytes, path);
        }
        catch (NotSupportedException exception)
        {
            CountUnsupported(exception.Message);
            return;
        }
        catch (InvalidDataException exception)
        {
            _failures.Add($"{path}: {exception.Message}");
            return;
        }

        ImportedModel? model;
        try
        {
            model = importer.ImportModel(path, context);
        }
        catch (NotSupportedException exception)
        {
            CountUnsupported(exception.Message);
            return;
        }
        catch (InvalidDataException exception)
        {
            _failures.Add($"{path}: {exception.Message}");
            return;
        }

        if (model is null)
        {
            _failures.Add($"{path}: importer returned no model for a file the census listed");
            return;
        }

        if (parsed.Layout == WarscapeWeightedLayout.Headerless)
        {
            Headerless++;
        }

        EquipmentRecords += parsed.Equipment.Count;
        for (int partIndex = 0; partIndex < parsed.Parts.Count; partIndex++)
        {
            WarscapeWeightedPart part = parsed.Parts[partIndex];
            if (part.Vertices.Count == 0 || part.Indices.Count == 0)
            {
                _emptyParts.Add($"{path} part {partIndex} '{part.Name}': vertices {part.Vertices.Count}, indices {part.Indices.Count}");
            }
        }

        if (parsed.Parts.Count == 0)
        {
            EquipmentOnly++;
            return;
        }

        if (parsed.Equipment.Count > 0)
        {
            DrawableWithHiddenEquipment++;
        }
        else
        {
            SkinnedDrawable++;
        }

        string family = model.Skeleton.Name;
        _families[family] = _families.GetValueOrDefault(family) + 1;
        FamilyByPath[path] = family;
        WarscapeWeightedReference reference = references.Single(candidate => candidate.Family == family);
        AccumulateVertexStatistics(path, parsed, reference);
    }

    private void AccumulateVertexStatistics(string path, WarscapeWeightedMeshFile parsed, WarscapeWeightedReference reference)
    {
        foreach (WarscapeWeightedPart part in parsed.Parts)
        {
            foreach (WarscapeWeightedVertex vertex in part.Vertices)
            {
                TotalVertices++;
                WarscapeWeightedSlots slots = WarscapeWeightedInfluenceReducer.Reduce(
                    path, part.Name, TotalVertices, vertex.Influences, reference.BoneCount);
                if (slots.RepeatsJoint)
                {
                    VerticesWithRepeatedJoint++;
                }

                if (slots.DroppedWeight > 0)
                {
                    ReducedVertices++;
                    MaxDroppedWeight = MathF.Max(MaxDroppedWeight, slots.DroppedWeight);
                }

                WarscapeWeightedBindVertex bind = WarscapeWeightedBindGeometry.Bind(vertex.Influences, reference.SourceWorlds);
                string source = bind.NormalSource.ToString();
                _normalSources[source] = _normalSources.GetValueOrDefault(source) + 1;
            }
        }
    }

    private void CountUnsupported(string message)
    {
        string category = message.Contains(ShipObservation, StringComparison.Ordinal) ? "ship"
            : message.Contains(HighEntropyObservation, StringComparison.Ordinal) ? "high-entropy"
            : message.Contains(UnrecognisedObservation, StringComparison.Ordinal) ? "unrecognised"
            : "other";
        _unsupported[category] = _unsupported.GetValueOrDefault(category) + 1;
        if (category == "other")
        {
            _failures.Add($"unsupported (other): {message}");
        }
    }

    private static byte[] ReadBytes(FileSystem fileSystem, string path)
    {
        FileSystemEntry entry = fileSystem.GetFile(path) ?? throw new InvalidDataException($"'{path}' is not in the packs.");
        using Stream stream = entry.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
