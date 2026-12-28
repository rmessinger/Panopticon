using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Providers;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Panopticon.Mods.Generals;
using Xunit;

namespace Panopticon.Tests.Content.Providers;

// Game boots run serially with all other game-booting classes (headless device and content parsing are process-wide state).
[Collection("SerialGameTests")]
public class ModelProviderLoaderTests
{
    private static string NewSandboxRoot(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", name, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static Game CreateEngineGame(string userRoot)
    {
        var installation = new GameInstallation(
            PanopticonEngineDefinition.Instance,
            () => PanopticonEngineContent.CreateFileSystem());

        return new Game(
            installation,
            null,
            new Configuration { NoAudio = true, UserDataRootPath = userRoot },
            null);
    }

    private static ContentProviderDiscovery Discovery(ContentProviderDescriptor descriptor, string? path = null)
    {
        return new ContentProviderDiscovery(
            descriptor,
            ContentProviderAvailability.Available,
            path: path);
    }

    private static ContentProviderDescriptor Ee2Descriptor => ContentProviderCatalog.Find("ee2")!;

    /// <summary>Loader that records its providers, so a test can observe whether they were disposed.</summary>
    private sealed class RecordingLoader(string sourceId, bool fails) : IModelProviderLoader
    {
        public string SourceId { get; } = sourceId;

        public List<RecordingProvider> Opened { get; } = [];

        public int LoadCalls { get; private set; }

        public LoadedModelProvider Load(ContentProviderDiscovery discovery, Game game)
        {
            LoadCalls++;
            if (fails)
            {
                throw new InvalidOperationException($"Recording loader '{SourceId}' refuses to load.");
            }

            var provider = new RecordingProvider(new ContentSource(SourceId, caseSensitiveNames: false));
            Opened.Add(provider);
            return provider;
        }
    }

    private sealed class RecordingProvider(ContentSource source) : LoadedModelProvider(source)
    {
        protected override void ReleaseResources()
        {
        }
    }

    [GraphicsFact]
    public void Unsupported_provider_fails_naming_provider_and_supported_loaders()
    {
        var userRoot = NewSandboxRoot("model-provider-unsupported");
        try
        {
            using var game = CreateEngineGame(userRoot);
            var bfme = ContentProviderCatalog.Find("bfme")!;

            var error = Assert.Throws<InvalidOperationException>(() =>
                game.LoadModelProviders([Discovery(bfme, path: "/nonexistent/bfme")]));

            Assert.Contains(bfme.DisplayName, error.Message);
            Assert.Contains("(bfme)", error.Message);
            Assert.Contains("Supported loader ids: ee2", error.Message);
            Assert.Contains("the rules host's own content", error.Message);
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void Unsupported_provider_beside_a_loadable_one_opens_nothing()
    {
        var userRoot = NewSandboxRoot("model-provider-all-or-nothing");
        try
        {
            using var game = CreateEngineGame(userRoot);
            var loader = new RecordingLoader("ee2", fails: false);
            var registry = new ModelProviderLoaderRegistry([loader]);
            using var set = new LoadedModelProviderSet();
            var bfme = ContentProviderCatalog.Find("bfme")!;

            Assert.Throws<InvalidOperationException>(() => set.Load(
                game,
                [Discovery(Ee2Descriptor, path: "/nonexistent/ee2"), Discovery(bfme, path: "/nonexistent/bfme")],
                registry));

            Assert.Equal(0, loader.LoadCalls);
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void Failing_load_disposes_providers_opened_earlier_in_the_same_call()
    {
        var userRoot = NewSandboxRoot("model-provider-rollback");
        try
        {
            using var game = CreateEngineGame(userRoot);
            var ee2Loader = new RecordingLoader("ee2", fails: false);
            var failingLoader = new RecordingLoader("fake", fails: true);
            var registry = new ModelProviderLoaderRegistry([ee2Loader, failingLoader]);
            using var set = new LoadedModelProviderSet();
            var fake = ContentProviderDescriptor.ForPathSource(
                new ContentSource("fake", caseSensitiveNames: false),
                "Fake provider",
                ContentProviderCapabilities.Models,
                "FAKE_PATH",
                []);

            Assert.Throws<InvalidOperationException>(() => set.Load(
                game,
                [Discovery(Ee2Descriptor, path: "/x"), Discovery(fake, path: "/y")],
                registry));

            Assert.Equal(1, ee2Loader.LoadCalls);
            Assert.Single(ee2Loader.Opened);
            Assert.True(ee2Loader.Opened[0].IsDisposed);
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void Rules_host_definition_and_its_base_chain_are_skipped()
    {
        var userRoot = NewSandboxRoot("model-provider-rules-host");
        try
        {
            using var game = CreateEngineGame(userRoot);

            var loaded = game.LoadModelProviders([Discovery(ContentProviderCatalog.PanopticonEngine)]);

            Assert.Empty(loaded);

            // Generals is the base of Zero Hour: a Zero Hour host already holds Generals content.
            Assert.True(LoadedModelProviderSet.IsRulesHostContent(GeneralsZeroHourDefinition.Instance, GeneralsDefinition.Instance));
            Assert.True(LoadedModelProviderSet.IsRulesHostContent(GeneralsZeroHourDefinition.Instance, GeneralsZeroHourDefinition.Instance));
            Assert.False(LoadedModelProviderSet.IsRulesHostContent(GeneralsDefinition.Instance, GeneralsZeroHourDefinition.Instance));
            Assert.False(LoadedModelProviderSet.IsRulesHostContent(GeneralsDefinition.Instance, null));
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void Loading_an_already_loaded_source_returns_the_open_instance()
    {
        var userRoot = NewSandboxRoot("model-provider-reuse");
        try
        {
            using var game = CreateEngineGame(userRoot);
            var loader = new RecordingLoader("ee2", fails: false);
            var registry = new ModelProviderLoaderRegistry([loader]);
            using var set = new LoadedModelProviderSet();

            var first = set.Load(game, [Discovery(Ee2Descriptor, path: "/x")], registry);
            var second = set.Load(game, [Discovery(Ee2Descriptor, path: "/x")], registry);

            Assert.Equal(1, loader.LoadCalls);
            Assert.Same(first[0], second[0]);
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void Disposing_the_set_disposes_every_opened_provider()
    {
        var userRoot = NewSandboxRoot("model-provider-dispose");
        try
        {
            using var game = CreateEngineGame(userRoot);
            var loader = new RecordingLoader("ee2", fails: false);
            var registry = new ModelProviderLoaderRegistry([loader]);
            var set = new LoadedModelProviderSet();
            set.Load(game, [Discovery(Ee2Descriptor, path: "/x")], registry);

            set.Dispose();

            Assert.True(loader.Opened.Single().IsDisposed);
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GraphicsFact]
    public void Missing_ee2_archive_fails_naming_provider_and_file()
    {
        var userRoot = NewSandboxRoot("model-provider-missing-archive");
        var install = NewSandboxRoot("model-provider-ee2-empty-install");
        try
        {
            using var game = CreateEngineGame(userRoot);

            var error = Assert.Throws<InvalidOperationException>(() =>
                game.LoadModelProviders([Discovery(Ee2Descriptor, path: install)]));

            Assert.Contains("Empire Earth II", error.Message);
            Assert.Contains("(ee2)", error.Message);
            Assert.Contains("zips/db.zip", error.Message);
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
            Directory.Delete(install, recursive: true);
        }
    }
}
