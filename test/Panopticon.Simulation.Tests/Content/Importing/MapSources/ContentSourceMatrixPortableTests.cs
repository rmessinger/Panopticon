using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;
using Panopticon.Data.Map;
using Panopticon.Graphics;
using Panopticon.IO;
using Panopticon.Logic.Map;
using Panopticon.Logic.Object;
using Panopticon.Mods.BuiltIn;
using Panopticon.Mods.Generals;
using Panopticon.Tests.Content.Providers;
using Panopticon.Tests.Data.IndependentMaps;
using Xunit;
using static Panopticon.Tests.Content.Importing.MapSources.ContentSourceMatrixSupport;
using static Panopticon.Tests.Content.Importing.MapSources.IndependentMapSession;

namespace Panopticon.Tests.Content.Importing.MapSources;

/// <summary>
/// Portable cells of the content source matrix: sources are the committed independent fixture, synthetic EE2 units
/// and in-memory hosts, with no installed title. Map providers are chosen by the real <see cref="ContentSelectionResolver"/>.
/// Loads go through the real loader and scene initialization. Every mounted source records the paths it served,
/// so a silent fallback to another source fails the test.
/// </summary>
[Collection("GraphicsTests")]
public sealed class ContentSourceMatrixPortableTests
{
    private const int ProofTickFrames = 30;

    private const string FixtureMapSourceId = "a6flat";

    private const string DecoyName = "A6EeDecoy";

    // The close-up aim is the unit's translation moved this many metres along Y. Positive moves the unit down the frame
    // (about 42 px per metre at the close-up height); this value places the unit near frame centre.
    private const float UnitAimShiftY = 7f;

    [GraphicsTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cell_a_e_IndependentMapWithGltfUnit_ResolvesTheSameInEitherRegistrationOrder(bool reversedRegistration)
    {
        var provider = SyntheticFlatMapFixture.Provider;
        var catalog = Catalog(reversedRegistration, provider);
        AssertInstallsUnavailable(catalog);

        var resolved = ResolvePortableMap(
            catalog,
            provider.Source,
            Variables((SyntheticFlatMap.ProviderEnvironmentVariable, SyntheticFlatMapFixture.SourceDirectory)));
        Assert.True(resolved.Succeeded, string.Join("\n", resolved.Failures.Select(f => f.ToString())));
        Assert.Equal(FixtureMapSourceId, resolved.MapProvider!.Provider.Source.Id);

        var userRoot = NewScratch("content-matrix-a-e");
        try
        {
            using var session = OpenSession(userRoot, resolved);
            var game = session.Game;
            var store = game.AssetStore;

            // Model publication order follows the registration order: glTF first, or EE2 first.
            IDisposable? ee2 = null;
            try
            {
                if (reversedRegistration)
                {
                    ee2 = PublishEe2Unit(game);
                    GltfFixtureUnit.PublishAnimatedSoldier(game);
                }
                else
                {
                    GltfFixtureUnit.PublishAnimatedSoldier(game);
                    ee2 = PublishEe2Unit(game);
                }

                game.Scripting.Active = false;
                game.StartSinglePlayerGame(SyntheticFlatMapFixture.PackageGltfDirectory);

                Assert.True(game.InGame);
                Assert.Null(game.Scene2D.ControlBar);

                var content = game.MapContent!;
                Assert.Equal(FixtureMapSourceId, content.MapSource.Id);
                Assert.True(content.IsIndependent);
                Assert.Empty(content.Diagnostics);

                var scene = Assert.IsType<Scene3D>(game.Scene3D);
                Assert.Single(scene.GameObjects.Objects, o => o.Definition.Name == SyntheticFlatMap.MarkerObjectName);

                var unit = Assert.Single(
                    scene.GameObjects.Objects,
                    o => o.Definition.Name == GltfFixtureUnit.AnimatedUnitName && o.Owner == scene.LocalPlayer);

                // Unit source: the glTF definition is the one the gltfproof source holds.
                var gltfDefinition = store.GetSourceContent(GltfSource).ObjectDefinitions.GetByName(GltfFixtureUnit.AnimatedUnitName);
                Assert.Same(gltfDefinition, unit.Definition);

                // Model and clip of the unit resolve from the store under the source-qualified names.
                var draw = Assert.Single(unit.Definition.Draws.Values.Select(container => container.Data).OfType<W3dModelDrawModuleData>());
                Assert.Equal(GltfModelRuntimeName, ModelStateModelName(draw));
                Assert.NotNull(store.Models.GetByName(GltfModelRuntimeName));
                Assert.Equal(GltfClipRuntimeName, ModelIdleClipName(draw));
                Assert.NotNull(store.ModelAnimations.GetByName(GltfClipRuntimeName));
                var gltfTextures = store.Textures
                    .Where(t => t.Name.StartsWith($"{GltfSource.Id}:", StringComparison.Ordinal))
                    .Select(t => t.Name)
                    .OrderBy(n => n, StringComparer.Ordinal)
                    .ToArray();

                // The second model source is present with its own unit and model.
                var ee2Definition = store.GetSourceContent(ContentSource.Ee2).ObjectDefinitions.GetByName(Ee2UnitName);
                Assert.NotNull(ee2Definition);
                Assert.NotNull(store.Models.GetByName(Ee2ModelRuntimeName));

                // Placed position: the map's placed object, as the scene places it.
                var placed = ExpectedPlacement(SyntheticFlatMapFixture.PackageGltfDirectory, GltfFixtureUnit.AnimatedUnitName);
                var expected = ExpectedTranslation(game, placed, gltfDefinition!);
                AssertTranslation(unit.Translation, expected);

                // Map-owned art is served by the map provider and not by the engine host. A6Sky.tga is declared by the
                // water set but never read by this load, so neither source serves it.
                foreach (var art in new[] { "A6Ground.tga", "A6Road.tga", "A6Water.tga" })
                {
                    Assert.Contains(session.MapServed, p => p.EndsWith(art, StringComparison.Ordinal));
                    Assert.DoesNotContain(session.HostServed, p => p.EndsWith(art, StringComparison.Ordinal));
                }

                Assert.DoesNotContain(session.HostServed, p => p.EndsWith("A6Sky.tga", StringComparison.Ordinal));
                Assert.Contains(session.MapServed, p => p.EndsWith("Terrain.ini", StringComparison.Ordinal));

                // Terrain texture bytes come from the map source's copy.
                var terrain = Assert.Single(content.TerrainTextures);
                Assert.Equal(FixtureMapSourceId, terrain.Source.Id);
                Assert.Equal(SyntheticFlatMap.TerrainTga(), terrain.TgaBytes);

                game.EnableFixedLogicTimestep();
                foreach (var player in scene.Players)
                {
                    player.DisableAI();
                }

                Tick(game, ProofTickFrames);

                // Close-up of the unit. The file name carries the matrix version suffix.
                const string fileName = "independent-map-portable-gltf-unit-v1.png";
                var aim = unit.Translation + new Vector3(0f, UnitAimShiftY, 0f);
                var frame = CaptureFrame(game, fileName, lookAt: aim, heightAboveGround: UnitCameraHeight);
                AssertCloseUpShowsTerrainAndUnit(frame, fileName);

                var signature = new[]
                {
                    $"map={content.MapSource.Id}",
                    $"unit={GltfSource.Id}:{GltfFixtureUnit.AnimatedUnitName}",
                    $"model={GltfModelRuntimeName}",
                    $"clip={GltfClipRuntimeName}",
                    $"textures={string.Join(",", gltfTextures)}",
                    $"ee2-unit={ContentSource.Ee2.Id}:{Ee2UnitName}",
                    $"ee2-model={Ee2ModelRuntimeName}",
                    $"placed={Describe(unit.Translation)}",
                };

                Assert.Equal(ExpectedSignature(Describe(expected)), signature);
                game.EndGame();
            }
            finally
            {
                ee2?.Dispose();
            }
        }
        finally
        {
            if (Directory.Exists(userRoot))
            {
                Directory.Delete(userRoot, recursive: true);
            }
        }
    }

    [GraphicsFact]
    public void Cell_f_UnitFromUninstalledEe2Source_FailsTheLoadAndIgnoresSameNamedDecoys()
    {
        var provider = SyntheticFlatMapFixture.Provider;
        var catalog = Catalog(reversed: false, provider);
        AssertInstallsUnavailable(catalog);

        var scratch = NewScratch("content-matrix-f");
        var userRoot = NewScratch("content-matrix-f-user");
        try
        {
            var mapDirectory = Path.Combine(scratch, "ee2-map");
            WritePackage(
                SyntheticFlatMap.Build(new SyntheticFlatMapOptions
                {
                    MapName = "PanopticonFlatEe2",
                    AdditionalObjects = [ObjectAt("ee2-unit", 480, 420, new Panopticon.Content.Importing.Maps.AssetReference(ContentSource.Ee2.Id, DecoyName))],
                }),
                mapDirectory);

            var resolved = ResolvePortableMap(
                catalog,
                provider.Source,
                Variables((SyntheticFlatMap.ProviderEnvironmentVariable, SyntheticFlatMapFixture.SourceDirectory)));
            Assert.True(resolved.Succeeded, string.Join("\n", resolved.Failures.Select(f => f.ToString())));

            using var session = OpenSession(userRoot, resolved);
            var game = session.Game;

            // Same-named decoys: one in the host's own collection, one in the glTF source. A fallback would find either.
            game.AssetStore.ObjectDefinitions.Add(ParseObjectDefinition(DecoyName));
            game.AssetStore.GetSourceContent(GltfSource).ObjectDefinitions.Add(ParseObjectDefinition(DecoyName));

            game.Scripting.Active = false;
            var failure = Assert.Throws<MapImportException>(() => game.StartSinglePlayerGame(mapDirectory));

            Assert.Contains(failure.Diagnostics, d => d.Message.Contains($"'{DecoyName}'", StringComparison.Ordinal)
                && d.Message.Contains("source 'ee2'", StringComparison.Ordinal));

            // Nothing was published: the load failed before any map content or scene existed.
            Assert.Null(game.MapContent);
            Assert.Null(game.Scene3D);

            // The host never serves the map package, so a host lookup for the ee2 map cannot have taken its place.
            Assert.DoesNotContain(session.HostServed, p => p.Contains("ee2-map", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
            if (Directory.Exists(userRoot))
            {
                Directory.Delete(userRoot, recursive: true);
            }
        }
    }

    [GraphicsTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cell_g_SameMapReferenceInTwoSources_LoadsTheSelectedProviderCopy(bool reversedCatalog)
    {
        var scratch = NewScratch("content-matrix-g");
        var userRoot = NewScratch("content-matrix-g-user");
        try
        {
            var selectedProvider = SyntheticFlatMapFixture.Provider;
            var otherProvider = AltMapProvider();
            var catalog = Catalog(reversedCatalog, selectedProvider, otherProvider);
            AssertInstallsUnavailable(catalog);

            // Both map sources, plus a decoy in the host, carry the same package name with different content.
            var selectedRoot = CopySource(Path.Combine(scratch, "selected"));
            var otherRoot = CopySource(Path.Combine(scratch, "other"));
            RecolourTga(Path.Combine(otherRoot, "Art", "Terrain", "A6Ground.tga"));

            WritePackage(
                SyntheticFlatMap.Build(new SyntheticFlatMapOptions { MapName = "PanopticonFlatShared" }),
                Path.Combine(selectedRoot, SharedPackageDirectory));

            WritePackage(
                SyntheticFlatMap.Build(new SyntheticFlatMapOptions
                {
                    MapName = "PanopticonFlatShared",
                    TerrainTexture = new Panopticon.Content.Importing.Maps.AssetReference(AltSourceId, SyntheticFlatMap.TerrainTypeName),
                    RoadType = new Panopticon.Content.Importing.Maps.AssetReference(AltSourceId, SyntheticFlatMap.RoadTypeName),
                    MarkerType = new Panopticon.Content.Importing.Maps.AssetReference(AltSourceId, SyntheticFlatMap.MarkerObjectName),
                }),
                Path.Combine(otherRoot, SharedPackageDirectory));

            var overlay = Path.Combine(scratch, "host-overlay");
            WritePackage(
                SyntheticFlatMap.Build(new SyntheticFlatMapOptions
                {
                    MapName = "PanopticonFlatDecoy",
                    AdditionalObjects = [ObjectAt("decoy-marker", 100, 100, new Panopticon.Content.Importing.Maps.AssetReference(FixtureMapSourceId, SyntheticFlatMap.MarkerObjectName))],
                }),
                Path.Combine(overlay, SharedPackageDirectory));

            // Both map providers are discoverable, each at its own root. The selection names the flat source by id only.
            var resolved = ResolvePortableMap(
                catalog,
                selectedProvider.Source,
                Variables(
                    (SyntheticFlatMap.ProviderEnvironmentVariable, selectedRoot),
                    (AltEnvironmentVariable, otherRoot)));
            Assert.True(resolved.Succeeded, string.Join("\n", resolved.Failures.Select(f => f.ToString())));
            Assert.Equal(FixtureMapSourceId, resolved.MapProvider!.Provider.Source.Id);
            Assert.Equal(selectedRoot, resolved.MapProvider.Path);

            using var session = OpenSession(userRoot, resolved, overlay);
            var game = session.Game;

            game.Scripting.Active = false;
            game.StartSinglePlayerGame(SharedMapPath);

            Assert.True(game.InGame);
            var content = game.MapContent!;
            Assert.Equal(FixtureMapSourceId, content.MapSource.Id);
            Assert.Empty(content.Diagnostics);

            var terrain = Assert.Single(content.TerrainTextures);
            Assert.Equal(FixtureMapSourceId, terrain.Source.Id);
            var selectedBytes = File.ReadAllBytes(Path.Combine(selectedRoot, "Art", "Terrain", "A6Ground.tga"));
            var otherBytes = File.ReadAllBytes(Path.Combine(otherRoot, "Art", "Terrain", "A6Ground.tga"));
            Assert.NotEqual(otherBytes, selectedBytes);
            Assert.Equal(selectedBytes, terrain.TgaBytes);

            // The scene holds exactly the selected copy's marker, at its placed position. The decoy marker at (100, 100) is absent.
            var scene = Assert.IsType<Scene3D>(game.Scene3D);
            var marker = Assert.Single(scene.GameObjects.Objects, o => o.Definition.Name == SyntheticFlatMap.MarkerObjectName);
            var placed = ExpectedPlacement(Path.Combine(selectedRoot, SharedPackageDirectory), SyntheticFlatMap.MarkerObjectName);
            AssertTranslation(marker.Translation, ExpectedTranslation(game, placed, marker.Definition));

            // The selected copy's files came from the map provider. The shared name was served by neither the host nor any other mount.
            Assert.Contains(session.MapServed, p => p.EndsWith("A6Ground.tga", StringComparison.Ordinal));
            Assert.DoesNotContain(session.HostServed, p => p.Contains("Shared", StringComparison.OrdinalIgnoreCase)
                || p.Contains("Decoy", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(session.HostServed, p => p.EndsWith("A6Ground.tga", StringComparison.Ordinal));

            game.EndGame();
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
            if (Directory.Exists(userRoot))
            {
                Directory.Delete(userRoot, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("rules")]
    [InlineData("map")]
    [InlineData("model")]
    public void Cell_h_ZeroHourSelectedWithOnlyGeneralsInstalled_FailsSelectionWithInstallAction(string role)
    {
        var scratch = NewScratch("content-matrix-h");
        try
        {
            var generalsRoot = FakeGeneralsRoot(scratch);
            var catalog = Catalog(reversed: false);
            var discovery = new InstallationDiscovery(catalog, [], name => name == "CNC_GENERALS_PATH" ? generalsRoot : null);

            // Generals is found through its variable, so the failure below is about Zero Hour alone.
            var generals = catalog.Single(p => p.Source.Id == "generals");
            Assert.Equal(ContentProviderAvailability.Available, discovery.Discover(generals).Availability);

            var zeroHour = ContentProviderCatalog.GeneralsZeroHour;
            var selection = role switch
            {
                "rules" => new ContentSelection(rulesHost: zeroHour),
                "map" => new ContentSelection(mapProvider: zeroHour, rulesHost: ContentSource.Generals),
                _ => new ContentSelection(modelProviders: [zeroHour], rulesHost: ContentSource.Generals),
            };

            var result = new ContentSelectionResolver(discovery, catalog).Resolve(selection);

            Assert.False(result.Succeeded);
            var failure = Assert.Single(result.Failures, f => f.Provider?.Source.Id == "generals_zh");
            Assert.Equal(ContentResolutionFailureReason.NotConfigured, failure.Reason);
            Assert.Contains("generals_zh", failure.ToString(), StringComparison.Ordinal);
            Assert.Contains("CNC_GENERALS_ZH_PATH", failure.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    [Fact]
    public void Cell_h_ZeroHourScopedReference_DoesNotResolveFromTheGeneralsHostStore()
    {
        var hostFs = GeneralsShapedFileSystem();
        var store = GeneralsShapedStore(hostFs);
        Assert.NotNull(store.ObjectDefinitions.GetByName("HostObject"));

        var catalog = ContentProviderCatalog.All.ToArray();
        var generals = catalog.Single(p => p.Source.Id == "generals");
        var validated = ValidatedMapInterchange.Create(SyntheticFlatMap.Build(new SyntheticFlatMapOptions()));
        var mapDiscovery = new ContentProviderDiscovery(
            SyntheticFlatMapFixture.Provider,
            ContentProviderAvailability.Available,
            path: SyntheticFlatMapFixture.SourceDirectory);

        // The map is independent: it names generals_zh, which the Generals host does not hold under that scope.
        var objects = new[] { new MapObject(Vector3.Zero, 0f, RoadType.None, "HostObject") { TypeScope = "generals_zh" } };
        var content = ResolvedMapContent.Resolve(
            "maps/scoped/Scoped.map",
            validated,
            objects,
            mapFile: null,
            generals,
            catalog,
            store,
            hostFs,
            mapDiscovery,
            new DiskFileSystem(SyntheticFlatMapFixture.SourceDirectory));

        try
        {
            Assert.True(content.IsStrict);
            Assert.Null(content.ResolveObject(new Panopticon.Content.Importing.Maps.AssetReference("generals_zh", "HostObject")));

            var exception = Assert.Throws<MapImportException>(() => content.ThrowIfRequiredReferencesMissing());
            Assert.Contains(exception.Diagnostics, d => d.Message.Contains("'generals_zh'", StringComparison.Ordinal)
                && d.Message.Contains("'HostObject'", StringComparison.Ordinal));
        }
        finally
        {
            content.Dispose();
        }
    }

    private static string NewScratch(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", name, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static string FakeGeneralsRoot(string scratch)
    {
        var root = Path.Combine(scratch, "Command and Conquer Generals");
        Directory.CreateDirectory(root);
        foreach (var file in GeneralsDefinition.RequiredInstallFiles)
        {
            File.WriteAllBytes(Path.Combine(root, file), []);
        }

        return root;
    }

    // Expected resolved signature of cells a and e. Names are source-qualified runtime names. The animated-skin
    // unit publishes no texture, so the texture entry is empty. The placement comes from the package.
    private static string[] ExpectedSignature(string placed) =>
    [
        "map=a6flat",
        "unit=gltfproof:AnimatedSoldier",
        "model=gltfproof:animated-skin.glb",
        "clip=gltfproof:animated-skin.glb#animation=0",
        "textures=",
        "ee2-unit=ee2:HeavyInfantry1UpgradeEpoch1",
        "ee2-model=ee2:lhi1_maceman_we",
        $"placed={placed}",
    ];
}
