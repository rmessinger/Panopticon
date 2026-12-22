using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Panopticon.Mathematics;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Installed-pack RMV2 census: every .rigid_model_v2 entry is read and imported. Requires SHOGUN2_PATH.
/// Expected counts: deep dive section 3, "Import census (WI-C12b-03)".
/// </summary>
[Trait("Category", "Interactive")]
public sealed class Shogun2Rmv2Tests
{
    private const string Extension = ".rigid_model_v2";
    private const string NoLodsReason = "no LODs";
    private const string NoImportableLod0Reason = "no importable LOD 0 mesh";
    private const string ArmstrongGunPath = @"rigidmodels\artillery\armstrong_gun\armstrong_gun.rigid_model_v2";
    private const string CastleGatePath =
        @"rigidmodels\buildings\castle_01_gate\castle_01_gate_piece09_destruct01_gate_closed.rigid_model_v2";

    private readonly ITestOutputHelper _output;

    public Shogun2Rmv2Tests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Shogun2Fact]
    public void ImportsEveryRigidModelAndReportsOutcomes()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var entries = fileSystem
            .GetFilesInDirectory(string.Empty, "*" + Extension, SearchOption.AllDirectories)
            .ToList();
        Assert.Equal(3317, entries.Count);

        var census = new Census();
        var context = new AssetImportContext(fileSystem, null);
        foreach (var entry in entries)
        {
            census.Add(entry, context);
        }

        _output.WriteLine("RMV2 import census");
        _output.WriteLine($"Entries: {entries.Count}; reader failures: {census.ReadFailures}");
        _output.WriteLine($"Versions: 0 = {census.VersionCount(0)}, 1 = {census.VersionCount(1)}, 2 = {census.VersionCount(2)}");
        _output.WriteLine($"Files imported: {census.Imported}");
        _output.WriteLine($"Files with posed bone-bound meshes: {census.Posed}");
        _output.WriteLine($"Files with an unposed bone-bound mesh: {census.UnposedBound}");
        _output.WriteLine($"Files with skipped meshes: {census.FilesWithSkips}");
        _output.WriteLine("Failures by reason:");
        foreach (var (reason, count) in census.Failures)
        {
            _output.WriteLine($"  {count,6}  {reason}");
        }

        _output.WriteLine("Meshes skipped by reason:");
        foreach (var (reason, count) in census.Skips)
        {
            _output.WriteLine($"  {count,6}  {reason}");
        }

        _output.WriteLine($"Largest imported vertex count: {census.LargestVertexCount} ({census.LargestVertexPath})");
        _output.WriteLine("Stored-normal agreement per layout (triangles whose first vertex normal agrees in sign with the converted winding-reversed geometric normal):");
        foreach (var (label, tally) in census.Agreement)
        {
            _output.WriteLine($"  {label,-20} {tally.Agree,10} of {tally.Total,10} = {100.0 * tally.Agree / tally.Total,7:F2}%");
        }

        Assert.Equal(65, census.VersionCount(0));
        Assert.Equal(562, census.VersionCount(1));
        Assert.Equal(2690, census.VersionCount(2));
        Assert.Equal(0, census.ReadFailures);
        Assert.Equal(130, census.Posed);
        Assert.Equal(46, census.UnposedBound);

        // 155 files have no importable LOD 0 mesh (grass, empty decals, bow waves, declared-only
        // meshes); the reason split was measured by a scratch probe that agrees with these counts.
        var failureTotal = census.Failures.Values.Sum();
        Assert.Equal(22, census.FailureCount(NoLodsReason));
        Assert.Equal(155, census.FailureCount(NoImportableLod0Reason));
        Assert.Equal(22 + 155, failureTotal);

        foreach (var label in new[] { "stride 32", "stride 40", "stride 44" })
        {
            Assert.True(census.Agreement.ContainsKey(label), $"No triangles measured for {label}.");
            var tally = census.Agreement[label];
            Assert.True(tally.Total > 0, $"No triangles measured for {label}.");
            Assert.True(
                (double)tally.Agree / tally.Total >= 0.95,
                $"{label} stored-normal agreement {(double)tally.Agree / tally.Total:P2} is below 95%.");
        }

        var stored = census.Agreement["stride 52 stored"];
        var reversed = census.Agreement["stride 52 reversed"];
        Assert.True(
            (double)stored.Agree / stored.Total > (double)reversed.Agree / reversed.Total,
            "The stored stride 52 vector order does not have the higher agreement rate.");
    }

    [Shogun2Fact]
    public void ArmstrongGunAndCastleGatePieceImportWithMeasuredCounts()
    {
        var armstrong = ImportRequired(ArmstrongGunPath);
        Assert.Equal(6, armstrong.SubObjects.Count);
        Assert.Equal(9551, SumVertices(armstrong));
        Assert.Equal(22035, SumIndices(armstrong));
        // Posed on the skeleton clip's frame 0: the wheels sit on y = 0 and the barrel lies level.
        AssertBox(armstrong, minX: -1.202f, maxX: 1.878f, minY: -0.848f, maxY: 0.848f, minZ: -0.002f, maxZ: 1.428f);

        var castle = ImportRequired(CastleGatePath);
        Assert.Equal(4, castle.SubObjects.Count);
        Assert.Equal(450, SumVertices(castle));
        Assert.Equal(450, SumIndices(castle));
        AssertBox(castle, minX: -22.718f, maxX: -17.204f, minY: -4.879f, maxY: -4.331f, minZ: 7.0f, maxZ: 11.108f);
    }

    private static ImportedModel ImportRequired(string path)
    {
        var context = new AssetImportContext(Shogun2Install.CreateFileSystem(), null);
        var model = new Rmv2ModelImporter().ImportModel(path, context);
        Assert.NotNull(model);
        return model!;
    }

    private static int SumVertices(ImportedModel model)
    {
        return model.SubObjects.Sum(sub => ((ImportedMesh)sub.RenderObject).Vertices.Count);
    }

    private static int SumIndices(ImportedModel model)
    {
        return model.SubObjects.Sum(sub => ((ImportedMesh)sub.RenderObject).Indices.Count);
    }

    private static void AssertBox(
        ImportedModel model,
        float minX,
        float maxX,
        float minY,
        float maxY,
        float minZ,
        float maxZ)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var sub in model.SubObjects)
        {
            var box = ((ImportedMesh)sub.RenderObject).BoundingBox;
            min = Vector3.Min(min, box.Min);
            max = Vector3.Max(max, box.Max);
        }

        const float tolerance = 0.01f;
        Assert.InRange(min.X, minX - tolerance, minX + tolerance);
        Assert.InRange(max.X, maxX - tolerance, maxX + tolerance);
        Assert.InRange(min.Y, minY - tolerance, minY + tolerance);
        Assert.InRange(max.Y, maxY - tolerance, maxY + tolerance);
        Assert.InRange(min.Z, minZ - tolerance, minZ + tolerance);
        Assert.InRange(max.Z, maxZ - tolerance, maxZ + tolerance);
    }

    private sealed class Census
    {
        private readonly Dictionary<uint, int> _versions = new();

        public int ReadFailures { get; private set; }

        public int Imported { get; private set; }

        public int Posed { get; private set; }

        public int UnposedBound { get; private set; }

        public int FilesWithSkips { get; private set; }

        public uint LargestVertexCount { get; private set; }

        public string LargestVertexPath { get; private set; } = string.Empty;

        public SortedDictionary<string, int> Failures { get; } = new(StringComparer.Ordinal);

        public SortedDictionary<string, int> Skips { get; } = new(StringComparer.Ordinal);

        public SortedDictionary<string, (long Agree, long Total)> Agreement { get; } = new(StringComparer.Ordinal);

        public int VersionCount(uint version)
        {
            return _versions.TryGetValue(version, out var count) ? count : 0;
        }

        public int FailureCount(string reason)
        {
            return Failures.TryGetValue(reason, out var count) ? count : 0;
        }

        public void Add(FileSystemEntry entry, AssetImportContext context)
        {
            var path = entry.FilePath;

            Rmv2File file;
            try
            {
                using var stream = entry.Open();
                file = Rmv2File.Read(stream, path);
            }
            catch (Exception)
            {
                ReadFailures++;
                return;
            }

            _versions[file.Version] = VersionCount(file.Version) + 1;

            var importer = new Rmv2ModelImporter();
            ImportedModel? model;
            try
            {
                model = importer.ImportModel(path, context);
            }
            catch (Exception ex)
            {
                Increment(Failures, ClassifyFailure(ex));
                return;
            }

            if (model is null)
            {
                Increment(Failures, "null model");
                return;
            }

            Imported++;
            if (importer.Diagnostics.Notes.Any(note => note.Contains("bone-bound meshes posed on", StringComparison.Ordinal)))
            {
                Posed++;
            }

            if (importer.Diagnostics.Warnings.Any(warning => warning.Contains("imported unposed", StringComparison.Ordinal)))
            {
                UnposedBound++;
            }

            if (importer.Diagnostics.Warnings.Count > 0)
            {
                FilesWithSkips++;
            }

            foreach (var warning in importer.Diagnostics.Warnings)
            {
                Increment(Skips, ClassifySkip(warning));
            }

            foreach (var sub in model.SubObjects)
            {
                var mesh = (ImportedMesh)sub.RenderObject;
                if (mesh.Vertices.Count > LargestVertexCount)
                {
                    LargestVertexCount = (uint)mesh.Vertices.Count;
                    LargestVertexPath = sub.FullName;
                }
            }

            MeasureAgreement(path, file, model);
        }

        private void MeasureAgreement(string path, Rmv2File file, ImportedModel model)
        {
            var importedByName = model.SubObjects.ToDictionary(
                sub => sub.FullName,
                sub => (ImportedMesh)sub.RenderObject,
                StringComparer.Ordinal);

            foreach (var mesh in file.Lods[0].Meshes)
            {
                if (mesh.Vertices.Count == 0 || mesh.Vertices[0].Normal is null)
                {
                    continue;
                }

                var fullName = $"{path}.{mesh.Index}.{mesh.ModelName}";
                if (!importedByName.TryGetValue(fullName, out var converted))
                {
                    continue;
                }

                if (mesh.Stride == 52)
                {
                    AddAgreement("stride 52 stored", converted, mesh, reversedOrder: false);
                    AddAgreement("stride 52 reversed", converted, mesh, reversedOrder: true);
                }
                else
                {
                    AddAgreement($"stride {mesh.Stride}", converted, mesh, reversedOrder: false);
                }
            }
        }

        private void AddAgreement(string label, ImportedMesh converted, Rmv2Mesh source, bool reversedOrder)
        {
            long agree = 0;
            long total = 0;
            for (var t = 0; t < converted.Indices.Count; t += 3)
            {
                var i0 = converted.Indices[t];
                var i1 = converted.Indices[t + 1];
                var i2 = converted.Indices[t + 2];

                var p0 = converted.Vertices[i0].Position;
                var geometric = Vector3.Cross(
                    converted.Vertices[i1].Position - p0,
                    converted.Vertices[i2].Position - p0);
                if (geometric.LengthSquared() == 0.0f)
                {
                    continue;
                }

                var normal = reversedOrder
                    ? ReversedEngineNormal(source.Vertices[i0].Normal!.Value)
                    : converted.Vertices[i0].Normal;

                total++;
                if (Vector3.Dot(geometric, normal) > 0.0f)
                {
                    agree++;
                }
            }

            var current = Agreement.TryGetValue(label, out var tally) ? tally : (0L, 0L);
            Agreement[label] = (current.Item1 + agree, current.Item2 + total);
        }

        private static Vector3 ReversedEngineNormal(Vector3 stored)
        {
            var engine = Shogun2AxisSystem.ToEngineDirection(new Vector3(stored.Z, stored.Y, stored.X));
            var length = engine.Length();
            return length > 0.0f ? engine / length : Vector3.UnitZ;
        }

        private static string ClassifyFailure(Exception ex)
        {
            if (ex.Message.Contains(NoLodsReason, StringComparison.Ordinal))
            {
                return NoLodsReason;
            }

            if (ex.Message.Contains(NoImportableLod0Reason, StringComparison.Ordinal))
            {
                return NoImportableLod0Reason;
            }

            return ex.GetType().Name;
        }

        private static string ClassifySkip(string warning)
        {
            if (warning.Contains("no geometry", StringComparison.Ordinal))
            {
                return "no geometry";
            }

            if (warning.Contains("unsupported vertex layout", StringComparison.Ordinal))
            {
                return "unsupported vertex layout";
            }

            if (warning.Contains("duplicate of mesh", StringComparison.Ordinal))
            {
                return "duplicate of mesh";
            }

            return "other";
        }

        private static void Increment(IDictionary<string, int> counts, string key)
        {
            counts[key] = counts.TryGetValue(key, out var count) ? count + 1 : 1;
        }
    }
}
