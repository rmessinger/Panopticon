#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Panopticon.Content;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Loaders;
using Panopticon.Data;
using Panopticon.Data.Ini;
using Panopticon.Data.Map;
using Panopticon.FileFormats;
using Panopticon.Graphics;
using Panopticon.Graphics.Rendering;
using Panopticon.Graphics.Shaders;
using Panopticon.IO;
using Panopticon.Logic.Map;
using Panopticon.Logic.Object;
using Panopticon.Mods.BuiltIn;
using Panopticon.Rendering;
using Panopticon.Tests.Content;
using Panopticon.Tests.Content.Importing;
using Xunit;

namespace Panopticon.Tests.Content.Importing.MapSources;

/// <summary>
/// Resolution of a map's source-scoped references before scene construction. Hosts and map providers are
/// built from the real provider catalog; INI content is parsed by the real parsers over in-memory file systems.
/// </summary>
[Collection("SerialGameTests")]
public sealed class ResolvedMapContentTests
{
    private const string MapPath = "maps/synthetic/synthetic.map";

    private const string MapSourceId = "mapsrc";

    private const string WaterIni = "WaterSet MORNING\n  WaterTexture = watertex.tga\nEnd\n";

    private static readonly byte[] HostTga = [0x48, 0x4F, 0x53, 0x54];

    private static readonly byte[] MapTga = [0x4D, 0x41, 0x50, 0x21];

    private static readonly ContentProviderDescriptor MapDescriptor = ContentProviderDescriptor.ForPathSource(
        new ContentSource(MapSourceId, caseSensitiveNames: false),
        "Synthetic map source",
        ContentProviderCapabilities.Maps,
        "MAPSRC_PATH",
        []);

    [Fact]
    public void LegacyHostLookupUsesTheOriginalHostObjectsAndFileSystem()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);

        var content = Resolve(
            [Entry(0, "grass", "terrain", "Grass")],
            [PlacedObject("terrain", "HostObject")],
            hostFs,
            store,
            mapDiscovery: null,
            mapFs: null,
            host: GeneralsCatalog());

        Assert.Empty(content.Diagnostics);
        Assert.Equal("generals", content.LegacySource?.Id);
        Assert.Same(store.ObjectDefinitions.GetByName("HostObject"), content.ResolveObject(new AssetReference("terrain", "HostObject")));
        Assert.Equal(HostTga, Assert.Single(content.TerrainTextures).TgaBytes);
    }

    [Fact]
    public void IndependentSourceTerrainUsesItsOwnDefinitionAndTgaBytes()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);
        var mapFs = MapFileSystem(terrain: ("Grass", "Grass.tga"), tga: ("Art/Terrain/Grass.tga", MapTga));

        var content = Resolve(
            [Entry(0, "grass", MapSourceId, "Grass")],
            [],
            hostFs,
            store,
            MapDiscovery(),
            mapFs,
            GeneralsCatalog());

        Assert.True(content.IsIndependent);
        var terrain = Assert.Single(content.TerrainTextures);
        Assert.Equal(MapSourceId, terrain.Source.Id);
        Assert.NotSame(store.TerrainTextures.GetByName("Grass"), terrain.Definition);
        Assert.Equal(MapTga, terrain.TgaBytes);
        Assert.Empty(content.Diagnostics);
    }

    [Fact]
    public void ForeignSourceObjectResolvesThroughItsSourceCollectionsWithoutHostFallback()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);

        var foreign = ParseObject("Shared", "Side = Ee2Side");
        store.GetSourceContent(ContentSource.Ee2).ObjectDefinitions.Add(foreign);

        var content = Resolve(
            [Entry(0, "grass", "generals", "Grass")],
            [PlacedObject("ee2", "Shared")],
            hostFs,
            store,
            mapDiscovery: null,
            mapFs: null,
            host: GeneralsCatalog());

        var resolved = content.ResolveObject(new AssetReference("ee2", "Shared"));
        Assert.Same(foreign, resolved);
        Assert.NotSame(store.ObjectDefinitions.GetByName("Shared"), resolved);
        Assert.Empty(content.Diagnostics);
    }

    [GraphicsFact]
    public void IsolatedRoadAndWaterTexturesLoadThroughTheMapFileSystem()
    {
        var hostFs = HostFileSystem();
        var mapFs = new MemoryFileSystem();
        AddIni(mapFs, "Data/INI/Terrain.ini", TerrainIni("Grass", "Grass.tga"));
        AddIni(mapFs, "Data/INI/Roads.ini", "Road Road1\n  Texture = roadtex.tga\n  RoadWidth = 10\n  RoadWidthInTexture = 0.5\nEnd\n");
        AddIni(mapFs, "Data/INI/Water.ini", WaterIni);
        mapFs.AddFile("Art/Terrain/Grass.tga", MapTga);
        mapFs.AddFile("art/textures/roadtex.tga", Tga());
        mapFs.AddFile("art/textures/watertex.tga", Tga());

        using var graphics = new TestGraphicsContext(hostFs);
        var store = graphics.Context.AssetStore;
        ParseHostIni(store, hostFs, "Data/INI/Terrain.ini");

        var content = Resolve(
            [Entry(0, "grass", MapSourceId, "Grass")],
            [RoadObject(MapSourceId, "Road1", RoadType.Start), RoadObject(MapSourceId, "Road1", RoadType.End)],
            hostFs,
            store,
            MapDiscovery(),
            mapFs,
            GeneralsCatalog());

        try
        {
            Assert.Empty(content.Diagnostics);
            var road = Assert.Single(content.RoadTemplates);
            Assert.NotNull(road.Template.Texture.Value);
            var water = Assert.Single(content.WaterSets);
            Assert.NotNull(water.WaterTexture.Value);
        }
        finally
        {
            content.Dispose();
        }
    }

    [Fact]
    public void StrictIndependentMapCollectsEveryMissingKindWithoutHostFallback()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);
        var mapFs = MapFileSystem(terrain: ("Rock", "Rock.tga"), tga: ("Art/Terrain/Rock.tga", MapTga));

        var mapFile = new MapFile { SidesList = SidesList.Create() };
        mapFile.SidesList.Players.Add(new Panopticon.Data.Map.Player { Name = "Player_1", Faction = "FactionAmerica" });

        var owned = PlacedObject(MapSourceId, "Obj1");
        owned.Properties.AddAsciiString("originalOwner", "Player_1/Team9");

        var content = Resolve(
            [Entry(0, "grass", MapSourceId, "Grass")],
            [owned, RoadObject(MapSourceId, "Road1", RoadType.Start), RoadObject(MapSourceId, "Road1", RoadType.End)],
            hostFs,
            store,
            MapDiscovery(),
            mapFs,
            GeneralsCatalog(),
            mapFile);

        try
        {
            Assert.True(content.IsStrict);
            Assert.NotNull(store.ObjectDefinitions.GetByName("Obj1"));
            Assert.NotNull(store.RoadTemplates.GetByName("Road1"));
            Assert.NotNull(store.PlayerTemplates.GetByName("FactionAmerica"));
            Assert.NotNull(store.TerrainTextures.GetByName("Grass"));

            var exception = Assert.Throws<MapImportException>(() => content.ThrowIfRequiredReferencesMissing());
            var messages = exception.Diagnostics.Select(d => d.Message).ToArray();

            Assert.All(exception.Diagnostics, d => Assert.Equal(MapInterchangeDiagnostic.ContentReference, d.Code));
            Assert.Contains(messages, m => m.Contains("terrain reference 'Grass'", StringComparison.Ordinal));
            Assert.Contains(messages, m => m.Contains("road reference 'Road1'", StringComparison.Ordinal));
            Assert.Contains(messages, m => m.Contains("object reference 'Obj1'", StringComparison.Ordinal));
            Assert.Contains(messages, m => m.Contains("team reference 'Team9'", StringComparison.Ordinal));
            Assert.Contains(messages, m => m.Contains("player reference 'FactionAmerica'", StringComparison.Ordinal));
            Assert.All(messages, m => Assert.Contains($"Map '{MapPath}'", m, StringComparison.Ordinal));
            Assert.All(messages, m => Assert.Contains($"source '{MapSourceId}'", m, StringComparison.Ordinal));
            Assert.Null(content.ResolveObject(new AssetReference(MapSourceId, "Obj1")));
        }
        finally
        {
            content.Dispose();
        }
    }

    [Fact]
    public void IndependentMapRejectsPathOnlyRulesHost()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);
        var mapFs = MapFileSystem(terrain: ("Grass", "Grass.tga"), tga: ("Art/Terrain/Grass.tga", MapTga));
        var pathOnly = ContentProviderDescriptor.ForPathSource(
            new ContentSource("rulespath", caseSensitiveNames: false),
            "Rules path",
            ContentProviderCapabilities.Rules,
            "RULESPATH_PATH",
            ["rules.txt"]);

        var exception = Assert.Throws<ArgumentException>(() => Resolve(
            [Entry(0, "grass", MapSourceId, "Grass")],
            [],
            hostFs,
            store,
            MapDiscovery(),
            mapFs,
            pathOnly));

        Assert.Equal("rulesHost", exception.ParamName);
        Assert.Contains("'rulespath'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NonStrictLegacyResolutionReturnsDiagnosticsWithoutThrowing()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);

        var content = Resolve(
            [Entry(0, "grass", "terrain", "Grass"), Entry(1, "missing", "terrain", "Missing")],
            [],
            hostFs,
            store,
            mapDiscovery: null,
            mapFs: null,
            host: GeneralsCatalog());

        Assert.False(content.IsStrict);
        Assert.Single(content.Diagnostics);
        Assert.Contains("terrain reference 'Missing' is missing from source 'generals'", content.Diagnostics[0].Message, StringComparison.Ordinal);
        content.ThrowIfRequiredReferencesMissing();
    }

    [Fact]
    public void EngineHostLegacyMapFailsWithSelectTitleAction()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);

        var content = Resolve(
            [Entry(0, "grass", "terrain", "Grass")],
            [],
            hostFs,
            store,
            mapDiscovery: null,
            mapFs: null,
            host: ContentProviderCatalog.PanopticonEngine);

        Assert.True(content.IsStrict);
        Assert.Null(content.LegacySource);
        var exception = Assert.Throws<MapImportException>(() => content.ThrowIfRequiredReferencesMissing());
        Assert.Contains(exception.Diagnostics, d => d.Message.Contains("Select the map's title as the rules host.", StringComparison.Ordinal));
    }

    [Fact]
    public void BaseMapOnExpansionUsesTheHostStoreAndFileSystem()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);
        var zeroHour = ContentProviderCatalog.All.Single(p => string.Equals(p.Source.Id, "generals_zh", StringComparison.OrdinalIgnoreCase));

        var content = Resolve(
            [Entry(0, "grass", "generals", "Grass")],
            [PlacedObject("generals", "HostObject")],
            hostFs,
            store,
            MapDiscoveryFor(GeneralsCatalog()),
            mapFs: null,
            host: zeroHour);

        Assert.False(content.IsIndependent);
        Assert.False(content.IsStrict);
        Assert.Equal("generals", content.LegacySource?.Id);
        Assert.Empty(content.Diagnostics);
        Assert.Same(store.ObjectDefinitions.GetByName("HostObject"), content.ResolveObject(new AssetReference("generals", "HostObject")));
        Assert.Equal(HostTga, Assert.Single(content.TerrainTextures).TgaBytes);
    }

    [Fact]
    public void DryIndependentMapRequiresNoWaterSetsOrCaustics()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);
        var mapFs = MapFileSystem(terrain: ("Grass", "Grass.tga"), tga: ("Art/Terrain/Grass.tga", MapTga));

        var content = Resolve(
            [Entry(0, "grass", MapSourceId, "Grass")],
            [],
            hostFs,
            store,
            MapDiscovery(),
            mapFs,
            GeneralsCatalog());

        Assert.Empty(content.Diagnostics);
        Assert.Empty(content.WaterSets);
        Assert.Null(content.ActiveWaterSet);
        content.ThrowIfRequiredReferencesMissing();
        content.Dispose();
    }

    [Fact]
    public void AmbiguousTerrainPaletteIsDiagnosedAndNotChosen()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);

        var content = Resolve(
            [Entry(0, "grass", "generals", "Grass"), Entry(1, "grass2", MapSourceId, "Grass")],
            [],
            hostFs,
            store,
            mapDiscovery: null,
            mapFs: null,
            host: GeneralsCatalog());

        Assert.Empty(content.TerrainTextures);
        var diagnostic = Assert.Single(content.Diagnostics);
        Assert.Contains("terrain reference 'Grass' is ambiguous", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains("generals", diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains(MapSourceId, diagnostic.Message, StringComparison.Ordinal);
        Assert.Contains(MapPath, diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WaypointObjectIsNotResolvedAsAnObjectDefinition()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);
        var mapFs = MapFileSystem(terrain: ("Grass", "Grass.tga"), tga: ("Art/Terrain/Grass.tga", MapTga));

        var content = Resolve(
            [Entry(0, "grass", MapSourceId, "Grass")],
            [PlacedObject(MapSourceId, Panopticon.Scripting.Waypoint.ObjectTypeName)],
            hostFs,
            store,
            MapDiscovery(),
            mapFs,
            GeneralsCatalog());

        try
        {
            Assert.True(content.IsStrict);
            Assert.Empty(content.Diagnostics);
            content.ThrowIfRequiredReferencesMissing();
        }
        finally
        {
            content.Dispose();
        }
    }

    [Fact]
    public void FlaggedStartAndEndRoadMarkersResolveTheirTemplate()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);
        var mapFs = MapFileSystem(terrain: ("Grass", "Grass.tga"), tga: ("Art/Terrain/Grass.tga", MapTga));
        AddMapRoad(mapFs);

        var content = Resolve(
            [Entry(0, "grass", MapSourceId, "Grass")],
            [
                RoadObject(MapSourceId, "Road1", RoadType.Start | RoadType.Angled),
                RoadObject(MapSourceId, "Road1", RoadType.End | RoadType.TightCurve),
            ],
            hostFs,
            store,
            MapDiscovery(),
            mapFs,
            GeneralsCatalog());

        try
        {
            Assert.Empty(content.Diagnostics);
            var road = Assert.Single(content.RoadTemplates);
            Assert.Equal("Road1", road.Name);
            Assert.Equal(MapSourceId, road.Source.Id);
            Assert.NotSame(store.RoadTemplates.GetByName("Road1"), road.Template);
        }
        finally
        {
            content.Dispose();
        }
    }

    [Fact]
    public void PolygonWaterSelectsTheLightingWaterSet()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);
        var mapFs = MapWithWater();
        var polygons = new MapPolygonTriggersRecord(1, [WaterPolygon("Lake")]);

        var content = Resolve(
            [Entry(0, "grass", MapSourceId, "Grass")],
            [],
            hostFs,
            store,
            MapDiscovery(),
            mapFs,
            GeneralsCatalog(),
            polygons: polygons);

        try
        {
            Assert.Empty(content.Diagnostics);
            Assert.Single(content.WaterSets);
            Assert.NotNull(content.ActiveWaterSet);
        }
        finally
        {
            content.Dispose();
        }
    }

    [Fact]
    public void StandingWaveAreasCountAsWater()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);
        var mapFs = MapWithWater();
        var waves = new MapStandingWaveAreasRecord(1, [new MapStandingWaveAreaRecord(1, "Surf", "", 0f, false, [], 0, 0, 0, 0, 0, 0, 0, 0, 0, "wavetex", false, "")]);

        var content = Resolve(
            [Entry(0, "grass", MapSourceId, "Grass")],
            [],
            hostFs,
            store,
            MapDiscovery(),
            mapFs,
            GeneralsCatalog(),
            waves: waves);

        try
        {
            Assert.Empty(content.Diagnostics);
            Assert.NotNull(content.ActiveWaterSet);
        }
        finally
        {
            content.Dispose();
        }
    }

    [Fact]
    public void ResidentPolygonWaterAndLightingCoverAbsentTypedMembers()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);
        var mapFs = MapWithWater();
        var mapFile = new MapFile
        {
            SidesList = SidesList.Create(),
            PolygonTriggers = new PolygonTriggers { Triggers = [new PolygonTrigger { Name = "Lake", IsWater = true }] },
            GlobalLighting = GlobalLighting.Create(),
        };

        var content = Resolve(
            [Entry(0, "grass", MapSourceId, "Grass")],
            [],
            hostFs,
            store,
            MapDiscovery(),
            mapFs,
            GeneralsCatalog(),
            mapFile,
            declareLighting: false);

        try
        {
            Assert.Empty(content.Diagnostics);
            Assert.NotNull(content.ActiveWaterSet);
        }
        finally
        {
            content.Dispose();
        }
    }

    [Fact]
    public void MissingLightingOnStrictDryMapIsDiagnosed()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);
        var mapFs = MapFileSystem(terrain: ("Grass", "Grass.tga"), tga: ("Art/Terrain/Grass.tga", MapTga));

        var content = Resolve(
            [Entry(0, "grass", MapSourceId, "Grass")],
            [],
            hostFs,
            store,
            MapDiscovery(),
            mapFs,
            GeneralsCatalog(),
            declareLighting: false);

        try
        {
            Assert.True(content.IsStrict);
            var diagnostic = Assert.Single(content.Diagnostics);
            Assert.Equal(MapInterchangeDiagnostic.ContentReference, diagnostic.Code);
            Assert.Contains("lighting reference 'GlobalLighting'", diagnostic.Message, StringComparison.Ordinal);
            Assert.Contains($"Map '{MapPath}'", diagnostic.Message, StringComparison.Ordinal);
            Assert.Contains($"source '{MapSourceId}'", diagnostic.Message, StringComparison.Ordinal);
            Assert.Throws<MapImportException>(() => content.ThrowIfRequiredReferencesMissing());
        }
        finally
        {
            content.Dispose();
        }
    }

    [Fact]
    public void ResidentBlendTilesResolveWhenThePaletteAndTypedBlendAreAbsent()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);
        var mapFile = new MapFile
        {
            SidesList = SidesList.Create(),
            BlendTileData = BlendTileData.CreateUniform(2, 2, "Grass"),
        };

        var content = Resolve(
            [],
            [],
            hostFs,
            store,
            mapDiscovery: null,
            mapFs: null,
            host: GeneralsCatalog(),
            mapFile: mapFile);

        Assert.Empty(content.Diagnostics);
        var terrain = Assert.Single(content.TerrainTextures);
        Assert.Equal("Grass", terrain.Name);
        Assert.Equal(HostTga, terrain.TgaBytes);
    }

    [Fact]
    public void TypedBlendTilesPrecedeResidentBlendTiles()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);
        var mapFile = new MapFile
        {
            SidesList = SidesList.Create(),
            BlendTileData = BlendTileData.CreateUniform(2, 2, "Missing"),
        };

        var content = Resolve(
            [],
            [],
            hostFs,
            store,
            mapDiscovery: null,
            mapFs: null,
            host: GeneralsCatalog(),
            mapFile: mapFile,
            typedBlend: TypedBlend("Grass"));

        Assert.Empty(content.Diagnostics);
        Assert.Equal("Grass", Assert.Single(content.TerrainTextures).Name);
    }

    [GraphicsFact]
    public void BorrowedHostTexturesKeepTheHostCacheAndRoleVariants()
    {
        var hostFs = new MemoryFileSystem();
        hostFs.AddFile("art/textures/hosttex.tga", Tga());

        using var graphics = new TestGraphicsContext(hostFs, OnDemandAssetLoadStrategy.CreateTextureOnly(PathResolvers.StandardTexture));
        var store = graphics.Context.AssetStore;
        var before = store.Textures.GetByName("hosttex");
        Assert.NotNull(before);

        var host = MapSourceContent.Borrow(ContentSource.Generals, store, hostFs);

        var plain = host.LoadTexture("hosttex");
        Assert.Same(before, plain);
        Assert.Same(store.Textures.GetByName("hosttex"), plain);

        var cutout = host.LoadTexture("hosttex", OnDemandTextureLoader.CutoutRole);
        Assert.NotNull(cutout);
        Assert.NotSame(plain, cutout);
        Assert.Same(store.Textures.GetByName("hosttex", OnDemandTextureLoader.CutoutRole), cutout);

        host.Dispose();

        // Borrowed content must not pop or dispose the host cache it reads.
        Assert.Same(before, store.Textures.GetByName("hosttex"));
    }

    [GraphicsFact]
    public void IsolatedTextureRoleVariantsAreCachedSeparately()
    {
        var mapFs = new MemoryFileSystem();
        mapFs.AddFile("art/textures/roletex.tga", Tga());

        using var graphics = new TestGraphicsContext();
        using var isolated = MapSourceContent.Isolate(new ContentSource(MapSourceId, caseSensitiveNames: false), mapFs, SageGame.CncGenerals, graphics.Context.AssetStore);

        var plain = isolated.LoadTexture("roletex");
        var cutout = isolated.LoadTexture("roletex", OnDemandTextureLoader.CutoutRole);

        Assert.NotNull(plain);
        Assert.NotNull(cutout);
        Assert.NotSame(plain, cutout);
        Assert.Same(plain, isolated.LoadTexture("roletex"));
        Assert.Same(cutout, isolated.LoadTexture("roletex", OnDemandTextureLoader.CutoutRole));
    }

    [GraphicsFact]
    public void LinearIsolatedTexturesUseAnSrgbFormat()
    {
        var hostFs = HostFileSystem();
        var mapFs = new MemoryFileSystem();
        mapFs.AddFile("art/textures/lineartex.tga", Tga());

        var device = GraphicsDeviceUtility.CreateGraphicsDevice(null, null);
        var settings = GraphicsSettings.Enhanced();
        var standard = new StandardGraphicsResources(device, settings);
        var shaderSet = new ShaderSetStore(device, RenderPipeline.CreateGameOutputDescription(settings));
        var shaders = new ShaderResourceManager(device, standard, shaderSet);
        try
        {
            var store = new AssetStore(SageGame.CncGenerals, hostFs, "english", device, standard, shaders, shaderSet, OnDemandAssetLoadStrategy.None);
            using var isolated = MapSourceContent.Isolate(new ContentSource(MapSourceId, caseSensitiveNames: false), mapFs, SageGame.CncGenerals, store);

            var texture = isolated.LoadTexture("lineartex");

            Assert.NotNull(texture);
            Assert.Equal(Veldrid.PixelFormat.R8_G8_B8_A8_UNorm_SRgb, texture.Texture.Format);
        }
        finally
        {
            device.WaitForIdle();
            shaders.Dispose();
            shaderSet.Dispose();
            standard.Dispose();
            device.Dispose();
        }
    }

    private static ContentProviderDescriptor GeneralsCatalog() =>
        ContentProviderCatalog.All.Single(p => string.Equals(p.Source.Id, "generals", StringComparison.OrdinalIgnoreCase));

    private static ContentProviderDiscovery MapDiscovery() => MapDiscoveryFor(MapDescriptor);

    private static ContentProviderDiscovery MapDiscoveryFor(ContentProviderDescriptor provider) =>
        new(provider, ContentProviderAvailability.Available, path: "/maps/synthetic");

    private static ResolvedMapContent Resolve(
        MaterialPaletteEntry[] palette,
        MapObject[] objects,
        MemoryFileSystem hostFs,
        AssetStore store,
        ContentProviderDiscovery? mapDiscovery,
        FileSystem? mapFs,
        ContentProviderDescriptor host,
        MapFile? mapFile = null,
        bool declareLighting = true,
        MapPolygonTriggersRecord? polygons = null,
        MapStandingWaveAreasRecord? waves = null,
        MapBlendTileData? typedBlend = null)
    {
        var model = BuildModel(palette, declareLighting, polygons, waves, typedBlend);
        var validated = ValidatedMapInterchange.Create(model);
        return ResolvedMapContent.Resolve(
            MapPath,
            validated,
            objects,
            mapFile,
            host,
            ContentProviderCatalog.All.ToArray(),
            store,
            hostFs,
            mapDiscovery,
            mapFs);
    }

    // Generals-shaped host: same-name terrain, object, road and player assets that an independent map must not reach.
    private static MemoryFileSystem HostFileSystem()
    {
        var fs = new MemoryFileSystem();
        AddIni(fs, "Data/INI/Terrain.ini", TerrainIni("Grass", "Grass.tga"));
        AddIni(fs, "Data/INI/Object.ini", "Object HostObject\n  Side = America\nEnd\nObject Obj1\n  Side = America\nEnd\n");
        AddIni(fs, "Data/INI/Roads.ini", "Road Road1\n  Texture = hostroad.tga\n  RoadWidth = 10\n  RoadWidthInTexture = 0.5\nEnd\n");
        AddIni(fs, "Data/INI/PlayerTemplate.ini", "PlayerTemplate FactionAmerica\n  Side = America\nEnd\n");
        fs.AddFile("Art/Terrain/Grass.tga", HostTga);
        return fs;
    }

    private static MemoryFileSystem MapFileSystem(
        (string Name, string Texture) terrain,
        (string Path, byte[] Bytes) tga)
    {
        var fs = new MemoryFileSystem();
        AddIni(fs, "Data/INI/Terrain.ini", TerrainIni(terrain.Name, terrain.Texture));
        fs.AddFile(tga.Path, tga.Bytes);
        return fs;
    }

    private static MemoryFileSystem MapWithWater()
    {
        var fs = MapFileSystem(terrain: ("Grass", "Grass.tga"), tga: ("Art/Terrain/Grass.tga", MapTga));
        AddIni(fs, "Data/INI/Water.ini", WaterIni);
        fs.AddFile("art/textures/watertex.tga", Tga());
        fs.AddFile("art/textures/wavetex.tga", Tga());
        return fs;
    }

    private static void AddMapRoad(MemoryFileSystem fs)
    {
        AddIni(fs, "Data/INI/Roads.ini", "Road Road1\n  Texture = roadtex.tga\n  RoadWidth = 10\n  RoadWidthInTexture = 0.5\nEnd\n");
        fs.AddFile("art/textures/roadtex.tga", Tga());
    }

    private static string TerrainIni(string name, string texture) => $"Terrain {name}\n  Texture = {texture}\nEnd\n";

    private static void AddIni(MemoryFileSystem fs, string path, string contents) => fs.AddFile(path, contents);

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
        ParseHostIni(store, fs, "Data/INI/Terrain.ini");
        ParseHostIni(store, fs, "Data/INI/Object.ini");
        ParseHostIni(store, fs, "Data/INI/Roads.ini");
        ParseHostIni(store, fs, "Data/INI/PlayerTemplate.ini");
        return store;
    }

    private static void ParseHostIni(AssetStore store, FileSystem fs, string path)
    {
        var entry = fs.GetFile(path);
        if (entry is not null)
        {
            new IniParser(entry, store, SageGame.CncGenerals, new IniDataContext(), Encoding.ASCII).ParseFile();
        }
    }

    private static ObjectDefinition ParseObject(string name, string body)
    {
        var scratch = new MemoryFileSystem();
        AddIni(scratch, "Data/INI/Object.ini", $"Object {name}\n  {body}\nEnd\n");
        var store = new AssetStore(SageGame.CncGenerals, scratch, null, null, null, null, null, OnDemandAssetLoadStrategy.None);
        store.PushScope();
        ParseHostIni(store, scratch, "Data/INI/Object.ini");
        return store.ObjectDefinitions.GetByName(name);
    }

    private static MaterialPaletteEntry Entry(byte index, string name, string scope, string texture) =>
        new(index, name, new AssetReference(scope, texture));

    private static MapObject PlacedObject(string scope, string typeName)
    {
        return new MapObject(Vector3.Zero, 0f, RoadType.None, typeName) { TypeScope = scope };
    }

    private static MapObject RoadObject(string scope, string typeName, RoadType roadType)
    {
        return new MapObject(Vector3.Zero, 0f, roadType, typeName) { TypeScope = scope };
    }

    private static MapPolygonTriggerRecord WaterPolygon(string name) =>
        new(name, null, 1, true, false, 0, [], false, Vector2.Zero, null, null, null, null, null, null, 0, 0, 0, 0, 0f);

    private static MapBlendTileData TypedBlend(string textureName) => new(
        8,
        0u,
        new ushort[0, 0],
        new uint[0, 0],
        new uint[0, 0],
        new uint[0, 0],
        new bool[0, 0],
        16u,
        [new MapBlendTextureRecord(textureName, 0u, 1u, 4u, 0u)],
        0u,
        0u,
        [],
        0u,
        []);

    private static byte[] Tga()
    {
        var header = new byte[18];
        header[2] = 2;
        header[12] = 2;
        header[14] = 2;
        header[16] = 32;
        header[17] = 8;
        return [.. header, .. new byte[2 * 2 * 4]];
    }

    private static MapInterchange BuildModel(
        MaterialPaletteEntry[] palette,
        bool declareLighting,
        MapPolygonTriggersRecord? polygons,
        MapStandingWaveAreasRecord? waves,
        MapBlendTileData? typedBlend)
    {
        var layout = new TerrainLayout(
            new MapQuantity(10, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalXy),
            Lattice.LatticeWidth,
            Lattice.LatticeHeight,
            Lattice.ChunksX,
            Lattice.ChunksY,
            0,
            new GeospatialTransform(null, null, null, 1.0, null, null, null),
            MapNodataPolicy.Fail,
            3,
            (uint)(Lattice.LatticeWidth * Lattice.LatticeHeight),
            [new MapTerrainBorder(0, 0, (uint)(Lattice.LatticeWidth - 1), (uint)(Lattice.LatticeHeight - 1))],
            [BuildChunk(0, 0, withLayers: palette.Length > 0), BuildChunk(1, 0, withLayers: palette.Length > 0)]);

        var provenance = new Panopticon.Content.Importing.Maps.Provenance(
            null,
            [],
            [new GeneratedFeature("feature-1", "lake", new Dictionary<string, string>())]);

        var report = new ImportReport([], [], 0, 0, []);

        var bytes = new byte[] { 1, 2, 3, 4 };
        var retained = new RetainedSection("GlobalVersion", 8, bytes, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());

        var lighting = declareLighting
            ? new MapGlobalLightingRecord(1, MapTimeOfDay.Morning, new Dictionary<MapTimeOfDay, MapLightingConfigurationRecord>(), 0xFF000000u)
            : null;

        return new MapInterchange(
            MapInterchange.CurrentSchemaVersion,
            new MapIdentity("synthetic", MapSourceKind.Generated, null),
            layout,
            new BlendModel(palette),
            null,
            null,
            provenance,
            report,
            [retained],
            blendTileData: typedBlend,
            globalLighting: lighting,
            polygonTriggers: polygons,
            standingWaveAreas: waves);
    }

    // Heights-only chunks (no palette) carry neither material nor mask layers; the validator requires both or neither.
    private static Chunk BuildChunk(int cx, int cy, bool withLayers)
    {
        var cells = CoreExtent(Lattice.LatticeWidth, cx) * CoreExtent(Lattice.LatticeHeight, cy);

        return new Chunk(
            new ChunkKey(cx, cy),
            new HeightLayer(BuildSamples(cx, cy)),
            withLayers ? new MaterialLayer(new byte[cells]) : null,
            withLayers ? new MaskLayer(new byte[cells]) : null,
            null);
    }

    private static float[] BuildSamples(int cx, int cy)
    {
        var storedWidth = CoreExtent(Lattice.LatticeWidth, cx) + 2;
        var storedHeight = CoreExtent(Lattice.LatticeHeight, cy) + 2;
        var samples = new float[storedWidth * storedHeight];

        for (var row = 0; row < storedHeight; row++)
        {
            for (var column = 0; column < storedWidth; column++)
            {
                var x = (cx * MapChunkGeometry.IntervalsPerChunkAxis) + column - 1;
                var y = (cy * MapChunkGeometry.IntervalsPerChunkAxis) + row - 1;
                samples[(row * storedWidth) + column] = x + y;
            }
        }

        return samples;
    }

    private static int CoreExtent(int latticePoints, int index) =>
        Math.Min(MapChunkGeometry.CorePointsPerAxis, latticePoints - (index * MapChunkGeometry.IntervalsPerChunkAxis));

    private static readonly LatticeGrid Lattice = new(257, 129, 2, 1);

    private readonly record struct LatticeGrid(int LatticeWidth, int LatticeHeight, int ChunksX, int ChunksY);

    private static readonly byte[] HostDirtTga = [0x48, 0x44, 0x52, 0x54];

    private static readonly byte[] MapDirtTga = [0x4D, 0x44, 0x52, 0x54];

    [Fact]
    public void ResolveRoad_ReturnsStartThenEndThenNull()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);
        var mapFs = MapFileSystem(terrain: ("Grass", "Grass.tga"), tga: ("Art/Terrain/Grass.tga", MapTga));
        AddMapRoad(mapFs);

        var content = Resolve(
            [Entry(0, "grass", MapSourceId, "Grass")],
            [
                RoadObject(MapSourceId, "Road1", RoadType.Start),
                RoadObject(MapSourceId, "Other", RoadType.End),
                RoadObject(MapSourceId, "Missing", RoadType.Start),
                RoadObject(MapSourceId, "Road1", RoadType.End),
            ],
            hostFs,
            store,
            MapDiscovery(),
            mapFs,
            GeneralsCatalog());

        try
        {
            var byStart = content.ResolveRoad("Road1", "Other");
            Assert.NotNull(byStart);
            Assert.Equal("Road1", byStart.Name);
            Assert.Same(byStart, content.ResolveRoad("Missing", "Road1"));
            Assert.Null(content.ResolveRoad("Missing", null));
            Assert.Null(content.ResolveRoad("Missing", "Other"));
        }
        finally
        {
            content.Dispose();
        }
    }

    [Fact]
    public void ResolvePlayerTemplate_NormalizesFactionPrefixesWithinTheMapSource()
    {
        var hostFs = HostFileSystem();
        AddIni(hostFs, "Data/INI/PlayerTemplate.ini", "PlayerTemplate FactionA6Flat\n  Side = HostSide\nEnd\nPlayerTemplate FactionAmerica\n  Side = America\nEnd\n");
        var store = HostStore(hostFs);
        var mapFs = new MemoryFileSystem();
        AddIni(mapFs, "Data/INI/PlayerTemplate.ini", "PlayerTemplate FactionA6Flat\n  Side = MapSide\nEnd\n");

        var independent = Resolve([], [], hostFs, store, MapDiscovery(), mapFs, GeneralsCatalog());
        try
        {
            Assert.Equal("MapSide", independent.ResolvePlayerTemplate("FactionA6Flat")!.Side);
            Assert.Null(independent.ResolvePlayerTemplate("FactionAmerica"));
        }
        finally
        {
            independent.Dispose();
        }

        var legacy = Resolve([], [], hostFs, store, mapDiscovery: null, mapFs: null, host: GeneralsCatalog());
        try
        {
            var hostTemplate = store.PlayerTemplates.GetByName("FactionAmerica");
            Assert.NotNull(hostTemplate);
            Assert.Same(hostTemplate, legacy.ResolvePlayerTemplate("FactionAmericaUSA"));
        }
        finally
        {
            legacy.Dispose();
        }
    }

    [Fact]
    public void IsHostPlayerTemplate_OnlyTheHostInstanceCounts()
    {
        var hostFs = HostFileSystem();
        AddIni(hostFs, "Data/INI/PlayerTemplate.ini", "PlayerTemplate FactionA6Flat\n  Side = HostSide\nEnd\nPlayerTemplate FactionAmerica\n  Side = America\nEnd\n");
        var store = HostStore(hostFs);
        var hostTemplate = store.PlayerTemplates.GetByName("FactionAmerica");
        Assert.NotNull(hostTemplate);

        var mapFs = new MemoryFileSystem();
        AddIni(mapFs, "Data/INI/PlayerTemplate.ini", "PlayerTemplate FactionA6Flat\n  Side = MapSide\nEnd\n");

        var independent = Resolve([], [], hostFs, store, MapDiscovery(), mapFs, GeneralsCatalog());
        try
        {
            Assert.False(independent.IsHostPlayerTemplate(independent.ResolvePlayerTemplate("FactionA6Flat")));
            Assert.True(independent.IsHostPlayerTemplate(hostTemplate));
            Assert.True(independent.IsHostPlayerTemplate(null));
        }
        finally
        {
            independent.Dispose();
        }

        var legacy = Resolve([], [], hostFs, store, mapDiscovery: null, mapFs: null, host: GeneralsCatalog());
        try
        {
            Assert.True(legacy.IsHostPlayerTemplate(legacy.ResolvePlayerTemplate("FactionAmericaUSA")));
        }
        finally
        {
            legacy.Dispose();
        }
    }

    [Fact]
    public void ResolvePlayerTemplate_StrictLoadNeverReadsTheHostForAnUndeclaredFaction()
    {
        var hostFs = HostFileSystem();
        AddIni(hostFs, "Data/INI/PlayerTemplate.ini", "PlayerTemplate FactionCivilian\n  Side = Civilian\nEnd\nPlayerTemplate FactionAmerica\n  Side = America\nEnd\n");
        var store = HostStore(hostFs);
        var hostCivilian = store.PlayerTemplates.GetByName("FactionCivilian");
        Assert.NotNull(hostCivilian);

        var mapFs = new MemoryFileSystem();
        AddIni(mapFs, "Data/INI/PlayerTemplate.ini", "PlayerTemplate FactionA6Flat\n  Side = MapSide\nEnd\n");

        var independent = Resolve([], [], hostFs, store, MapDiscovery(), mapFs, GeneralsCatalog());
        try
        {
            Assert.True(independent.IsStrict);
            Assert.Null(independent.ResolvePlayerTemplate("FactionCivilian"));
        }
        finally
        {
            independent.Dispose();
        }

        var legacy = Resolve([], [], hostFs, store, mapDiscovery: null, mapFs: null, host: GeneralsCatalog());
        try
        {
            Assert.False(legacy.IsStrict);
            Assert.Same(hostCivilian, legacy.ResolvePlayerTemplate("FactionCivilian"));
        }
        finally
        {
            legacy.Dispose();
        }
    }

    [Fact]
    public void FindTerrainTexture_PrefersThePaletteThenTheMapSourceDeclaration()
    {
        var hostFs = DirtHostFileSystem();
        var store = HostStore(hostFs);
        var mapFs = DirtMapFileSystem();

        var content = Resolve(
            [Entry(0, "grass", MapSourceId, "Grass")],
            [],
            hostFs,
            store,
            MapDiscovery(),
            mapFs,
            GeneralsCatalog());

        try
        {
            Assert.Empty(content.Diagnostics);
            Assert.Same(content.TerrainTextures[0], content.FindTerrainTexture("grass"));

            var dirt = content.FindTerrainTexture("DirtType1");
            Assert.NotNull(dirt);
            Assert.Equal(MapSourceId, dirt.Source.Id);
            Assert.Equal(MapDirtTga, dirt.TgaBytes);

            Assert.Null(content.FindTerrainTexture("Unknown"));
        }
        finally
        {
            content.Dispose();
        }
    }

    [Fact]
    public void FindTerrainTexture_LegacyHostResidentMapReadsTheHostDeclaration()
    {
        var hostFs = DirtHostFileSystem();
        var store = HostStore(hostFs);

        var independent = Resolve(
            [],
            [],
            hostFs,
            store,
            MapDiscovery(),
            DirtMapFileSystem(),
            GeneralsCatalog());

        var legacy = Resolve([], [], hostFs, store, mapDiscovery: null, mapFs: null, host: GeneralsCatalog());

        try
        {
            var hostDirt = legacy.FindTerrainTexture("DirtType1");
            var mapDirt = independent.FindTerrainTexture("DirtType1");
            Assert.NotNull(hostDirt);
            Assert.NotNull(mapDirt);
            Assert.Equal(HostDirtTga, hostDirt.TgaBytes);
            Assert.NotSame(mapDirt, hostDirt);
        }
        finally
        {
            legacy.Dispose();
            independent.Dispose();
        }
    }

    [GraphicsFact]
    public void LegacyHostResidentMap_LoadsDefaultMacroCloudAndCausticsFromTheHost()
    {
        var hostFs = HostFileSystem();
        hostFs.AddFile("art/textures/tsnoiseurb.dds", Tga());
        hostFs.AddFile("art/textures/tscloudmed.dds", Tga());
        for (var i = 0; i < 32; i++)
        {
            hostFs.AddFile($"art/textures/causts{i:D2}.dds", Tga());
        }

        using var graphics = new TestGraphicsContext(hostFs, OnDemandAssetLoadStrategy.CreateTextureOnly(PathResolvers.StandardTexture));
        var store = graphics.Context.AssetStore;

        var content = Resolve([], [], hostFs, store, mapDiscovery: null, mapFs: null, host: GeneralsCatalog());

        try
        {
            var macro = store.Textures.GetByName("tsnoiseurb.dds");
            var cloud = store.Textures.GetByName("tscloudmed.dds", OnDemandTextureLoader.DataRole);
            Assert.NotNull(macro);
            Assert.NotNull(cloud);
            Assert.Same(macro, content.MacroTexture);
            Assert.Same(cloud, content.CloudTexture);

            Assert.NotNull(content.Caustics);
            Assert.Equal(32, content.Caustics.Count);
            Assert.Same(store.Textures.GetByName("causts00"), content.Caustics[0]);
            Assert.Same(store.Textures.GetByName("causts31"), content.Caustics[31]);
            Assert.Empty(content.Notes);
        }
        finally
        {
            content.Dispose();
        }
    }

    [GraphicsFact]
    public void IndependentMap_HasNoDefaultMacroCloudOrCaustics_AndNotesEachOnce()
    {
        var hostFs = HostFileSystem();
        hostFs.AddFile("art/textures/tsnoiseurb.dds", Tga());
        hostFs.AddFile("art/textures/tscloudmed.dds", Tga());
        for (var i = 0; i < 32; i++)
        {
            hostFs.AddFile($"art/textures/causts{i:D2}.dds", Tga());
        }

        using var graphics = new TestGraphicsContext(hostFs, OnDemandAssetLoadStrategy.CreateTextureOnly(PathResolvers.StandardTexture));
        var store = graphics.Context.AssetStore;

        var content = Resolve([], [], hostFs, store, MapDiscovery(), new MemoryFileSystem(), GeneralsCatalog());

        try
        {
            Assert.Null(content.MacroTexture);
            Assert.Null(content.CloudTexture);
            Assert.Null(content.Caustics);

            Assert.Equal(3, content.Notes.Count);
            Assert.All(content.Notes, note => Assert.Contains(MapPath, note.Message, StringComparison.Ordinal));
            Assert.Contains("macro", content.Notes[0].Message, StringComparison.Ordinal);
            Assert.Contains("cloud", content.Notes[1].Message, StringComparison.Ordinal);
            Assert.Contains("caustics", content.Notes[2].Message, StringComparison.Ordinal);

            Assert.Empty(content.Diagnostics);
            content.ThrowIfRequiredReferencesMissing();
        }
        finally
        {
            content.Dispose();
        }
    }

    [Fact]
    public void EngineHostMap_HasNoDefaultMacroCloudOrCaustics()
    {
        var hostFs = PanopticonEngineContent.CreateFileSystem();
        var store = HostStore(hostFs);
        var validated = ValidatedMapInterchange.Create(BuildModel([], true, null, null, null));

        var content = ResolvedMapContent.Resolve(
            MapPath,
            validated,
            [],
            null,
            ContentProviderCatalog.PanopticonEngine,
            ContentProviderCatalog.All.ToArray(),
            store,
            hostFs,
            null,
            null);

        try
        {
            Assert.True(content.IsStrict);
            Assert.Null(content.MacroTexture);
            Assert.Null(content.CloudTexture);
            Assert.Null(content.Caustics);
            Assert.Equal(3, content.Notes.Count);
        }
        finally
        {
            content.Dispose();
        }
    }

    [Fact]
    public void IsIndependentAndIsStrictLoad_FollowTheHostAndTheMapProvider()
    {
        var catalog = ContentProviderCatalog.All;
        var generals = GeneralsCatalog();
        var zeroHour = catalog.Single(p => string.Equals(p.Source.Id, "generals_zh", StringComparison.OrdinalIgnoreCase));
        var engine = ContentProviderCatalog.PanopticonEngine;

        Assert.False(ResolvedMapContent.IsIndependentMap(generals, catalog, null));
        Assert.False(ResolvedMapContent.IsStrictLoad(generals, catalog, null));

        Assert.True(ResolvedMapContent.IsIndependentMap(generals, catalog, MapDiscovery()));
        Assert.True(ResolvedMapContent.IsStrictLoad(generals, catalog, MapDiscovery()));

        Assert.False(ResolvedMapContent.IsIndependentMap(generals, catalog, MapDiscoveryFor(generals)));
        Assert.False(ResolvedMapContent.IsStrictLoad(generals, catalog, MapDiscoveryFor(generals)));

        Assert.False(ResolvedMapContent.IsIndependentMap(zeroHour, catalog, MapDiscoveryFor(generals)));
        Assert.False(ResolvedMapContent.IsStrictLoad(zeroHour, catalog, MapDiscoveryFor(generals)));

        Assert.False(ResolvedMapContent.IsIndependentMap(engine, catalog, null));
        Assert.True(ResolvedMapContent.IsStrictLoad(engine, catalog, null));

        Assert.Throws<ArgumentNullException>(() => ResolvedMapContent.IsIndependentMap(null!, catalog, null));
        Assert.Throws<ArgumentNullException>(() => ResolvedMapContent.IsStrictLoad(null!, catalog, null));
    }

    [GraphicsFact]
    public void MapDeclaredMacroTexture_IsRequiredAndCloudTextureIsOptional()
    {
        var hostFs = HostFileSystem();
        var store = HostStore(hostFs);

        var missing = Resolve([], [], hostFs, store, MapDiscovery(), new MemoryFileSystem(), GeneralsCatalog(), MacroMapFile());
        try
        {
            var diagnostic = Assert.Single(missing.Diagnostics);
            Assert.Contains("terrain macro texture", diagnostic.Message, StringComparison.Ordinal);
            Assert.Contains("mymacro.dds", diagnostic.Message, StringComparison.Ordinal);
            Assert.Contains(MapSourceId, diagnostic.Message, StringComparison.Ordinal);
            Assert.Contains(MapPath, diagnostic.Message, StringComparison.Ordinal);
            Assert.Throws<MapImportException>(() => missing.ThrowIfRequiredReferencesMissing());

            Assert.Equal(2, missing.Notes.Count);
            Assert.Contains("cloud", missing.Notes[0].Message, StringComparison.Ordinal);
            Assert.Contains("caustics", missing.Notes[1].Message, StringComparison.Ordinal);
            Assert.DoesNotContain(missing.Notes, note => note.Message.Contains("macro", StringComparison.Ordinal));
        }
        finally
        {
            missing.Dispose();
        }

        using var graphics = new TestGraphicsContext(hostFs);
        var mapFs = new MemoryFileSystem();
        mapFs.AddFile("art/textures/mymacro.dds", Tga());

        var present = Resolve([], [], hostFs, graphics.Context.AssetStore, MapDiscovery(), mapFs, GeneralsCatalog(), MacroMapFile());
        try
        {
            Assert.NotNull(present.MacroTexture);
            Assert.Empty(present.Diagnostics);
            Assert.Contains(present.Notes, note => note.Message.Contains("cloud", StringComparison.Ordinal));
            Assert.DoesNotContain(present.Notes, note => note.Message.Contains("macro", StringComparison.Ordinal));
        }
        finally
        {
            present.Dispose();
        }
    }

    private static MemoryFileSystem DirtHostFileSystem()
    {
        var fs = HostFileSystem();
        AddIni(fs, "Data/INI/Terrain.ini", TerrainIni("Grass", "Grass.tga") + TerrainIni("DirtType1", "Dirt.tga"));
        fs.AddFile("Art/Terrain/Dirt.tga", HostDirtTga);
        return fs;
    }

    private static MemoryFileSystem DirtMapFileSystem()
    {
        var fs = new MemoryFileSystem();
        AddIni(fs, "Data/INI/Terrain.ini", TerrainIni("Grass", "Grass.tga") + TerrainIni("DirtType1", "Dirt.tga"));
        fs.AddFile("Art/Terrain/Grass.tga", MapTga);
        fs.AddFile("Art/Terrain/Dirt.tga", MapDirtTga);
        return fs;
    }

    private static MapFile MacroMapFile()
    {
        using var stream = new MemoryStream(MacroEnvironmentBytes("mymacro.dds", string.Empty));
        using var reader = new BinaryReader(stream);
        var environment = EnvironmentData.Parse(reader, new MapParseContext(new AssetNameCollection()));
        return new MapFile { SidesList = SidesList.Create(), EnvironmentData = environment };
    }

    // Mirrors CreateEnvironmentDataBytes in RetainedBackendMetricTests, with the texture names as parameters.
    private static byte[] MacroEnvironmentBytes(string macroTexture, string cloudTexture)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((ushort)3);
        var sizePos = stream.Position;
        writer.Write(0u);
        var startPos = stream.Position;

        writer.Write(18.0f);
        writer.Write(0.85f);
        writer.Write(false);
        writer.WriteUInt16PrefixedAsciiString(macroTexture);
        writer.WriteUInt16PrefixedAsciiString(cloudTexture);

        var endPos = stream.Position;
        stream.Position = sizePos;
        writer.Write((uint)(endPos - startPos));
        stream.Position = endPos;
        return stream.ToArray();
    }
}
