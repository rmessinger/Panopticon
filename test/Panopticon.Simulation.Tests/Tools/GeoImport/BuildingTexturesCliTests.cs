#nullable enable

using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Tools.GeoImport;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

[Collection("SerialGameTests")]
public sealed class BuildingTexturesCliTests
{
    [GameFact(Panopticon.SageGame.CncGenerals)]
    public void Package_WithBuildingTextures_CarriesTexturesIntoThePackage()
    {
        using var fixture = CycleMapFixture.Create();
        var root = NewRoot();
        try
        {
            var payload = Path.Combine(root, "payload");
            var materials = MakeMaterials(Path.Combine(root, "materials"));
            var package = Path.Combine(root, "package");
            var terrainTextures = MakeTerrainTextureMap(root);
            RunCli(["import", "--manifest", fixture.ManifestPath, "--out", payload]);
            var (exit, _, error) = RunCli(["package", "--payload", payload, "--textures", terrainTextures, "--out", package, "--building-textures", materials]);
            Assert.True(exit == 0, error);
            Assert.Equal(5, Directory.GetFiles(Path.Combine(package, "buildings", "textures")).Length);
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(package, "manifest.json")));
            var entry = manifest.RootElement.GetProperty("buildings");
            Assert.Equal(5, entry.GetProperty("textures").GetArrayLength());
            Assert.Equal(8, entry.GetProperty("textureBindings").GetArrayLength());
            AssertMeshes(package, MapPackageBuildingCodec.MeshFormatVersion);
            Assert.Empty(error);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [GameFact(Panopticon.SageGame.CncGenerals)]
    public void Package_WithoutBuildingTextures_StaysUntextured()
    {
        using var fixture = CycleMapFixture.Create();
        var root = NewRoot();
        try
        {
            var payload = Path.Combine(root, "payload");
            var package = Path.Combine(root, "package");
            var terrainTextures = MakeTerrainTextureMap(root);
            RunCli(["import", "--manifest", fixture.ManifestPath, "--out", payload]);
            var (exit, _, error) = RunCli(["package", "--payload", payload, "--textures", terrainTextures, "--out", package]);
            Assert.True(exit == 0, error);
            Assert.False(Directory.Exists(Path.Combine(package, "buildings", "textures")));
            AssertMeshes(package, MapPackageBuildingCodec.LegacyMeshFormatVersion);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [GameFact(Panopticon.SageGame.CncGenerals)]
    public void Package_WithMissingBuildingTexturesDirectory_FailsWithoutWriting()
    {
        using var fixture = CycleMapFixture.Create();
        var root = NewRoot();
        try
        {
            var payload = Path.Combine(root, "payload");
            var package = Path.Combine(root, "package");
            var terrainTextures = MakeTerrainTextureMap(root);
            RunCli(["import", "--manifest", fixture.ManifestPath, "--out", payload]);
            var (exit, _, error) = RunCli(["package", "--payload", payload, "--textures", terrainTextures, "--out", package, "--building-textures", Path.Combine(root, "missing")]);
            Assert.NotEqual(0, exit);
            Assert.Contains("GEO-PKG-037", error);
            Assert.False(Directory.Exists(package));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    internal static string MakeMaterials(string root)
    {
        Directory.CreateDirectory(root);
        var roles = new[] { "wall_brick", "wall_plaster", "roof_slate", "roof_clay" };
        var materials = roles.Select((role, index) =>
        {
            using var image = new Image<Rgba32>(32, 32, new Rgba32((byte)(80 + index * 20), (byte)(90 + index * 15), (byte)(100 + index * 10)));
            using (var stream = File.Create(Path.Combine(root, role + ".jpg")))
            {
                image.SaveAsJpeg(stream);
            }

            var tileSizeMeters = role == "roof_slate" ? 1.5 : role == "roof_clay" ? 1.0 : 2.5;
            return new { asset_id = "Asset" + index, role, maps = new { basecolor = role + ".jpg" }, tile_size_meters = tileSizeMeters, url = "https://example.invalid/" + role };
        }).ToArray();
        File.WriteAllText(Path.Combine(root, "materials.json"), JsonSerializer.Serialize(new { license = "CC0-1.0", materials }));
        File.WriteAllText(Path.Combine(root, "LICENSES.md"), "Synthetic test licence.\n");
        return root;
    }

    internal static string MakeTerrainTextureMap(string root)
    {
        var path = Path.Combine(root, "terrain-textures.json");
        File.WriteAllText(path, "{\"grass\":\"GrassType1\",\"paved\":\"AsphaltType1\"}");
        return path;
    }

    internal static void AssertMeshes(string package, int version)
    {
        foreach (var mesh in Directory.GetFiles(Path.Combine(package, "buildings"), "chunk-*.bin"))
        {
            var bytes = File.ReadAllBytes(mesh);
            Assert.Equal(0x314D4250u, BinaryPrimitives.ReadUInt32LittleEndian(bytes));
            Assert.Equal((uint)version, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
        }
    }

    internal static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static (int Exit, string Output, string Error) RunCli(string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = GeoImportCli.Run(arguments, output, error, CancellationToken.None);
        return (exit, output.ToString(), error.ToString());
    }
}
