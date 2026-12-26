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
using Panopticon.Data;
using Panopticon.Data.Ini;
using Panopticon.Data.Map;
using Panopticon.IO;
using Panopticon.Logic.Map;
using Panopticon.Logic.Object;
using Panopticon.Mods.BuiltIn;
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

    [Fact]
    public void IsolatedRoadAndWaterTexturesLoadThroughTheMapFileSystem()
    {
        var hostFs = HostFileSystem();
        var mapFs = new MemoryFileSystem();
        AddIni(mapFs, "Data/INI/Terrain.ini", TerrainIni("Grass", "Grass.tga"));
        AddIni(mapFs, "Data/INI/Roads.ini", "Road Road1\n  Texture = roadtex.tga\n  RoadWidth = 10\n  RoadWidthInTexture = 0.5\nEnd\n");
        AddIni(mapFs, "Data/INI/Water.ini", "WaterSet MORNING\n  WaterTexture = watertex.tga\nEnd\n");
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
            MapDiscoveryFor(ContentProviderCatalog.All.Single(p => string.Equals(p.Source.Id, "generals", StringComparison.OrdinalIgnoreCase))),
            mapFs: null,
            host: zeroHour);

        Assert.False(content.IsIndependent);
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
        MapFile? mapFile = null)
    {
        var model = BuildModel(palette);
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

    private static MapInterchange BuildModel(MaterialPaletteEntry[] palette)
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
            [BuildChunk(0, 0), BuildChunk(1, 0)]);

        var provenance = new Panopticon.Content.Importing.Maps.Provenance(
            null,
            [],
            [new GeneratedFeature("feature-1", "lake", new Dictionary<string, string>())]);

        var report = new ImportReport([], [], 0, 0, []);

        var bytes = new byte[] { 1, 2, 3, 4 };
        var retained = new RetainedSection("GlobalVersion", 8, bytes, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());

        return new MapInterchange(
            MapInterchange.CurrentSchemaVersion,
            new MapIdentity("synthetic", MapSourceKind.Generated, null),
            layout,
            new BlendModel(palette),
            null,
            null,
            provenance,
            report,
            [retained]);
    }

    private static Chunk BuildChunk(int cx, int cy)
    {
        var cells = CoreExtent(Lattice.LatticeWidth, cx) * CoreExtent(Lattice.LatticeHeight, cy);

        return new Chunk(
            new ChunkKey(cx, cy),
            new HeightLayer(BuildSamples(cx, cy)),
            new MaterialLayer(new byte[cells]),
            new MaskLayer(new byte[cells]),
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
}
