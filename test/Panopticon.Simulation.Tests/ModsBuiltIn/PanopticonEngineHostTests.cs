using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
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
    public void Definition_ProbeOfTempDirectory_IsFalse_AndLegendDeclaresNoInitFiles()
    {
        var root = NewSandboxRoot("engine-host-probe");
        try
        {
            var definition = PanopticonEngineDefinition.Instance;

            Assert.False(definition.Probe(root));

            var legend = definition.SubsystemLegend;
            Assert.DoesNotContain("InitFile =", legend.BuiltInText);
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

    [Fact]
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
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [Fact]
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
