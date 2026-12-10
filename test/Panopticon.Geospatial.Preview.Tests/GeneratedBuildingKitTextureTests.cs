using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Geospatial.Preview;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace Panopticon.Geospatial.Preview.Tests;

public sealed class GeneratedBuildingKitTextureTests
{
    [Fact]
    public void TryLoadKitCropsCellsAndWritesKitProvenance()
    {
        using var fixture = Fixture.Create();
        var placement = Placement();
        Assert.True(GeneratedBuildingTextures.TryLoadKit(fixture.Root, placement, out var set, out var error), error);
        Assert.NotNull(set);
        Assert.Equal(new[] { "wall_brick.rgba8", "wall_plaster.rgba8", "roof_slate.rgba8", "roof_clay.rgba8", "kit_door.rgba8", "kit_window.rgba8", "kit_chimney.rgba8", "provenance.json" }, set!.Files.Select(file => file.Name));
        Assert.Equal(new[] { (20, 56), (24, 24), (12, 12) }, set.Files.Skip(4).Take(3).Select(file => (file.Width, file.Height)));
        Assert.Equal(11, set.Bindings.Count);
        Assert.Equal((8, "kit_door.rgba8", 1.0), (set.Bindings[8].MaterialVariant, set.Bindings[8].Texture, set.Bindings[8].TileSizeMeters));
        Assert.Equal((9, "kit_window.rgba8", 1.0), (set.Bindings[9].MaterialVariant, set.Bindings[9].Texture, set.Bindings[9].TileSizeMeters));
        Assert.Equal((10, "kit_chimney.rgba8", 0.6), (set.Bindings[10].MaterialVariant, set.Bindings[10].Texture, set.Bindings[10].TileSizeMeters));
        foreach (var file in set.Files.Take(4))
        {
            Assert.Equal((1024, 1024), (file.Width, file.Height));
        }

        var dimensions = new[] { (20, 56), (24, 24), (12, 12) };
        var colors = new[] { new byte[] { 210, 20, 30, 255 }, new byte[] { 20, 210, 30, 255 }, new byte[] { 20, 30, 210, 255 } };
        for (var i = 0; i < 3; i++)
        {
            var file = set.Files[4 + i];
            var pixels = file.Bytes;
            var firstPixel = pixels[..4];
            Assert.Equal(colors[i], firstPixel);
            for (var offset = 0; offset < pixels.Length; offset += 4)
            {
                Assert.Equal(firstPixel, pixels[offset..(offset + 4)]);
            }

            Assert.Equal(dimensions[i], (file.Width, file.Height));
        }

        using var document = JsonDocument.Parse(set.Files[^1].Bytes);
        var kit = document.RootElement.GetProperty("kit");
        Assert.Equal(Fixture.KitName, kit.GetProperty("name").GetString());
        Assert.Equal("kenney-kit", kit.GetProperty("slug").GetString());
        Assert.Equal("CC0-1.0", kit.GetProperty("license").GetString());
        Assert.Equal("abc123", kit.GetProperty("zipSha256").GetString());
        Assert.Equal(64, kit.GetProperty("sheetSizePx").GetInt32());
        Assert.Equal(Fixture.KitLicenseText, kit.GetProperty("licenseText").GetString());
        Assert.Equal("kit sheet cell cropped at native resolution", kit.GetProperty("method").GetString());
        Assert.Equal(placement.Doors, kit.GetProperty("placement").GetProperty("doors").GetInt32());
        Assert.Equal(3, kit.GetProperty("textures").GetArrayLength());
        var textureRecords = kit.GetProperty("textures").EnumerateArray().ToArray();
        Assert.Equal(new[] { "kit_door", "kit_window", "kit_chimney" }, textureRecords.Select(texture => texture.GetProperty("role").GetString()));
        Assert.Equal(new[] { "door.png", "window.png", "chimney.png" }, textureRecords.Select(texture => texture.GetProperty("sourceFile").GetString()));
        var cells = new[] { new[] { 10, 4, 30, 60 }, new[] { 34, 10, 58, 34 }, new[] { 2, 2, 14, 14 } };
        for (var i = 0; i < textureRecords.Length; i++)
        {
            var texture = textureRecords[i];
            Assert.Equal(cells[i], texture.GetProperty("cellPx").EnumerateArray().Select(value => value.GetInt32()));
            Assert.Equal(64, texture.GetProperty("sourceSha256").GetString()!.Length);
            Assert.Equal(64, texture.GetProperty("sha256").GetString()!.Length);
            Assert.Equal(dimensions[i].Item1, texture.GetProperty("width").GetInt32());
            Assert.Equal(dimensions[i].Item2, texture.GetProperty("height").GetInt32());
            var sourceBytes = File.ReadAllBytes(Path.Combine(fixture.Root, new[] { "door.png", "window.png", "chimney.png" }[i]));
            Assert.Equal(Convert.ToHexString(SHA256.HashData(sourceBytes)).ToLowerInvariant(), texture.GetProperty("sourceSha256").GetString());
            Assert.Equal(Convert.ToHexString(SHA256.HashData(set.Files[4 + i].Bytes)).ToLowerInvariant(), texture.GetProperty("sha256").GetString());
        }

        Assert.Equal(placement.Windows, kit.GetProperty("placement").GetProperty("windows").GetInt32());
        Assert.Equal(placement.Chimneys, kit.GetProperty("placement").GetProperty("chimneys").GetInt32());
        Assert.Equal(placement.Triangles, kit.GetProperty("placement").GetProperty("triangles").GetInt32());
        Assert.Equal(2, kit.GetProperty("placement").GetProperty("windowSkips").GetProperty("door-span").GetInt32());
    }

    [Fact]
    public void TryLoadKitFailsWithoutKitSectionOrLicense()
    {
        using var fixture = Fixture.Create();
        fixture.WriteCatalog(includeKit: false);
        Assert.False(GeneratedBuildingTextures.TryLoadKit(fixture.Root, Placement(), out var noKit, out var noKitError));
        Assert.Null(noKit);
        Assert.Contains("kit section", noKitError);
        fixture.WriteCatalog();
        File.Delete(Path.Combine(fixture.Root, "KIT-LICENSE.md"));
        Assert.False(GeneratedBuildingTextures.TryLoadKit(fixture.Root, Placement(), out var noLicense, out var licenseError));
        Assert.Null(noLicense);
        Assert.Contains("KIT-LICENSE.md", licenseError);
    }

    [Fact]
    public void TryLoadKitReportsMissingFilesAndInvalidCells()
    {
        using var fixture = Fixture.Create();
        fixture.WriteCatalog(missingCellRole: "window");
        AssertKitFails(fixture, "cells_px");
        fixture.WriteCatalog();
        File.Delete(Path.Combine(fixture.Root, "door.png"));
        AssertKitFails(fixture, "does not exist");
        using (var image = new Image<Rgba32>(64, 64))
        {
            image.SaveAsPng(Path.Combine(fixture.Root, "door.png"));
        }

        fixture.WriteCatalog(invalidCell: [10, 4, 65, 60]);
        AssertKitFails(fixture, "image size 64x64");
        fixture.WriteCatalog(invalidCell: [10, 4, 10, 60]);
        AssertKitFails(fixture, "door");
        fixture.WriteCatalog();
        File.Delete(Path.Combine(fixture.Root, "chimney.png"));
        fixture.WriteCatalog();
        AssertKitFails(fixture, "does not exist");
    }

    [Fact]
    public void TryLoadKitRequiresBaseLicenseAndNonKitProvenanceOmitsKit()
    {
        using var fixture = Fixture.Create();
        File.Delete(Path.Combine(fixture.Root, "LICENSES.md"));
        Assert.False(GeneratedBuildingTextures.TryLoadKit(fixture.Root, Placement(), out var noBaseLicense, out var error));
        Assert.Null(noBaseLicense);
        Assert.Contains("LICENSES.md", error);
    }

    private static void AssertKitFails(Fixture fixture, string message)
    {
        Assert.False(GeneratedBuildingTextures.TryLoadKit(fixture.Root, Placement(), out var textures, out var error));
        Assert.Null(textures);
        Assert.Contains(message, error);
    }

    [Fact]
    public void TryLoadIgnoresKitCatalogForLegacyOutput()
    {
        using var fixture = Fixture.Create();
        Assert.True(GeneratedBuildingTextures.TryLoad(fixture.Root, out var withKit, out _));
        using (var document = JsonDocument.Parse(withKit!.Files[^1].Bytes))
        {
            Assert.False(document.RootElement.TryGetProperty("kit", out _));
        }

        fixture.WriteCatalog(includeKit: false);
        Assert.True(GeneratedBuildingTextures.TryLoad(fixture.Root, out var withoutKit, out _));
        Assert.Equal(withKit!.Files[^1].Bytes, withoutKit!.Files[^1].Bytes);
        Assert.Equal(5, withKit.Files.Count);
        Assert.Equal(8, withKit.Bindings.Count);
    }

    [Fact]
    public void TryLoadKitIsDeterministic()
    {
        using var fixture = Fixture.Create();
        Assert.True(GeneratedBuildingTextures.TryLoadKit(fixture.Root, Placement(), out var first, out _));
        Assert.True(GeneratedBuildingTextures.TryLoadKit(fixture.Root, Placement(), out var second, out _));
        Assert.Equal(first!.Files.Select(file => file.Bytes), second!.Files.Select(file => file.Bytes));
    }

    private static GeneratedBuildingKitPlacementSummary Placement() =>
        new(1, 2, 3, 12, new Dictionary<string, int>(StringComparer.Ordinal) { ["wall-too-low"] = 1 },
            new Dictionary<string, int>(StringComparer.Ordinal) { ["door-span"] = 2 },
            new Dictionary<string, int>(StringComparer.Ordinal) { ["roof-too-small"] = 3 });

    private sealed class Fixture : IDisposable
    {
        public const string KitName = "Kenney building kit";
        public const string KitLicenseText = "Kit license text.\n";
        private readonly Rgba32[] _cellColors = [new(210, 20, 30), new(20, 210, 30), new(20, 30, 210)];
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "opencode", Guid.NewGuid().ToString("N"));
        private static readonly string[] Roles = ["wall_brick", "wall_plaster", "roof_slate", "roof_clay"];

        public static Fixture Create()
        {
            var fixture = new Fixture();
            Directory.CreateDirectory(fixture.Root);
            fixture.WriteCatalog();
            File.WriteAllText(Path.Combine(fixture.Root, "LICENSES.md"), "Base licenses.\n");
            File.WriteAllText(Path.Combine(fixture.Root, "KIT-LICENSE.md"), KitLicenseText);
            for (var i = 0; i < Roles.Length; i++)
            {
                using var image = new Image<Rgba32>(32, 32, new Rgba32((byte)(i + 20), 40, 60));
                image.SaveAsJpeg(Path.Combine(fixture.Root, Roles[i] + ".jpg"));
            }

            for (var i = 0; i < 3; i++)
            {
                using var image = new Image<Rgba32>(64, 64, new Rgba32(1, 2, 3));
                var cells = new[] { (X: 10, Y: 4, W: 20, H: 56), (X: 34, Y: 10, W: 24, H: 24), (X: 2, Y: 2, W: 12, H: 12) };
                var cell = cells[i];
                image.ProcessPixelRows(accessor =>
                {
                    for (var y = cell.Y; y < cell.Y + cell.H; y++)
                    {
                        for (var x = cell.X; x < cell.X + cell.W; x++)
                        {
                            accessor.GetRowSpan(y)[x] = fixture._cellColors[i];
                        }
                    }
                });
                image.SaveAsPng(Path.Combine(fixture.Root, new[] { "door.png", "window.png", "chimney.png" }[i]));
            }

            return fixture;
        }

        public void WriteCatalog(bool includeKit = true, string? missingCellRole = null, int[]? invalidCell = null)
        {
            var materials = Roles.Select((role, index) => new
            {
                asset_id = "Material" + index,
                role,
                maps = new { basecolor = role + ".jpg" },
                tile_size_meters = role.StartsWith("wall", StringComparison.Ordinal) ? 2.5 : role == "roof_slate" ? 1.5 : 1.0,
                url = "https://example.invalid/" + role,
            });
            var kit = new
            {
                slug = "kenney-kit",
                name = KitName,
                page_url = "https://example.invalid/kit",
                license = "CC0-1.0",
                zip_sha256 = "abc123",
                sheet_size_px = 64,
                files = new Dictionary<string, string> { ["door"] = "door.png", ["window"] = "window.png", ["chimney"] = "chimney.png" },
                cells_px = new Dictionary<string, int[]> { ["door"] = [10, 4, 30, 60], ["window"] = [34, 10, 58, 34], ["chimney"] = [2, 2, 14, 14] },
                unknown_member = "ignored",
            };
            if (missingCellRole is not null)
            {
                kit.cells_px.Remove(missingCellRole);
            }

            if (invalidCell is not null)
            {
                kit.cells_px["door"] = invalidCell;
            }

            var root = new Dictionary<string, object> { ["license"] = "CC0-1.0", ["materials"] = materials };
            if (includeKit)
            {
                root["kit"] = kit;
            }

            File.WriteAllText(Path.Combine(Root, "materials.json"), JsonSerializer.Serialize(root));
        }

        public void Dispose() => Directory.Delete(Root, true);
    }
}
