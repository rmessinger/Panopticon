using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Data.Dds;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Installed-pack VMPF census and bind-pose checks. Requires SHOGUN2_PATH. Expected values: deep dive
/// section 4 (WI-C12b-04 import census, oracle in out/skin_result.json).
/// </summary>
[Trait("Category", "Interactive")]
public sealed class Shogun2PartTests
{
    private const string Extension = ".variant_part_mesh";
    private const string HeadPath = @"variantmodels\unitparts\japan\heads\ashigaru\mesh.variant_part_mesh";
    private const string HorsePath = @"variantmodels\unitparts\horse\_horseparts\body\horsebody\mesh.variant_part_mesh";
    private const string HorseStem = "variantmodels/unitparts/horse/_horseparts/chestnut/texture";
    private const string ManClip = "animations/shogun_animation/battle/men/reference/shogun2_tpose.anim";
    private const float BoxTolerance = 0.005f;
    private const float GapTolerance = 0.002f;
    private const int ExpectedEntries = 563;

    private static readonly string[] ExpectedFailureReasons =
    {
        "no reference clip mapped for skeleton 'campaign_ship'",
        "version 0 skinned part has no skeleton name",
    };

    private readonly ITestOutputHelper _output;

    public Shogun2PartTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Shogun2Fact]
    public void ImportsEveryPartAndReportsOutcomes()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var entries = fileSystem.GetFilesInDirectory(string.Empty, "*" + Extension, SearchOption.AllDirectories).ToList();
        Assert.Equal(ExpectedEntries, entries.Count);

        var imported = 0;
        var failures = new List<(string Path, string Reason)>();
        var formatCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var formatZeroNotes = 0;
        var propFiles = new List<string>();
        var context = new AssetImportContext(fileSystem, null);

        foreach (var entry in entries)
        {
            var file = ReadPartFile(entry);
            var key = $"version {file.Version}, format {file.VertexFormat}";
            formatCounts.TryGetValue(key, out var seen);
            formatCounts[key] = seen + 1;

            var importer = new Rmv2ModelImporter();
            try
            {
                importer.ImportModel(entry.FilePath, context);
                imported++;
                if (file.VertexFormat == 0)
                {
                    formatZeroNotes++;
                }

                if (file.VertexFormat == 2)
                {
                    propFiles.Add($"{entry.FilePath}: {string.Join("; ", importer.Diagnostics.Notes)}");
                }
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidDataException)
            {
                failures.Add((entry.FilePath, ex.Message));
            }
        }

        _output.WriteLine($"Files imported: {imported} of {entries.Count}.");
        _output.WriteLine($"Failures: {failures.Count}.");
        foreach (var (path, reason) in failures)
        {
            _output.WriteLine($"  FAIL {path}: {reason}");
        }

        _output.WriteLine($"Format 0 files imported as stored: {formatZeroNotes}.");
        foreach (var (key, count) in formatCounts)
        {
            _output.WriteLine($"  {key}: {count} files");
        }

        foreach (var line in propFiles)
        {
            _output.WriteLine($"  format 2 props: {line}");
        }

        Assert.Equal(6, failures.Count);
        foreach (var (_, reason) in failures)
        {
            Assert.True(
                ExpectedFailureReasons.Any(expected => reason.Contains(expected, StringComparison.Ordinal)),
                $"Unexpected failure reason: {reason}");
        }
    }

    [Shogun2Fact]
    public void HeadImportsWithMeasuredBoxesAndTwoInfluenceGap()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var context = new AssetImportContext(fileSystem, null);

        var model = new Rmv2ModelImporter().ImportModel(HeadPath, context);

        var mesh = (ImportedMesh)model!.SubObjects.Single().RenderObject;
        Assert.Equal(695, mesh.Vertices.Count);
        Assert.Equal(2832, mesh.Indices.Count);
        AssertBox(mesh, new Vector3(-0.051f, -0.093f, 1.395f), new Vector3(0.169f, 0.093f, 1.757f));

        var extentForward = mesh.BoundingBox.Max.X;
        var extentBackward = -mesh.BoundingBox.Min.X;
        Assert.True(extentForward > 2.0f * extentBackward, $"forward {extentForward} vs backward {extentBackward}");

        var gap = MaxTwoInfluenceGap(fileSystem, HeadPath, out var twoInfluence);
        _output.WriteLine($"Head two-influence vertices: {twoInfluence}, max gap {gap:F6} m.");
        Assert.True(gap <= GapTolerance, $"head max gap {gap}");
    }

    [Shogun2Fact]
    public void HorseBodyImportsThroughImportPartWithChestnutStemAndFourRoles()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var context = new AssetImportContext(fileSystem, null);

        var model = new Rmv2ModelImporter().ImportPart(HorsePath, HorseStem, context);

        var mesh = (ImportedMesh)model!.SubObjects.Single().RenderObject;
        Assert.Equal(1976, mesh.Vertices.Count);
        Assert.Equal(9492, mesh.Indices.Count);
        AssertBox(mesh, new Vector3(-2.043f, -0.368f, -0.004f), new Vector3(1.701f, 0.368f, 2.671f));

        var gap = MaxTwoInfluenceGap(fileSystem, HorsePath, out var twoInfluence);
        _output.WriteLine($"Horse body two-influence vertices: {twoInfluence}, max gap {gap:F6} m.");
        Assert.True(gap <= GapTolerance, $"horse max gap {gap}");

        var pbr = Assert.Single(mesh.Materials).PbrMetallicRoughness!;
        Assert.NotNull(pbr.BaseColorTexture);
        Assert.NotNull(pbr.MetallicRoughnessTexture);
        Assert.Equal(ImportedChannelRemap.NormalXInAlphaYInGreen, pbr.NormalTexture!.ChannelRemap);
        Assert.Equal(ImportedChannelRemap.OcclusionFromAlpha, pbr.OcclusionTexture!.ChannelRemap);
    }

    /// <summary>
    /// Samples the chestnut base colour at the engine uv of each horse body vertex. The PBR shader samples
    /// at (u, 1 - uv.y), so the stored (u, v) is the texel read. Upside-down UVs make the top third of the
    /// horse (the back and withers) sample the barrel-grey lower texels instead of the warm flank.
    /// </summary>
    [Shogun2Fact]
    public void HorseBodyUvsSampleChestnutTextureUpright()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var model = new Rmv2ModelImporter().ImportPart(HorsePath, HorseStem, new AssetImportContext(fileSystem, null));
        var mesh = (ImportedMesh)model!.SubObjects.Single().RenderObject;
        var uvs = mesh.MeshParts[0].TextureCoordinates0!;
        Assert.Equal(mesh.Vertices.Count, uvs.Count);

        var entry = fileSystem.GetFile(HorseStem + "_basecolor.dds");
        Assert.NotNull(entry);
        using var texture = DdsBlockDecoder.DecodeBaseMip(DdsFile.FromFileSystemEntry(entry!));

        var top = Enumerable.Range(0, mesh.Vertices.Count)
            .OrderByDescending(i => mesh.Vertices[i].Position.Z)
            .Take(mesh.Vertices.Count / 3)
            .ToArray();

        long sumR = 0;
        long sumG = 0;
        long sumB = 0;
        foreach (var i in top)
        {
            var pixel = SampleNearest(texture, uvs[i]);
            sumR += pixel.R;
            sumG += pixel.G;
            sumB += pixel.B;
        }

        var meanR = (double)sumR / top.Length;
        var meanG = (double)sumG / top.Length;
        var meanB = (double)sumB / top.Length;
        _output.WriteLine($"Horse top third ({top.Length} vertices): mean RGB ({meanR:F1}, {meanG:F1}, {meanB:F1}).");
        Assert.True(meanR > meanB + 25.0, $"top third mean R {meanR:F1} vs B {meanB:F1}");

        var padding = 0;
        foreach (var uv in uvs)
        {
            var pixel = SampleNearest(texture, uv);
            if (Math.Abs(pixel.R - 75) <= 12 && Math.Abs(pixel.G - 80) <= 12 && Math.Abs(pixel.B - 85) <= 12)
            {
                padding++;
            }
        }

        _output.WriteLine($"Horse vertices sampling padding grey: {padding} of {uvs.Count}.");
        Assert.True(padding < uvs.Count * 0.01, $"{padding} of {uvs.Count} vertices sample the padding grey");
    }

    /// <summary>
    /// Nearest texel for an imported uv: the shader reads (u, 1 - imported.y), so row = floor((1 - imported.y) * height).
    /// </summary>
    private static SixLabors.ImageSharp.PixelFormats.Rgba32 SampleNearest(
        SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32> texture,
        Vector2 imported)
    {
        var x = Math.Clamp((int)MathF.Floor(imported.X * texture.Width), 0, texture.Width - 1);
        var y = Math.Clamp((int)MathF.Floor((1.0f - imported.Y) * texture.Height), 0, texture.Height - 1);
        return texture[x, y];
    }

    /// <summary>
    /// The blank shoulders texture is fully transparent (A = 0). The soldier composition binds the part to the
    /// <c>_blank</c> texture stem, so the import uses that stem explicitly. Variant parts are alpha masked at the
    /// variant cutoff, so the part must import as Mask, not Opaque.
    /// </summary>
    [Shogun2Fact]
    public void BlankShouldersPartImportsAlphaMasked()
    {
        const string blankShoulders = @"variantmodels\unitparts\japan\_blank\shoulders\blank_shoulders\mesh.variant_part_mesh";
        const string blankStem = "VariantModels/UnitParts/Japan/_blank/tex/texture";
        var fileSystem = Shogun2Install.CreateFileSystem();
        var model = new Rmv2ModelImporter().ImportPart(blankShoulders, blankStem, new AssetImportContext(fileSystem, null));

        Assert.NotNull(model);
        Assert.NotEmpty(model!.SubObjects);
        foreach (var subObject in model.SubObjects)
        {
            var material = Assert.Single(((ImportedMesh)subObject.RenderObject).Materials);
            Assert.Equal(ImportedAlphaMode.Mask, material.PbrMetallicRoughness!.AlphaMode);
            Assert.Equal(128f / 255f, material.PbrMetallicRoughness.AlphaCutoff);
        }
    }

    [Shogun2Fact]
    public void HeadMaterialBindsCompleteEditionSetWithRemaps()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var model = new Rmv2ModelImporter().ImportModel(HeadPath, new AssetImportContext(fileSystem, null));

        var pbr = Assert.Single(((ImportedMesh)model!.SubObjects.Single().RenderObject).Materials).PbrMetallicRoughness!;
        Assert.EndsWith("_basecolor.dds", pbr.BaseColorTexture!.ImageSource.VirtualPath, StringComparison.Ordinal);
        Assert.EndsWith("_mra.dds", pbr.MetallicRoughnessTexture!.ImageSource.VirtualPath, StringComparison.Ordinal);
        Assert.Equal(ImportedChannelRemap.None, pbr.MetallicRoughnessTexture.ChannelRemap);
        Assert.Equal(ImportedChannelRemap.NormalXInAlphaYInGreen, pbr.NormalTexture!.ChannelRemap);
        Assert.Equal(ImportedChannelRemap.OcclusionFromAlpha, pbr.OcclusionTexture!.ChannelRemap);
    }

    [Shogun2Fact]
    public void ManLeftBonesHavePositiveEngineYAndRightBonesNegative()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var clip = AnimFile.Read(OpenStream(fileSystem, ManClip), ManClip);
        var worlds = clip.ComputeWorldTransforms(0);

        var checkedLeft = 0;
        var checkedRight = 0;
        for (var b = 0; b < clip.Bones.Count; b++)
        {
            var name = clip.Bones[b].Name;
            var engine = Shogun2AxisSystem.ToEnginePosition(worlds[b].Translation);
            if (name.StartsWith("Left", StringComparison.Ordinal))
            {
                checkedLeft++;
                Assert.True(engine.Y > 0.0f, $"{name} engine Y {engine.Y}");
            }
            else if (name.StartsWith("Right", StringComparison.Ordinal))
            {
                checkedRight++;
                Assert.True(engine.Y < 0.0f, $"{name} engine Y {engine.Y}");
            }
        }

        Assert.True(checkedLeft > 0 && checkedRight > 0, $"left {checkedLeft}, right {checkedRight}");
    }

    [Shogun2Fact]
    public void LegacyDiffuseFolderBindsBaseColourOnly()
    {
        var fileSystem = Shogun2Install.CreateFileSystem();
        var entries = fileSystem.GetFilesInDirectory(string.Empty, "*" + Extension, SearchOption.AllDirectories);

        string? found = null;
        foreach (var entry in entries)
        {
            var stem = SiblingStem(entry.FilePath);
            if (fileSystem.GetFile(stem + "_diffuse.dds") is not null && fileSystem.GetFile(stem + "_basecolor.dds") is null)
            {
                found = entry.FilePath;
                break;
            }
        }

        Assert.NotNull(found);
        var model = new Rmv2ModelImporter().ImportModel(found!, new AssetImportContext(fileSystem, null));
        var pbr = Assert.Single(((ImportedMesh)model!.SubObjects.Single().RenderObject).Materials).PbrMetallicRoughness!;
        Assert.EndsWith("_diffuse.dds", pbr.BaseColorTexture!.ImageSource.VirtualPath, StringComparison.Ordinal);
        _output.WriteLine($"Legacy diffuse part: {found}");
    }

    private static VmpfFile ReadPartFile(FileSystemEntry entry)
    {
        using var stream = entry.Open();
        using var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        buffered.Position = 0;
        return VmpfFile.Read(buffered, entry.FilePath);
    }

    private static Stream OpenStream(FileSystem fileSystem, string path)
    {
        var entry = fileSystem.GetFile(path) ?? throw new InvalidOperationException($"Missing '{path}'.");
        using var stream = entry.Open();
        var buffered = new MemoryStream();
        stream.CopyTo(buffered);
        buffered.Position = 0;
        return buffered;
    }

    private static string SiblingStem(string meshPath)
    {
        var normalized = meshPath.Replace('\\', '/');
        return normalized.Substring(0, normalized.LastIndexOf('/') + 1) + "tex/texture";
    }

    /// <summary>
    /// Largest |M0 p0 - M1 p1| over two-influence vertices, computed from the file and the clip's frame 0
    /// world transforms (the same bind-pose math the importer uses).
    /// </summary>
    private static float MaxTwoInfluenceGap(FileSystem fileSystem, string path, out int twoInfluence)
    {
        var file = ReadPartFile(fileSystem.GetFile(path)!);
        Assert.True(Shogun2ReferencePoses.TryGet(file.SkeletonName, out var clipPath));
        var clip = AnimFile.Read(OpenStream(fileSystem, clipPath), clipPath);
        var worlds = clip.ComputeWorldTransforms(0);
        var part = file.Parts[0];

        var max = 0.0f;
        twoInfluence = 0;
        foreach (var v in part.Vertices)
        {
            if (v.Weight0 >= 255)
            {
                continue;
            }

            twoInfluence++;
            var a = Vector3.Transform(v.Position0, worlds[v.BoneIndex0]);
            var b = Vector3.Transform(v.Position1, worlds[v.BoneIndex1]);
            max = MathF.Max(max, Vector3.Distance(a, b));
        }

        return max;
    }

    private static void AssertBox(ImportedMesh mesh, Vector3 min, Vector3 max)
    {
        var box = mesh.BoundingBox;
        Assert.InRange(box.Min.X, min.X - BoxTolerance, min.X + BoxTolerance);
        Assert.InRange(box.Min.Y, min.Y - BoxTolerance, min.Y + BoxTolerance);
        Assert.InRange(box.Min.Z, min.Z - BoxTolerance, min.Z + BoxTolerance);
        Assert.InRange(box.Max.X, max.X - BoxTolerance, max.X + BoxTolerance);
        Assert.InRange(box.Max.Y, max.Y - BoxTolerance, max.Y + BoxTolerance);
        Assert.InRange(box.Max.Z, max.Z - BoxTolerance, max.Z + BoxTolerance);
    }
}
