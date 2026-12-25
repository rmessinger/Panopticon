#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.Content.Loaders;
using Panopticon.FileFormats.BigHugeGames;
using Panopticon.IO;
using Panopticon.Mathematics;
using Panopticon.Tests.Data.WarBuilder;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Installed Rise of Legends tests over the operator's game root
/// (RISE_OF_LEGENDS_PATH), skipped without it. The proof units import through
/// LoadFromInstall plus WarBuilderBigFileSystem with pinned measured counts
/// and no GPU work; the corpus census classifies every archived and loose .bh3
/// through the reader and every .tga by header signature, printing the counts
/// for the record. Chirality and outward-facing checks pin the imported
/// bind-pose behavior across the Y-reflection coordinate boundary. Nothing is
/// materialized and no game data is copied.
/// </summary>
[Trait("Category", "Interactive")]
[Collection("Rise of Legends install")]
public sealed class RiseOfLegendsInstalledTests
{
    // Measured on the installed game; the counts are (skin entries, render
    // vertices, triangles, bones) for the LOD 0 model of each proof unit.
    private static readonly (string Unit, float Scale, int SkinEntries, int RenderVertices, int Triangles, int Bones, string DiffusePath, string NormalPath)[] ProofUnits =
    [
        ("ASSASSIN", 1.8f, 1442, 1253, 1393, 83, "art/units/vinci/assassin_diffuse_512.tga", "art/units/vinci/assassin_dot3_512.tga"),
        ("ZEKE", 1.9f, 463, 457, 248, 33, "art/units/vinci/zeke_diffuse_256.tga", "art/units/vinci/zeke_dot3_256.tga"),
        ("JAGUARKNIGHT", 2.4f, 1267, 1019, 748, 38, "art/units/cuotl/jaguar_diffuse_256.tga", "art/units/cuotl/jaguar_dot3_256.tga"),
    ];

    // Census expectations measured by this suite's full run on the installed
    // game; the Python pre-census predicted 779 readable, 2 unsupported
    // multi_part_root (dirigible_cargo_01/02), and 2 non_finite_value
    // failures of 783 archived .bh3, which the measured counts below match.
    private const int ExpectedArchivedImported = 413;
    private const int ExpectedArchivedWithDiagnostics = 366;
    private const int ExpectedArchivedUnsupported = 2;
    private const int ExpectedArchivedFailed = 2;
    private const int ExpectedArchivedTotal = 783;

    // Importer census pins (measured through ImportModel over the same archived corpus): 779 of
    // 783 files import (2 unsupported multipart and 2 non-finite failures unchanged), and the
    // measured static-only set imports the rigid dominant bind path flagged un-animated.
    private const int ExpectedImporterImportedTotal = 779;
    private const int ExpectedImporterStaticOnly = 67;
    private const int ExpectedLooseImported = 0;
    private const int ExpectedLooseWithDiagnostics = 21;
    private const int ExpectedLooseUnsupported = 0;
    private const int ExpectedLooseFailed = 0;
    private const int ExpectedLooseTotal = 21;
    private const int ExpectedDxtOne = 324;
    private const int ExpectedDxtThree = 0;
    private const int ExpectedDxtFive = 3073;
    private const int ExpectedUncompressed32 = 374;
    private const int ExpectedOtherTextures = 0;
    private const int ExpectedArchivedTextureTotal = 3771;
    private const int ExpectedLooseTextureOther = 9;
    private const int ExpectedLooseTextureTotal = 9;

    private readonly ITestOutputHelper _output;

    public RiseOfLegendsInstalledTests(ITestOutputHelper output) => _output = output;

    [WarBuilderRiseOfLegendsFact]
    public void ProofUnits_ImportWithMeasuredCountsBoundTexturesAndTeamColor()
    {
        var root = WarBuilderRiseOfLegendsInstall.GetRoot();
        var catalog = RiseOfLegendsUnitCatalog.LoadFromInstall(root);
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();

        foreach (var (unit, scale, skinEntries, renderVertices, triangles, bones, diffusePath, normalPath) in ProofUnits)
        {
            var resolveResult = catalog.ResolveUnit(unit);
            Assert.Null(resolveResult.Diagnostics.Entries.FirstOrDefault());
            var binding = resolveResult.Binding!;
            Assert.True(MathF.Abs(binding.Scale - scale) <= 1e-6f, $"{unit} scale {binding.Scale} != {scale}");

            var diagnostics = new ExternalImportDiagnostics();
            var importer = new RiseOfLegendsModelImporter(diagnostics);
            var model = importer.ImportUnit(binding, new AssetImportContext(fileSystem, null));
            Assert.NotNull(model);

            // No failed or unsupported step; every outcome is imported or imported with diagnostics.
            Assert.DoesNotContain(diagnostics.Entries, diagnostic => diagnostic.Status is ExternalImportStatus.Failed or ExternalImportStatus.Unsupported);

            var mesh = Assert.IsType<ImportedMesh>(model!.SubObjects[0].RenderObject);
            Assert.Equal(renderVertices, mesh.Vertices.Count);
            Assert.Equal(triangles, mesh.Indices.Count / 3);
            Assert.Equal(bones, model.Skeleton.Bones.Count);

            var entry = fileSystem.GetFile(binding.ModelPath);
            Assert.NotNull(entry);
            using (var stream = entry!.Open())
            using (var buffered = new MemoryStream())
            {
                stream.CopyTo(buffered);
                var file = Bh3LegendsFile.Read(buffered.ToArray(), binding.ModelPath);
                Assert.Equal(skinEntries, file.Mesh.SkinEntryCount);
            }

            // Bound texture paths: the baked diffuse is embedded under the
            // resolved diffuse path as its diagnostic name; the normal map
            // binds by virtual path.
            var material = Assert.Single(mesh.Materials).PbrMetallicRoughness!;
            var baseColor = material.BaseColorTexture!;
            Assert.Equal(ImportedImageSourceKind.EmbeddedBytes, baseColor.ImageSource.Kind);
            Assert.Equal(diffusePath, baseColor.ImageSource.DiagnosticName);
            var normal = material.NormalTexture!;
            Assert.Equal(ImportedImageSourceKind.VirtualPath, normal.ImageSource.Kind);
            Assert.Equal(normalPath, normal.ImageSource.VirtualPath);

            // Team color: Assassin's mask is entirely zero, so the diffuse is
            // bound directly under teamcolor_mask_empty; Zeke and Jaguar
            // carry a baked composite that differs from the raw diffuse.
            var maskEmptyEntries = diagnostics.Entries
                .Where(candidate => candidate.Reason == RiseOfLegendsModelImporter.TeamColorMaskEmptyReason)
                .ToArray();
            var teamPath = diffusePath.Replace(Path.GetFileName(diffusePath), teamColorMapName(diffusePath));
            var diffuseTexture = RiseOfLegendsTextures.Decode(fileSystem.GetFile(diffusePath)!.Open());
            var baked = ImportedImageDecoder.Decode(baseColor.ImageSource, fileSystem);
            if (unit == "ASSASSIN")
            {
                var emptyMask = Assert.Single(maskEmptyEntries);
                Assert.Equal(teamPath, emptyMask.Path);
                Assert.Equal(diffuseTexture.RgbaPixels.ToArray(), baked.RgbaPixels.ToArray());
            }
            else
            {
                Assert.Empty(maskEmptyEntries);
                Assert.False(diffuseTexture.RgbaPixels.ToArray().SequenceEqual(baked.RgbaPixels.ToArray()), $"{unit} diffuse was not team-color baked.");
            }

            var bounds = BindPoseBounds(model.Skeleton, mesh);
            _output.WriteLine(
                $"{unit}: skin entries {skinEntries}, render vertices {renderVertices}, triangles {triangles}, bones {bones}, " +
                $"XML scale {binding.Scale}, bind-pose bounds min ({bounds.Min.X:0.###}, {bounds.Min.Y:0.###}, {bounds.Min.Z:0.###}) " +
                $"max ({bounds.Max.X:0.###}, {bounds.Max.Y:0.###}, {bounds.Max.Z:0.###}), diagnostics {diagnostics.Entries.Count}.");
        }

        _output.WriteLine("ASSASSIN mask empty (diffuse bound directly); ZEKE and JAGUARKNIGHT team colors baked into the embedded PNG.");
    }

    private static string teamColorMapName(string diffusePath)
    {
        // assassin_diffuse_512.tga -> assassin_TC_512.tga; zeke_diffuse_256.tga -> zeke_team_256.tga;
        // jaguar_diffuse_256.tga -> jaguar_team_256.tga.
        var fileName = Path.GetFileName(diffusePath);
        if (fileName.StartsWith("assassin", StringComparison.OrdinalIgnoreCase))
        {
            return fileName.Replace("diffuse", "TC", StringComparison.OrdinalIgnoreCase);
        }

        return fileName.Replace("diffuse", "team", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Chirality of the imported bind pose: the units face +X (by the toe
    /// bones, flattened), and the hand and foot bones named "R" sit on the
    /// engine -Y side of their "L" partners, so units are anatomically
    /// correct after the Y-reflection boundary instead of mirrored.
    /// </summary>
    [WarBuilderRiseOfLegendsFact]
    public void ProofUnits_FacePositiveX_WithTheRightSideOnEngineNegativeY()
    {
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        foreach (var unit in new[] { "ASSASSIN", "JAGUARKNIGHT" })
        {
            var model = ImportProofUnit(unit, fileSystem);
            var skeleton = model.Skeleton;
            var worlds = BindPoseWorlds(skeleton);

            var forward = BoneWorld(skeleton, worlds, "Bip01 L Toe0") - BoneWorld(skeleton, worlds, "Bip01 L Foot")
                + BoneWorld(skeleton, worlds, "Bip01 R Toe0") - BoneWorld(skeleton, worlds, "Bip01 R Foot");
            forward.Z = 0f;
            forward = Vector3.Normalize(forward);
            Assert.True(forward.X > 0.9f, $"{unit} faces {forward}, not +X.");

            var right = Vector3.Cross(forward, Vector3.UnitZ);
            foreach (var (rightBone, leftBone) in new[]
                     {
                         ("Bip01 R Hand", "Bip01 L Hand"),
                         ("Bip01 R Foot", "Bip01 L Foot"),
                     })
            {
                var spread = Vector3.Dot(BoneWorld(skeleton, worlds, rightBone) - BoneWorld(skeleton, worlds, leftBone), right);
                Assert.True(spread > 0f, $"{unit}: {rightBone} is not on the engine -Y side of {leftBone} (dot {spread:0.###}).");
                _output.WriteLine($"{unit}: {rightBone} minus {leftBone} along right: {spread:0.###}.");
            }

            var rightHand = BoneWorld(skeleton, worlds, "Bip01 R Hand");
            var leftHand = BoneWorld(skeleton, worlds, "Bip01 L Hand");
            _output.WriteLine(
                $"{unit}: forward ({forward.X:0.###}, {forward.Y:0.###}, {forward.Z:0.###}), " +
                $"R Hand world ({rightHand.X:0.###}, {rightHand.Y:0.###}, {rightHand.Z:0.###}), " +
                $"L Hand world ({leftHand.X:0.###}, {leftHand.Y:0.###}, {leftHand.Z:0.###}).");
        }
    }

    // Measured by this suite on the installed game: archived .bh3 files the
    // importer loads whose skeleton carries both hand bones (names starting
    // "bip" and ending "rhand"/"lhand" after removing spaces). The raw data
    // has 277 such rigs; exactly kahanwalker_lod_0 and kahan_peasant_lod_0
    // fail import on non-finite positions (verified independently), so 275
    // rigs import, including the 60 static-only rigs C11c once refused. Every
    // measured rig keeps the R hand below the L hand in engine Y.
    private const int ExpectedRigsWithBothHands = 275;

    /// <summary>
    /// Corpus-wide chirality in the imported bind pose: every loaded rig with
    /// both hand bones keeps the R hand below the L hand in engine Y.
    /// </summary>
    [WarBuilderRiseOfLegendsFact]
    public void Corpus_RigsWithBothHands_KeepTheRightHandBelowTheLeftInEngineY()
    {
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        var rigs = 0;
        var violations = new List<string>();
        foreach (var entry in fileSystem.GetFilesInDirectory(string.Empty, "*.bh3", SearchOption.AllDirectories)
            .OrderBy(file => file.FilePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(file => file.FilePath, StringComparer.Ordinal))
        {
            ImportedModel? model;
            try
            {
                model = new RiseOfLegendsModelImporter().ImportModel(entry.FilePath, new AssetImportContext(fileSystem, null));
            }
            catch (Exception exception) when (
                exception is BigHugeGamesChunkException or InvalidDataException)
            {
                // Unsupported or malformed meshes are not loaded by the importer.
                continue;
            }

            if (model is null)
            {
                continue;
            }

            int? rightHandIndex = null;
            int? leftHandIndex = null;
            for (var b = 0; b < model.Skeleton.Bones.Count; b++)
            {
                var key = model.Skeleton.Bones[b].Name.Replace(" ", string.Empty).ToLowerInvariant();
                if (!key.StartsWith("bip", StringComparison.Ordinal))
                {
                    continue;
                }

                if (key.EndsWith("rhand", StringComparison.Ordinal))
                {
                    rightHandIndex = b;
                }

                if (key.EndsWith("lhand", StringComparison.Ordinal))
                {
                    leftHandIndex = b;
                }
            }

            if (rightHandIndex is null || leftHandIndex is null)
            {
                continue;
            }

            rigs++;
            var worlds = BindPoseWorlds(model.Skeleton);
            var rightY = worlds[rightHandIndex.Value].Translation.Y;
            var leftY = worlds[leftHandIndex.Value].Translation.Y;
            if (rightY >= leftY)
            {
                violations.Add($"{entry.FilePath}: R Hand y {rightY:0.###} >= L Hand y {leftY:0.###}");
            }
        }

        _output.WriteLine($"rigs with both hand bones: {rigs} (pinned {ExpectedRigsWithBothHands}); violations {violations.Count}.");
        foreach (var violation in violations)
        {
            _output.WriteLine("  " + violation);
        }

        Assert.Equal(ExpectedRigsWithBothHands, rigs);
        Assert.Empty(violations);
    }

    /// <summary>
    /// Outward-facing check in bind-pose world space: the geometric normal of
    /// each triangle (cross in imported index order) must agree with the
    /// summed vertex normals of its vertices. The corpus stores coherent
    /// normals (source data measured 0.983 Assassin LOD0, 0.987 Jaguar), and
    /// the Y reflection with flipped winding preserves that agreement.
    /// </summary>
    [WarBuilderRiseOfLegendsFact]
    public void ProofUnit_TrianglesAgreeWithVertexNormals_InBindPoseWorldSpace()
    {
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();
        foreach (var unit in new[] { "ASSASSIN", "JAGUARKNIGHT" })
        {
            var model = ImportProofUnit(unit, fileSystem);
            var mesh = Assert.IsType<ImportedMesh>(model.SubObjects[0].RenderObject);
            var worlds = BindPoseWorlds(model.Skeleton);

            var outward = 0;
            var triangles = 0;
            for (var index = 0; index + 2 < mesh.Indices.Count; index += 3)
            {
                var i0 = mesh.Indices[index];
                var i1 = mesh.Indices[index + 1];
                var i2 = mesh.Indices[index + 2];
                var p0 = Vector3.Transform(mesh.Vertices[i0].Position, worlds[(int)mesh.Vertices[i0].BoneIndex0]);
                var p1 = Vector3.Transform(mesh.Vertices[i1].Position, worlds[(int)mesh.Vertices[i1].BoneIndex0]);
                var p2 = Vector3.Transform(mesh.Vertices[i2].Position, worlds[(int)mesh.Vertices[i2].BoneIndex0]);
                var geometric = Vector3.Cross(p1 - p0, p2 - p0);
                var length = geometric.Length();
                if (length < 1e-9f)
                {
                    continue;
                }

                triangles++;
                var summed = Vector3.TransformNormal(mesh.Vertices[i0].Normal, worlds[(int)mesh.Vertices[i0].BoneIndex0])
                    + Vector3.TransformNormal(mesh.Vertices[i1].Normal, worlds[(int)mesh.Vertices[i1].BoneIndex0])
                    + Vector3.TransformNormal(mesh.Vertices[i2].Normal, worlds[(int)mesh.Vertices[i2].BoneIndex0]);
                var summedLength = summed.Length();
                if (summedLength < 1e-9f)
                {
                    continue;
                }

                if (Vector3.Dot(geometric / length, summed / summedLength) > 0f)
                {
                    outward++;
                }
            }

            var fraction = triangles == 0 ? 0f : (float)outward / triangles;
            Assert.True(fraction >= 0.95f, $"{unit} outward fraction {outward}/{triangles} = {fraction:0.###} is below 0.95.");
            _output.WriteLine($"{unit}: outward triangles {outward} of {triangles} = {fraction:0.###}.");
        }
    }

    private static ImportedModel ImportProofUnit(string unit, WarBuilderBigFileSystem fileSystem)
    {
        var catalog = RiseOfLegendsUnitCatalog.LoadFromInstall(WarBuilderRiseOfLegendsInstall.GetRoot());
        var resolveResult = catalog.ResolveUnit(unit);
        Assert.Null(resolveResult.Diagnostics.Entries.FirstOrDefault());
        var model = new RiseOfLegendsModelImporter().ImportUnit(
            resolveResult.Binding!,
            new AssetImportContext(fileSystem, null));
        Assert.NotNull(model);
        return model!;
    }

    private static Matrix4x4[] BindPoseWorlds(ImportedSkeleton skeleton)
    {
        var worlds = new Matrix4x4[skeleton.Bones.Count];
        for (var b = 0; b < skeleton.Bones.Count; b++)
        {
            var bone = skeleton.Bones[b];
            worlds[b] = bone.ParentIndex < 0
                ? bone.BindLocalMatrix
                : bone.BindLocalMatrix * worlds[bone.ParentIndex];
        }

        return worlds;
    }

    private static Vector3 BoneWorld(ImportedSkeleton skeleton, Matrix4x4[] worlds, string name)
    {
        for (var b = 0; b < skeleton.Bones.Count; b++)
        {
            if (skeleton.Bones[b].Name == name)
            {
                return worlds[b].Translation;
            }
        }

        throw new InvalidOperationException($"Bone '{name}' not found in '{skeleton.Name}'.");
    }

    private static AxisAlignedBoundingBox BindPoseBounds(ImportedSkeleton skeleton, ImportedMesh mesh)
    {
        var worlds = BindPoseWorlds(skeleton);
        var points = new Vector3[mesh.Vertices.Count];
        for (var i = 0; i < mesh.Vertices.Count; i++)
        {
            points[i] = Vector3.Transform(mesh.Vertices[i].Position, worlds[(int)mesh.Vertices[i].BoneIndex0]);
        }

        return AxisAlignedBoundingBox.CreateFromPoints(points);
    }

    [WarBuilderRiseOfLegendsFact]
    public void CorpusCensus_ClassifiesEveryBh3AndEveryTgaHeader()
    {
        var root = WarBuilderRiseOfLegendsInstall.GetRoot();
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();

        var archived = CensusBh3(fileSystem.GetFilesInDirectory(string.Empty, "*.bh3", SearchOption.AllDirectories)
            .Select(entry => (Path: entry.FilePath, Open: (Func<Stream>)(() => entry.Open())))
            .OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(file => file.Path, StringComparer.Ordinal)
            .ToArray());
        var looseFiles = Directory
            .EnumerateFiles(Path.Combine(root, "art"), "*", SearchOption.AllDirectories)
            .Where(path => Path.GetExtension(path).Equals(".bh3", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => (Path: path, Open: (Func<Stream>)(() => File.OpenRead(path))));
        var loose = CensusBh3(looseFiles);

        var textureHeaders = fileSystem.GetFilesInDirectory(string.Empty, "*.tga", SearchOption.AllDirectories)
            .Select(entry => (Name: entry.FilePath, Bytes: ReadHeader(entry.Open(), 92)))
            .ToArray();
        var textureCounts = CountTextureSignatures(textureHeaders);

        var looseTextureFiles = Directory
            .EnumerateFiles(Path.Combine(root, "art"), "*", SearchOption.AllDirectories)
            .Where(path => Path.GetExtension(path).Equals(".tga", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        var looseTextureCounts = CountTextureSignatures(
            looseTextureFiles.Select(path => (Name: path, Bytes: ReadHeader(File.OpenRead(path), 92))).ToArray());

        _output.WriteLine(
            "archived .bh3: imported {0}, imported_with_diagnostics {1}, unsupported {2}, failed {3} of {4} files; " +
            "reasons {5}; unsupported {6}; failed {7}.",
            archived.Imported, archived.WithDiagnostics, archived.Unsupported, archived.Failed, archived.Total,
            DescribeReasons(archived.Reasons), DescribeFiles(archived.UnsupportedFiles), DescribeFiles(archived.FailedFiles));
        _output.WriteLine(
            "loose art/ .bh3: imported {0}, imported_with_diagnostics {1}, unsupported {2}, failed {3} of {4} files; " +
            "reasons {5}; unsupported {6}; failed {7}.",
            loose.Imported, loose.WithDiagnostics, loose.Unsupported, loose.Failed, loose.Total,
            DescribeReasons(loose.Reasons), DescribeFiles(loose.UnsupportedFiles), DescribeFiles(loose.FailedFiles));
        _output.WriteLine(
            "archived .tga signatures: DXT1 {0}, DXT3 {1}, DXT5 {2}, uncompressed32 {3}, other {4} of {5} files.",
            textureCounts.Dxt1, textureCounts.Dxt3, textureCounts.Dxt5, textureCounts.Uncompressed32, textureCounts.Other, textureHeaders.Length);
        _output.WriteLine(
            "loose art/ .tga signatures: DXT1 {0}, DXT3 {1}, DXT5 {2}, uncompressed32 {3}, other {4} of {5} files.",
            looseTextureCounts.Dxt1, looseTextureCounts.Dxt3, looseTextureCounts.Dxt5, looseTextureCounts.Uncompressed32, looseTextureCounts.Other, looseTextureFiles.Length);

        AssertArchived(archived);
        AssertLoose(loose);
        Assert.Equal(ExpectedArchivedTextureTotal, textureHeaders.Length);
        Assert.Equal(ExpectedDxtOne, textureCounts.Dxt1);
        Assert.Equal(ExpectedDxtThree, textureCounts.Dxt3);
        Assert.Equal(ExpectedDxtFive, textureCounts.Dxt5);
        Assert.Equal(ExpectedUncompressed32, textureCounts.Uncompressed32);
        Assert.Equal(ExpectedOtherTextures, textureCounts.Other);
        Assert.Equal(ExpectedLooseTextureTotal, looseTextureFiles.Length);
        Assert.Equal(ExpectedLooseTextureOther, looseTextureCounts.Other);
    }

    private static void AssertArchived((int Imported, int WithDiagnostics, int Unsupported, int Failed, int Total, Dictionary<string, int> Reasons, List<string> UnsupportedFiles, List<string> FailedFiles) census)
    {
        var mismatches = new List<string>();
        Check(ExpectedArchivedImported, census.Imported, "archived imported", mismatches);
        Check(ExpectedArchivedWithDiagnostics, census.WithDiagnostics, "archived imported_with_diagnostics", mismatches);
        Check(ExpectedArchivedUnsupported, census.Unsupported, "archived unsupported", mismatches);
        Check(ExpectedArchivedFailed, census.Failed, "archived failed", mismatches);
        Check(ExpectedArchivedTotal, census.Total, "archived total", mismatches);
        if (mismatches.Count > 0)
        {
            Assert.Fail(
                "Archived .bh3 census diverges from the pinned measured counts: " + string.Join("; ", mismatches) +
                ". Measured reasons: " + DescribeReasons(census.Reasons) +
                "; unsupported: " + DescribeFiles(census.UnsupportedFiles) +
                "; failed: " + DescribeFiles(census.FailedFiles) + ".");
        }
    }

    private static void AssertLoose((int Imported, int WithDiagnostics, int Unsupported, int Failed, int Total, Dictionary<string, int> Reasons, List<string> UnsupportedFiles, List<string> FailedFiles) census)
    {
        var mismatches = new List<string>();
        Check(ExpectedLooseImported, census.Imported, "loose imported", mismatches);
        Check(ExpectedLooseWithDiagnostics, census.WithDiagnostics, "loose imported_with_diagnostics", mismatches);
        Check(ExpectedLooseUnsupported, census.Unsupported, "loose unsupported", mismatches);
        Check(ExpectedLooseFailed, census.Failed, "loose failed", mismatches);
        Check(ExpectedLooseTotal, census.Total, "loose total", mismatches);
        if (mismatches.Count > 0)
        {
            Assert.Fail(
                "Loose .bh3 census diverges from the pinned measured counts: " + string.Join("; ", mismatches) +
                ". Measured reasons: " + DescribeReasons(census.Reasons) +
                "; unsupported: " + DescribeFiles(census.UnsupportedFiles) +
                "; failed: " + DescribeFiles(census.FailedFiles) + ".");
        }
    }

    private static void Check(int expected, int actual, string label, List<string> mismatches)
    {
        if (expected != actual)
        {
            mismatches.Add($"{label}: measured {actual}, pinned {expected}");
        }
    }

    [WarBuilderRiseOfLegendsFact]
    public void ImporterCensus_ClassifiesEveryArchivedBh3ThroughTheImporter()
    {
        // The production model importer over every archived .bh3: 779 of 783 import (2
        // unsupported multipart and 2 non-finite failures unchanged from the reader census), of
        // which the measured static-only set imports the rigid dominant bind path under the
        // skin_influence_static_only diagnostic and can never be animated. No truncation or
        // fallback is used anywhere.
        using var fileSystem = WarBuilderRiseOfLegendsInstall.CreateBigFileSystem();

        int imported = 0;
        int withDiagnostics = 0;
        int unsupported = 0;
        int failed = 0;
        int staticOnly = 0;
        var unsupportedFiles = new List<string>();
        var failedFiles = new List<string>();
        var staticOnlyFiles = new List<string>();
        foreach (var entry in fileSystem.GetFilesInDirectory(string.Empty, "*.bh3", SearchOption.AllDirectories)
            .OrderBy(file => file.FilePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(file => file.FilePath, StringComparer.Ordinal))
        {
            var diagnostics = new ExternalImportDiagnostics();
            try
            {
                var model = new RiseOfLegendsModelImporter(diagnostics).ImportModel(entry.FilePath, new AssetImportContext(fileSystem, null));
                if (model is null)
                {
                    failed++;
                    failedFiles.Add($"{entry.FilePath} (returned null)");
                    continue;
                }

                if (model.AnimationUnsupportedReason is not null)
                {
                    staticOnly++;
                    staticOnlyFiles.Add($"{entry.FilePath} ({diagnostics.Entries.FirstOrDefault(candidate => candidate.Reason == RiseOfLegendsModelImporter.SkinInfluencesStaticOnlyReason)?.Slot})");
                }

                if (diagnostics.Entries.Count == 0)
                {
                    imported++;
                }
                else
                {
                    withDiagnostics++;
                }
            }
            catch (BigHugeGamesUnsupportedException exception)
            {
                unsupported++;
                unsupportedFiles.Add($"{entry.FilePath} ({exception.Reason})");
            }
            catch (BigHugeGamesMalformedException exception)
            {
                failed++;
                failedFiles.Add($"{entry.FilePath} ({exception.Reason})");
            }
        }

        _output.WriteLine(
            "importer census: imported {0}, imported_with_diagnostics {1} (static_only {2}), unsupported {3}, failed {4}.",
            imported, withDiagnostics, staticOnly, unsupported, failed);
        foreach (var file in unsupportedFiles.Concat(failedFiles))
        {
            _output.WriteLine("  " + file);
        }

        foreach (var file in staticOnlyFiles)
        {
            _output.WriteLine("  static-only " + file);
        }

        Assert.Equal(ExpectedImporterImportedTotal, imported + withDiagnostics);
        Assert.Equal(ExpectedImporterStaticOnly, staticOnly);
        Assert.Equal(ExpectedArchivedUnsupported, unsupported);
        Assert.Equal(ExpectedArchivedFailed, failed);
    }

    private static
        (int Imported, int WithDiagnostics, int Unsupported, int Failed, int Total, Dictionary<string, int> Reasons, List<string> UnsupportedFiles, List<string> FailedFiles)
        CensusBh3(IEnumerable<(string Path, Func<Stream> Open)> files)
    {
        int imported = 0;
        int withDiagnostics = 0;
        int unsupported = 0;
        int failed = 0;
        var reasons = new Dictionary<string, int>(StringComparer.Ordinal);
        var unsupportedFiles = new List<string>();
        var failedFiles = new List<string>();
        foreach (var (path, open) in files)
        {
            using var stream = open();
            using var buffered = new MemoryStream();
            stream.CopyTo(buffered);
            try
            {
                var file = Bh3LegendsFile.Read(buffered.ToArray(), path);
                if (file.Diagnostics.Count == 0)
                {
                    imported++;
                }
                else
                {
                    withDiagnostics++;
                    Count(reasons, "unknown_chunk_skipped");
                }
            }
            catch (BigHugeGamesUnsupportedException exception)
            {
                unsupported++;
                unsupportedFiles.Add($"{Path.GetFileName(path)} ({exception.Reason})");
                Count(reasons, exception.Reason);
            }
            catch (BigHugeGamesMalformedException exception)
            {
                failed++;
                failedFiles.Add($"{Path.GetFileName(path)} ({exception.Reason})");
                Count(reasons, exception.Reason);
            }
        }

        return (imported, withDiagnostics, unsupported, failed, imported + withDiagnostics + unsupported + failed, reasons, unsupportedFiles, failedFiles);
    }

    private static
        (int Dxt1, int Dxt3, int Dxt5, int Uncompressed32, int Other)
        CountTextureSignatures((string Name, byte[] Bytes)[] headers)
    {
        int dxt1 = 0;
        int dxt3 = 0;
        int dxt5 = 0;
        int uncompressed32 = 0;
        int other = 0;
        foreach (var (_, bytes) in headers)
        {
            switch (ClassifyTextureHeader(bytes))
            {
                case 0:
                    dxt1++;
                    break;
                case 1:
                    dxt3++;
                    break;
                case 2:
                    dxt5++;
                    break;
                case 3:
                    uncompressed32++;
                    break;
                default:
                    other++;
                    break;
            }
        }

        return (dxt1, dxt3, dxt5, uncompressed32, other);
    }

    /// <summary>Header-signature classification: 0 DXT1, 1 DXT3, 2 DXT5, 3 uncompressed 32-bit, 4 other.</summary>
    private static int ClassifyTextureHeader(byte[] header)
    {
        if (header.Length < 92)
        {
            return 4;
        }

        if (header[0] != (byte)'D' || header[1] != (byte)'D' || header[2] != (byte)'S' || header[3] != (byte)' ')
        {
            return 4;
        }

        var fourCc = BitConverter.ToUInt32(header, 84);
        if (fourCc == 0x31545844)
        {
            return 0;
        }

        if (fourCc == 0x33545844)
        {
            return 1;
        }

        if (fourCc == 0x35545844)
        {
            return 2;
        }

        var pixelFormatFlags = BitConverter.ToUInt32(header, 80);
        var bitCount = BitConverter.ToUInt32(header, 88);
        if (fourCc == 0 && (pixelFormatFlags & 0x40) != 0 && bitCount == 32)
        {
            return 3;
        }

        return 4;
    }

    private static byte[] ReadHeader(Stream stream, int count)
    {
        var buffer = new byte[count];
        var read = 0;
        while (read < count)
        {
            var chunk = stream.Read(buffer, read, count - read);
            if (chunk == 0)
            {
                break;
            }

            read += chunk;
        }

        return buffer[..read];
    }

    private static string DescribeReasons(Dictionary<string, int> reasons)
    {
        return reasons.Count == 0
            ? "none"
            : string.Join(", ", reasons.Select(reason => $"{reason.Key} {reason.Value}").OrderBy(reason => reason, StringComparer.Ordinal));
    }

    private static string DescribeFiles(List<string> files)
    {
        return files.Count == 0 ? "none" : string.Join(", ", files);
    }

    private static void Count(Dictionary<string, int> reasons, string reason)
    {
        reasons[reason] = reasons.GetValueOrDefault(reason) + 1;
    }
}
