using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Gltf;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Loaders;
using Panopticon.Data;
using Panopticon.Gui;
using Panopticon.IO;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tools.TestHarness;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;
using Size = Panopticon.Mathematics.Size;

namespace Panopticon.Tests.ModsBuiltIn;

// Game boots run serially with all other game-booting classes (headless device and content parsing are process-wide state).
[Collection("SerialGameTests")]
public class PanopticonEngineHostTests
{
    private const int CaptureSize = 256;

    private static readonly string[] ExpectedLegendLines =
    [
        "LoadSubsystem TheWritableGlobalData",
        @"InitFile = Data\INI\GameData.ini",
        "LoadSubsystem TheTerrainTypes",
        @"InitFile = Data\INI\Terrain.ini",
        "LoadSubsystem TheTerrainRoads",
        @"InitFile = Data\INI\Roads.ini",
        "LoadSubsystem ThePlayerTemplateStore",
        @"InitFile = Data\INI\PlayerTemplate.ini",
        "LoadSubsystem TheRankInfoStore",
        @"InitFile = Data\INI\Rank.ini",
    ];

    // Names of shipped Generals assets, install locations and factions that engine content must never use.
    private static readonly string[] ForbiddenGeneralsTokens =
    [
        "Command and Conquer",
        "Generals",
        "Zero Hour",
        "GrassType1",
        "DirtType1",
        "causts",
        "tsnoiseurb",
        "FactionAmerica",
        "FactionGLA",
    ];

    private static string GltfFixtureRoot
    {
        get
        {
            var current = new DirectoryInfo(AppContext.BaseDirectory);
            while (current != null && current.Name != "bin")
            {
                current = current.Parent;
            }

            current = current?.Parent ?? throw new InvalidOperationException("Could not locate test output root.");

            return Path.Combine(current.FullName, "Content", "Importing", "Gltf", "Fixtures");
        }
    }

    private static string NewSandboxRoot(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", name, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static Game CreateEngineGame(string userRoot, List<string> requested)
    {
        var installation = new GameInstallation(
            PanopticonEngineDefinition.Instance,
            () => new RecordingFileSystem(PanopticonEngineContent.CreateFileSystem(), requested));

        return new Game(
            installation,
            null,
            new Configuration { NoAudio = true, UserDataRootPath = userRoot },
            null);
    }

    [Fact]
    public void Definition_HasEngineFacts()
    {
        var definition = PanopticonEngineDefinition.Instance;

        Assert.Equal("panopticon", definition.Identifier);
        Assert.Equal(SageGame.CncGenerals, definition.Game);
        Assert.Null(definition.BaseGame);
        Assert.Empty(definition.RegistryKeys);
        Assert.Empty(definition.LanguageRegistryKeys);
        Assert.Null(definition.Steam);
        Assert.Null(definition.ControlBar);
        Assert.Null(definition.CommandListOverlay);
        Assert.Same(NoOpMainMenuSource.Instance, definition.MainMenu);
        Assert.Null(definition.LauncherImagePath);
        Assert.Throws<NotSupportedException>(() => definition.LauncherExecutable);
    }

    [Fact]
    public void Definition_ProbeOfTempDirectory_IsFalse_AndLegendDeclaresEngineDefaults()
    {
        var root = NewSandboxRoot("engine-host-probe");
        try
        {
            var definition = PanopticonEngineDefinition.Instance;

            Assert.False(definition.Probe(root));

            var legend = definition.SubsystemLegend;
            var declared = legend.BuiltInText!
                .Split('\n')
                .Select(line => line.Trim())
                .Where(line => line.StartsWith("LoadSubsystem", StringComparison.Ordinal) || line.StartsWith("InitFile", StringComparison.Ordinal))
                .ToArray();
            Assert.Equal(ExpectedLegendLines, declared);
            Assert.Null(legend.InstallFilePath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Definition_CreateScene25D_WithNullArguments_DoesNotThrow()
    {
        var scene = PanopticonEngineDefinition.Instance.CreateScene25D(null!, null!);

        Assert.NotNull(scene);
    }

    [Fact]
    public void Resolution_NeverProbes_AndResolvesEngineHost()
    {
        var discovery = new InstallationDiscovery(
            ContentProviderCatalog.All,
            [new ThrowingLocator()],
            name => throw new InvalidOperationException($"Environment variable '{name}' must not be read."));

        var result = new ContentSelectionResolver(discovery, ContentProviderCatalog.All).Resolve(ContentSelection.Empty);

        Assert.True(result.Succeeded);
        Assert.Same(ContentProviderCatalog.PanopticonEngine, result.RulesHostProvider);
        Assert.Null(result.RulesHostInstallation!.Path);
        Assert.NotNull(result.RulesHostInstallation!.CreateFileSystem());
    }

    [GraphicsFact]
    public void Game_ConstructsWithNoInstallation_AndReadsOnlyEngineContent()
    {
        var userRoot = NewSandboxRoot("engine-host-user-data");
        var requested = new List<string>();
        try
        {
            using var game = CreateEngineGame(userRoot, requested);

            Assert.Same(PanopticonEngineDefinition.Instance, game.Definition);
            Assert.Equal(SageGame.CncGenerals, game.SageGame);
            Assert.Equal(ContentSource.Panopticon, game.AssetStore.RootUnitSource);
            Assert.Null(game.ContentManager.UnitImport);
            Assert.Null(game.LauncherImage);
            Assert.Null(game.ContentManager.InstallationPath);

            // The engine asks its own file system for the hard-coded optional INI files, so an empty record would make the check below vacuous.
            Assert.NotEmpty(requested);
            Assert.All(requested, path =>
            {
                var normalized = FileSystem.NormalizeFilePath(path);
                Assert.False(Path.IsPathRooted(normalized), $"Rooted path requested: {path}");
                Assert.DoesNotContain("Command and Conquer Generals", normalized.Split(Path.DirectorySeparatorChar));
            });

            // The engine's own declared INI files are requested through the same recording file system.
            var gameDataPath = FileSystem.NormalizeFilePath(@"Data\INI\GameData.ini");
            Assert.Contains(requested, path => string.Equals(FileSystem.NormalizeFilePath(path), gameDataPath, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void Game_ExposesEngineDeclaredDefinitions()
    {
        var userRoot = NewSandboxRoot("engine-host-definitions");
        try
        {
            using var game = CreateEngineGame(userRoot, new List<string>());
            var assets = game.AssetStore;

            var gameData = assets.GameData.Current;
            Assert.True(gameData.PartitionCellSize > 0, $"PartitionCellSize was {gameData.PartitionCellSize}.");

            // The camera values the tactical view needs: a non-zero pitch keeps the view offset finite.
            Assert.Equal(55.0f, gameData.CameraPitch);
            Assert.Equal(0.0f, gameData.CameraYaw);
            Assert.True(gameData.CameraHeight > 0, $"CameraHeight was {gameData.CameraHeight}.");
            Assert.True(gameData.MinCameraHeight > 0, $"MinCameraHeight was {gameData.MinCameraHeight}.");
            Assert.True(gameData.MaxCameraHeight > gameData.MinCameraHeight, $"MaxCameraHeight was {gameData.MaxCameraHeight}.");
            Assert.True(gameData.EnforceMaxCameraHeight);
            Assert.True(gameData.CameraAdjustSpeed > 0, $"CameraAdjustSpeed was {gameData.CameraAdjustSpeed}.");
            Assert.Equal("Panopticon Data", game.UserDataLeafName);
            Assert.Equal("Panopticon Data", PanopticonEngineDefinition.Instance.UserDataLeafName);

            Assert.Equal(1, assets.Ranks.Count);
            Assert.Equal(1, assets.Ranks.GetByName("1").InternalId);

            Assert.Equal(1, assets.TerrainTextures.Count);
            Assert.NotNull(assets.TerrainTextures.GetByName("PanopticonGround"));

            Assert.Equal(1, assets.RoadTemplates.Count);
            Assert.NotNull(assets.RoadTemplates.GetByName("PanopticonRoad"));

            Assert.Equal(4, assets.WaterSets.Count);
            foreach (var timeOfDay in new[] { "Morning", "Afternoon", "Evening", "Night" })
            {
                Assert.NotNull(assets.WaterSets.GetByName(timeOfDay));
            }

            Assert.NotNull(assets.WaterTransparency.Current);

            Assert.Equal(1, assets.PlayerTemplates.Count);
            Assert.NotNull(assets.PlayerTemplates.GetByName("FactionPanopticon"));
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void EngineHost_UserDataFolder_IsTheEnginesOwn()
    {
        var installation = new GameInstallation(
            PanopticonEngineDefinition.Instance,
            () => PanopticonEngineContent.CreateFileSystem());
        using var game = new Game(installation, null, new Configuration { NoAudio = true }, null);

        Assert.Equal("Panopticon Data", game.UserDataLeafName);
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Panopticon Data"),
            game.UserDataFolder);
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Panopticon Data"),
            game.UserAppDataFolder);
    }

    [GraphicsFact]
    public void PlayableTemplate_IsNonObserver_WithNoStartingBuildingOrUnits()
    {
        var userRoot = NewSandboxRoot("engine-host-player");
        try
        {
            using var game = CreateEngineGame(userRoot, new List<string>());

            var template = game.AssetStore.PlayerTemplates.GetByName("FactionPanopticon");

            Assert.True(template.PlayableSide);
            Assert.False(template.IsObserver);
            Assert.Null(template.StartingBuilding);
            Assert.Empty(template.StartingUnits);
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void TerrainTemplate_TextureOpensAtArtTerrainPath_AsNonEmptyTga()
    {
        var userRoot = NewSandboxRoot("engine-host-terrain");
        try
        {
            using var game = CreateEngineGame(userRoot, new List<string>());

            var terrain = game.AssetStore.TerrainTextures.GetByName("PanopticonGround");
            Assert.NotNull(terrain);
            Assert.Equal("PanopticonGround.tga", terrain.Texture);

            // Terrain.CreateTextures opens Art/Terrain/<Texture> through the game file system.
            var entry = game.ContentManager.FileSystem.GetFile(Path.Combine("Art", "Terrain", terrain.Texture));
            Assert.NotNull(entry);

            byte[] bytes;
            using (var stream = entry.Open())
            using (var buffer = new MemoryStream())
            {
                stream.CopyTo(buffer);
                bytes = buffer.ToArray();
            }

            // TGA header: byte 2 is the image type (2 = uncompressed truecolour); bytes 12-15 hold width and height.
            Assert.Equal(2, bytes[2]);
            var headerWidth = BitConverter.ToUInt16(bytes, 12);
            var headerHeight = BitConverter.ToUInt16(bytes, 14);
            Assert.True(headerWidth > 0 && headerWidth == headerHeight, $"Terrain TGA is {headerWidth}x{headerHeight}.");

            using var image = Image.Load<Rgba32>(bytes);
            Assert.Equal(headerWidth, image.Width);
            Assert.Equal(headerHeight, image.Height);

            var hasColour = false;
            for (var y = 0; y < image.Height && !hasColour; y++)
            {
                for (var x = 0; x < image.Width && !hasColour; x++)
                {
                    var pixel = image[x, y];
                    hasColour = pixel.R != 0 || pixel.G != 0 || pixel.B != 0;
                }
            }

            Assert.True(hasColour, "Terrain TGA has no non-black pixel.");
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void PlayableSide_FactionNameAndSideName_ResolveToSameTemplate()
    {
        var userRoot = NewSandboxRoot("engine-host-side-match");
        try
        {
            using var game = CreateEngineGame(userRoot, new List<string>());

            var template = game.AssetStore.PlayerTemplates.GetByName("FactionPanopticon");
            Assert.NotNull(template);
            Assert.Equal("Panopticon", template.Side);

            // Map players carry "Faction" + Side (SidesListUtility matches a map faction and a bare SideName this way).
            var mapFaction = "Faction" + template.Side;
            Assert.Equal("FactionPanopticon", mapFaction);

            // Player.FromMapData resolves the map faction as the template name.
            Assert.Same(template, game.AssetStore.PlayerTemplates.GetByName(mapFaction));

            // PlayerSetting.SideName is the bare Side; the prefix rule maps it to the same template name.
            Assert.Same(template, game.AssetStore.PlayerTemplates.GetByName("Faction" + template.Side));
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void TextureOnlyStrategy_ResolvesRoadAndWaterTextures_AndLoadsNoModels()
    {
        var userRoot = NewSandboxRoot("engine-host-textures");
        try
        {
            using var game = CreateEngineGame(userRoot, new List<string>());
            var assets = game.AssetStore;

            var roadTexture = assets.Textures.GetByName("PanopticonRoad.tga");
            Assert.NotNull(roadTexture);
            Assert.True(roadTexture.Texture.Width > 0 && roadTexture.Texture.Height > 0);
            Assert.Same(roadTexture, assets.RoadTemplates.GetByName("PanopticonRoad").Texture.Value);

            var waterTexture = assets.Textures.GetByName("PanopticonWater.tga");
            Assert.NotNull(waterTexture);
            Assert.True(waterTexture.Texture.Width > 0 && waterTexture.Texture.Height > 0);
            Assert.Same(waterTexture, assets.WaterSets.GetByName("Morning").WaterTexture.Value);

            // The texture-only strategy has no model or audio loader, so those collections resolve nothing.
            Assert.Null(assets.Models.GetByName("PanopticonRoad"));
            Assert.Null(assets.AudioFiles.GetByName("PanopticonRoad"));
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [Fact]
    public void EngineContent_NamesNoGeneralsInstallOrAssets()
    {
        var fileSystem = PanopticonEngineContent.CreateFileSystem();
        var texts = new List<string> { PanopticonEngineContent.SubsystemLegend };

        Assert.NotEmpty(PanopticonEngineContent.FilePaths);
        foreach (var path in PanopticonEngineContent.FilePaths)
        {
            texts.Add(path);
            var entry = fileSystem.GetFile(path) ?? throw new InvalidOperationException($"Engine file missing: {path}");
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            texts.Add(Encoding.ASCII.GetString(buffer.ToArray()));
        }

        foreach (var text in texts)
        {
            foreach (var token in ForbiddenGeneralsTokens)
            {
                Assert.False(text.Contains(token, StringComparison.OrdinalIgnoreCase), $"Engine content names '{token}'.");
            }
        }
    }

    [GraphicsFact]
    public void Gltf_StaticTriangle_ImportsMaterializesAndRendersOnEngineHost()
    {
        var userRoot = NewSandboxRoot("engine-host-user-data");
        var proofRoot = NewSandboxRoot("engine-host-gltf-proof");
        var requested = new List<string>();
        try
        {
            using var game = CreateEngineGame(userRoot, requested);

            var fixtureFileSystem = new DiskFileSystem(GltfFixtureRoot);
            var importContext = new AssetImportContext(fixtureFileSystem, language: null);
            var importer = new GltfModelImporter(GltfImportOptions.Default);

            var gameLoadContext = game.AssetStore.LoadContext;
            var loadContext = new AssetLoadContext(
                new CompositeFileSystem(fixtureFileSystem, gameLoadContext.FileSystem),
                gameLoadContext.Language,
                gameLoadContext.GraphicsDevice,
                gameLoadContext.StandardGraphicsResources,
                gameLoadContext.ShaderResources,
                gameLoadContext.ShaderSetStore,
                gameLoadContext.AssetStore);

            var importedModel = importer.ImportModel("static-triangle.glb", importContext)
                ?? throw new InvalidOperationException("Fixture import returned null: static-triangle.glb");
            var model = ImportedModelMaterializer.MaterializeModel(importedModel, loadContext);

            Assert.NotEmpty(model.SubObjects);

            var warmUpPath = Path.Combine(proofRoot, "warmup.png");
            StandaloneModelCapture.Capture(game, model, loadContext, warmUpPath, new Size(CaptureSize, CaptureSize), null, CaptureTransform());

            var outputPath = Path.Combine(proofRoot, "static-triangle.png");
            StandaloneModelCapture.Capture(game, model, loadContext, outputPath, new Size(CaptureSize, CaptureSize), null, CaptureTransform());

            Assert.True(File.Exists(outputPath));
            using var image = Image.Load<Rgba32>(outputPath);
            var distinctColors = new HashSet<Rgba32>();
            for (var y = 0; y < image.Height; y++)
            {
                for (var x = 0; x < image.Width; x++)
                {
                    distinctColors.Add(image[x, y]);
                }
            }

            Assert.True(distinctColors.Count > 1, $"Capture '{outputPath}' has one color.");
        }
        finally
        {
            // The proof directory is kept: the asserted PNG is evidence for the report.
            Directory.Delete(userRoot, recursive: true);
        }
    }

    private static Matrix4x4 CaptureTransform()
    {
        return Matrix4x4.CreateRotationZ(GltfRuntimeProofScenario.CaptureYawRadians) * Matrix4x4.CreateScale(GltfRuntimeProofScenario.CaptureMagnification);
    }

    private sealed class ThrowingLocator : IInstallationLocator
    {
        public IEnumerable<GameInstallation> FindInstallations(IGameDefinition game)
        {
            throw new InvalidOperationException("No installation locator may be called for the engine host.");
        }

        public IEnumerable<string> FindInstallationPaths(IGameDefinition game)
        {
            throw new InvalidOperationException("No installation locator may be called for the engine host.");
        }
    }

    private sealed class RecordingFileSystem : FileSystem
    {
        private readonly FileSystem _inner;
        private readonly List<string> _requested;

        public RecordingFileSystem(FileSystem inner, List<string> requested)
        {
            _inner = inner;
            _requested = requested;
            AddDisposable(inner);
        }

        public override FileSystemEntry? GetFile(string filePath)
        {
            _requested.Add(filePath);
            return _inner.GetFile(filePath);
        }

        public override IEnumerable<FileSystemEntry> GetFilesInDirectory(
            string directoryPath,
            string searchPattern = "*",
            SearchOption searchOption = SearchOption.TopDirectoryOnly)
        {
            _requested.Add(directoryPath);
            return _inner.GetFilesInDirectory(directoryPath, searchPattern, searchOption);
        }
    }
}
