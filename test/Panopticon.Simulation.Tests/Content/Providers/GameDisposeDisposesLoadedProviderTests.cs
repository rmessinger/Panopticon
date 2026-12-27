using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using Panopticon.Content.Providers;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Xunit;

namespace Panopticon.Tests.Content.Providers;

/// <summary>
/// A6 group 3 proof (OP #1297): a model provider opened through <see cref="Game.LoadModelProviders"/>
/// is owned by the game. Disposing the game disposes the provider: its
/// <see cref="LoadedModelProvider.IsDisposed"/> flag flips and its mounted archives close. The
/// discovery is a real ee2-shaped install (three archive files over temporary zips) on the
/// engine-only panopticon host, with no installation at all.
/// </summary>
[Collection("SerialGameTests")]
public sealed class GameDisposeDisposesLoadedProviderTests
{
    private static string NewSandboxRoot(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", name, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void ZipWithOneEntry(string path, string entryName)
    {
        using var stream = new FileStream(path, FileMode.CreateNew);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        using (archive.CreateEntry(entryName).Open())
        {
        }
    }

    /// <summary>An ee2-shaped install root: zips/db.zip, zips/graphics.zip, zips/textures.zip.</summary>
    private static string NewEe2ShapedInstall()
    {
        var root = NewSandboxRoot("game-dispose-ee2-install");
        var zips = Directory.CreateDirectory(Path.Combine(root, "zips"));
        ZipWithOneEntry(Path.Combine(zips.FullName, "db.zip"), "db/Units/human.ddf");
        ZipWithOneEntry(Path.Combine(zips.FullName, "graphics.zip"), "cache/nifcache/lhi1_maceman_we.nifcache");
        ZipWithOneEntry(Path.Combine(zips.FullName, "textures.zip"), "cache/texcache/lhi1_maceman.texcache");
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

    private static ContentProviderDiscovery Ee2Discovery(string path)
    {
        return new ContentProviderDiscovery(
            ContentProviderCatalog.Find("ee2")!,
            ContentProviderAvailability.Available,
            path: path);
    }

    [GraphicsFact]
    public void DisposingTheGame_DisposesTheProviderItLoaded()
    {
        var userRoot = NewSandboxRoot("game-dispose-user");
        var install = NewEe2ShapedInstall();
        try
        {
            var game = CreateEngineGame(userRoot);
            var provider = Assert.IsAssignableFrom<Ee2ModelProvider>(
                Assert.Single(game.LoadModelProviders([Ee2Discovery(install)])));

            Assert.Equal("ee2", provider.Source.Id);
            Assert.False(provider.IsDisposed);

            game.Dispose();

            Assert.True(provider.IsDisposed);
            Assert.Throws<ObjectDisposedException>(() => provider.Publish(Ee2PublishRequest()));
        }
        finally
        {
            Directory.Delete(userRoot, recursive: true);
            Directory.Delete(install, recursive: true);
        }
    }

    private static Ee2PublishRequest Ee2PublishRequest() => new(
        UnitTypes: ["HeavyInfantry1"],
        RowKeys: [],
        DdfPaths: ["db/Units/human.ddf"],
        Epoch: 1,
        Region: "we",
        ExcludedMechanics: [],
        RpsDamageTypes: new Dictionary<string, string>(),
        DamageEffects: new Dictionary<string, string>(),
        ImpactEffectDamageTypes: new Dictionary<string, string>(),
        GameUnitsPerSourceDistance: 12,
        GameUnitsPerSourceModelUnit: null);
}
