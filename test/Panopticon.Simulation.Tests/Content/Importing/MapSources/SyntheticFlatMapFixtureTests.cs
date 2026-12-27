#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Panopticon.Content;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Loaders;
using Panopticon.Data;
using Panopticon.Data.Ini;
using Panopticon.Data.Map;
using Panopticon.FileFormats;
using Panopticon.IO;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tests.Data.IndependentMaps;
using Xunit;

namespace Panopticon.Tests.Content.Importing.MapSources;

[Collection("SerialGameTests")]
public sealed class SyntheticFlatMapFixtureTests
{
    private const string WriteFixturesVariable = "PANOPTICON_WRITE_MAP_FIXTURES";
    private const string MapPath = "maps/a6flat/PanopticonFlat.map";
    private const string BrokenVariantScope = "a6flat";
    private const float LightTolerance = 1e-5f;

    private static readonly string[] ForbiddenTokens =
    [
        "Command and Conquer",
        "Generals",
        "Zero Hour",
        "GrassType1",
        "DirtType1",
        "causts",
        "tsnoiseurb",
        "tscloudmed",
        "FactionAmerica",
        "FactionGLA",
    ];

    private static readonly byte[] HostTga = [0x48, 0x4F, 0x53, 0x54];

    [Fact]
    public void CommittedPackages_AreByteIdenticalToFreshGeneration()
    {
        if (Environment.GetEnvironmentVariable(WriteFixturesVariable) == "1")
        {
            RegenerateCommittedFixture();
        }

        using var scratch = new ScratchRoot();
        var freshPackage = Path.Combine(scratch.Root, "Package");
        var freshGltf = Path.Combine(scratch.Root, "PackageGltf");

        var basePackage = SyntheticFlatMap.WritePackage(SyntheticFlatMap.Build(new SyntheticFlatMapOptions()), freshPackage);
        Assert.True(basePackage.Success, string.Join("; ", basePackage.Diagnostics.Select(d => d.Message)));

        var gltfPackage = SyntheticFlatMap.WritePackage(SyntheticFlatMap.Build(SyntheticFlatMap.GltfOptions()), freshGltf);
        Assert.True(gltfPackage.Success, string.Join("; ", gltfPackage.Diagnostics.Select(d => d.Message)));

        AssertDirectoriesIdentical(SyntheticFlatMapFixture.PackageDirectory, freshPackage);
        AssertDirectoriesIdentical(SyntheticFlatMapFixture.PackageGltfDirectory, freshGltf);
    }

    [Fact]
    public void CommittedSource_DeclaresOnlyOriginalNames()
    {
        var source = SyntheticFlatMapFixture.SourceDirectory;
        var relevant = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".tga", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        // Five INI files and four TGA images; a smaller count means the fixture is incomplete, not that names are clean.
        Assert.Equal(9, relevant.Length);

        foreach (var file in relevant)
        {
            var relative = Path.GetRelativePath(source, file);

            foreach (var token in ForbiddenTokens)
            {
                Assert.DoesNotContain(token, relative, StringComparison.OrdinalIgnoreCase);
            }

            if (file.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
            {
                var text = File.ReadAllText(file);

                foreach (var token in ForbiddenTokens)
                {
                    Assert.DoesNotContain(token, text, StringComparison.OrdinalIgnoreCase);
                }
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Package_ReadsBackWithScopedReferences(bool gltf)
    {
        var validated = ReadValidated(gltf ? SyntheticFlatMapFixture.PackageGltfDirectory : SyntheticFlatMapFixture.PackageDirectory);

        var palette = Assert.Single(validated.Model.Blend.Palette);
        Assert.Equal(new AssetReference(SyntheticFlatMap.MapSourceId, SyntheticFlatMap.TerrainTypeName), palette.Texture);

        var objects = RuntimeBridge.MaterializeMapObjects(validated);
        Assert.Equal(gltf ? 6 : 5, objects.Length);

        var roads = objects.Where(o => o.TypeName == SyntheticFlatMap.RoadTypeName).ToArray();
        Assert.Equal(2, roads.Length);
        Assert.Contains(roads, o => o.RoadType == Panopticon.Data.Map.RoadType.Start && o.TypeScope == SyntheticFlatMap.MapSourceId);
        Assert.Contains(roads, o => o.RoadType == Panopticon.Data.Map.RoadType.End && o.TypeScope == SyntheticFlatMap.MapSourceId);

        var waypointNames = objects
            .Where(o => o.TypeName == SyntheticFlatMap.WaypointTypeName)
            .Select(o => new Panopticon.Scripting.Waypoint(o).Name)
            .ToArray();
        Assert.Equal(new[] { "Player_1_Start", "InitialCameraPosition" }, waypointNames);

        var marker = Assert.Single(objects, o => o.TypeName == SyntheticFlatMap.MarkerObjectName);
        Assert.Equal(SyntheticFlatMap.MapSourceId, marker.TypeScope);

        var unit = objects.Where(o => o.TypeName == SyntheticFlatMap.GltfUnitName).ToArray();
        if (gltf)
        {
            var textured = Assert.Single(unit);
            Assert.Equal(SyntheticFlatMap.GltfUnitScope, textured.TypeScope);
        }
        else
        {
            Assert.Empty(unit);
        }

        var mapFile = MapFile.FromInterchange(validated);

        Assert.NotNull(mapFile.BlendTileData);
        var blendTexture = Assert.Single(mapFile.BlendTileData.Textures);
        Assert.Equal(palette.Name, blendTexture.Name);

        Assert.NotNull(mapFile.WaypointsList);
        Assert.Empty(mapFile.WaypointsList.WaypointPaths);

        Assert.Equal(2, mapFile.SidesList.Players.Count);
        Assert.Equal(string.Empty, mapFile.SidesList.Players[0].Name);

        var player = Assert.Single(mapFile.SidesList.Players, p => p.Name == SyntheticFlatMap.PlayerName);
        Assert.True(player.IsHuman);
        Assert.Equal(SyntheticFlatMap.PlayerTemplateName, player.Faction);

        // SidesList.Create also adds a neutral team, so the named team is asserted to be unique rather than the only team.
        Assert.Single(mapFile.SidesList.Teams, t => t.Name == SyntheticFlatMap.TeamName);

        var lake = Assert.Single(mapFile.PolygonTriggers.Triggers);
        Assert.True(lake.IsWater);

        Assert.NotNull(mapFile.GlobalLighting);
        Assert.Equal(TimeOfDay.Morning, mapFile.GlobalLighting.Time);
    }

    [Fact]
    public void Lighting_MaterializesToTheEngineNeutralDaylight()
    {
        var validated = ReadValidated(SyntheticFlatMapFixture.PackageDirectory);

        var actual = RuntimeBridge.MaterializeGlobalLighting(validated);
        Assert.NotNull(actual);

        var expected = GlobalLighting.CreateForGeneratedMap();
        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(expected.Time, actual.Time);

        foreach (var time in new[] { TimeOfDay.Morning, TimeOfDay.Afternoon, TimeOfDay.Evening, TimeOfDay.Night })
        {
            var want = expected.LightingConfigurations[time];
            var got = actual.LightingConfigurations[time];

            AssertLightNear(want.TerrainSun, got.TerrainSun, $"{time} TerrainSun");
            AssertLightNear(want.TerrainAccent1, got.TerrainAccent1, $"{time} TerrainAccent1");
            AssertLightNear(want.ObjectSun, got.ObjectSun, $"{time} ObjectSun");
            AssertLightNear(want.ObjectAccent1, got.ObjectAccent1, $"{time} ObjectAccent1");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Source_ResolvesEveryReferenceThroughItsOwnSource(bool gltf)
    {
        var hostFs = GeneralsShapedHost();
        var store = HostStore(hostFs);
        var packageDirectory = gltf ? SyntheticFlatMapFixture.PackageGltfDirectory : SyntheticFlatMapFixture.PackageDirectory;
        var validated = ReadValidated(packageDirectory);
        var objects = RuntimeBridge.MaterializeMapObjects(validated);
        var mapFile = MapFile.FromInterchange(validated);
        var generals = ContentProviderCatalog.All.Single(p => string.Equals(p.Source.Id, "generals", StringComparison.OrdinalIgnoreCase));

        var content = ResolvedMapContent.Resolve(
            MapPath,
            validated,
            objects,
            mapFile,
            rulesHost: generals,
            catalog: ContentProviderCatalog.All.ToArray(),
            hostStore: store,
            hostFileSystem: hostFs,
            mapDiscovery: new ContentProviderDiscovery(
                SyntheticFlatMapFixture.Provider,
                ContentProviderAvailability.Available,
                path: SyntheticFlatMapFixture.SourceDirectory),
            mapFileSystem: new DiskFileSystem(SyntheticFlatMapFixture.SourceDirectory));

        try
        {
            Assert.True(content.IsIndependent);
            Assert.True(content.IsStrict);

            if (gltf)
            {
                // The glTF unit is intentionally not published here, so it is the single expected unresolved reference.
                var diagnostic = Assert.Single(content.Diagnostics);
                Assert.Contains(SyntheticFlatMap.GltfUnitName, diagnostic.Message, StringComparison.Ordinal);
                Assert.Contains(SyntheticFlatMap.GltfUnitScope, diagnostic.Message, StringComparison.Ordinal);
            }
            else
            {
                Assert.Empty(content.Diagnostics);
            }

            var terrain = Assert.Single(content.TerrainTextures);
            Assert.Equal(SyntheticFlatMap.TerrainTga(), terrain.TgaBytes);

            Assert.NotNull(content.ResolveRoad(SyntheticFlatMap.RoadTypeName, SyntheticFlatMap.RoadTypeName));
            Assert.NotNull(content.ResolvePlayerTemplate(SyntheticFlatMap.PlayerTemplateName));
            Assert.NotNull(content.ActiveWaterSet);
            Assert.NotNull(content.ResolveObject(new AssetReference(SyntheticFlatMap.MapSourceId, SyntheticFlatMap.MarkerObjectName)));
        }
        finally
        {
            content.Dispose();
        }
    }

    [Fact]
    public void Options_BuildBrokenVariants()
    {
        var variants = new (string Name, SyntheticFlatMapOptions Options)[]
        {
            ("missing-terrain", new SyntheticFlatMapOptions { TerrainTexture = new AssetReference(BrokenVariantScope, "A6Missing") }),
            ("missing-road", new SyntheticFlatMapOptions { RoadType = new AssetReference(BrokenVariantScope, "A6MissingRoad") }),
            ("missing-marker", new SyntheticFlatMapOptions { MarkerType = new AssetReference(BrokenVariantScope, "A6MissingObject") }),
            ("missing-owner-team", new SyntheticFlatMapOptions { OwnerTeam = "teamNobody" }),
            ("missing-faction", new SyntheticFlatMapOptions { PlayerFaction = "FactionNobody" }),
            ("unscoped-terrain", new SyntheticFlatMapOptions { TerrainTexture = new AssetReference("", "A6Ground") }),
        };

        using var scratch = new ScratchRoot();

        foreach (var (name, options) in variants)
        {
            var model = SyntheticFlatMap.Build(options);
            var result = SyntheticFlatMap.WritePackage(model, Path.Combine(scratch.Root, name));
            Assert.True(result.Success, $"{name}: {string.Join("; ", result.Diagnostics.Select(d => d.Message))}");
        }
    }

    private static void RegenerateCommittedFixture()
    {
        var root = SyntheticFlatMapFixture.Root;

        foreach (var directory in new[] { "Source", "Package", "PackageGltf" })
        {
            var path = Path.Combine(root, directory);

            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }

        SyntheticFlatMap.WriteSourceContent(SyntheticFlatMapFixture.SourceDirectory);

        var basePackage = SyntheticFlatMap.WritePackage(SyntheticFlatMap.Build(new SyntheticFlatMapOptions()), SyntheticFlatMapFixture.PackageDirectory);
        Assert.True(basePackage.Success, string.Join("; ", basePackage.Diagnostics.Select(d => d.Message)));

        var gltfPackage = SyntheticFlatMap.WritePackage(SyntheticFlatMap.Build(SyntheticFlatMap.GltfOptions()), SyntheticFlatMapFixture.PackageGltfDirectory);
        Assert.True(gltfPackage.Success, string.Join("; ", gltfPackage.Diagnostics.Select(d => d.Message)));
    }

    private static ValidatedMapInterchange ReadValidated(string packageDirectory) =>
        ValidatedMapInterchange.Create(new PackageReader(packageDirectory).Read());

    private static void AssertDirectoriesIdentical(string expectedRoot, string actualRoot)
    {
        var expected = RelativeFiles(expectedRoot);
        var actual = RelativeFiles(actualRoot);

        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual);

        foreach (var relative in expected)
        {
            var expectedBytes = File.ReadAllBytes(Path.Combine(expectedRoot, relative));
            var actualBytes = File.ReadAllBytes(Path.Combine(actualRoot, relative));

            Assert.True(
                expectedBytes.AsSpan().SequenceEqual(actualBytes),
                $"{relative} differs from fresh generation: expected {expectedBytes.Length} bytes, actual {actualBytes.Length} bytes.");
        }
    }

    private static string[] RelativeFiles(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();

    // Generals-shaped host: a same-named terrain and player template that an independent map must not reach.
    private static MemoryFileSystem GeneralsShapedHost()
    {
        var fs = new MemoryFileSystem();
        fs.AddFile("Data/INI/Terrain.ini", "Terrain A6Ground\n  Texture = HostGround.tga\nEnd\n");
        fs.AddFile("Data/INI/PlayerTemplate.ini", "PlayerTemplate FactionA6Flat\n  Side = HostSide\nEnd\n");
        fs.AddFile("Art/Terrain/HostGround.tga", HostTga);
        return fs;
    }

    private static AssetStore HostStore(FileSystem fs)
    {
        var store = new AssetStore(
            SageGame.CncGenerals,
            fs,
            language: null,
            graphicsDevice: null,
            standardGraphicsResources: null,
            shaderResources: null,
            shaderSetStore: null,
            OnDemandAssetLoadStrategy.None);
        store.PushScope();

        foreach (var path in new[] { "Data/INI/Terrain.ini", "Data/INI/PlayerTemplate.ini" })
        {
            var entry = fs.GetFile(path);

            if (entry is not null)
            {
                new IniParser(entry, store, SageGame.CncGenerals, new IniDataContext(), Encoding.ASCII).ParseFile();
            }
        }

        return store;
    }

    private static void AssertLightNear(GlobalLight want, GlobalLight got, string label)
    {
        AssertVectorNear(want.Ambient, got.Ambient, $"{label} Ambient");
        AssertVectorNear(want.Color, got.Color, $"{label} Color");
        AssertVectorNear(want.Direction, got.Direction, $"{label} Direction");
    }

    private static void AssertVectorNear(Vector3 expected, Vector3 actual, string label)
    {
        Assert.True(MathF.Abs(expected.X - actual.X) <= LightTolerance, $"{label} X: expected {expected.X}, actual {actual.X}");
        Assert.True(MathF.Abs(expected.Y - actual.Y) <= LightTolerance, $"{label} Y: expected {expected.Y}, actual {actual.Y}");
        Assert.True(MathF.Abs(expected.Z - actual.Z) <= LightTolerance, $"{label} Z: expected {expected.Z}, actual {actual.Z}");
    }

    private sealed class ScratchRoot : IDisposable
    {
        public ScratchRoot()
        {
            Root = Path.Combine(Path.GetTempPath(), "opencode", "a6-synthetic-flat-map", Guid.NewGuid().ToString("N"));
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
