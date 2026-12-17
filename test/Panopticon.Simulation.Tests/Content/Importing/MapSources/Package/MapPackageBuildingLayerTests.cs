#nullable enable

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Xunit;

namespace Panopticon.Tests.Content.Importing.MapSources.Package;

public sealed class MapPackageBuildingLayerTests
{
    private const string BuildingsPath = "buildings/buildings.json";

    private const string MeshPath = "buildings/chunk-0-0.bin";

    private const string TexturePath = "buildings/textures/base.rgba";

    [Fact]
    public void TexturedBuildingLayer_WritesTextureFilesBindingsAndVersionTwoMeshes()
    {
        using var scratch = new ScratchRoot();
        var layer = BuildTexturedLayer();
        var target = Path.Combine(scratch.Root, "textured");

        var result = LegacyMapPackageImporter.Import(BuildModel(layer), target);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Equal(layer.Textures!.Files[0].Bytes, File.ReadAllBytes(Path.Combine(target, TexturePath)));
        Assert.Equal(layer.Textures.Files[1].Bytes, File.ReadAllBytes(Path.Combine(target, MapPackageFormat.BuildingTexturePath("provenance.json"))));
        var manifest = ReadManifest(target).Buildings!;
        Assert.Equal(2, manifest.Textures!.Count);
        Assert.Equal(2, manifest.TextureBindings!.Count);
        Assert.Equal(layer.Textures.Files[0].Bytes.Length, manifest.Textures[0].ByteLength);
        Assert.Equal(Sha256Hex(layer.Textures.Files[0].Bytes), manifest.Textures[0].Sha256);
        Assert.Equal(layer.Textures.Bindings, manifest.TextureBindings!.Select(binding => binding.ToModel()));
        var mesh = File.ReadAllBytes(Path.Combine(target, MeshPath));
        Assert.Equal("PBM1", Encoding.ASCII.GetString(mesh, 0, 4));
        Assert.Equal((uint)MapPackageBuildingCodec.MeshFormatVersion, BinaryPrimitives.ReadUInt32LittleEndian(mesh.AsSpan(4, 4)));
    }

    [Fact]
    public void TexturedBuildingLayer_ReloadsAndResavesIdentically()
    {
        using var scratch = new ScratchRoot();
        var first = Path.Combine(scratch.Root, "first");
        Assert.True(LegacyMapPackageImporter.Import(BuildModel(BuildTexturedLayer()), first).Success);
        var loaded = new PackageReader(first).Read().Buildings!;
        var expectedTextures = BuildTexturedLayer().Textures!;
        Assert.Equal(expectedTextures.Files.Select(file => (file.Name, file.Path, file.Encoding, file.Width, file.Height)), loaded.Textures!.Files.Select(file => (file.Name, file.Path, file.Encoding, file.Width, file.Height)));
        Assert.Equal(expectedTextures.Files.Select(file => file.Bytes), loaded.Textures.Files.Select(file => file.Bytes));
        Assert.Equal(expectedTextures.Bindings, loaded.Textures.Bindings);
        Assert.Equal(
            BuildTexturedLayer().MeshChunks[0].Segments[0].Vertices.Select(vertex => (vertex.U, vertex.V)),
            loaded.MeshChunks[0].Segments[0].Vertices.Select(vertex => ((double)(float)vertex.U, (double)(float)vertex.V)));
        var second = Path.Combine(scratch.Root, "second");
        Assert.True(LegacyMapPackageImporter.Import(BuildModel(loaded), second).Success);
        Assert.Equal(FileTreeDigests(first).Where(path => path.StartsWith("buildings/", StringComparison.Ordinal)),
            FileTreeDigests(second).Where(path => path.StartsWith("buildings/", StringComparison.Ordinal)));
    }

    [Fact]
    public void UntexturedBuildingLayer_WritesNoTextureMembers()
    {
        using var scratch = new ScratchRoot();
        var target = Path.Combine(scratch.Root, "plain");
        Assert.True(LegacyMapPackageImporter.Import(BuildModel(BuildBuildingLayer()), target).Success);
        Assert.False(Directory.Exists(Path.Combine(target, "buildings", "textures")));
        Assert.Null(ReadManifest(target).Buildings!.Textures);
        Assert.Null(ReadManifest(target).Buildings!.TextureBindings);
        var mesh = File.ReadAllBytes(Path.Combine(target, MeshPath));
        Assert.Equal((uint)MapPackageBuildingCodec.LegacyMeshFormatVersion, BinaryPrimitives.ReadUInt32LittleEndian(mesh.AsSpan(4, 4)));
    }

    [Fact]
    public void TamperedBuildingTexture_FailsToLoad()
    {
        using var scratch = new ScratchRoot();
        var target = Path.Combine(scratch.Root, "tampered");
        Assert.True(LegacyMapPackageImporter.Import(BuildModel(BuildTexturedLayer()), target).Success);
        var file = Path.Combine(target, TexturePath);
        var bytes = File.ReadAllBytes(file);
        bytes[0] ^= 0xff;
        File.WriteAllBytes(file, bytes);
        Assert.Contains(Assert.Throws<MapImportException>(() => new PackageReader(target).Read()).Diagnostics, d => d.Code == MapPackageChunkDiagnostic.DigestMismatch);
        File.WriteAllBytes(file, []);
        Assert.Contains(Assert.Throws<MapImportException>(() => new PackageReader(target).Read()).Diagnostics, d => d.Code == MapPackageChunkDiagnostic.LengthMismatch);
    }

    [Fact]
    public void TexturedLayer_RejectsVersionOneMeshes()
    {
        using var scratch = new ScratchRoot();
        var target = Path.Combine(scratch.Root, "legacy-mesh");
        Assert.True(LegacyMapPackageImporter.Import(BuildModel(BuildTexturedLayer()), target).Success);
        var path = Path.Combine(target, MeshPath);
        var legacy = MapPackageBuildingCodec.EncodeMesh(BuildBuildingLayer().MeshChunks[0]);
        File.WriteAllBytes(path, legacy);
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(target, MapPackageFormat.ManifestFileName)))!.AsObject();
        root["buildings"]!["meshChunks"]![0]!["byteLength"] = legacy.Length;
        root["buildings"]!["meshChunks"]![0]!["sha256"] = Sha256Hex(legacy);
        File.WriteAllText(Path.Combine(target, MapPackageFormat.ManifestFileName), root.ToJsonString());
        Assert.Contains(Assert.Throws<MapImportException>(() => new PackageReader(target).Read()).Diagnostics, d => d.Message.Contains("texture coordinates", StringComparison.Ordinal));
    }

    [Fact]
    public void InvalidTextureManifest_IsRejected()
    {
        using var scratch = new ScratchRoot();
        var target = Path.Combine(scratch.Root, "manifest-source");
        Assert.True(LegacyMapPackageImporter.Import(BuildModel(BuildTexturedLayer()), target).Success);
        var original = File.ReadAllText(Path.Combine(target, MapPackageFormat.ManifestFileName));

        foreach (Action<JsonObject> change in new Action<JsonObject>[]
        {
            root => root["buildings"]!["textures"]![0]!["path"] = "elsewhere/base.rgba",
            root => root["buildings"]!["textures"]![0]!["byteLength"] = 15,
            root => root["buildings"]!["textureBindings"]![0]!["texture"] = "missing",
            root => root["buildings"]!["textureBindings"]![1]!["materialVariant"] = 0,
            root => root["buildings"]!["textureBindings"] = new JsonArray(),
        })
        {
            var document = JsonNode.Parse(original)!.AsObject();
            change(document);
            var (_, diagnostics) = MapPackageManifestJson.ParseAndValidate(document.ToJsonString());
            Assert.NotEmpty(diagnostics);
        }
    }

    [Fact]
    public void DuplicateTexturePath_IsRejectedBeforeStaging()
    {
        using var scratch = new ScratchRoot();
        var target = Path.Combine(scratch.Root, "duplicate-path");
        Assert.True(LegacyMapPackageImporter.Import(BuildModel(BuildTexturedLayer()), Path.Combine(scratch.Root, "source")).Success);
        var manifest = ReadManifest(Path.Combine(scratch.Root, "source"));
        var textures = manifest.Buildings!.Textures!.Select(texture => texture with { Path = BuildingsPath }).ToArray();
        manifest = manifest with { Buildings = manifest.Buildings with { Textures = textures } };
        var result = MapPackageDirectoryWriter.Write(target, manifest, new EmptyPayloadProvider());
        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == MapPackageDiagnostic.PathInvalid);
    }

    [Fact]
    public void Writer_VerifiesStagedBuildingTextures()
    {
        using var scratch = new ScratchRoot();
        var source = Path.Combine(scratch.Root, "source");
        var target = Path.Combine(scratch.Root, "target");
        Assert.True(LegacyMapPackageImporter.Import(BuildModel(BuildTexturedLayer()), source).Success);
        var manifest = ReadManifest(source);

        var result = MapPackageDirectoryWriter.Write(target, manifest, new DirectoryPayloadProvider(source));

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code is MapPackageChunkDiagnostic.LengthMismatch or MapPackageChunkDiagnostic.DigestMismatch);
        Assert.False(Directory.Exists(target));
    }

    private static BuildingLayerSet BuildTexturedLayer()
    {
        var baseBytes = Enumerable.Range(0, 16).Select(value => (byte)value).ToArray();
        var files = new BuildingTextureFile[]
        {
            new("base.rgba", TexturePath, MapPackageFormat.EncodingRgba8, 2, 2, baseBytes),
            new("provenance.json", MapPackageFormat.BuildingTexturePath("provenance.json"), MapPackageFormat.EncodingJson, 0, 0, Encoding.UTF8.GetBytes("{\"source\":\"test\"}")),
        };
        var bindings = new BuildingTextureBinding[]
        {
            new(0, "base.rgba", 2.5),
            new(4, "base.rgba", 1.5),
        };
        var basic = BuildBuildingLayer();
        return new BuildingLayerSet(basic.Buildings, basic.MeshChunks, new BuildingTextureSet(files, bindings));
    }

    private sealed class EmptyPayloadProvider : IMapPackagePayloadProvider
    {
        public float[] GetHeights(MapPackageLayerEntry entry) => [];
        public byte[] GetMaterials(MapPackageLayerEntry entry) => [];
        public byte[] GetMasks(MapPackageLayerEntry entry) => [];
        public byte[] GetImagery(MapPackageLayerEntry entry) => [];
        public byte[] GetRetainedSection(MapPackageRetainedEntry entry) => [];
    }

    private sealed class DirectoryPayloadProvider(string root) : IMapPackagePayloadProvider
    {
        private byte[] Read(string path) => File.ReadAllBytes(Path.Combine(root, path));
        public float[] GetHeights(MapPackageLayerEntry entry)
        {
            Assert.True(MapPackageChunkCodec.TryDecodeHeights(Read(entry.Path), out var samples, out _));
            return samples!;
        }

        public byte[] GetMaterials(MapPackageLayerEntry entry) => Read(entry.Path);
        public byte[] GetMasks(MapPackageLayerEntry entry) => Read(entry.Path);
        public byte[] GetImagery(MapPackageLayerEntry entry) => Read(entry.Path);
        public byte[] GetRetainedSection(MapPackageRetainedEntry entry) => Read(entry.Path);
        public byte[] GetBuildingMetadata(MapPackageBuildingsEntry entry) => Read(entry.Path);
        public byte[] GetBuildingMesh(MapPackageBuildingMeshEntry entry) => Read(entry.Path);
        public byte[] GetBuildingTexture(MapPackageBuildingTextureEntry entry) => [];
    }

    [Fact]
    public void BuildingLayer_WritesVersionThreeAndReloadsWithIdenticalBytes()
    {
        using var scratch = new ScratchRoot();
        var firstDir = Path.Combine(scratch.Root, "first");
        var write = LegacyMapPackageImporter.Import(BuildModel(BuildBuildingLayer()), firstDir);

        Assert.True(write.Success, string.Join("; ", write.Diagnostics));

        var manifest = ReadManifest(firstDir);
        Assert.Equal(MapPackageFormat.BuildingPackageVersion, manifest.PackageVersion);
        Assert.NotNull(manifest.Buildings);
        Assert.Equal(BuildingsPath, manifest.Buildings!.Path);
        Assert.Equal(MapPackageFormat.EncodingJson, manifest.Buildings.Encoding);
        Assert.Equal(1, manifest.Buildings.BuildingCount);
        Assert.Single(manifest.Buildings.MeshChunks);

        var mesh = manifest.Buildings.MeshChunks[0];
        Assert.Equal(MeshPath, mesh.Path);
        Assert.Equal(MapPackageFormat.EncodingPbm1, mesh.Encoding);
        Assert.Equal(1, mesh.SegmentCount);
        Assert.Equal(4, mesh.VertexCount);
        Assert.Equal(6, mesh.IndexCount);

        var tree = FileTreeDigests(firstDir);
        Assert.Contains(tree, entry => entry.StartsWith(BuildingsPath + " ", StringComparison.Ordinal));
        Assert.Contains(tree, entry => entry.StartsWith(MeshPath + " ", StringComparison.Ordinal));

        var reloaded = new PackageReader(firstDir).Read();

        Assert.NotNull(reloaded.Buildings);
        AssertBuildingLayersEqual(BuildBuildingLayer(), reloaded.Buildings!);

        var secondDir = Path.Combine(scratch.Root, "second");
        Assert.True(LegacyMapPackageImporter.Import(reloaded, secondDir).Success);
        Assert.Equal(File.ReadAllBytes(Path.Combine(firstDir, BuildingsPath)), File.ReadAllBytes(Path.Combine(secondDir, BuildingsPath)));
        Assert.Equal(File.ReadAllBytes(Path.Combine(firstDir, MeshPath)), File.ReadAllBytes(Path.Combine(secondDir, MeshPath)));
    }

    [Fact]
    public void EmptyBuildingLayer_OmitsBuildingsMemberAndKeepsVersionOne()
    {
        using var scratch = new ScratchRoot();
        var packageDir = Path.Combine(scratch.Root, "empty-layer");

        Assert.True(LegacyMapPackageImporter.Import(BuildModel(new BuildingLayerSet([], [])), packageDir).Success);

        var text = File.ReadAllText(Path.Combine(packageDir, MapPackageFormat.ManifestFileName));
        Assert.Contains("\"packageVersion\": 1", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"buildings\"", text, StringComparison.Ordinal);
        Assert.Null(new PackageReader(packageDir).Read().Buildings);
    }

    [Fact]
    public void ZeroSegmentMeshChunk_FailsWriteWithBuildingDiagnostic()
    {
        using var scratch = new ScratchRoot();
        var layer = new BuildingLayerSet(BuildBuildingLayer().Buildings, [new BuildingMeshChunk(0, 0, [])]);

        var write = LegacyMapPackageImporter.Import(BuildModel(layer), Path.Combine(scratch.Root, "zero-segment"));

        Assert.False(write.Success);
        Assert.Contains(write.Diagnostics, diagnostic => diagnostic.Code == MapPackageDiagnostic.BuildingLayer);
    }

    [Fact]
    public void MeshByteFlip_FailsDigestAndYieldsNoModel()
    {
        using var scratch = new ScratchRoot();
        var packageDir = WriteBuildingPackage(scratch, "mesh-flip");
        var meshFile = Path.Combine(packageDir, MeshPath);
        var bytes = File.ReadAllBytes(meshFile);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(meshFile, bytes);

        var exception = Assert.Throws<MapImportException>(() => new PackageReader(packageDir).Read());

        Assert.Contains(exception.Diagnostics, diagnostic => diagnostic.Message.Contains(MeshPath, StringComparison.Ordinal));
    }

    [Fact]
    public void MetadataWithUnknownMember_FailsWithoutModel()
    {
        using var scratch = new ScratchRoot();
        var packageDir = WriteBuildingPackage(scratch, "metadata-unknown");
        var metadataFile = Path.Combine(packageDir, BuildingsPath);
        var document = JsonNode.Parse(File.ReadAllBytes(metadataFile))!.AsObject();
        document["unexpected"] = JsonValue.Create(true);
        var metadataBytes = Encoding.UTF8.GetBytes(document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).Replace("\r\n", "\n") + "\n");
        File.WriteAllBytes(metadataFile, metadataBytes);

        var manifestPath = Path.Combine(packageDir, MapPackageFormat.ManifestFileName);
        var root = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        root["buildings"]!["byteLength"] = JsonValue.Create(metadataBytes.Length);
        root["buildings"]!["sha256"] = JsonValue.Create(Sha256Hex(metadataBytes));
        File.WriteAllText(manifestPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        var exception = Assert.Throws<MapImportException>(() => new PackageReader(packageDir).Read());

        Assert.Contains(exception.Diagnostics, diagnostic => diagnostic.Code == MapPackageDiagnostic.BuildingLayer);
    }

    [Fact]
    public void BuildingLayerUnderVersionTwo_FailsManifestValidation()
    {
        using var scratch = new ScratchRoot();
        var packageDir = WriteBuildingPackage(scratch, "v2-with-buildings");
        var manifestPath = Path.Combine(packageDir, MapPackageFormat.ManifestFileName);
        var root = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        root["packageVersion"] = JsonValue.Create(MapPackageFormat.VectorPackageVersion);
        File.WriteAllText(manifestPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        var exception = Assert.Throws<MapImportException>(() => new PackageReader(packageDir).Read());

        Assert.Contains(exception.Diagnostics, diagnostic => diagnostic.Message.Contains("carries a building layer", StringComparison.Ordinal));
    }

    [Fact]
    public void MeshDecode_RejectsBadMagicTruncationAndOutOfRangeIndex()
    {
        var bytes = MapPackageBuildingCodec.EncodeMesh(BuildBuildingLayer().MeshChunks[0]);

        var badMagic = (byte[])bytes.Clone();
        badMagic[0] = (byte)'X';
        Assert.Throws<FormatException>(() => MapPackageBuildingCodec.DecodeMesh(badMagic, 0, 0));

        Assert.Throws<FormatException>(() => MapPackageBuildingCodec.DecodeMesh(bytes[..^1], 0, 0));

        var outOfRange = (byte[])bytes.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(outOfRange.AsSpan(outOfRange.Length - 4), 99u);
        Assert.Throws<FormatException>(() => MapPackageBuildingCodec.DecodeMesh(outOfRange, 0, 0));
    }

    [Fact]
    public void MeshEncode_WithTextureCoordinates_WritesVersionTwoAndRoundTrips()
    {
        var chunk = TextureCoordinateChunk();
        var bytes = MapPackageBuildingCodec.EncodeMesh(chunk, includeTextureCoordinates: true);
        Assert.Equal((uint)MapPackageBuildingCodec.MeshFormatVersion, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
        Assert.Equal(12 + 36 + (32 * 4) + (4 * 6), bytes.Length);

        var decoded = MapPackageBuildingCodec.DecodeMesh(bytes, 0, 0);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(chunk.Segments[0].Vertices[i].U, decoded.Segments[0].Vertices[i].U, 6);
            Assert.Equal(chunk.Segments[0].Vertices[i].V, decoded.Segments[0].Vertices[i].V, 6);
        }
    }

    [Fact]
    public void MeshDecode_AcceptsVersionOneWithZeroTextureCoordinates()
    {
        var chunk = TextureCoordinateChunk();
        var decoded = MapPackageBuildingCodec.DecodeMesh(MapPackageBuildingCodec.EncodeMesh(chunk), 0, 0);

        for (var i = 0; i < 4; i++)
        {
            var source = chunk.Segments[0].Vertices[i];
            var result = decoded.Segments[0].Vertices[i];
            Assert.Equal(source.X, result.X);
            Assert.Equal(source.Y, result.Y);
            Assert.Equal(source.Z, result.Z);
            Assert.Equal(source.NormalX, result.NormalX);
            Assert.Equal(source.NormalY, result.NormalY);
            Assert.Equal(source.NormalZ, result.NormalZ);
            Assert.Equal(0d, result.U);
            Assert.Equal(0d, result.V);
        }
    }

    [Fact]
    public void MeshDecode_RejectsUnknownFormatVersion()
    {
        var bytes = MapPackageBuildingCodec.EncodeMesh(TextureCoordinateChunk(), includeTextureCoordinates: true);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 3);

        Assert.Contains("unsupported", Assert.Throws<FormatException>(() => MapPackageBuildingCodec.DecodeMesh(bytes, 0, 0)).Message);
    }

    [Fact]
    public void MeshDecode_RejectsNonFiniteTextureCoordinate()
    {
        var bytes = MapPackageBuildingCodec.EncodeMesh(TextureCoordinateChunk(), includeTextureCoordinates: true);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12 + 36 + 24), 0x7FC00000);

        Assert.Throws<FormatException>(() => MapPackageBuildingCodec.DecodeMesh(bytes, 0, 0));
    }

    private static BuildingMeshChunk TextureCoordinateChunk()
    {
        var original = BuildBuildingLayer().MeshChunks[0].Segments[0];
        var vertices = original.Vertices.Select((vertex, index) =>
            new BuildingVertex(vertex.X, vertex.Y, vertex.Z, vertex.NormalX, vertex.NormalY, vertex.NormalZ, index == 0 ? 0.25d : 1.25d, index == 0 ? 1.75d : 2.5d)).ToArray();
        return new BuildingMeshChunk(0, 0, [new BuildingMeshSegment(original.MaterialVariant, vertices, original.Indices, original.MinX, original.MinY, original.MinZ, original.MaxX, original.MaxY, original.MaxZ)]);
    }

    [Fact]
    public void MeshRanges_RoundTripByPartStableIdAndResaveIdentically()
    {
        using var scratch = new ScratchRoot();
        var first = Path.Combine(scratch.Root, "first");
        var layer = BuildRangedBuildingLayer();
        Assert.True(LegacyMapPackageImporter.Import(BuildModel(layer), first).Success);
        Assert.Equal(MapPackageBuildingCodec.RangedDocumentVersion, MetadataVersion(first));

        var loaded = new PackageReader(first).Read().Buildings!;
        AssertBuildingLayersEqual(layer, loaded);

        var rangesByPart = loaded.Buildings.SelectMany(building => building.Parts)
            .ToDictionary(part => part.PartStableId, part => part.MeshRanges!.Select(range => (range.SegmentIndex, range.FirstIndex, range.IndexCount)).ToArray());
        Assert.Equal([(0, 0, 3), (1, 0, 3)], rangesByPart["part-0"]);
        Assert.Equal([(0, 3, 3), (1, 3, 3)], rangesByPart["part-1"]);

        var second = Path.Combine(scratch.Root, "second");
        Assert.True(LegacyMapPackageImporter.Import(BuildModel(loaded), second).Success);
        Assert.Equal(File.ReadAllBytes(Path.Combine(first, BuildingsPath)), File.ReadAllBytes(Path.Combine(second, BuildingsPath)));
        Assert.Equal(File.ReadAllBytes(Path.Combine(first, MeshPath)), File.ReadAllBytes(Path.Combine(second, MeshPath)));
    }

    [Fact]
    public void LayerWithoutRanges_WritesVersionOneDocumentAndLoadsWithoutRanges()
    {
        using var scratch = new ScratchRoot();
        var packageDir = WriteBuildingPackage(scratch, "no-ranges");

        Assert.Equal(MapPackageBuildingCodec.DocumentVersion, MetadataVersion(packageDir));
        Assert.DoesNotContain("meshRanges", File.ReadAllText(Path.Combine(packageDir, BuildingsPath)), StringComparison.Ordinal);
        Assert.All(new PackageReader(packageDir).Read().Buildings!.Buildings.SelectMany(building => building.Parts), part => Assert.Null(part.MeshRanges));
    }

    [Fact]
    public void VersionOneDocumentCarryingRanges_FailsToLoad()
    {
        using var scratch = new ScratchRoot();
        var packageDir = Path.Combine(scratch.Root, "v1-with-ranges");
        Assert.True(LegacyMapPackageImporter.Import(BuildModel(BuildRangedBuildingLayer()), packageDir).Success);

        var metadataFile = Path.Combine(packageDir, BuildingsPath);
        var document = JsonNode.Parse(File.ReadAllBytes(metadataFile))!.AsObject();
        document["version"] = JsonValue.Create(MapPackageBuildingCodec.DocumentVersion);
        var metadataBytes = Encoding.UTF8.GetBytes(document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).Replace("\r\n", "\n") + "\n");
        File.WriteAllBytes(metadataFile, metadataBytes);

        var manifestPath = Path.Combine(packageDir, MapPackageFormat.ManifestFileName);
        var root = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        root["buildings"]!["byteLength"] = JsonValue.Create(metadataBytes.Length);
        root["buildings"]!["sha256"] = JsonValue.Create(Sha256Hex(metadataBytes));
        File.WriteAllText(manifestPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        var exception = Assert.Throws<MapImportException>(() => new PackageReader(packageDir).Read());

        Assert.Contains(exception.Diagnostics, diagnostic => diagnostic.Code == MapPackageDiagnostic.BuildingLayer && diagnostic.Message.Contains("ranges require version", StringComparison.Ordinal));
    }

    // Two segments (variants 1 and 2) hold the same quad; each part owns one of its two triangles in both.
    private static BuildingLayerSet BuildRangedBuildingLayer()
    {
        var template = BuildBuildingLayer().MeshChunks[0].Segments[0];
        var first = template;
        var second = new BuildingMeshSegment(2, template.Vertices, template.Indices, template.MinX, template.MinY, template.MinZ, template.MaxX, template.MaxY, template.MaxZ);
        var footprint = new VectorPolygonGeometry(
            new VectorRing(
            [
                new VectorPosition(0d, 0d, null),
                new VectorPosition(4d, 0d, null),
                new VectorPosition(4d, 4d, null),
                new VectorPosition(0d, 4d, null),
                new VectorPosition(0d, 0d, null),
            ]),
            []);
        var parts = new[]
        {
            new BuildingPart("part-0", footprint, 0, 0, [new BuildingMeshRange(0, 0, 3), new BuildingMeshRange(1, 0, 3)]),
            new BuildingPart("part-1", footprint, 0, 0, [new BuildingMeshRange(0, 3, 3), new BuildingMeshRange(1, 3, 3)]),
        };
        var building = new GeneratedBuilding(
            "osm-way-2",
            "bldg-1",
            new Dictionary<string, string> { ["building"] = "yes" },
            12d,
            "SourceAttribute",
            12d,
            "Flat",
            null,
            1,
            "FootprintMedian",
            0d,
            2d,
            0.5d,
            0d,
            12d,
            parts);

        return new BuildingLayerSet([building], [new BuildingMeshChunk(0, 0, [first, second])]);
    }

    private static string WriteBuildingPackage(ScratchRoot scratch, string name)
    {
        var packageDir = Path.Combine(scratch.Root, name);
        var write = LegacyMapPackageImporter.Import(BuildModel(BuildBuildingLayer()), packageDir);
        Assert.True(write.Success, string.Join("; ", write.Diagnostics));

        return packageDir;
    }

    private static BuildingLayerSet BuildBuildingLayer()
    {
        var footprint = new VectorPolygonGeometry(
            new VectorRing(
            [
                new VectorPosition(0d, 0d, null),
                new VectorPosition(4d, 0d, null),
                new VectorPosition(4d, 4d, null),
                new VectorPosition(0d, 4d, null),
                new VectorPosition(0d, 0d, null),
            ]),
            []);

        var building = new GeneratedBuilding(
            "osm-way-1",
            "bldg-0",
            new Dictionary<string, string> { ["building"] = "yes" },
            12d,
            "SourceAttribute",
            12d,
            "Flat",
            null,
            1,
            "FootprintMedian",
            0d,
            2d,
            0.5d,
            0d,
            12d,
            [new BuildingPart("part-0", footprint, 0, 0)]);

        var segment = new BuildingMeshSegment(
            1,
            [
                new BuildingVertex(0d, 0d, 0d, 0d, 0d, 1d),
                new BuildingVertex(4d, 0d, 0d, 0d, 0d, 1d),
                new BuildingVertex(4d, 4d, 0d, 0d, 0d, 1d),
                new BuildingVertex(0d, 4d, 0d, 0d, 0d, 1d),
            ],
            [0u, 1u, 2u, 0u, 2u, 3u],
            0d,
            0d,
            0d,
            4d,
            4d,
            0d);

        return new BuildingLayerSet([building], [new BuildingMeshChunk(0, 0, [segment])]);
    }

    private static MapInterchange BuildModel(BuildingLayerSet? buildings)
    {
        const int latticePoints = 129;
        const int storedExtent = latticePoints + 2;

        var heights = new float[storedExtent * storedExtent];

        for (var i = 0; i < heights.Length; i++)
        {
            heights[i] = 25.0f + (i * 0.125f);
        }

        var chunk = new Chunk(new ChunkKey(0, 0), new HeightLayer(heights), null, null, null);

        var layout = new TerrainLayout(
            new MapQuantity(10, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalXy),
            latticePoints,
            latticePoints,
            1,
            1,
            6,
            null!,
            MapNodataPolicy.Fail,
            3,
            latticePoints * latticePoints,
            [new MapTerrainBorder(0, 0, latticePoints - 1, latticePoints - 1)],
            [chunk]);

        return new MapInterchange(
            MapInterchange.CurrentSchemaVersion,
            new MapIdentity("BuildingLayerMap", MapSourceKind.Generated, null),
            layout,
            new BlendModel([]),
            null,
            null,
            new Provenance(null, [], []),
            new ImportReport([], [], 0, 0, []),
            [],
            buildings: buildings);
    }

    private static MapPackageManifest ReadManifest(string packageDir)
    {
        var (manifest, diagnostics) = MapPackageManifestJson.ParseAndValidate(File.ReadAllText(Path.Combine(packageDir, MapPackageFormat.ManifestFileName)));
        Assert.Empty(diagnostics);

        return manifest!;
    }

    private static void AssertBuildingLayersEqual(BuildingLayerSet expected, BuildingLayerSet actual)
    {
        Assert.Equal(expected.Buildings.Count, actual.Buildings.Count);

        for (var index = 0; index < expected.Buildings.Count; index++)
        {
            var left = expected.Buildings[index];
            var right = actual.Buildings[index];

            Assert.Equal(left.SourceId, right.SourceId);
            Assert.Equal(left.FeatureId, right.FeatureId);
            Assert.Equal(AttributeText(left.Attributes), AttributeText(right.Attributes));
            Assert.Equal(Bits(left.HeightMeters), Bits(right.HeightMeters));
            Assert.Equal(Bits(left.HeightGameUnits), Bits(right.HeightGameUnits));
            Assert.Equal(left.HeightSource, right.HeightSource);
            Assert.Equal(left.RoofRule, right.RoofRule);
            Assert.Equal(left.RoofFallbackReason, right.RoofFallbackReason);
            Assert.Equal(left.MaterialVariant, right.MaterialVariant);
            Assert.Equal(left.SeatMethod, right.SeatMethod);
            Assert.Equal(Bits(left.SupportMinZ), Bits(right.SupportMinZ));
            Assert.Equal(Bits(left.SupportMaxZ), Bits(right.SupportMaxZ));
            Assert.Equal(Bits(left.SinkGameUnits), Bits(right.SinkGameUnits));
            Assert.Equal(Bits(left.BaseZ), Bits(right.BaseZ));
            Assert.Equal(Bits(left.EaveZ), Bits(right.EaveZ));
            Assert.Equal(left.Parts.Count, right.Parts.Count);

            for (var part = 0; part < left.Parts.Count; part++)
            {
                Assert.Equal(left.Parts[part].PartStableId, right.Parts[part].PartStableId);
                Assert.Equal(left.Parts[part].ChunkX, right.Parts[part].ChunkX);
                Assert.Equal(left.Parts[part].ChunkY, right.Parts[part].ChunkY);
                Assert.Equal(GeometryText(left.Parts[part].Footprint), GeometryText(right.Parts[part].Footprint));
                Assert.Equal(RangeText(left.Parts[part].MeshRanges), RangeText(right.Parts[part].MeshRanges));
            }
        }

        Assert.Equal(expected.MeshChunks.Count, actual.MeshChunks.Count);

        for (var chunkIndex = 0; chunkIndex < expected.MeshChunks.Count; chunkIndex++)
        {
            var left = expected.MeshChunks[chunkIndex];
            var right = actual.MeshChunks[chunkIndex];

            Assert.Equal(left.ChunkX, right.ChunkX);
            Assert.Equal(left.ChunkY, right.ChunkY);
            Assert.Equal(left.Segments.Count, right.Segments.Count);

            for (var segmentIndex = 0; segmentIndex < left.Segments.Count; segmentIndex++)
            {
                var leftSegment = left.Segments[segmentIndex];
                var rightSegment = right.Segments[segmentIndex];

                Assert.Equal(leftSegment.MaterialVariant, rightSegment.MaterialVariant);
                Assert.Equal(string.Join(",", leftSegment.Indices), string.Join(",", rightSegment.Indices));
                Assert.Equal(
                    string.Join(";", leftSegment.Vertices.Select(VertexText)),
                    string.Join(";", rightSegment.Vertices.Select(VertexText)));
                Assert.Equal(
                    string.Join(" ", new[] { leftSegment.MinX, leftSegment.MinY, leftSegment.MinZ, leftSegment.MaxX, leftSegment.MaxY, leftSegment.MaxZ }.Select(Bits)),
                    string.Join(" ", new[] { rightSegment.MinX, rightSegment.MinY, rightSegment.MinZ, rightSegment.MaxX, rightSegment.MaxY, rightSegment.MaxZ }.Select(Bits)));
            }
        }
    }

    private static string RangeText(IReadOnlyList<BuildingMeshRange>? ranges) =>
        ranges is null ? "none" : string.Join(";", ranges.Select(range => $"{range.SegmentIndex}:{range.FirstIndex}:{range.IndexCount}"));

    private static int MetadataVersion(string packageDir) =>
        JsonNode.Parse(File.ReadAllBytes(Path.Combine(packageDir, BuildingsPath)))!["version"]!.GetValue<int>();

    private static string AttributeText(IReadOnlyDictionary<string, string> attributes) =>
        string.Join(";", attributes.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value));

    private static string VertexText(BuildingVertex vertex) =>
        string.Join(" ", new[] { vertex.X, vertex.Y, vertex.Z, vertex.NormalX, vertex.NormalY, vertex.NormalZ, vertex.U, vertex.V }.Select(Bits));

    private static string Bits(double value) => BitConverter.DoubleToInt64Bits(value).ToString("x16", CultureInfo.InvariantCulture);

    private static string GeometryText(VectorGeometry geometry) => geometry switch
    {
        VectorPointGeometry point => "Point(" + PositionText(point.Position) + ")",
        VectorLineStringGeometry line => "LineString(" + string.Join(", ", line.Positions.Select(PositionText)) + ")",
        VectorPolygonGeometry polygon => "Polygon(" + string.Join(", ", new[] { polygon.OuterRing }.Concat(polygon.InnerRings).Select(ring => "(" + string.Join(", ", ring.Positions.Select(PositionText)) + ")")) + ")",
        VectorMultiGeometry multi => "Multi(" + string.Join(", ", multi.Geometries.Select(GeometryText)) + ")",
        _ => throw new InvalidOperationException($"Unexpected vector geometry '{geometry.GetType().Name}'."),
    };

    private static string PositionText(VectorPosition position) =>
        Bits(position.X) + " " + Bits(position.Y) + " " + (position.AltitudeMeters is { } altitude ? Bits(altitude) : "none");

    private static IReadOnlyList<string> FileTreeDigests(string packageRoot)
    {
        return Directory
            .EnumerateFiles(packageRoot, "*", SearchOption.AllDirectories)
            .Select(file => (Path: Path.GetRelativePath(packageRoot, file).Replace('\\', '/'), Digest: Sha256Hex(File.ReadAllBytes(file))))
            .OrderBy(entry => entry.Path, StringComparer.Ordinal)
            .Select(entry => $"{entry.Path} {entry.Digest}")
            .ToArray();
    }

    private static string Sha256Hex(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed class ScratchRoot : IDisposable
    {
        public ScratchRoot()
        {
            Root = Path.Combine(Path.GetTempPath(), "PanopticonTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }
}
