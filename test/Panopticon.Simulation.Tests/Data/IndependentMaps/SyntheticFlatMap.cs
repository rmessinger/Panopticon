#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Data;
using Panopticon.Data.Map;
using Panopticon.Logic.Map;

namespace Panopticon.Tests.Data.IndependentMaps;

/// <summary>
/// Generator for the committed independent map fixture. Every name and pixel is original; no installed game is read.
/// </summary>
internal static class SyntheticFlatMap
{
    internal const string MapSourceId = "a6flat";
    internal const string ProviderEnvironmentVariable = "PANOPTICON_A6_FLAT_MAP_PATH";
    internal const string ProviderDisplayName = "A6 synthetic flat map source";
    internal const string TerrainTypeName = "A6Ground";
    internal const string RoadTypeName = "A6Road";
    internal const string MarkerObjectName = "A6Marker";
    internal const string PlayerTemplateName = "FactionA6Flat";
    internal const string PlayerName = "PlyrA6Flat";
    internal const string TeamName = "teamPlyrA6Flat";
    internal const string SideName = "A6Flat";

    // Panopticon.Scripting.Waypoint, not the Maps.Waypoint record of the same short name.
    internal const string WaypointTypeName = Panopticon.Scripting.Waypoint.ObjectTypeName;

    internal const string GltfUnitScope = "gltfproof";
    internal const string GltfUnitName = "AnimatedSoldier";

    private const int CoreExtent = 129;
    private const int StoredExtent = CoreExtent + 2;
    private const int MapAreaCells = CoreExtent * CoreExtent;

    // Stored heights are feet in whole 0.625 ft steps (8-bit elevations). The map is a plateau at 150 ft with a lake
    // basin: bed at 85 ft inside the lake, a one-sample ring at 110 ft, water surface at 140 ft. The engine's water
    // shader needs that depth to show the surface.
    private const float FlatHeight = 150f;
    private const float LakeBedHeight = 85f;
    private const float LakeRingHeight = 110f;
    private const float LakeWaterHeightFeet = 140f;

    private static readonly string[] TimesOfDay = ["Morning", "Afternoon", "Evening", "Night"];

    // The lighting header stores the engine TimeOfDay value raw (Morning = 1, GlobalLighting.cs:172).
    // MapTimeOfDay.Morning is 0, which GlobalLighting.Parse rejects, so the header uses the raw value.
    private const MapTimeOfDay HeaderMorning = (MapTimeOfDay)1;

    internal static MapInterchange Build(SyntheticFlatMapOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var heights = new float[StoredExtent * StoredExtent];
        Array.Fill(heights, FlatHeight);

        // Lake polygon x 720..1120 ft, y 180..500 ft; lattice index is feet / 10.
        CarveHeights(heights, xMin: 74, xMax: 110, yMin: 20, yMax: 48, LakeBedHeight);
        CarveHeights(heights, xMin: 73, xMax: 111, yMin: 19, yMax: 49, LakeRingHeight, ringOnly: true);

        var chunk = new Chunk(
            new ChunkKey(0, 0),
            new HeightLayer(heights),
            new MaterialLayer(new byte[MapAreaCells]),
            new MaskLayer(new byte[MapAreaCells]),
            null);

        var layout = new TerrainLayout(
            GameUnit(10, MapQuantityFrame.MapLocalXy),
            CoreExtent,
            CoreExtent,
            1,
            1,
            0,
            new GeospatialTransform(null, null, null, 1.0, null, null, null),
            MapNodataPolicy.Fail,
            3,
            (uint)MapAreaCells,
            [new MapTerrainBorder(0, 0, (uint)(CoreExtent - 1), (uint)(CoreExtent - 1))],
            [chunk]);

        var palette = new[] { new MaterialPaletteEntry(0, options.TerrainTexture.Name, options.TerrainTexture) };

        var objects = new List<PlacedObject>
        {
            Placed("road-start", 160, 640, options.RoadType, (uint)Panopticon.Data.Map.RoadType.Start, null),
            Placed("road-end", 1120, 640, options.RoadType, (uint)Panopticon.Data.Map.RoadType.End, null),
            Placed(
                "waypoint-player-1-start",
                320,
                900,
                new AssetReference("", WaypointTypeName),
                0,
                WaypointProperties("Player_1_Start", 1)),
            Placed(
                "waypoint-initial-camera",
                640,
                640,
                new AssetReference("", WaypointTypeName),
                0,
                WaypointProperties("InitialCameraPosition", 2)),
        };

        if (options.MarkerType is { } marker)
        {
            var owner = new Dictionary<string, MapPropertyValue>
            {
                ["originalOwner"] = new MapPropertyValue.AsciiStringValue(OriginalOwner(options.OwnerTeam)),
            };

            objects.Add(Placed("marker", 320, 420, marker, 0, owner));
        }

        objects.AddRange(options.AdditionalObjects);

        var provenance = new Panopticon.Content.Importing.Maps.Provenance(
            null,
            [],
            [new GeneratedFeature("a6-lake", "lake", new Dictionary<string, string>())]);

        var report = new ImportReport([], [], 0, 0, []);

        return new MapInterchange(
            MapInterchange.CurrentSchemaVersion,
            new MapIdentity(options.MapName, MapSourceKind.Generated, null),
            layout,
            new BlendModel(palette),
            new PlacedObjectSet(objects),
            null,
            provenance,
            report,
            [CreateSidesSection(options)],
            blendTileData: BuildBlendTileData(options.TerrainTexture.Name),
            globalLighting: BuildLighting(),
            waypointPaths: new MapWaypointPathsRecord(0, []),
            polygonTriggers: BuildWater());
    }

    internal static RetainedSection CreateSidesSection(SyntheticFlatMapOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var sidesList = SidesList.Create();

        sidesList.Players.Add(new Panopticon.Data.Map.Player
        {
            Name = PlayerName,
            IsHuman = true,
            DisplayName = "A6 Flat",
            Faction = options.PlayerFaction,
        });

        sidesList.Teams.Add(new Panopticon.Data.Map.Team
        {
            Name = options.OwnerTeam,
            Owner = PlayerName,
            IsSingleton = true,
        });

        using var stream = new MemoryStream();

        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            sidesList.WriteTo(writer, new AssetNameCollection(), mapHasAssetList: false);
        }

        var bytes = stream.ToArray();
        return new RetainedSection(SidesList.AssetName, sidesList.Version, bytes, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
    }

    internal static MapPackageWriteResult WritePackage(MapInterchange model, string packageDirectory)
    {
        ArgumentNullException.ThrowIfNull(model);
        _ = ValidatedMapInterchange.Create(model);
        return LegacyMapPackageImporter.Write(model, packageDirectory);
    }

    /// <summary>Options for the committed <c>PackageGltf</c> package: the base map plus the glTF fixture unit.</summary>
    internal static SyntheticFlatMapOptions GltfOptions()
    {
        var defaults = new SyntheticFlatMapOptions();

        return new SyntheticFlatMapOptions
        {
            MapName = "PanopticonFlatGltf",
            AdditionalObjects = [GltfUnit(defaults.OwnerTeam)],
        };
    }

    internal static PlacedObject GltfUnit(string ownerTeam)
    {
        var owner = new Dictionary<string, MapPropertyValue>
        {
            ["originalOwner"] = new MapPropertyValue.AsciiStringValue(OriginalOwner(ownerTeam)),
        };

        // The animated-skin fixture is a flat mesh facing +X and the default camera looks along +Y, so the unit is turned to face the camera.
        return Placed("gltf-unit", 480, 420, new AssetReference(GltfUnitScope, GltfUnitName), 0, owner, orientation: -(double)(MathF.PI / 2));
    }

    /// <summary>Writes the provider directory: INI definitions and the uncompressed TGA images they name.</summary>
    /// <param name="playerTemplateName">Name of the player template the source declares; the committed fixture uses <see cref="PlayerTemplateName"/>.</param>
    internal static void WriteSourceContent(string sourceRoot, string playerTemplateName = PlayerTemplateName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(playerTemplateName);

        WriteText(sourceRoot, "Data/INI/Terrain.ini", Ini(
            "Terrain A6Ground",
            "  Texture = A6Ground.tga",
            "  BlendEdges = Yes",
            "  Class = Plain",
            "  RestrictConstruction = No",
            "End"));

        WriteText(sourceRoot, "Data/INI/Roads.ini", Ini(
            "Road A6Road",
            "  Texture = A6Road.tga",
            "  RoadWidth = 8",
            "  RoadWidthInTexture = 0.5",
            "End"));

        WriteText(sourceRoot, "Data/INI/Water.ini", WaterIni());

        WriteText(sourceRoot, "Data/INI/PlayerTemplate.ini", Ini(
            $"PlayerTemplate {playerTemplateName}",
            $"  Side = {SideName}",
            "  PlayableSide = Yes",
            "  IsObserver = No",
            "  StartMoney = 0",
            "  PreferredColor = R:64 G:128 B:224",
            "End"));

        WriteText(sourceRoot, "Data/INI/Object.ini", Ini(
            $"Object {MarkerObjectName}",
            $"  Side = {SideName}",
            "End"));

        WriteBytes(sourceRoot, "Art/Terrain/A6Ground.tga", Tga(168, 158, 110));
        WriteBytes(sourceRoot, "Art/Textures/A6Road.tga", Tga(128, 84, 56));
        WriteBytes(sourceRoot, "Art/Textures/A6Water.tga", Tga(38, 92, 156));
        WriteBytes(sourceRoot, "Art/Textures/A6Sky.tga", Tga(176, 204, 236));
    }

    internal static byte[] TerrainTga() => Tga(168, 158, 110);

    internal static ContentProviderDescriptor Provider() =>
        ContentProviderDescriptor.ForPathSource(
            new Panopticon.Content.Importing.Units.ContentSource(MapSourceId, caseSensitiveNames: false),
            ProviderDisplayName,
            ContentProviderCapabilities.Maps,
            ProviderEnvironmentVariable,
            ["Data/INI/Terrain.ini"]);

    // Stored index of core sample (x, y) is ((y + 1) * StoredExtent) + (x + 1). With ringOnly, only the rectangle's border is set.
    private static void CarveHeights(float[] heights, int xMin, int xMax, int yMin, int yMax, float value, bool ringOnly = false)
    {
        for (var y = yMin; y <= yMax; y++)
        {
            for (var x = xMin; x <= xMax; x++)
            {
                var onRing = x == xMin || x == xMax || y == yMin || y == yMax;
                if (ringOnly && !onRing)
                {
                    continue;
                }

                heights[((y + 1) * StoredExtent) + (x + 1)] = value;
            }
        }
    }

    private static PlacedObject Placed(
        string stableId,
        double x,
        double y,
        AssetReference type,
        uint roadType,
        Dictionary<string, MapPropertyValue>? properties,
        double orientation = 0.0) =>
        new(
            stableId,
            GameUnit(x, MapQuantityFrame.MapLocalXy),
            GameUnit(y, MapQuantityFrame.MapLocalXy),
            GameUnit(0, MapQuantityFrame.MapLocalZ),
            orientation,
            type,
            roadType,
            properties ?? new Dictionary<string, MapPropertyValue>());

    // Engine convention is "<player>/<team>"; the team is the segment after the slash (GameObject.FromMapObject).
    private static string OriginalOwner(string teamName) => $"{PlayerName}/{teamName}";

    private static Dictionary<string, MapPropertyValue> WaypointProperties(string name, int id) => new()
    {
        ["waypointName"] = new MapPropertyValue.AsciiStringValue(name),
        ["waypointID"] = new MapPropertyValue.IntegerValue(id),
    };

    private static MapQuantity GameUnit(double value, MapQuantityFrame frame) =>
        new(value, MapQuantityUnit.GameUnit, frame);

    // Every lattice cell is tile 0 and passable; the single texture record spans the whole 16-cell texture.
    private static MapBlendTileData BuildBlendTileData(string textureName)
    {
        const int lattice = CoreExtent;

        return new MapBlendTileData(
            Version: 8,
            NumTiles: (uint)(lattice * lattice),
            Tiles: new ushort[lattice, lattice],
            Blends: new uint[lattice, lattice],
            ThreeWayBlends: new uint[lattice, lattice],
            CliffTextures: new uint[lattice, lattice],
            Impassability: new bool[lattice, lattice],
            TextureCellCount: 16,
            Textures: [new MapBlendTextureRecord(textureName, 0, 16, 4, 0)],
            MagicValue1: 0,
            MagicValue2: 0,
            BlendDescriptions: [],
            ParsedCliffTextureMappingsCount: 0,
            CliffTextureMappings: []);
    }

    private static MapGlobalLightingRecord BuildLighting()
    {
        var sun = new MapGlobalLightRecord(
            new Vector3(0.38f, 0.38f, 0.38f),
            new Vector3(0.52f, 0.51f, 0.49f),
            Vector3.Normalize(new Vector3(0.50f, 0.35f, -0.79f)));

        var fill = new MapGlobalLightRecord(
            new Vector3(0.04f, 0.04f, 0.04f),
            new Vector3(0.08f, 0.08f, 0.08f),
            Vector3.Normalize(new Vector3(-0.55f, -0.40f, -0.73f)));

        var unused = new MapGlobalLightRecord(Vector3.Zero, Vector3.Zero, Vector3.Zero);

        var configuration = new MapLightingConfigurationRecord(
            TerrainSun: sun,
            TerrainAccent1: fill,
            TerrainAccent2: unused,
            ObjectSun: sun,
            ObjectAccent1: fill,
            ObjectAccent2: unused,
            InfantrySun: unused,
            InfantryAccent1: unused,
            InfantryAccent2: unused);

        var configurations = new Dictionary<MapTimeOfDay, MapLightingConfigurationRecord>
        {
            [MapTimeOfDay.Morning] = configuration,
            [MapTimeOfDay.Afternoon] = configuration,
            [MapTimeOfDay.Evening] = configuration,
            [MapTimeOfDay.Night] = configuration,
        };

        return new MapGlobalLightingRecord(6, HeaderMorning, configurations, 0xFF000000u);
    }

    // Version 4 matches the field layout SerializePolygonTriggers writes; version 1 is read without the
    // layer, water and river fields that the writer always emits. Vertices are game units, written as truncated integers.
    private static MapPolygonTriggersRecord BuildWater() => new(
        4,
        [
            new MapPolygonTriggerRecord(
                "Lake",
                null,
                1,
                true,
                false,
                0,
                [
                    new Vector3(720, 180, LakeWaterHeightFeet),
                    new Vector3(1120, 180, LakeWaterHeightFeet),
                    new Vector3(1120, 500, LakeWaterHeightFeet),
                    new Vector3(720, 500, LakeWaterHeightFeet),
                ],
                false,
                Vector2.Zero,
                null,
                null,
                null,
                null,
                null,
                null,
                0,
                0,
                0,
                0,
                0f),
        ]);

    private static string WaterIni()
    {
        var lines = new List<string>();

        foreach (var time in TimesOfDay)
        {
            lines.AddRange(
            [
                $"WaterSet {time}",
                "  SkyTexture = A6Sky.tga",
                "  WaterTexture = A6Water.tga",
                "  Vertex00Color = R:38 G:92 B:156 A:255",
                "  Vertex10Color = R:38 G:92 B:156 A:255",
                "  Vertex01Color = R:38 G:92 B:156 A:255",
                "  Vertex11Color = R:38 G:92 B:156 A:255",
                "  DiffuseColor = R:255 G:255 B:255 A:255",
                "  TransparentDiffuseColor = R:255 G:255 B:255 A:176",
                "  UScrollPerMS = 0.0",
                "  VScrollPerMS = 0.0",
                "  SkyTexelsPerUnit = 1.0",
                "  WaterRepeatCount = 2",
                "End",
                string.Empty,
            ]);
        }

        lines.AddRange(
        [
            "WaterTransparency",
            "  TransparentWaterMinOpacity = 0.85",
            "  TransparentWaterDepth = 4",
            "  StandingWaterColor = R:38 G:92 B:156",
            "  StandingWaterTexture = A6Water.tga",
            "  AdditiveBlending = No",
            "  RadarWaterColor = R:24 G:56 B:96",
            "End",
        ]);

        return Ini([.. lines]);
    }

    private static string Ini(params string[] lines) => string.Join('\n', lines) + "\n";

    private static void WriteText(string root, string relativePath, string text) =>
        WriteBytes(root, relativePath, Encoding.ASCII.GetBytes(text));

    private static void WriteBytes(string root, string relativePath, byte[] bytes)
    {
        var path = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    // Uncompressed 32-bit truecolor TGA, 8 by 8, bottom-left origin, opaque. Pixels are stored B, G, R, A.
    private static byte[] Tga(byte red, byte green, byte blue)
    {
        const int size = 8;
        const int headerLength = 18;

        var bytes = new byte[headerLength + (size * size * 4)];
        bytes[2] = 2;
        bytes[12] = size;
        bytes[14] = size;
        bytes[16] = 32;
        bytes[17] = 8;

        for (var pixel = 0; pixel < size * size; pixel++)
        {
            var offset = headerLength + (pixel * 4);
            bytes[offset] = blue;
            bytes[offset + 1] = green;
            bytes[offset + 2] = red;
            bytes[offset + 3] = 255;
        }

        return bytes;
    }
}

/// <summary>Build options. Defaults produce the committed map; broken variants override single references.</summary>
internal sealed record SyntheticFlatMapOptions
{
    public string MapName { get; init; } = "PanopticonFlat";

    public AssetReference TerrainTexture { get; init; } = new(SyntheticFlatMap.MapSourceId, SyntheticFlatMap.TerrainTypeName);

    public AssetReference RoadType { get; init; } = new(SyntheticFlatMap.MapSourceId, SyntheticFlatMap.RoadTypeName);

    /// <summary>Null places no marker object.</summary>
    public AssetReference? MarkerType { get; init; } = new(SyntheticFlatMap.MapSourceId, SyntheticFlatMap.MarkerObjectName);

    public IReadOnlyList<PlacedObject> AdditionalObjects { get; init; } = [];

    public string OwnerTeam { get; init; } = SyntheticFlatMap.TeamName;

    public string PlayerFaction { get; init; } = SyntheticFlatMap.PlayerTemplateName;
}
