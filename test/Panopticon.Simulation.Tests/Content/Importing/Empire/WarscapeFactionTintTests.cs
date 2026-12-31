using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Content.Loaders;
using Panopticon.FileFormats.Pack;
using Panopticon.Mathematics;
using Panopticon.Tests.Content;
using Panopticon.Tests.Content.Importing.Shogun2;
using Panopticon.Tests.Data.Dds;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Decision tests of the EMPIRE faction tint: which diagnostic fires, and whether a part's base colour becomes an
/// embedded tinted image. In-memory files and hand-built sub-objects; no install.
/// </summary>
public sealed class WarscapeFactionTintTests
{
    private const string Diffuse = "unitmodels/textures/euro_test_diffuse.dds";
    private const string Gloss = "unitmodels/textures/euro_test_gloss_map.dds";
    private const string FactionsTable = @"db\factions_tables\factions";
    private const uint DxtOne = 0x31545844;
    private const uint Dxt5FourCc = 0x35545844;
    private const string Model = "euro_test#0#1#unarmed";

    [Fact]
    public void FactionWithAWeightedGlossBindsAnEmbeddedTintedDiffuseWithNoDiagnostic()
    {
        var files = Files(gloss: Bc3(alpha: 0xFF), factions: FactionsTableWith("britain"));
        var diagnostics = new ExternalImportDiagnostics();
        var parts = new List<ImportedSubObject> { Part("body", Diffuse) };

        var tint = new WarscapeFactionTint(files, diagnostics);
        tint.Apply(parts, Model, Gloss, "britain");

        Assert.Empty(diagnostics.Entries);
        Assert.True(IsTinted(parts[0]));
        Assert.Equal(1, tint.Bakes);
        var baked = ImportedImageDecoder.Decode(Source(parts[0]), files);
        var rgba = baked.RgbaPixels.Span;
        Assert.True(rgba[0] > rgba[1], "britain's red should dominate the tinted white texel");
    }

    [Fact]
    public void NoFactionWithAWeightedGlossRecordsOneUnboundAndLeavesTheBaseColour()
    {
        var files = Files(gloss: Bc3(alpha: 0xFF), factions: FactionsTableWith("britain"));
        var diagnostics = new ExternalImportDiagnostics();
        var parts = new List<ImportedSubObject> { Part("body", Diffuse), Part("legs", Diffuse) };

        new WarscapeFactionTint(files, diagnostics).Apply(parts, Model, Gloss, faction: null);

        Assert.Equal(new[] { "faction_colour_unbound" }, Reasons(diagnostics));
        Assert.All(parts, part => Assert.False(IsTinted(part)));
    }

    [Fact]
    public void NoFactionWithAnAllZeroGlossGivesNoDiagnosticAndLeavesTheBaseColour()
    {
        var files = Files(gloss: Bc3(alpha: 0x00), factions: FactionsTableWith("britain"));
        var diagnostics = new ExternalImportDiagnostics();
        var parts = new List<ImportedSubObject> { Part("body", Diffuse) };

        new WarscapeFactionTint(files, diagnostics).Apply(parts, Model, Gloss, faction: null);

        Assert.Empty(diagnostics.Entries);
        Assert.False(IsTinted(parts[0]));
    }

    [Fact]
    public void UnknownFactionRecordsFactionColoursMissingAndLeavesTheBaseColour()
    {
        var files = Files(gloss: Bc3(alpha: 0xFF), factions: FactionsTableWith("britain"));
        var diagnostics = new ExternalImportDiagnostics();
        var parts = new List<ImportedSubObject> { Part("body", Diffuse) };

        new WarscapeFactionTint(files, diagnostics).Apply(parts, Model, Gloss, "nowhere");

        Assert.Equal(new[] { "faction_colours_missing" }, Reasons(diagnostics));
        Assert.False(IsTinted(parts[0]));
    }

    [Fact]
    public void MissingFactionsTableRecordsFactionColoursMissingAndLeavesTheBaseColour()
    {
        var files = Files(gloss: Bc3(alpha: 0xFF), factions: null);
        var diagnostics = new ExternalImportDiagnostics();
        var parts = new List<ImportedSubObject> { Part("body", Diffuse) };

        new WarscapeFactionTint(files, diagnostics).Apply(parts, Model, Gloss, "britain");

        Assert.Equal(new[] { "faction_colours_missing" }, Reasons(diagnostics));
        Assert.False(IsTinted(parts[0]));
    }

    [Fact]
    public void MissingGlossWithAFactionRecordsMaskMissingNamingThePath()
    {
        var files = Files(gloss: null, factions: FactionsTableWith("britain"));
        var diagnostics = new ExternalImportDiagnostics();
        var parts = new List<ImportedSubObject> { Part("body", Diffuse) };

        new WarscapeFactionTint(files, diagnostics).Apply(parts, Model, Gloss, "britain");

        ExternalImportDiagnostic entry = Assert.Single(diagnostics.Entries);
        Assert.Equal("faction_colour_mask_missing", entry.Reason);
        Assert.Equal($"gloss '{Gloss}' (missing)", entry.Slot);
        Assert.False(IsTinted(parts[0]));
    }

    [Fact]
    public void NonBc3GlossWithAFactionRecordsMaskMissingAndLeavesTheBaseColour()
    {
        var dxt1Gloss = SyntheticDdsBuilder.Build(4, 4, DxtOne, SyntheticDdsBuilder.BuildPayload(4, 4, 8, 0xFF));
        var files = Files(gloss: dxt1Gloss, factions: FactionsTableWith("britain"));
        var diagnostics = new ExternalImportDiagnostics();
        var parts = new List<ImportedSubObject> { Part("body", Diffuse) };

        new WarscapeFactionTint(files, diagnostics).Apply(parts, Model, Gloss, "britain");

        ExternalImportDiagnostic entry = Assert.Single(diagnostics.Entries);
        Assert.Equal("faction_colour_mask_missing", entry.Reason);
        Assert.Equal($"gloss '{Gloss}' (not BC3 (Bc1))", entry.Slot);
        Assert.False(IsTinted(parts[0]));
    }

    [Fact]
    public void UndecodableGlossWithAFactionRecordsMaskMissingAndLeavesTheBaseColour()
    {
        var files = Files(gloss: Encoding.ASCII.GetBytes("not a dds file"), factions: FactionsTableWith("britain"));
        var diagnostics = new ExternalImportDiagnostics();
        var parts = new List<ImportedSubObject> { Part("body", Diffuse) };

        new WarscapeFactionTint(files, diagnostics).Apply(parts, Model, Gloss, "britain");

        ExternalImportDiagnostic entry = Assert.Single(diagnostics.Entries);
        Assert.Equal("faction_colour_mask_missing", entry.Reason);
        Assert.Equal($"gloss '{Gloss}' (undecodable)", entry.Slot);
        Assert.False(IsTinted(parts[0]));
    }

    [Fact]
    public void AllZeroGlossWithAFactionIsUntintedWithNoDiagnostic()
    {
        var files = Files(gloss: Bc3(alpha: 0x00), factions: FactionsTableWith("britain"));
        var diagnostics = new ExternalImportDiagnostics();
        var parts = new List<ImportedSubObject> { Part("body", Diffuse) };

        new WarscapeFactionTint(files, diagnostics).Apply(parts, Model, Gloss, "britain");

        Assert.Empty(diagnostics.Entries);
        Assert.False(IsTinted(parts[0]));
    }

    [Fact]
    public void TwoPartsSharingADiffuseBakeOnce()
    {
        var files = Files(gloss: Bc3(alpha: 0xFF), factions: FactionsTableWith("britain"));
        var diagnostics = new ExternalImportDiagnostics();
        var parts = new List<ImportedSubObject> { Part("body", Diffuse), Part("legs", Diffuse) };

        var tint = new WarscapeFactionTint(files, diagnostics);
        tint.Apply(parts, Model, Gloss, "britain");

        Assert.Empty(diagnostics.Entries);
        Assert.All(parts, part => Assert.True(IsTinted(part)));
        Assert.Equal(1, tint.Bakes);
    }

    /// <summary>In-memory files: a white DXT1 diffuse, the gloss (absent when null), and the factions table (absent when null).</summary>
    private static MemoryFileSystem Files(byte[]? gloss, byte[]? factions)
    {
        var files = new MemoryFileSystem();
        files.AddFile(Diffuse, SyntheticDdsBuilder.Build(4, 4, DxtOne, WhiteDxt1Block()));
        if (gloss is not null)
        {
            files.AddFile(Gloss, gloss);
        }

        if (factions is not null)
        {
            files.AddFile(FactionsTable, factions);
        }

        return files;
    }

    /// <summary>One 4x4 DXT1 block, both endpoints white (0xFFFF) and every index 0: opaque white. Index bits all 1 would decode as transparent black.</summary>
    private static byte[] WhiteDxt1Block()
    {
        var payload = SyntheticDdsBuilder.BuildPayload(4, 4, 8);
        payload[0] = 0xFF;
        payload[1] = 0xFF;
        payload[2] = 0xFF;
        payload[3] = 0xFF;
        return payload;
    }

    /// <summary>A BC3 4x4 map whose every texel has the given alpha (the alpha block of each 16-byte block is that value).</summary>
    private static byte[] Bc3(byte alpha)
    {
        return SyntheticDdsBuilder.Build(4, 4, Dxt5FourCc, SyntheticDdsBuilder.BuildPayload(4, 4, 16, alpha));
    }

    private static byte[] FactionsTableWith(string key)
    {
        var row = WarscapeSyntheticContent.Row(
            EmpireDbSchema.Factions,
            ("key", key),
            ("uniform_colour_r", 192f),
            ("uniform_colour_g", 22f),
            ("uniform_colour_b", 16f));
        return SyntheticDbTableBuilder.Build(EmpireDbSchema.Factions, new List<object?[]> { row });
    }

    private static ImportedSubObject Part(string name, string diffusePath)
    {
        var vertices = new[]
        {
            new ImportedVertex(Vector3.Zero, Vector3.UnitZ),
            new ImportedVertex(Vector3.UnitX, Vector3.UnitZ),
            new ImportedVertex(Vector3.UnitY, Vector3.UnitZ),
        };
        var box = AxisAlignedBoundingBox.CreateFromPoints(vertices.Select(vertex => vertex.Position).ToArray());
        var center = (box.Min + box.Max) / 2.0f;
        var sphere = new BoundingSphere(center, Vector3.Distance(center, box.Max));
        var baseColour = new ImportedTextureBinding(
            ImportedImageSource.CreateVirtualPath(diffusePath),
            uvSet: 0,
            new ImportedSampler(),
            ImportedTextureRole.BaseColor,
            ImportedChannelRemap.None);
        var pbr = new ImportedPbrMetallicRoughness(
            baseColorTexture: baseColour,
            metallicFactor: 0.0f,
            roughnessFactor: 1.0f,
            alphaMode: ImportedAlphaMode.Mask,
            alphaCutoff: 0.5f);
        var material = ImportedMaterial.CreatePbrMetallicRoughness(pbr, new List<ImportedMaterialProperty>());
        var meshPart = new ImportedMeshPart(
            new[] { Vector2.Zero, Vector2.UnitX, Vector2.UnitY },
            textureCoordinates1: null,
            startIndex: 0,
            indexCount: 3,
            blendEnabled: false,
            materialIndex: 0);
        var mesh = new ImportedMesh(
            vertices,
            new ushort[] { 0, 1, 2 },
            box,
            sphere,
            hidden: false,
            cameraOriented: false,
            hasHouseColor: false,
            isSkinned: false,
            materials: [material],
            meshParts: [meshPart]);
        return new ImportedSubObject(name, name, 0, mesh);
    }

    private static ImportedImageSource Source(ImportedSubObject sub)
    {
        return ((ImportedMesh)sub.RenderObject).Materials[0].PbrMetallicRoughness!.BaseColorTexture!.ImageSource;
    }

    private static bool IsTinted(ImportedSubObject sub)
    {
        return Source(sub).Kind == ImportedImageSourceKind.EmbeddedBytes;
    }

    private static IReadOnlyList<string> Reasons(ExternalImportDiagnostics diagnostics)
    {
        return diagnostics.Entries.Select(entry => entry.Reason).ToList();
    }
}
