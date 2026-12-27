using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.Logic.Object;
using Panopticon.Tests.Data.IndependentMaps;
using Xunit;
using static Panopticon.Tests.Content.Importing.MapSources.IndependentMapSession;

namespace Panopticon.Tests.Content.Importing.MapSources;

// Game boots run serially with all other game-booting classes (headless device and content parsing are process-wide state).
[Collection("SerialGameTests")]
public class IndependentMapGeneralsHostTests
{
    private const int ProofTickFrames = 30;

    // Generals assets that the map shadows or references by name.
    private const string GrassTypeName = "GrassType1";
    private const string SandTypeName = "SandType1";
    private const string RangerName = "AmericaInfantryRanger";
    private const string GeneralsFactionName = "FactionAmerica";

    // Overview thresholds: fractions of the 1280x800 frame, measured with the colour classes of IndependentMapSession.
    private const double GroundMin = 0.05d;
    private const double RoadMin = 0.0015d;
    private const double WaterMin = 0.05d;

    // The map's own terrain type, sharing its name with Generals' GrassType1 and naming the map texture A6Ground.tga.
    private const string GrassTerrainBlock =
        "Terrain GrassType1\n" +
        "  Texture = A6Ground.tga\n" +
        "  BlendEdges = Yes\n" +
        "  Class = Plain\n" +
        "  RestrictConstruction = No\n" +
        "End\n";

    [GameFact(SageGame.CncGenerals)]
    public void IndependentMap_RendersItsOwnContentBesideAGeneralsUnit()
    {
        var scratch = NewSandboxRoot("independent-map-generals-host");
        var userRoot = NewSandboxRoot("independent-map-generals-host-session");
        try
        {
            var root = SyntheticFlatMapFixture.CopyTo(scratch);
            var source = Path.Combine(root, "Source");
            File.AppendAllText(Path.Combine(source, "Data", "INI", "Terrain.ini"), GrassTerrainBlock);

            // Legacy placement: X and Y in map-local game units, Z in the map-local height frame, as the fixture generator places its objects.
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

            var options = new SyntheticFlatMapOptions
            {
                TerrainTexture = new AssetReference(SyntheticFlatMap.MapSourceId, GrassTypeName),
                AdditionalObjects = [ranger],
            };
            var packageDirectory = WriteMapPackage(Path.Combine(scratch, "package"), options);

            var resolution = SessionResolverFor(source, out _).Resolve(new ContentSelection(mapProvider: SyntheticFlatMapFixture.Provider.Source, rulesHost: ContentSource.Generals));
            Assert.True(resolution.Succeeded);

            var game = CreateSessionGame(resolution, userRoot);
            game.UseContentResolution(resolution);
            game.Scripting.Active = false;
            game.StartSinglePlayerGame(packageDirectory);

            Assert.True(game.InGame);

            var content = game.MapContent!;
            Assert.NotNull(content);
            Assert.True(content.IsIndependent);
            Assert.True(content.IsStrict);
            Assert.Empty(content.Diagnostics);

            // The map's own terrain type wins over the installed GrassType1 of the same name.
            var terrain = Assert.Single(content.TerrainTextures);
            Assert.Equal(SyntheticFlatMap.MapSourceId, terrain.Source.Id);
            Assert.Equal("A6Ground.tga", terrain.Definition.Texture);
            Assert.Equal(SyntheticFlatMap.TerrainTga(), terrain.TgaBytes);

            var installedGrass = game.AssetStore.TerrainTextures.GetByName(GrassTypeName);
            Assert.NotNull(installedGrass);
            Assert.NotSame(terrain.Definition, installedGrass);
            Assert.NotEqual("A6Ground.tga", installedGrass.Texture, StringComparer.OrdinalIgnoreCase);

            // The legacy empty-scope name resolves to the Generals unit.
            Assert.Same(game.AssetStore.ObjectDefinitions.GetByName(RangerName), content.ResolveObject(new AssetReference("", RangerName)));

            // Generals supplies macro, cloud and caustics textures; the independent map supplies none and none is substituted.
            Assert.Null(content.MacroTexture);
            Assert.Null(content.CloudTexture);
            Assert.Null(content.Caustics);
            Assert.Equal(3, content.Notes.Count);

            var morning = Assert.Single(content.WaterSets, s => s.TimeOfDay.ToString() == "Morning");
            Assert.NotNull(morning.WaterTexture.Value);
            Assert.Equal("A6Water.tga", morning.WaterTexture.Value.Name);

            var scene = game.Scene3D!;
            Assert.Equal("A6Water.tga", scene.WaterAreas.WaterTransparency.StandingWaterTexture);
            Assert.Single(scene.GameObjects.Objects, o => o.Definition.Name == RangerName);
            Assert.Single(scene.GameObjects.Objects, o => o.Definition.Name == SyntheticFlatMap.MarkerObjectName);
            Assert.Equal(SyntheticFlatMap.PlayerTemplateName, scene.LocalPlayer.Side);

            // The local player's side is map content, so no Generals control bar or starting structures appear.
            Assert.Null(game.Scene2D.ControlBar);
            Assert.DoesNotContain(scene.GameObjects.Objects, o => o.Definition.KindOf.Get(ObjectKinds.Structure));

            foreach (var player in scene.Players)
            {
                player.DisableAI();
            }

            game.EnableFixedLogicTimestep();
            Tick(game, ProofTickFrames);

            const string fileName = "independent-map-generals-host-ranger.png";
            var frame = CaptureFrame(game, fileName);
            AssertRendered(frame, fileName);

            game.EndGame();
            game.Dispose();
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void MissingReference_FailsThoughGeneralsHasTheAsset()
    {
        var resolution = SessionResolver(out var provider).Resolve(new ContentSelection(mapProvider: provider.Source, rulesHost: ContentSource.Generals));
        Assert.True(resolution.Succeeded);

        var scratch = NewSandboxRoot("a6-generals-missing-reference");
        var userRoot = NewSandboxRoot("a6-generals-missing-reference-session");
        try
        {
            var game = CreateSessionGame(resolution, userRoot);
            game.UseContentResolution(resolution);
            game.Scripting.Active = false;

            var variants = new (string Name, SyntheticFlatMapOptions Options, string Key)[]
            {
                ("terrain", new SyntheticFlatMapOptions { TerrainTexture = new AssetReference(SyntheticFlatMap.MapSourceId, SandTypeName) }, SandTypeName),
                ("object", new SyntheticFlatMapOptions { MarkerType = new AssetReference(SyntheticFlatMap.MapSourceId, RangerName) }, RangerName),
                ("player", new SyntheticFlatMapOptions { PlayerFaction = GeneralsFactionName }, GeneralsFactionName),
            };

            foreach (var (name, options, key) in variants)
            {
                // Generals holds the asset under the missing key, so the failure is the map's reference, not a host gap.
                Assert.NotNull(game.AssetStore.TerrainTextures.GetByName(SandTypeName));
                Assert.NotNull(game.AssetStore.ObjectDefinitions.GetByName(RangerName));
                Assert.NotNull(game.AssetStore.PlayerTemplates.GetByName(GeneralsFactionName));

                var packageDirectory = WriteMapPackage(Path.Combine(scratch, "package-" + name), options);

                var ex = Assert.Throws<MapImportException>(() => game.StartSinglePlayerGame(packageDirectory));

                Assert.Contains(key, ex.Message);
                Assert.Contains(SyntheticFlatMap.MapSourceId, ex.Message);
                Assert.Contains(packageDirectory, ex.Message);
                Assert.Null(game.Scene3D);
            }

            // The failed loads published nothing, so the same session starts the committed map.
            game.StartSinglePlayerGame(SyntheticFlatMapFixture.PackageDirectory);

            Assert.True(game.InGame);
            Assert.True(game.MapContent!.IsIndependent);

            game.EndGame();
            game.Dispose();
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
            Directory.Delete(userRoot, recursive: true);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void GeneralsHost_WithIndependentProviderBound_LoadsInstalledMapsFromTheHost()
    {
        // The independent provider is bound but holds no installed map, so the host serves the map and its shell.
        var resolution = SessionResolver(out var provider).Resolve(new ContentSelection(mapProvider: provider.Source, rulesHost: ContentSource.Generals));
        Assert.True(resolution.Succeeded);

        var scratch = NewSandboxRoot("a6-generals-host-installed-map");
        var userRoot = NewSandboxRoot("a6-generals-host-installed-map-session");
        try
        {
            var game = CreateSessionGame(resolution, userRoot);
            game.UseContentResolution(resolution);
            game.Scripting.Active = false;
            game.StartSinglePlayerGame("maps/alpine assault/alpine assault.map", 1);

            Assert.True(game.InGame);
            Assert.False(game.MapContent!.IsIndependent);
            Assert.False(game.MapContent.IsStrict);
            Assert.All(game.MapContent.TerrainTextures, terrain => Assert.Equal("generals", terrain.Source.Id));

            // A Generals faction's player gets the Generals control bar, so the host content is in use.
            Assert.NotNull(game.Scene2D.ControlBar);

            game.EndGame();
            game.Dispose();
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
            Directory.Delete(userRoot, recursive: true);
        }
    }

    private static string WriteMapPackage(string packageDirectory, SyntheticFlatMapOptions options)
    {
        var result = SyntheticFlatMap.WritePackage(SyntheticFlatMap.Build(options), packageDirectory);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return packageDirectory;
    }

    /// <summary>
    /// Asserts the overview frame is lit and varied, shows the ground, road and water colour classes, and that its PNG was written.
    /// The measured fractions are also written next to the PNG as <c>&lt;fileName&gt;.colours.txt</c>.
    /// </summary>
    private static void AssertRendered(CapturedFrame frame, string fileName)
    {
        AssertLitAndVaried(frame);

        var colours = ColourClasses.Compute(frame.PixelData);
        File.WriteAllText(
            Path.Combine(ProofDirectory(), fileName + ".colours.txt"),
            FormattableString.Invariant($"Ground {colours.Ground:F6}\nRoad {colours.Road:F6}\nWater {colours.Water:F6}\n"));

        Assert.True(colours.Ground >= GroundMin, $"Ground fraction {colours.Ground:P2} is below {GroundMin:P2}.");
        Assert.True(colours.Road >= RoadMin, $"Road fraction {colours.Road:P2} is below {RoadMin:P2}.");
        Assert.True(colours.Water >= WaterMin, $"Water fraction {colours.Water:P2} is below {WaterMin:P2}.");

        AssertPngWritten(fileName);
    }

    private static void AssertLitAndVaried(CapturedFrame frame)
    {
        var luminance = LuminanceStats.Compute(frame.PixelData);
        Assert.True(
            luminance.BrightFraction >= 0.005d,
            $"Render is black: only {luminance.BrightFraction:P2} of pixels have luminance > 8 (min {luminance.Min}, max {luminance.Max}, mean {luminance.Mean:F1}).");
        Assert.True(
            luminance.Distinct > 32,
            $"Render is uniform: stddev {luminance.StandardDeviation:F2}, distinct values {luminance.Distinct}.");
    }

    private static void AssertPngWritten(string fileName)
    {
        var png = Path.Combine(ProofDirectory(), fileName);
        Assert.True(File.Exists(png), "The capture PNG was not written.");
        Assert.True(new FileInfo(png).Length > 1000, $"The capture PNG {png} is too small.");
    }
}
