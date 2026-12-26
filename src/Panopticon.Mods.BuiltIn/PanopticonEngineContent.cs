using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Panopticon.Content.Importing.Units.Packages;
using Panopticon.IO;

namespace Panopticon.Mods.BuiltIn;

/// <summary>
/// Engine-owned scene and rule defaults served from memory. Every value is an original Panopticon
/// default chosen so that a map can initialize terrain, roads, water, and a playable side without
/// any installed game content. Values are not copies of any shipped game data.
/// </summary>
public static class PanopticonEngineContent
{
    /// <summary>
    /// Declares only the INI files the engine needs. Each subsystem reads one file, so a missing entry
    /// here means that subsystem stays empty. Water.ini needs no entry: SubsystemLoader loads it from a
    /// fixed path in the Core subsystem.
    /// </summary>
    public const string SubsystemLegend =
        """
        LoadSubsystem TheWritableGlobalData
            Loader = INI
            InitFile = Data\INI\GameData.ini
        End

        LoadSubsystem TheTerrainTypes
            Loader = INI
            InitFile = Data\INI\Terrain.ini
        End

        LoadSubsystem TheTerrainRoads
            Loader = INI
            InitFile = Data\INI\Roads.ini
        End

        LoadSubsystem ThePlayerTemplateStore
            Loader = INI
            InitFile = Data\INI\PlayerTemplate.ini
        End

        LoadSubsystem TheRankInfoStore
            Loader = INI
            InitFile = Data\INI\Rank.ini
        End
        """;

    /// <summary>
    /// Map cell size for spatial partitioning. Must be positive: PartitionCellManager divides by it.
    /// The value trades lookup granularity against cell count and has no gameplay meaning.
    /// Camera values give the host a usable camera: pitch and yaw in degrees, heights in legacy distance units. Without a pitch the view offset divides by tan(0).
    /// </summary>
    private const string GameDataIni =
        """
        GameData
            PartitionCellSize = 64
            CameraPitch = 55.0
            CameraYaw = 0.0
            CameraHeight = 500
            MinCameraHeight = 80
            MaxCameraHeight = 1400
            EnforceMaxCameraHeight = Yes
            CameraAdjustSpeed = 0.1
        End
        """;

    /// <summary>
    /// One terrain class with one texture. Edge blending is on so adjacent terrain tiles join without
    /// hard seams, and construction is unrestricted so the default ground is buildable.
    /// </summary>
    private const string TerrainIni =
        """
        Terrain PanopticonGround
            Texture = PanopticonGround.tga
            BlendEdges = Yes
            Class = Plain
            RestrictConstruction = No
        End
        """;

    /// <summary>
    /// One road template. RoadWidth is in source units; RoadWidthInTexture is the fraction of the
    /// texture width covered by the road, so the texture is drawn at half its width.
    /// </summary>
    private const string RoadsIni =
        """
        Road PanopticonRoad
            Texture = PanopticonRoad.tga
            RoadWidth = 8
            RoadWidthInTexture = 0.5
        End
        """;

    /// <summary>
    /// The single playable side. The name carries the Faction prefix so a map faction "FactionPanopticon"
    /// resolves this template, and a PlayerSetting SideName "Panopticon" matches it through the same
    /// prefix rule. No StartingBuilding and no StartingUnit fields, so a map start creates an empty side.
    /// StartMoney is zero so resources come only from the map. The side is not an observer, so it can
    /// issue orders.
    /// </summary>
    private const string PlayerTemplateIni =
        """
        PlayerTemplate FactionPanopticon
            Side = Panopticon
            PlayableSide = Yes
            IsObserver = No
            StartMoney = 0
            PreferredColor = R:64 G:128 B:224
        End
        """;

    /// <summary>
    /// The single rank. Rank 1 is the rank every player starts at, so it needs no skill points and
    /// grants no sciences.
    /// </summary>
    private const string RankIni =
        """
        Rank 1
            RankName = PanopticonRank1
            SkillPointsNeeded = 0
            SciencePurchasePointsGranted = 0
        End
        """;

    /// <summary>
    /// Water appearance for each time of day. All four sets share one palette: the map time of day
    /// selects a set by name, so every name needs an entry. Vertex colours carry alpha so the surface
    /// stays translucent when the water is shallow.
    /// </summary>
    private const string WaterIni =
        """
        WaterSet Morning
            SkyTexture = PanopticonSky.tga
            WaterTexture = PanopticonWater.tga
            Vertex00Color = R:40 G:90 B:150 A:255
            Vertex10Color = R:40 G:90 B:150 A:255
            Vertex01Color = R:40 G:90 B:150 A:255
            Vertex11Color = R:40 G:90 B:150 A:255
            DiffuseColor = R:255 G:255 B:255 A:255
            TransparentDiffuseColor = R:255 G:255 B:255 A:160
            UScrollPerMS = 0.0
            VScrollPerMS = 0.0
            SkyTexelsPerUnit = 1.0
            WaterRepeatCount = 4
        End

        WaterSet Afternoon
            SkyTexture = PanopticonSky.tga
            WaterTexture = PanopticonWater.tga
            Vertex00Color = R:40 G:90 B:150 A:255
            Vertex10Color = R:40 G:90 B:150 A:255
            Vertex01Color = R:40 G:90 B:150 A:255
            Vertex11Color = R:40 G:90 B:150 A:255
            DiffuseColor = R:255 G:255 B:255 A:255
            TransparentDiffuseColor = R:255 G:255 B:255 A:160
            UScrollPerMS = 0.0
            VScrollPerMS = 0.0
            SkyTexelsPerUnit = 1.0
            WaterRepeatCount = 4
        End

        WaterSet Evening
            SkyTexture = PanopticonSky.tga
            WaterTexture = PanopticonWater.tga
            Vertex00Color = R:40 G:90 B:150 A:255
            Vertex10Color = R:40 G:90 B:150 A:255
            Vertex01Color = R:40 G:90 B:150 A:255
            Vertex11Color = R:40 G:90 B:150 A:255
            DiffuseColor = R:255 G:255 B:255 A:255
            TransparentDiffuseColor = R:255 G:255 B:255 A:160
            UScrollPerMS = 0.0
            VScrollPerMS = 0.0
            SkyTexelsPerUnit = 1.0
            WaterRepeatCount = 4
        End

        WaterSet Night
            SkyTexture = PanopticonSky.tga
            WaterTexture = PanopticonWater.tga
            Vertex00Color = R:40 G:90 B:150 A:255
            Vertex10Color = R:40 G:90 B:150 A:255
            Vertex01Color = R:40 G:90 B:150 A:255
            Vertex11Color = R:40 G:90 B:150 A:255
            DiffuseColor = R:255 G:255 B:255 A:255
            TransparentDiffuseColor = R:255 G:255 B:255 A:160
            UScrollPerMS = 0.0
            VScrollPerMS = 0.0
            SkyTexelsPerUnit = 1.0
            WaterRepeatCount = 4
        End

        WaterTransparency
            TransparentWaterMinOpacity = 0.25
            TransparentWaterDepth = 4
            StandingWaterColor = R:40 G:90 B:150
            StandingWaterTexture = PanopticonWater.tga
            AdditiveBlending = No
            RadarWaterColor = R:32 G:64 B:112
        End
        """;

    private static readonly Dictionary<string, byte[]> FileContents = CreateFiles();

    /// <summary>Paths served by CreateFileSystem, in insertion order.</summary>
    public static IReadOnlyCollection<string> FilePaths => FileContents.Keys;

    public static FileSystem CreateFileSystem()
    {
        var fileSystem = new UnitPackageMemoryFileSystem();
        foreach (var (path, content) in FileContents)
        {
            fileSystem.AddFile(path, content);
        }

        return fileSystem;
    }

    private static Dictionary<string, byte[]> CreateFiles()
    {
        // Textures are 4x4 flat colours: the engine only needs dimensions and a colour, not detail.
        return new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        {
            [@"Data\INI\GameData.ini"] = Ascii(GameDataIni),
            [@"Data\INI\Terrain.ini"] = Ascii(TerrainIni),
            [@"Data\INI\Roads.ini"] = Ascii(RoadsIni),
            [@"Data\INI\PlayerTemplate.ini"] = Ascii(PlayerTemplateIni),
            [@"Data\INI\Rank.ini"] = Ascii(RankIni),
            [@"Data\INI\Water.ini"] = Ascii(WaterIni),
            [@"Art\Terrain\PanopticonGround.tga"] = CreateFlatTga(4, 4, 110, 140, 90),
            [@"art\textures\PanopticonRoad.tga"] = CreateFlatTga(4, 4, 96, 96, 96),
            [@"art\textures\PanopticonWater.tga"] = CreateFlatTga(4, 4, 40, 90, 150),
            [@"art\textures\PanopticonSky.tga"] = CreateFlatTga(4, 4, 150, 190, 230),
        };
    }

    private static byte[] Ascii(string text)
    {
        return Encoding.ASCII.GetBytes(text);
    }

    /// <summary>
    /// Uncompressed 32-bit truecolour TGA with an opaque alpha channel and bottom-left origin.
    /// </summary>
    private static byte[] CreateFlatTga(short width, short height, byte red, byte green, byte blue)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write((byte)0); // ID length
            writer.Write((byte)0); // colour map type: none
            writer.Write((byte)2); // image type: uncompressed truecolour
            writer.Write((short)0); // colour map origin
            writer.Write((short)0); // colour map length
            writer.Write((byte)0); // colour map entry size
            writer.Write((short)0); // X origin
            writer.Write((short)0); // Y origin
            writer.Write(width);
            writer.Write(height);
            writer.Write((byte)32); // bits per pixel
            writer.Write((byte)0x08); // descriptor: 8 alpha bits, bottom-left origin

            for (var i = 0; i < width * height; i++)
            {
                writer.Write(blue);
                writer.Write(green);
                writer.Write(red);
                writer.Write((byte)255);
            }
        }

        return stream.ToArray();
    }
}
