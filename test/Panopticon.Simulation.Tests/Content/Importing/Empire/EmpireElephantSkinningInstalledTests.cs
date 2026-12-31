using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Panopticon.Tools.TestHarness;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// EMPIRE skinning error in source mm against full influence, per family (skeleton), over every LOD of its chain, every clip
/// of its mount tables and every frame. (a) single bind position, (b) four influences, (c) the importer's current slots.
/// Interactive: requires EMPIRE_TOTAL_WAR_PATH and skips at discovery when unset.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class EmpireElephantSkinningInstalledTests
{
    /// <summary>
    /// Largest allowed excess of a measured max or p99 over its baseline, in mm. Baselines are pinned from earlier runs;
    /// a value differing from its baseline by more than 0.02 mm is printed.
    /// </summary>
    private const double BaselineToleranceMm = 0.1;

    private static readonly Family[] Families =
    [
        new("elephant", 4, 25, 5278026,
            [
                new(1748, 28, new(63.37, 3.34), new(33.95, 0.44), new(63.37, 5.50)),
                new(1166, 26, new(63.37, 2.82), new(33.95, 3.05), new(63.37, 6.02)),
                new(783, 28, new(59.45, 3.87), new(217.77, 12.87), new(216.64, 14.90)),
                new(385, 19, new(50.28, 4.88), new(130.81, 9.08), new(130.81, 11.89)),
            ],
            new(4082, 101, new(63.37, 3.46), new(217.77, 5.39), new(216.64, 7.67))),
        new("camel", 4, 25, 4622416,
            [
                new(1611, 0, new(11.34, 0.39), new(0.00, 0.00), new(11.34, 0.39)),
                new(1229, 0, new(11.35, 0.23), new(0.00, 0.00), new(11.35, 0.23)),
                new(830, 0, new(5.36, 0.22), new(0.00, 0.00), new(5.36, 0.22)),
                new(346, 2, new(30.71, 7.89), new(39.77, 0.00), new(39.77, 8.84)),
            ],
            new(4016, 2, new(30.71, 1.13), new(39.77, 0.00), new(39.77, 1.18))),
    ];

    private static readonly Dictionary<string, Lazy<Report>> Cache = Families.ToDictionary(
        family => family.Skeleton,
        family => new Lazy<Report>(() => Measure(family.Skeleton)));

    private readonly ITestOutputHelper _output;

    public EmpireElephantSkinningInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [EmpireFact]
    public void ClipsLodsAndVertexCountsAreExact()
    {
        foreach (Family family in Families)
        {
            Report report = Cache[family.Skeleton].Value;
            Print(family.Skeleton, report);
            Assert.Equal(family.Lods, report.Lods.Count);
            Assert.Equal(family.Clips, report.Clips);
            Assert.Empty(report.Excluded);
            Assert.Empty(report.Unbound);
            for (int k = 0; k < family.PerLod.Length; k++)
            {
                Assert.Equal(family.PerLod[k].Vertices, report.Lods[k].Vertices);
                Assert.Equal(family.PerLod[k].OverFour, report.Lods[k].OverFour);
            }

            Assert.Equal(family.Pooled.Vertices, report.Pooled.Vertices);
            Assert.Equal(family.Pooled.OverFour, report.Pooled.OverFour);
            Assert.Equal(family.Samples, report.Pooled.Samples);
        }
    }

    [EmpireFact]
    public void ErrorsStayWithinBaselinesAndSingleJointsMatchFullInfluence()
    {
        foreach (Family family in Families)
        {
            Report report = Cache[family.Skeleton].Value;
            foreach ((Lod lod, Baseline baseline) in report.Lods.Zip(family.PerLod).Append((report.Pooled, family.Pooled)))
            {
                string where = $"{family.Skeleton} {lod.Name}";
                Check(where, "a", lod.Single, baseline.Single);
                Check(where, "b", lod.Four, baseline.Four);
                Check(where, "c", lod.Current, baseline.Current);
                Assert.True(lod.SingleJointViolations == 0, $"{where}: {lod.SingleJointViolations} single-joint sample(s) at or beyond {BaselineToleranceMm} mm.");
            }
        }
    }

    private static void Check(string where, string letter, Summary measured, Cut baseline)
    {
        Assert.True(measured.Max <= baseline.Max + BaselineToleranceMm, $"{where} ({letter}) max {measured.Max:F4} mm exceeds baseline {baseline.Max} mm.");
        Assert.True(measured.P99 <= baseline.P99 + BaselineToleranceMm, $"{where} ({letter}) p99 {measured.P99:F4} mm exceeds baseline {baseline.P99} mm.");
    }

    private void Print(string family, Report report)
    {
        _output.WriteLine($"{family}: {report.Lods.Count} LOD(s), {report.Clips} clip(s), {report.Excluded.Count} excluded, {report.Unbound.Count} unbound slot(s).");
        foreach (string text in report.Excluded.Concat(report.Unbound))
        {
            _output.WriteLine($"  not measured: {text}");
        }

        foreach (Lod lod in report.Lods.Append(report.Pooled))
        {
            string line = $"{family} {lod.Name}: vertices {lod.Vertices}, over four {lod.OverFour}, samples {lod.Samples} | " +
                          $"(a) max {lod.Single.Max:F4} p99 {lod.Single.P99:F4} mean {lod.Single.Mean:F4} | " +
                          $"(b) max {lod.Four.Max:F4} p99 {lod.Four.P99:F4} mean {lod.Four.Mean:F4} | " +
                          $"(c) max {lod.Current.Max:F4} p99 {lod.Current.P99:F4} mean {lod.Current.Mean:F4}";
            _output.WriteLine(line);
            Console.WriteLine(line);
        }
    }

    private static Report Measure(string skeleton)
    {
        using var fileSystem = EmpireInstall.CreateFileSystem();
        ElephantChain chain = WarscapeElephantProofChain.Find(fileSystem, skeleton) ?? throw new InvalidDataException($"No '{skeleton}' chain.");
        var tables = WarscapeTables.Load(fileSystem, WarscapeSchemas.For(WarscapeTitle.Empire));
        var binder = new WarscapeAnimationBinder(fileSystem);
        var unbound = new List<string>();
        var excluded = new List<string>();
        var clips = new List<ImportedAnimation>();
        foreach (string path in Clips(fileSystem, binder, MountTables(tables, binder, skeleton), unbound))
        {
            ImportedAnimation? clip = LoadClip(fileSystem, path, out string? reason);
            if (clip is null)
            {
                excluded.Add($"{path}: {reason}");
            }
            else
            {
                clips.Add(clip);
            }
        }

        IReadOnlyList<WarscapeWeightedReference> references = WarscapeWeightedReferences.For(fileSystem);
        WarscapeWeightedReference reference = references.Single(candidate => candidate.Family == skeleton);
        var lods = chain.LodFiles.Select(path => MeasureLod(fileSystem, references, reference, path, clips)).ToList();
        Lod pooled = new(
            "pooled",
            lods.Sum(lod => lod.Lod.Vertices),
            lods.Sum(lod => lod.Lod.OverFour),
            lods.Sum(lod => lod.Lod.Samples),
            Summarize(lods.SelectMany(lod => lod.Single).ToArray()),
            Summarize(lods.SelectMany(lod => lod.Four).ToArray()),
            Summarize(lods.SelectMany(lod => lod.Current).ToArray()),
            lods.Sum(lod => lod.Lod.SingleJointViolations));
        return new Report(lods.Select(lod => lod.Lod).ToList(), pooled, clips.Count, excluded, unbound);
    }

    private static (Lod Lod, double[] Single, double[] Four, double[] Current) MeasureLod(
        FileSystem fileSystem,
        IReadOnlyList<WarscapeWeightedReference> references,
        WarscapeWeightedReference reference,
        string path,
        List<ImportedAnimation> clips)
    {
        IReadOnlyList<Vertex> vertices = ImportVertices(fileSystem, references, path);
        var single = new List<double>();
        var four = new List<double>();
        var current = new List<double>();
        long violations = 0;
        foreach (ImportedAnimation clip in clips)
        {
            foreach (Matrix4x4[] posed in WarscapeSkinningComparison.World(clip, reference.Skeleton.Bones))
            {
                Matrix4x4[] skin = WarscapeSkinningComparison.Skin(posed, reference.Skeleton.Bones);
                foreach (Vertex vertex in vertices)
                {
                    Vector3 truth = WarscapeSkinningComparison.Full(vertex.Influences, posed);
                    double c = WarscapeSkinningComparison.Mm(WarscapeSkinningComparison.Current(vertex.Imported, skin), truth);
                    single.Add(WarscapeSkinningComparison.Mm(WarscapeSkinningComparison.SingleBind(vertex.Influences, vertex.Imported.Position, skin), truth));
                    four.Add(WarscapeSkinningComparison.Mm(WarscapeSkinningComparison.Four(vertex.Influences, posed, vertex.Kept), truth));
                    current.Add(c);
                    violations += vertex.SingleJoint && c >= BaselineToleranceMm ? 1 : 0;
                }
            }
        }

        var lod = new Lod(
            Path.GetFileName(path),
            vertices.Count,
            vertices.Count(vertex => vertex.OverFour),
            single.Count,
            Summarize(single.ToArray()),
            Summarize(four.ToArray()),
            Summarize(current.ToArray()),
            violations);
        return (lod, single.ToArray(), four.ToArray(), current.ToArray());
    }

    /// <summary>Exact max, p99 (sorted entry (long)(n * 0.99)) and mean. Sorts in place.</summary>
    private static Summary Summarize(double[] values)
    {
        Array.Sort(values);
        return new Summary(values[^1], WarscapeSkinningComparison.Percentile99(values), values.Average());
    }

    private static List<Vertex> ImportVertices(FileSystem fileSystem, IReadOnlyList<WarscapeWeightedReference> references, string path)
    {
        ImportedModel model = new WarscapeWeightedModelImporter(new ExternalImportDiagnostics(), references)
            .ImportModel(path, new AssetImportContext(fileSystem, null))
            ?? throw new InvalidDataException($"'{path}' did not import.");
        FileSystemEntry entry = fileSystem.GetFile(path) ?? throw new InvalidDataException($"'{path}' is not in the packs.");
        using var memory = new MemoryStream();
        using (Stream stream = entry.Open())
        {
            stream.CopyTo(memory);
        }

        WarscapeWeightedMeshFile file = WarscapeWeightedMeshFile.Read(memory.ToArray(), path);
        var parts = file.Parts.Where(part => part.Vertices.Count > 0 && part.Indices.Count > 0).ToList();
        var skinned = model.SubObjects.Select(sub => sub.RenderObject).OfType<ImportedMesh>().ToList();
        if (skinned.Count != parts.Count)
        {
            throw new InvalidDataException($"'{path}': {skinned.Count} sub-objects for {parts.Count} parts.");
        }

        int boneCount = references.Single(candidate => candidate.Family == model.Skeleton.Name).BoneCount;
        var vertices = new List<Vertex>();
        for (int p = 0; p < parts.Count; p++)
        {
            if (skinned[p].Vertices.Count != parts[p].Vertices.Count)
            {
                throw new InvalidDataException($"'{path}' part {p}: {skinned[p].Vertices.Count} vertices for {parts[p].Vertices.Count}.");
            }

            for (int i = 0; i < parts[p].Vertices.Count; i++)
            {
                IReadOnlyList<WarscapeWeightedInfluence> influences = parts[p].Vertices[i].Influences;
                int merged = WarscapeSkinningComparison.MergedJoints(influences).Count;
                HashSet<uint> kept = WarscapeSkinningComparison.KeptJoints(path, parts[p].Name, i, influences, boneCount);
                vertices.Add(new Vertex(skinned[p].Vertices[i], influences, kept, merged == 1, merged > 4));
            }
        }

        return vertices;
    }

    /// <summary>Clip import through the production importer. Null with the reason when it is missing or binds to its own frame 0.</summary>
    private static ImportedAnimation? LoadClip(FileSystem fileSystem, string path, out string? reason)
    {
        var diagnostics = new ExternalImportDiagnostics();
        try
        {
            ImportedAnimation? anim = new WarscapeAnimationImporter(diagnostics).ImportAnimation(path, new AssetImportContext(fileSystem, null));
            reason = anim is null ? "not in the packs"
                : diagnostics.Entries.Any(entry => entry.Reason == "no_reference_skeleton") ? "binds to its own frame 0" : null;
            return reason is null ? anim : null;
        }
        catch (Exception exception) when (exception is NotSupportedException or InvalidDataException)
        {
            reason = exception.Message;
            return null;
        }
    }

    private static List<string> MountTables(WarscapeTables tables, WarscapeAnimationBinder binder, string skeleton)
    {
        return tables.UnitStatsLand.Rows
            .Select(row => row.Get<string?>("mount_animations_table"))
            .Where(name => !string.IsNullOrEmpty(name))
            .Select(name => name!)
            .Distinct(StringComparer.Ordinal)
            .Where(name => binder.FindTable(name) is { } table && table.SkeletonType == skeleton)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Clips of every slot of every table, through the production binder. Unbound slots are recorded, not skipped.</summary>
    private static List<string> Clips(FileSystem fileSystem, WarscapeAnimationBinder binder, IEnumerable<string> tableNames, List<string> unbound)
    {
        var clips = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string name in tableNames)
        {
            AnimationTable table = binder.FindTable(name) ?? throw new InvalidDataException($"Table '{name}' is not defined.");
            var slots = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (AnimationTableFragment fragment in table.Fragments)
            {
                string path = "animations/battleconfiguration/" + fragment.Name + ".txt";
                if (fileSystem.GetFile(path) is null)
                {
                    unbound.Add($"{name}: fragment '{path}' is not in the packs");
                }
                else
                {
                    slots.UnionWith(FragmentFile.Parse(WarscapePaths.ReadText(fileSystem, path), path, AnimationTextDialect.Empire).Slots.Keys);
                }
            }

            foreach (string slot in slots)
            {
                BindingOutcome<ClipSlotBinding> outcome = binder.BindSlot(table, slot);
                if (!outcome.IsBound)
                {
                    unbound.Add($"{name}/{slot}: {outcome.Reason}");
                    continue;
                }

                foreach (ClipVariant variant in outcome.Value!.Variants)
                {
                    clips.Add(variant.File.Path.Replace('\\', '/'));
                }
            }
        }

        return clips.ToList();
    }

    private sealed record Vertex(ImportedVertex Imported, IReadOnlyList<WarscapeWeightedInfluence> Influences, HashSet<uint> Kept, bool SingleJoint, bool OverFour);

    private sealed record Summary(double Max, double P99, double Mean);

    private sealed record Lod(string Name, int Vertices, int OverFour, long Samples, Summary Single, Summary Four, Summary Current, long SingleJointViolations);

    private sealed record Cut(double Max, double P99);

    private sealed record Baseline(int Vertices, int OverFour, Cut Single, Cut Four, Cut Current);

    private sealed record Family(string Skeleton, int Lods, int Clips, long Samples, Baseline[] PerLod, Baseline Pooled);

    private sealed record Report(IReadOnlyList<Lod> Lods, Lod Pooled, int Clips, IReadOnlyList<string> Excluded, IReadOnlyList<string> Unbound);
}
