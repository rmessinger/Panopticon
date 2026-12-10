using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Panopticon.Geospatial.Preview.Tests;

/// <summary>Writes the four base role JPEGs, the three kit PNG sheets, and the kit material catalog for texture and conversion tests.</summary>
internal static class GeneratedBuildingKitMaterialFixture
{
    private static readonly string[] Roles = ["wall_brick", "wall_plaster", "roof_slate", "roof_clay"];

    public const string KitName = "Kenney building kit";

    public const string KitLicenseText = "Kit license text.\n";

    public static Fixture Create()
    {
        var cellColors = new Rgba32[] { new(210, 20, 30), new(20, 210, 30), new(20, 30, 210) };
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
                        accessor.GetRowSpan(y)[x] = cellColors[i];
                    }
                }
            });
            image.SaveAsPng(Path.Combine(fixture.Root, new[] { "door.png", "window.png", "chimney.png" }[i]));
        }

        return fixture;
    }

    public sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "opencode", Guid.NewGuid().ToString("N"));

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
