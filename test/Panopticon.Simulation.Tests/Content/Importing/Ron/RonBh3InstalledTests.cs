using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Gltf;
using Panopticon.Content.Importing.Ron;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Ron;

/// <summary>
/// Installed Rise of Nations BH3 importer census (OP #1259): every install <c>.bh3</c> file is
/// enumerated case-insensitively and recursively, imported through the actual
/// <see cref="IModelImporter"/> (ExternalFormatFactory, format <c>RON_BH3</c>), and assigned
/// exactly one classified outcome with path and reason. Bound proof tests resolve the three
/// documented proof units through the unit catalog and call <c>ImportUnit</c>, asserting the
/// actual texture binding, the XML scale on the root bone, and the measured bone, vertex, and
/// triangle counts. Exact counts are measured values of the documented corpus version
/// 00.2024.06.2000 and are asserted only when the install reports that version; the
/// classification invariants (one outcome per file, reasons for Unsupported and Failed, nothing
/// unclassified or ignored) hold on any install. No assertion requires every file to import.
/// Requires RON_PATH; no game asset is copied into the source.
/// </summary>
[Trait("Category", "Interactive")]
[Collection("Ron install")]
public sealed class RonBh3InstalledTests
{
    private const string DocumentedVersion = "00.2024.06.2000";

    // Measured values of the documented corpus (deep dive sections 2.1, 2.3, and 7): 1844
    // single-pair files import cleanly; the three two-pair files are Unsupported.
    private const int ExpectedBh3Files = 1847;
    private const int ExpectedImportedFiles = 1844;
    private const int ExpectedImportedWithDiagnosticsFiles = 0;
    private const int ExpectedUnsupportedFiles = 3;
    private const int ExpectedFailedFiles = 0;

    // Stable reason of the BH3 reader for a second mesh and bone pair; the reader exposes no
    // constant, Bh3File.Read carries the literal.
    private const string MultiPartRootReason = "multi_part_root";

    private static readonly string[] ExpectedMultiPartPaths =
    [
        "art/citizen6_fem_Na.BH3",
        "art/granary_3kz.BH3",
        "art/merchantfleet.BH3",
    ];

    // Measured proof units (deep dive section 2.4 and section 4.5) and the non-opaque texel
    // counts the texture inspection reports for their textures under the provisional alpha
    // policy (deep dive section 2.6).
    private static readonly ProofUnit Hoplite =
        new("HOPLITE-DEFAULT-AGE0", "art/hoplite.bh3", "art/hoplite.bh3", "art/hoplite.tga", "art/hoplite.tga", 1.15f, 29, 181, 209, ExpectedHopliteNonOpaqueTexels);

    private static readonly ProofUnit HorseArcher =
        new("HORSEARCHER-DEFAULT-AGE0", "art/horsearcher.bh3", "art/horsearcher.BH3", "art/horsearcher.tga", "art/horsearcher.tga", 1.0f, 41, 319, 327, ExpectedHorseArcherNonOpaqueTexels);

    private static readonly ProofUnit MediumTank =
        new("MEDIUMTANK-DEFAULT-AGE0", "art/Euro_Mtank.bh3", "art/Euro_MTank.BH3", "art/Euro_Mtank.tga", "art/Euro_MTank.tga", 0.9f, 12, 359, 255, ExpectedMediumTankNonOpaqueTexels);

    private const int ExpectedHopliteNonOpaqueTexels = 1079;
    private const int ExpectedHorseArcherNonOpaqueTexels = 3060;
    private const int ExpectedMediumTankNonOpaqueTexels = 3448;

    // One shared catalog for the class: the install tree is indexed once, not once per test.
    private static readonly RonUnitCatalog SharedCatalog = RonInstall.CreateCatalog();

    private readonly ITestOutputHelper _output;

    public RonBh3InstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [RonFact]
    public void Bh3Census_ClassifiesEveryInstallFileWithExactlyOneOutcome()
    {
        var fileSystem = RonInstall.CreateFileSystem();
        var context = new AssetImportContext(fileSystem, language: null);
        var version = ReadInstallVersion(fileSystem);
        var corpusIsDocumented = string.Equals(version, DocumentedVersion, StringComparison.Ordinal);

        var paths = fileSystem
            .GetFilesInDirectory(string.Empty, "*.bh3", SearchOption.AllDirectories)
            .Select(entry => RonPathNormalizer.Normalize(entry.FilePath))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

        var entries = new List<CensusEntry>(paths.Count);
        var anomalies = new List<string>();

        foreach (var path in paths)
        {
            var sink = new ExternalImportDiagnostics();
            IModelImporter importer = CreateImporter(sink);
            entries.Add(Classify(path, importer, context, sink, anomalies));
        }

        var statusCounts = entries.GroupBy(entry => entry.Status).ToDictionary(group => group.Key, group => group.Count());
        var reasonCounts = entries
            .Where(entry => entry.Reason.Length > 0)
            .GroupBy(entry => entry.Reason, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

        _output.WriteLine($"Install version: {version ?? "<missing>"}; documented corpus: {corpusIsDocumented}");
        _output.WriteLine($"Enumerated {paths.Count} .bh3 files case-insensitively under the install root.");
        foreach (var entry in entries)
        {
            _output.WriteLine(entry.Reason.Length > 0
                ? $"{entry.Status} {entry.Path} ({entry.Reason})"
                : $"{entry.Status} {entry.Path}");
        }

        _output.WriteLine("Outcome counts:");
        foreach (var status in new[]
                 {
                     ExternalImportStatus.Imported,
                     ExternalImportStatus.ImportedWithDiagnostics,
                     ExternalImportStatus.Unsupported,
                     ExternalImportStatus.Failed,
                 })
        {
            _output.WriteLine($"  {status}: {statusCounts.GetValueOrDefault(status)}");
        }

        _output.WriteLine("Reason counts:");
        foreach (var (reason, count) in reasonCounts.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            _output.WriteLine($"  {count,6}  {reason}");
        }

        if (anomalies.Count > 0)
        {
            _output.WriteLine("Anomalies:");
            foreach (var anomaly in anomalies)
            {
                _output.WriteLine($"  {anomaly}");
            }
        }

        // Exactly one outcome per discovered file; the loop above guarantees the pairing, the
        // equality asserts it against the enumeration.
        Assert.Equal(paths.Count, entries.Count);

        // Nothing escaped classification: no uncaught-exception fallback, no null return without
        // a classified entry, no model produced alongside a Failed or Unsupported entry.
        Assert.True(anomalies.Count == 0, string.Join(Environment.NewLine, anomalies));

        // Every outcome that did not import cleanly carries a reason, and imported-with-
        // diagnostics names what was ignored.
        foreach (var entry in entries)
        {
            if (entry.Status is not ExternalImportStatus.Imported)
            {
                Assert.False(
                    entry.Reason.Length == 0,
                    $"Outcome {entry.Status} for '{entry.Path}' carries no reason.");
            }
        }

        if (!corpusIsDocumented)
        {
            _output.WriteLine(
                "Install version differs from the documented corpus; the exact corpus and outcome counts are not asserted.");
            return;
        }

        Assert.Equal(ExpectedBh3Files, paths.Count);
        Assert.Equal(ExpectedImportedFiles, statusCounts.GetValueOrDefault(ExternalImportStatus.Imported));
        Assert.Equal(
            ExpectedImportedWithDiagnosticsFiles,
            statusCounts.GetValueOrDefault(ExternalImportStatus.ImportedWithDiagnostics));
        Assert.Equal(ExpectedUnsupportedFiles, statusCounts.GetValueOrDefault(ExternalImportStatus.Unsupported));
        Assert.Equal(ExpectedFailedFiles, statusCounts.GetValueOrDefault(ExternalImportStatus.Failed));

        var unsupported = entries.Where(entry => entry.Status == ExternalImportStatus.Unsupported).ToList();
        Assert.Equal(
            ExpectedMultiPartPaths.OrderBy(path => path, StringComparer.Ordinal).ToArray(),
            unsupported.Select(entry => entry.Path).OrderBy(path => path, StringComparer.Ordinal).ToArray());
        Assert.All(unsupported, entry => Assert.Equal(MultiPartRootReason, entry.Reason));
    }

    [RonFact]
    public void HopliteImportUnit_BindsTextureScaleAndMeasuredCounts()
    {
        AssertBoundProofUnit(Hoplite);
    }

    [RonFact]
    public void HorseArcherImportUnit_BindsTextureScaleAndMeasuredCounts()
    {
        AssertBoundProofUnit(HorseArcher);
    }

    [RonFact]
    public void MediumTankImportUnit_BindsTextureScaleAndMeasuredCounts()
    {
        AssertBoundProofUnit(MediumTank);
    }

    [RonFact]
    public void UnboundImportModel_ImportsHopliteUntexturedAtUnitScaleOne()
    {
        var fileSystem = RonInstall.CreateFileSystem();
        var context = new AssetImportContext(fileSystem, language: null);
        var sink = new ExternalImportDiagnostics();
        var importer = CreateImporter(sink);

        var model = importer.ImportModel("art/hoplite.bh3", context);

        Assert.NotNull(model);
        Assert.Empty(sink.Entries);
        var mesh = Assert.IsType<ImportedMesh>(Assert.Single(model!.SubObjects).RenderObject);
        var pbr = Assert.Single(mesh.Materials).PbrMetallicRoughness;
        Assert.NotNull(pbr);
        Assert.Null(pbr!.BaseColorTexture);
        Assert.Equal(1.0f, model.Skeleton.Bones[0].BindScale);
    }

    private void AssertBoundProofUnit(ProofUnit proof)
    {
        var fileSystem = RonInstall.CreateFileSystem();
        var context = new AssetImportContext(fileSystem, language: null);
        var version = ReadInstallVersion(fileSystem);
        var corpusIsDocumented = string.Equals(version, DocumentedVersion, StringComparison.Ordinal);

        var resolve = SharedCatalog.ResolveUnit(proof.UnitKey);
        Assert.Empty(resolve.Diagnostics.Entries);
        Assert.NotNull(resolve.Binding);
        var binding = resolve.Binding!;

        if (corpusIsDocumented)
        {
            Assert.Equal(proof.ModelPath, binding.ModelPath);
            Assert.Equal(proof.ResolvedModelPath, binding.ResolvedModelPath);
            Assert.Equal(proof.TexturePath, binding.TexturePath);
            Assert.Equal(proof.ResolvedTexturePath, binding.ResolvedTexturePath);
            Assert.Equal(proof.Scale, binding.Scale);
        }

        var sink = new ExternalImportDiagnostics();
        RonModelImporter importer = CreateImporter(sink);

        var model = importer.ImportUnit(binding, context);

        Assert.NotNull(model);

        // Every proof texture carries non-opaque texels, so the provisional opaque alpha policy
        // reports exactly one alpha_policy_provisional entry naming the texture and unit.
        var diagnostics = sink.Entries;
        _output.WriteLine($"{proof.UnitKey} diagnostics: {diagnostics.Count}");
        foreach (var diagnostic in diagnostics)
        {
            _output.WriteLine($"  {diagnostic.Status} {diagnostic.Reason} '{diagnostic.Path}' slot {diagnostic.Slot}");
        }

        if (corpusIsDocumented)
        {
            var diagnostic = Assert.Single(diagnostics);
            Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, diagnostic.Status);
            Assert.Equal(RonModelImporter.AlphaPolicyProvisionalReason, diagnostic.Reason);
            Assert.Equal(proof.ResolvedTexturePath, diagnostic.Path);
            Assert.Equal(proof.UnitKey, diagnostic.UnitKey);
            Assert.Equal($"non_opaque_texels {proof.NonOpaqueTexels.ToString(System.Globalization.CultureInfo.InvariantCulture)}", diagnostic.Slot);
        }

        var subObject = Assert.Single(model!.SubObjects);
        Assert.Equal(proof.UnitKey, subObject.FullName);
        var mesh = Assert.IsType<ImportedMesh>(subObject.RenderObject);
        Assert.True(mesh.IsSkinned);

        var material = Assert.Single(mesh.Materials);
        Assert.Equal(ImportedMaterial.PbrMetallicRoughnessFamily, material.ShaderFamily);
        var pbr = material.PbrMetallicRoughness;
        Assert.NotNull(pbr);
        Assert.Equal(RonModelImporter.RonProvisionalAlphaMode, pbr!.AlphaMode);

        Assert.NotNull(pbr.BaseColorTexture);
        var texture = pbr.BaseColorTexture!;
        Assert.Equal(ImportedImageSourceKind.VirtualPath, texture.ImageSource.Kind);
        Assert.Equal(ImportedTextureRole.BaseColor, texture.Role);
        Assert.Equal(0, texture.UvSet);

        // The bound texture is the XML texture resolved on disk, not a stem inferred from the
        // model, so the virtual path matches the catalog's resolved casing exactly.
        Assert.Equal(binding.ResolvedTexturePath, texture.ImageSource.VirtualPath);

        var skeleton = model.Skeleton;
        var rootBone = skeleton.Bones[0];
        Assert.Equal(-1, rootBone.ParentIndex);

        // The XML scale lands on the root bone's bind transform alone.
        Assert.Equal(binding.Scale, rootBone.BindScale);
        Assert.All(skeleton.Bones.Skip(1), bone => Assert.Equal(1.0f, bone.BindScale));

        if (corpusIsDocumented)
        {
            Assert.Equal(proof.UnitKey, skeleton.Name);
            Assert.Equal(proof.Bones, skeleton.Bones.Count);
            Assert.Equal(proof.Vertices, mesh.Vertices.Count);
            Assert.Equal(proof.Triangles * 3, mesh.Indices.Count);
        }

        var part = Assert.Single(mesh.MeshParts);
        Assert.Equal(0u, part.StartIndex);
        Assert.Equal((uint)mesh.Indices.Count, part.IndexCount);
        Assert.Equal(0, part.MaterialIndex);
        Assert.All(mesh.Vertices, vertex =>
        {
            Assert.Equal(1.0f, vertex.BoneWeight0);
            Assert.True(vertex.BoneIndex0 < (uint)skeleton.Bones.Count);
        });
    }

    private static RonModelImporter CreateImporter(ExternalImportDiagnostics sink)
    {
        Assert.True(
            ExternalFormatFactory.TryCreateModelImporter(
                RonModelImporter.FormatId,
                new ExternalImporterOptions(new GltfImportOptions(), null, sink),
                out var importer),
            $"The factory must create the {RonModelImporter.FormatId} model importer.");
        var modelImporter = Assert.IsType<RonModelImporter>(importer);
        return modelImporter;
    }

    /// <summary>
    /// Classifies one file into exactly one census outcome. Classified reader exceptions map to
    /// Unsupported or Failed through their stable reason; any other exception or a null return
    /// without a classified entry is recorded as an anomaly so nothing is silently ignored.
    /// </summary>
    private static CensusEntry Classify(
        string path,
        IModelImporter importer,
        AssetImportContext context,
        ExternalImportDiagnostics sink,
        List<string> anomalies)
    {
        ImportedModel? model = null;
        try
        {
            model = importer.ImportModel(path, context);
        }
        catch (BigHugeGamesUnsupportedException exception)
        {
            if (exception.Reason.Length == 0)
            {
                anomalies.Add($"{path}: {nameof(BigHugeGamesUnsupportedException)} without a reason.");
            }

            return new CensusEntry(path, ExternalImportStatus.Unsupported, exception.Reason);
        }
        catch (BigHugeGamesChunkException exception)
        {
            if (exception.Reason.Length == 0)
            {
                anomalies.Add($"{path}: {nameof(BigHugeGamesChunkException)} without a reason.");
            }

            return new CensusEntry(path, ExternalImportStatus.Failed, exception.Reason);
        }
        catch (Exception exception)
        {
            // The importer reports every classified failure in the sink before throwing; an
            // exception without a blocking entry is not one of the classified outcomes.
            var blocking = FindBlocking(sink);
            if (blocking is null)
            {
                anomalies.Add($"{path}: unclassified {exception.GetType().Name}: {exception.Message}");
                return new CensusEntry(path, ExternalImportStatus.Failed, "unclassified_exception");
            }

            return blocking;
        }

        if (model is not null)
        {
            var blocking = FindBlocking(sink);
            if (blocking is not null)
            {
                anomalies.Add($"{path}: the importer returned a model alongside a {blocking.Status} entry '{blocking.Reason}'.");
            }

            var reasons = sink.Entries
                .Where(entry => entry.Status == ExternalImportStatus.ImportedWithDiagnostics)
                .Select(entry => entry.Reason)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            return new CensusEntry(
                path,
                reasons.Length > 0 ? ExternalImportStatus.ImportedWithDiagnostics : ExternalImportStatus.Imported,
                string.Join(";", reasons));
        }

        var failed = FindBlocking(sink);
        if (failed is null)
        {
            anomalies.Add($"{path}: the importer returned null without a classified diagnostics entry.");
            return new CensusEntry(path, ExternalImportStatus.Failed, "unclassified_null");
        }

        return failed;
    }

    private static CensusEntry? FindBlocking(ExternalImportDiagnostics sink)
    {
        var entry = sink.Entries.FirstOrDefault(
            candidate => candidate.Status is ExternalImportStatus.Failed or ExternalImportStatus.Unsupported);
        return entry is null ? null : new CensusEntry(entry.Path, entry.Status, entry.Reason);
    }

    private static string? ReadInstallVersion(FileSystem fileSystem)
    {
        var entry = fileSystem.GetFile(RonDefinition.VersionMarkerPath);
        if (entry is null)
        {
            return null;
        }

        using var stream = entry.Open();
        return XElement.Load(stream).Element("VERSION")?.Attribute("current_version")?.Value;
    }

    private sealed record CensusEntry(string Path, ExternalImportStatus Status, string Reason);

    /// <summary>
    /// One documented proof unit: XML model and texture paths, their actual disk casing, the XML
    /// scale, the measured bone, vertex, and triangle counts, and the measured non-opaque texel
    /// count of its texture.
    /// </summary>
    private sealed record ProofUnit(
        string UnitKey,
        string ModelPath,
        string ResolvedModelPath,
        string TexturePath,
        string ResolvedTexturePath,
        float Scale,
        int Bones,
        int Vertices,
        int Triangles,
        int NonOpaqueTexels);
}
