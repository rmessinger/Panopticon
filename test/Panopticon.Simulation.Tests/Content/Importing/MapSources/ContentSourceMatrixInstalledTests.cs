using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Providers;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.Logic.Object;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tests.Content.Providers;
using Panopticon.Tests.Data.IndependentMaps;
using Xunit;
using static Panopticon.Tests.Content.Importing.MapSources.ContentSourceMatrixSupport;
using static Panopticon.Tests.Content.Importing.MapSources.IndependentMapSession;

namespace Panopticon.Tests.Content.Importing.MapSources;

/// <summary>
/// Operator cells of the content source matrix: installed titles, resolved through the real <see cref="ContentSelectionResolver"/>
/// with no locators and an environment that holds only the variables each cell declares. A missing install skips with its
/// variable and probe inputs. Every loading cell asserts the sources, resources, placed position and one simulation tick,
/// that each unit is visible in its close-up, then writes the capture. The portable cells live in
/// <see cref="ContentSourceMatrixPortableTests"/>.
/// </summary>
[Collection("GraphicsTests")]
public sealed class ContentSourceMatrixInstalledTests
{
    private const int ProofTickFrames = 30;

    private const string GeneralsVariable = "CNC_GENERALS_PATH";
    private const string ZeroHourVariable = "CNC_GENERALS_ZH_PATH";
    private const string Ee2Variable = "EMPIRE_EARTH_II_PATH";

    private const string AlpineMapPath = "maps/alpine assault/alpine assault.map";
    private const string RangerName = "AmericaInfantryRanger";
    private const string GrassTypeName = "GrassType1";
    private const string ZeroHourScope = "generals_zh";

    // Runtime names of the Generals Ranger and the EE2 idle clip, and the EE2 textures, as measured on the install (see
    // the *-measured-v2.txt files of the evidence run).
    private const string RangerModelRuntimeName = "AIRngr_SKN";
    private const string RangerClipRuntimeName = "AIRngr_SKL.AIRngr_STA";
    private const string Ee2ClipRuntimeName = "ee2:lhi1_maceman_we#kf=Graphics/Humans/sh_maceman_idle01.kf";
    private static readonly string[] Ee2TextureNames = ["ee2:lhi1_maceman_we.tga"];

    // The glTF fixture is a flat mesh facing +X, and the default camera looks along +Y: it is turned to face the camera.
    // This matches the placed yaw in SyntheticFlatMap.GltfUnit.
    private const float UnitYaw = -MathF.PI / 2f;
    private const string GltfFacingText = "yaw=-pi/2";

    // Channel difference (0-255) that counts as a change of a pixel, so small shifts of the environment do not count.
    private const int ChangeLevel = 32;

    // A unit's signal must be at least this multiple of its own isolated noise (identical captures with only it present).
    private const int NoiseMultiple = 3;

    // A unit must change at least this many pixels of the 1280x800 close-up when it is moved away (see ChangedPixels).
    private const int MinimumVisiblePixels = 500;



    // Distance a unit is moved to take it out of the close-up.
    private const float AwayMetres = 150f;

    // Close-up aim shift in metres along +Y. The glTF fixture and the Ranger on the independent map draw below their
    // origin in frame, so the aim moves the unit toward frame centre.
    private const float CloseUpAimShiftY = 7f;
    private static readonly Vector3 AimShift = new(0f, CloseUpAimShiftY, 0f);

    // Two units 14 m apart, aimed at their midpoint, fit clear of the HUD minimap and the frame edges at this height.
    // At 40 m the glTF triangle covered about 200 px; at 22 m with a +7 m aim it sat under the minimap.
    private const float TwoUnitCameraHeight = 16f;

    // Spawn spots in game units on Alpine Assault. The Ranger spot matches the spawn in ImportedUnitSpawnScaleTests.
    private static readonly Vector2 RangerSpot = new(470f, 700f);
    private static readonly Vector2 GltfSpot = new(470f, 700f);
    private static readonly Vector2 Ee2Spot = new(484f, 700f);

    // The map's own terrain type, sharing its name with Generals' GrassType1 (as IndependentMapGeneralsHostTests uses it).
    private const string GrassTerrainBlock =
        "Terrain GrassType1\n" +
        "  Texture = A6Ground.tga\n" +
        "  BlendEdges = Yes\n" +
        "  Class = Plain\n" +
        "  RestrictConstruction = No\n" +
        "End\n";

    [GameFact(SageGame.CncGenerals)]
    public void Cell_b_GeneralsUnitOnGeneralsMap_PlacesTheRangerOnAlpineAssault()
    {
        var resolution = ResolveInstalled(
            Catalog(reversed: false),
            new ContentSelection(mapProvider: ContentSource.Generals, rulesHost: ContentSource.Generals),
            Variables((GeneralsVariable, Env(GeneralsVariable))));
        AssertRulesHostPath(resolution, GeneralsVariable);

        using var session = new InstalledSession(resolution, "a6g6-b");
        var game = session.Game;
        game.StartSinglePlayerGame(AlpineMapPath, 1);

        Assert.True(game.InGame);
        var content = game.MapContent!;
        Assert.Equal(ContentSource.Generals.Id, content.MapSource.Id);
        Assert.False(content.IsIndependent);

        var definition = game.AssetStore.ObjectDefinitions.GetByName(RangerName);
        Assert.NotNull(definition);
        Assert.Equal(ContentSource.Generals.Id, BootUnitSourceId(game, RangerName));

        var unit = SpawnAt(game, definition!, RangerSpot);
        Assert.Same(definition, unit.Definition);
        var binding = AssertBound(game, definition!);
        Measure("b", $"model={binding.Model}", $"clip={binding.Clip}");
        Assert.Equal(RangerModelRuntimeName, binding.Model);
        Assert.Equal(RangerClipRuntimeName, binding.Clip);

        var expected = GroundedAt(game, RangerSpot);
        AssertTranslation(unit.Translation, expected);
        Tick(game);
        AssertTranslation(unit.Translation, expected);

        const string fileName = "a6g6-b-generals-unit-generals-map-v2.png";
        var frame = AssertVisibleUnits(game, "b", expected, UnitCameraHeight, fileName, unit);
        AssertCloseUpShowsTerrainAndUnit(frame, fileName);
    }

    [GameFact(SageGame.CncGenerals)]
    public void Cell_c_GltfUnitOnGeneralsMap_PlacesTheAnimatedSoldierOnAlpineAssault()
    {
        var resolution = ResolveInstalled(
            Catalog(reversed: false),
            new ContentSelection(mapProvider: ContentSource.Generals, rulesHost: ContentSource.Generals),
            Variables((GeneralsVariable, Env(GeneralsVariable))));
        AssertRulesHostPath(resolution, GeneralsVariable);

        using var session = new InstalledSession(resolution, "a6g6-c-gltf");
        var game = session.Game;

        GltfFixtureUnit.PublishAnimatedSoldier(game);
        game.StartSinglePlayerGame(AlpineMapPath, 1);

        Assert.True(game.InGame);
        var content = game.MapContent!;
        Assert.Equal(ContentSource.Generals.Id, content.MapSource.Id);

        var store = game.AssetStore;
        var definition = store.GetSourceContent(GltfSource).ObjectDefinitions.GetByName(GltfFixtureUnit.AnimatedUnitName);
        Assert.NotNull(definition);
        Assert.Null(store.ObjectDefinitions.GetByName(GltfFixtureUnit.AnimatedUnitName));

        var unit = SpawnAt(game, definition!, GltfSpot, UnitYaw);
        Assert.Same(definition, unit.Definition);
        AssertFacing(unit);
        var binding = AssertBound(game, definition!);
        Assert.Equal(GltfModelRuntimeName, binding.Model);
        Assert.Equal(GltfClipRuntimeName, binding.Clip);

        // The glTF fixture publishes no texture, so the gltfproof texture set is empty.
        var textures = PublishedTextures(game, GltfSource.Id + ":");
        Assert.Empty(textures);

        var expected = GroundedAt(game, GltfSpot);
        AssertTranslation(unit.Translation, expected);
        Tick(game);
        AssertTranslation(unit.Translation, expected);
        AssertFacing(unit);

        const string fileName = "a6g6-c-gltf-unit-generals-map-v2.png";
        var frame = AssertVisibleUnits(game, "c-gltf", expected + AimShift, UnitCameraHeight, fileName, unit);
        AssertCloseUpShowsTerrainAndUnit(frame, fileName);

        var signature = new[]
        {
            $"map={content.MapSource.Id}",
            $"unit={GltfSource.Id}:{GltfFixtureUnit.AnimatedUnitName}",
            $"model={binding.Model}",
            $"clip={binding.Clip}",
            "textures=none published",
            $"facing={GltfFacingText}",
            $"placed={Describe(unit.Translation)}",
        };
        Assert.Equal(GltfSignature(Describe(expected)), signature);
    }

    [GeneralsAndEe2Theory]
    [Trait("Category", "Interactive")]
    [InlineData(false)]
    [InlineData(true)]
    public void Cell_c_Ee2UnitBesideGltfUnitOnGeneralsMap_ResolvesTheSameInEitherOrder(bool reversedOrder)
    {
        var resolution = ResolveInstalled(
            Catalog(reversedOrder),
            new ContentSelection(mapProvider: ContentSource.Generals, modelProviders: [ContentSource.Ee2], rulesHost: ContentSource.Generals),
            Variables((GeneralsVariable, Env(GeneralsVariable)), (Ee2Variable, Env(Ee2Variable))));
        AssertRulesHostPath(resolution, GeneralsVariable);
        AssertModelProviderPath(resolution, ContentSource.Ee2, Ee2Variable);

        using var session = new InstalledSession(resolution, "a6g6-c-ee2");
        var game = session.Game;

        // Model publication order: EE2 first when reversed, glTF first otherwise.
        if (reversedOrder)
        {
            PublishEe2FromInstall(game, resolution);
            GltfFixtureUnit.PublishAnimatedSoldier(game);
        }
        else
        {
            GltfFixtureUnit.PublishAnimatedSoldier(game);
            PublishEe2FromInstall(game, resolution);
        }

        game.StartSinglePlayerGame(AlpineMapPath, 1);

        Assert.True(game.InGame);
        var content = game.MapContent!;
        Assert.Equal(ContentSource.Generals.Id, content.MapSource.Id);

        var store = game.AssetStore;
        var gltfDefinition = store.GetSourceContent(GltfSource).ObjectDefinitions.GetByName(GltfFixtureUnit.AnimatedUnitName);
        var ee2Definition = store.GetSourceContent(ContentSource.Ee2).ObjectDefinitions.GetByName(Ee2UnitName);
        Assert.NotNull(gltfDefinition);
        Assert.NotNull(ee2Definition);

        var gltfUnit = SpawnAt(game, gltfDefinition!, GltfSpot, UnitYaw);
        var ee2Unit = SpawnAt(game, ee2Definition!, Ee2Spot);
        Assert.Same(gltfDefinition, gltfUnit.Definition);
        Assert.Same(ee2Definition, ee2Unit.Definition);
        AssertFacing(gltfUnit);

        var gltfBinding = AssertBound(game, gltfDefinition!);
        var ee2Binding = AssertBound(game, ee2Definition!);
        var ee2Textures = PublishedTextures(game, ContentSource.Ee2.Id + ":");
        var row = reversedOrder ? "c-ee2-reversed" : "c-ee2-forward";
        Measure(row, $"ee2-model={ee2Binding.Model}", $"ee2-clip={ee2Binding.Clip}", $"ee2-textures={string.Join(",", ee2Textures)}");

        Assert.Equal(GltfModelRuntimeName, gltfBinding.Model);
        Assert.Equal(GltfClipRuntimeName, gltfBinding.Clip);
        Assert.Equal(Ee2ModelRuntimeName, ee2Binding.Model);
        Assert.Equal(Ee2ClipRuntimeName, ee2Binding.Clip);
        Assert.NotEmpty(ee2Textures);
        Assert.Equal(Ee2TextureNames, ee2Textures);

        var gltfExpected = GroundedAt(game, GltfSpot);
        var ee2Expected = GroundedAt(game, Ee2Spot);
        AssertTranslation(gltfUnit.Translation, gltfExpected);
        AssertTranslation(ee2Unit.Translation, ee2Expected);

        Tick(game);
        AssertTranslation(gltfUnit.Translation, gltfExpected);
        AssertTranslation(ee2Unit.Translation, ee2Expected);
        AssertFacing(gltfUnit);

        const string fileName = "a6g6-c-ee2-unit-generals-map-v2.png";
        var aim = (gltfExpected + ee2Expected) / 2f;
        var frame = AssertVisibleUnits(game, row, aim, TwoUnitCameraHeight, fileName, gltfUnit, ee2Unit);
        AssertCloseUpShowsTerrainAndUnit(frame, fileName);

        var signature = new[]
        {
            $"map={content.MapSource.Id}",
            $"unit={GltfSource.Id}:{GltfFixtureUnit.AnimatedUnitName}",
            $"model={gltfBinding.Model}",
            $"clip={gltfBinding.Clip}",
            "textures=none published",
            $"facing={GltfFacingText}",
            $"placed={Describe(gltfUnit.Translation)}",
            $"ee2-unit={ContentSource.Ee2.Id}:{Ee2UnitName}",
            $"ee2-model={ee2Binding.Model}",
            $"ee2-clip={ee2Binding.Clip}",
            $"ee2-textures={string.Join(",", ee2Textures)}",
            $"ee2-placed={Describe(ee2Unit.Translation)}",
        };
        Assert.Equal(Ee2Signature(Describe(gltfExpected), Describe(ee2Expected)), signature);
    }

    [GameTheory(SageGame.CncGenerals)]
    [InlineData(false)]
    [InlineData(true)]
    public void Cell_d_GeneralsUnitOnIndependentMap_ResolvesTheSameInEitherOrder(bool reversedOrder)
    {
        var scratch = NewSandboxRoot("a6g6-d");
        IDisposable? ee2Synthetic = null;
        try
        {
            // The scratch copy carries the terrain block, so the map provider must read the copy, not the committed fixture.
            var source = Path.Combine(SyntheticFlatMapFixture.CopyTo(scratch), "Source");
            File.AppendAllText(Path.Combine(source, "Data", "INI", "Terrain.ini"), GrassTerrainBlock);

            // Legacy placement: X and Y in map-local game units, as IndependentMapGeneralsHostTests places it.
            var ranger = new PlacedObject(
                "ranger",
                new MapQuantity(560, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalXy),
                new MapQuantity(420, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalXy),
                new MapQuantity(0, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalZ),
                0.0,
                new AssetReference("", RangerName),
                0,
                new Dictionary<string, MapPropertyValue>
                {
                    ["originalOwner"] = new MapPropertyValue.AsciiStringValue($"{SyntheticFlatMap.PlayerName}/{SyntheticFlatMap.TeamName}"),
                });

            var packageDirectory = Path.Combine(scratch, "package");
            var written = SyntheticFlatMap.WritePackage(
                SyntheticFlatMap.Build(new SyntheticFlatMapOptions
                {
                    TerrainTexture = new AssetReference(SyntheticFlatMap.MapSourceId, GrassTypeName),
                    AdditionalObjects = [ranger],
                }),
                packageDirectory);
            Assert.True(written.Success, string.Join("; ", written.Diagnostics.Select(d => d.Message)));

            var catalog = Catalog(reversedOrder, SyntheticFlatMapFixture.Provider);
            var resolution = ResolveInstalled(
                catalog,
                new ContentSelection(mapProvider: SyntheticFlatMapFixture.Provider.Source, rulesHost: ContentSource.Generals),
                Variables(
                    (SyntheticFlatMap.ProviderEnvironmentVariable, source),
                    (GeneralsVariable, Env(GeneralsVariable))));
            AssertRulesHostPath(resolution, GeneralsVariable);

            using var session = new InstalledSession(resolution, "a6g6-d");
            var game = session.Game;

            // Model publication order: synthetic EE2 first when reversed, glTF first otherwise.
            if (reversedOrder)
            {
                ee2Synthetic = PublishEe2Unit(game);
                GltfFixtureUnit.PublishAnimatedSoldier(game);
            }
            else
            {
                GltfFixtureUnit.PublishAnimatedSoldier(game);
                ee2Synthetic = PublishEe2Unit(game);
            }

            game.StartSinglePlayerGame(packageDirectory);

            Assert.True(game.InGame);
            var content = game.MapContent!;
            Assert.True(content.IsIndependent);
            Assert.Equal(SyntheticFlatMap.MapSourceId, content.MapSource.Id);
            Assert.Empty(content.Diagnostics);

            // The legacy empty-scope reference resolves to the Generals unit, not to any published source.
            var definition = game.AssetStore.ObjectDefinitions.GetByName(RangerName);
            Assert.NotNull(definition);
            Assert.Same(definition, content.ResolveObject(new AssetReference("", RangerName)));
            Assert.Equal(ContentSource.Generals.Id, BootUnitSourceId(game, RangerName));

            var scene = game.Scene3D!;
            var unit = Assert.Single(scene.GameObjects.Objects, o => o.Definition.Name == RangerName);
            Assert.Same(definition, unit.Definition);
            var binding = AssertBound(game, definition!);
            Measure(reversedOrder ? "d-reversed" : "d-forward", $"model={binding.Model}", $"clip={binding.Clip}");
            Assert.Equal(RangerModelRuntimeName, binding.Model);
            Assert.Equal(RangerClipRuntimeName, binding.Clip);

            var placed = ExpectedPlacement(packageDirectory, RangerName);
            var expected = ExpectedTranslation(game, placed, definition!);
            AssertTranslation(unit.Translation, expected);

            Tick(game);
            AssertTranslation(unit.Translation, expected);

            const string fileName = "a6g6-d-generals-unit-independent-map-v2.png";
            var row = reversedOrder ? "d-reversed" : "d-forward";
            var frame = AssertVisibleUnits(game, row, unit.Translation + AimShift, UnitCameraHeight, fileName, unit);
            AssertCloseUpShowsTerrainAndUnit(frame, fileName);

            var signature = new[]
            {
                $"map={content.MapSource.Id}",
                $"unit={BootUnitSourceId(game, RangerName)}:{RangerName}",
                $"model={binding.Model}",
                $"clip={binding.Clip}",
                $"placed={Describe(unit.Translation)}",
            };
            Assert.Equal(RangerSignature(Describe(expected)), signature);
        }
        finally
        {
            ee2Synthetic?.Dispose();
            Directory.Delete(scratch, recursive: true);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void Cell_h_GeneralsOnlyScopedReferenceToZeroHour_FailsTheLoadNamingTheSource()
    {
        var provider = SyntheticFlatMapFixture.Provider;
        var catalog = Catalog(reversed: false, provider);
        var variables = Variables(
            (GeneralsVariable, Env(GeneralsVariable)),
            (SyntheticFlatMap.ProviderEnvironmentVariable, SyntheticFlatMapFixture.SourceDirectory));

        // Zero Hour is undiscoverable here: its variable is not in the environment.
        var zeroHour = catalog.Single(p => p.Source.Id == ContentProviderCatalog.GeneralsZeroHour.Id);
        Assert.Equal(
            ContentProviderAvailability.NotConfigured,
            new InstallationDiscovery(catalog, [], name => variables.TryGetValue(name, out var value) ? value : null).Discover(zeroHour).Availability);

        var resolution = ResolveInstalled(
            catalog,
            new ContentSelection(mapProvider: provider.Source, rulesHost: ContentSource.Generals),
            variables);
        AssertRulesHostPath(resolution, GeneralsVariable);

        var scratch = NewSandboxRoot("a6g6-h");
        try
        {
            // The Generals Ranger in the host's empty scope is the decoy: a fallback from generals_zh to it would load.
            var packageDirectory = Path.Combine(scratch, "package");
            var written = SyntheticFlatMap.WritePackage(
                SyntheticFlatMap.Build(new SyntheticFlatMapOptions
                {
                    AdditionalObjects = [ObjectAt("zh-ranger", 560, 420, new AssetReference(ZeroHourScope, RangerName))],
                }),
                packageDirectory);
            Assert.True(written.Success, string.Join("; ", written.Diagnostics.Select(d => d.Message)));

            using var session = new InstalledSession(resolution, "a6g6-h");
            var game = session.Game;

            // The decoy is real: the Generals host holds the Ranger in the empty scope, so only the scope keeps the load from using it.
            Assert.NotNull(game.AssetStore.ObjectDefinitions.GetByName(RangerName));
            Assert.Equal(ContentSource.Generals.Id, BootUnitSourceId(game, RangerName));

            var failure = Assert.Throws<MapImportException>(() => game.StartSinglePlayerGame(packageDirectory));
            var text = failure.Message + "\n" + string.Join("\n", failure.Diagnostics.Select(d => d.Message));
            Assert.Contains($"'{ZeroHourScope}'", text, StringComparison.Ordinal);
            Assert.Contains($"'{RangerName}'", text, StringComparison.Ordinal);

            Assert.Null(game.MapContent);
            Assert.Null(game.Scene3D);
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void Cell_h_ZeroHourSelectionWithGeneralsOnly_FailsNotConfiguredNamingItsVariable()
    {
        var catalog = Catalog(reversed: false);
        var variables = Variables((GeneralsVariable, Env(GeneralsVariable)));

        var result = new ContentSelectionResolver(PortableDiscovery(catalog, variables), catalog).Resolve(
            new ContentSelection(mapProvider: ContentProviderCatalog.GeneralsZeroHour, rulesHost: ContentSource.Generals));

        Assert.False(result.Succeeded);
        var failure = Assert.Single(result.Failures, f => f.Provider?.Source.Id == ContentProviderCatalog.GeneralsZeroHour.Id);
        Assert.Equal(ContentResolutionFailureReason.NotConfigured, failure.Reason);
        Assert.Contains(ZeroHourScope, failure.ToString(), StringComparison.Ordinal);
        Assert.Contains(ZeroHourVariable, failure.ToString(), StringComparison.Ordinal);
    }

    // ---- Expected signatures: fixed values built from the cell inputs, not from a previous row --------------------------

    private static string[] GltfSignature(string placed) =>
    [
        "map=generals",
        "unit=gltfproof:AnimatedSoldier",
        $"model={GltfModelRuntimeName}",
        $"clip={GltfClipRuntimeName}",
        "textures=none published",
        $"facing={GltfFacingText}",
        $"placed={placed}",
    ];

    private static string[] Ee2Signature(string gltfPlaced, string ee2Placed) =>
    [
        "map=generals",
        "unit=gltfproof:AnimatedSoldier",
        $"model={GltfModelRuntimeName}",
        $"clip={GltfClipRuntimeName}",
        "textures=none published",
        $"facing={GltfFacingText}",
        $"placed={gltfPlaced}",
        $"ee2-unit={ContentSource.Ee2.Id}:{Ee2UnitName}",
        $"ee2-model={Ee2ModelRuntimeName}",
        $"ee2-clip={Ee2ClipRuntimeName}",
        $"ee2-textures={string.Join(",", Ee2TextureNames)}",
        $"ee2-placed={ee2Placed}",
    ];

    private static string[] RangerSignature(string placed) =>
    [
        "map=a6flat",
        $"unit=generals:{RangerName}",
        $"model={RangerModelRuntimeName}",
        $"clip={RangerClipRuntimeName}",
        $"placed={placed}",
    ];

    // ---- Helpers ---------------------------------------------------------------------------------------------------------

    private static string Env(string name)
    {
        return Environment.GetEnvironmentVariable(name)
            ?? throw new InvalidOperationException($"{name} must be set for this cell; the cell skips when it is missing.");
    }

    private static ContentResolution ResolveInstalled(
        IReadOnlyList<ContentProviderDescriptor> catalog,
        ContentSelection selection,
        IReadOnlyDictionary<string, string> variables)
    {
        var resolution = new ContentSelectionResolver(PortableDiscovery(catalog, variables), catalog).Resolve(selection);
        Assert.True(resolution.Succeeded, string.Join("\n", resolution.Failures.Select(f => f.ToString())));
        return resolution;
    }

    private static void AssertRulesHostPath(ContentResolution resolution, string variable)
    {
        Assert.Equal(Normalize(Env(variable)), Normalize(resolution.RulesHostInstallation!.Path!));
    }

    private static void AssertModelProviderPath(ContentResolution resolution, ContentSource source, string variable)
    {
        var provider = Assert.Single(resolution.ModelProviders, p => p.Provider.Source.Id == source.Id);
        Assert.Equal(Normalize(Env(variable)), Normalize(provider.Path!));
    }

    private static string Normalize(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);

    /// <summary>Asserts that the boot import holds the unit under <paramref name="name"/> and returns its source id.</summary>
    private static string BootUnitSourceId(Game game, string name)
    {
        var bootImport = game.ContentManager.UnitImport;
        Assert.NotNull(bootImport);
        return bootImport!.Set.Records.OfType<UnitRecord>().Single(record => record.Id.Name == name).Id.Source.Id;
    }

    private static void PublishEe2FromInstall(Game game, ContentResolution resolution)
    {
        var loaded = game.LoadModelProviders(resolution.ModelProviders);
        var provider = Assert.IsAssignableFrom<Ee2ModelProvider>(loaded.Single(p => p.Source == ContentSource.Ee2));
        var result = provider.Publish(MacemanRequest());
        Assert.True(
            result.Succeeded,
            $"EE2 publication failed:\n{string.Join("\n", result.Diagnostics.Where(d => d.IsError))}");
        Assert.DoesNotContain(result.Diagnostics, d => d.IsError);
        Assert.All(result.Published!.Ids, id => Assert.Equal(ContentSource.Ee2.Id, id.Source.Id));
    }

    private static float GroundAt(Game game, Vector2 spot)
    {
        return game.Scene3D!.Terrain.GetGroundHeight(spot) ?? 0f;
    }

    private static Vector3 GroundedAt(Game game, Vector2 spot) => new(spot.X, spot.Y, GroundAt(game, spot));

    /// <summary>Spawns through the normal object path at a ground-level spot, as ImportedUnitSpawnScaleTests does.</summary>
    private static GameObject SpawnAt(Game game, ObjectDefinition definition, Vector2 spot, float? yaw = null)
    {
        var scene = game.Scene3D!;
        var unit = scene.GameObjects.CreateObject(definition, game.PlayerManager.GetCivilianPlayer());
        if (yaw is { } angle)
        {
            unit.SetRotation(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle));
        }

        unit.SetTranslation(GroundedAt(game, spot));
        unit.UpdateColliders();
        return unit;
    }

    private static void AssertFacing(GameObject unit)
    {
        var expected = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, UnitYaw);
        Assert.True(
            MathF.Abs(Quaternion.Dot(unit.Transform.Rotation, expected)) >= 0.9999f,
            $"{unit.Definition.Name} faces {unit.Transform.Rotation}, not the yaw {UnitYaw} of the fixture facing.");
    }

    /// <summary>
    /// Asserts the draw binds a model and an idle clip that the store resolves, and that every visible mesh part binds a
    /// forward material pass. Texture names are not reachable from native Generals meshes (Material holds no names), so
    /// textures are checked through the published store collections instead. Returns the runtime model and clip names.
    /// </summary>
    private static (string Model, string Clip) AssertBound(Game game, ObjectDefinition definition)
    {
        var store = game.AssetStore;
        var draw = Assert.Single(definition.Draws.Values.Select(container => container.Data).OfType<W3dModelDrawModuleData>());

        var modelName = ModelStateModelName(draw);
        var clipName = IdleClipName(draw);
        var model = store.Models.GetByName(modelName);
        Assert.NotNull(model);
        Assert.NotNull(store.ModelAnimations.GetByName(clipName));

        var meshes = model!.SubObjects
            .Select(subObject => subObject.RenderObject)
            .OfType<ModelMesh>()
            .Where(mesh => !mesh.Hidden)
            .ToList();
        Assert.NotEmpty(meshes);
        foreach (var mesh in meshes)
        {
            Assert.NotEmpty(mesh.MeshParts);
            Assert.All(mesh.MeshParts, part => Assert.NotNull(part.Material.ForwardPass));
        }

        return (modelName, clipName);
    }

    /// <summary>Runtime name of the idle clip, with the fallbacks native Generals draws need (see MixedSourceGeneralsHostInteractiveTests).</summary>
    private static string IdleClipName(W3dModelDrawModuleData draw)
    {
        var idle = draw.AnimationStates.FirstOrDefault(state => state.IsIdleAnimation)
            ?? draw.AnimationStates.FirstOrDefault(state =>
                state.ConditionFlags.Count > 0
                && !state.ConditionFlags[0].AnyBitSet
                && state.Animations.Any(animation => !string.IsNullOrEmpty(animation.Animation?.Name)))
            ?? draw.AnimationStates.FirstOrDefault(state =>
                state.Animations.Any(animation => !string.IsNullOrEmpty(animation.Animation?.Name)))
            ?? throw new InvalidOperationException("The draw module binds no idle clip.");
        return idle.Animations
            .Select(animation => animation.Animation)
            .First(reference => !string.IsNullOrEmpty(reference?.Name))
            .Name;
    }

    /// <summary>Sorted names of the published textures whose qualified name starts with <paramref name="prefix"/>.</summary>
    private static string[] PublishedTextures(Game game, string prefix) =>
        game.AssetStore.Textures
            .Where(t => t.Name.StartsWith(prefix, StringComparison.Ordinal))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

    /// <summary>Writes measured runtime values of a cell to the proof directory.</summary>
    private static void Measure(string cell, params string[] lines) =>
        File.WriteAllLines(Path.Combine(ProofDirectory(), $"{cell}-measured-v2.txt"), lines);

    /// <summary>
    /// Count of pixels that differ by more than <see cref="ChangeLevel"/> in any channel between two BGRA frames. Moving a
    /// unit also shifts small values across the whole frame (median 3 levels, none above 40 in the measured pair), so
    /// only strong changes count as the unit.
    /// </summary>
    private static int ChangedPixels(CapturedFrame before, CapturedFrame after)
    {
        Assert.Equal(before.PixelData.Length, after.PixelData.Length);
        var changed = 0;
        for (var index = 0; index + 3 < after.PixelData.Length; index += 4)
        {
            if (Math.Abs(before.PixelData[index] - after.PixelData[index]) > ChangeLevel
                || Math.Abs(before.PixelData[index + 1] - after.PixelData[index + 1]) > ChangeLevel
                || Math.Abs(before.PixelData[index + 2] - after.PixelData[index + 2]) > ChangeLevel)
            {
                changed++;
            }
        }

        return changed;
    }

    /// <summary>
    /// Saves the close-up with every unit in place, for evidence. Then each unit is measured in isolation: the other units
    /// are moved out of frame, the unit is captured present, then moved away and captured twice (noise: the background
    /// alone, with this unit away too; signal: present against away).
    /// Every unit is restored before the next. The signal must reach <see cref="MinimumVisiblePixels"/> and be at least
    /// <see cref="NoiseMultiple"/> times that unit's noise. Probe captures and the measured counts go to the proof directory.
    /// </summary>
    private static CapturedFrame AssertVisibleUnits(Game game, string cell, Vector3 aim, float height, string savedFileName, params GameObject[] units)
    {
        var saved = CaptureFrame(game, savedFileName, aim, height);
        var originals = units.Select(u => u.Translation).ToArray();

        var lines = new List<string>();
        var failures = new List<string>();
        for (var index = 0; index < units.Length; index++)
        {
            var unit = units[index];
            var name = unit.Definition.Name;

            for (var other = 0; other < units.Length; other++)
            {
                if (other != index)
                {
                    MoveAway(game, units[other]);
                }
            }

            var present = CaptureFrame(game, $"{cell}-{name}-present-v2.png", aim, height);

            // Noise is measured with this unit also away, so it is the background alone (its own animation is out of frame).
            MoveAway(game, unit);
            var without = CaptureFrame(game, $"{cell}-{name}-without-v2.png", aim, height);
            var repeat = CaptureFrame(game, $"{cell}-{name}-without-repeat-v2.png", aim, height);
            var noise = ChangedPixels(without, repeat);
            var signal = ChangedPixels(present, without);

            for (var restore = 0; restore < units.Length; restore++)
            {
                units[restore].SetTranslation(originals[restore]);
                units[restore].UpdateColliders();
            }

            lines.Add($"{cell}: {name} signal {signal} px, isolated noise {noise} px (minimum {MinimumVisiblePixels}, {NoiseMultiple}x noise)");
            if (signal < MinimumVisiblePixels || signal < NoiseMultiple * noise)
            {
                failures.Add($"{name} is not visible in {cell}: signal {signal} px, isolated noise {noise} px.");
            }
        }

        File.WriteAllLines(Path.Combine(ProofDirectory(), $"{cell}-visibility-v4.txt"), lines);
        Assert.True(failures.Count == 0, string.Join("\n", failures));

        return saved;
    }

    private static void MoveAway(Game game, GameObject unit)
    {
        var away = new Vector2(unit.Translation.X + AwayMetres, unit.Translation.Y);
        unit.SetTranslation(GroundedAt(game, away));
        unit.UpdateColliders();
    }

    private static Ee2PublishRequest MacemanRequest() => new(
        UnitTypes: ["HeavyInfantry1"],
        RowKeys: [],
        DdfPaths: ["db/Units/human.ddf", "db/Units/heavy_infantry1.ddf"],
        Epoch: 1,
        Region: "we",
        ExcludedMechanics: Exclusions,
        RpsDamageTypes: new Dictionary<string, string>(),
        DamageEffects: new Dictionary<string, string>(),
        ImpactEffectDamageTypes: new Dictionary<string, string>(),
        GameUnitsPerSourceDistance: 12,
        GameUnitsPerSourceModelUnit: null);

    // Same exclusions as MixedSourceGeneralsHostInteractiveTests, which publishes the same maceman from the real install.
    private static readonly string[] Exclusions =
    [
        "ownertype", "rps", "FootprintType", "SizeY", "mass", "popCount", "attributes", "stance",
        "Garrisonable", "Convertable", "ConvertAttack", "Cost", "UPGRADEREFS", "Attack.applyDamageTime",
        "Attack.WeaponType", "Move.angAccel",
    ];

    private static void Tick(Game game)
    {
        foreach (var player in game.Scene3D!.Players)
        {
            player.DisableAI();
        }

        // A capture pauses logic so its warm-up renders do not advance it; the tick resumes it.
        game.IsLogicRunning = true;
        game.EnableFixedLogicTimestep();
        IndependentMapSession.Tick(game, ProofTickFrames);
    }

    /// <summary>A game on the rules host of a resolution, with its user root, disposed with the cell.</summary>
    private sealed class InstalledSession : IDisposable
    {
        public InstalledSession(ContentResolution resolution, string name)
        {
            UserRoot = NewSandboxRoot(name);
            Game = CreateSessionGame(resolution, UserRoot);
            Game.UseContentResolution(resolution);
            Game.Scripting.Active = false;
        }

        public Game Game { get; }

        private string UserRoot { get; }

        public void Dispose()
        {
            Game.Dispose();
            if (Directory.Exists(UserRoot))
            {
                Directory.Delete(UserRoot, recursive: true);
            }
        }
    }
}
