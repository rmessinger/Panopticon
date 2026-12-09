#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Client;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Generation;
using Panopticon.Geospatial.Grid;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Manifest;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Payload.Models;
using Panopticon.Geospatial.Preview;
using Panopticon.Geospatial.Projection;
using Panopticon.Geospatial.Sampling;
using Panopticon.Graphics;
using Panopticon.Input;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Tests;
using Panopticon.Tests.Data;
using Xunit;

namespace Panopticon.Tests.Client;

/// <summary>
/// Shared tyre model cache on the installed game: a model's tyres are imported once, a second
/// drawable of the same model reuses that entry, the cached contacts match a fresh resolution, and
/// every tyre bound encloses the imported tyre vertices.
/// </summary>
[Collection("SerialGameTests")]
public sealed class WheelTyreModelTests
{
    private const string DozerDefinitionName = "AmericaVehicleDozer";

    private const string HumveeDefinitionName = "AmericaVehicleHumvee";

    // Metric cutover scale: runtime lattice coordinates and heights are in meters.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    /// <summary>Measured dozer tyre hub offsets (instance space, legacy units scaled to meters), as in WheelContactPointsTests.</summary>
    private const float RearAxleForward = -14.491f * S;

    private const float FrontAxleForward = -1.578f * S;

    private const float LeftLateral = -7.109f * S;

    private const float RightLateral = 7.187f * S;

    [GameFact(SageGame.CncGenerals)]
    public void Dozer_CachedContactsMatchAFreshResolution()
    {
        WithLoadedGame(game =>
        {
            var dozer = StartDrawable(game, DozerDefinitionName);
            var instance = FirstW3dModelInstance(dozer);
            Assert.NotNull(instance);

            var first = ResolveContacts(game, instance!);
            var second = ResolveContacts(game, instance!);

            for (var index = 0; index < first.Length; index++)
            {
                Assert.Equal(first[index], second[index]);
            }

            var entry = WheelTyreModel.TryGetCached(instance!.Model);
            Assert.NotNull(entry);
            Assert.Equal(4, entry!.Tyres.Count);
        });
    }

    [GameFact(SageGame.CncGenerals)]
    public void SecondDrawableOfTheModel_ReusesTheEntry()
    {
        WithLoadedGame(game =>
        {
            var first = StartDrawable(game, DozerDefinitionName);
            var firstInstance = FirstW3dModelInstance(first);
            Assert.NotNull(firstInstance);
            ResolveContacts(game, firstInstance!);

            var entry = WheelTyreModel.TryGetCached(firstInstance!.Model);
            Assert.NotNull(entry);

            var second = StartDrawable(game, DozerDefinitionName);
            var secondInstance = FirstW3dModelInstance(second);
            Assert.NotNull(secondInstance);
            ResolveContacts(game, secondInstance!);

            Assert.Same(entry, WheelTyreModel.TryGetCached(secondInstance!.Model));
            Assert.Same(entry, WheelTyreModel.GetOrImport(secondInstance!.Model, game.AssetStore.LoadContext));
        });
    }

    [GameFact(SageGame.CncGenerals)]
    public void Dozer_TyreBoundsEncloseEveryImportedVertex()
    {
        WithLoadedGame(game =>
        {
            AssertBoundsEnclose(game, DozerDefinitionName, expectedTyres: 4);
        });
    }

    [GameFact(SageGame.CncGenerals)]
    public void Humvee_TyreBoundsEncloseEveryImportedVertex()
    {
        WithLoadedGame(game =>
        {
            AssertBoundsEnclose(game, HumveeDefinitionName, expectedTyres: null);
        });
    }

    [GameFact(SageGame.CncGenerals)]
    public void Footprint_AllocatesNothingPerCall()
    {
        WithLoadedGame(game =>
        {
            var drawable = StartDrawable(game, DozerDefinitionName);
            var instance = FirstW3dModelInstance(drawable);
            Assert.NotNull(instance);

            _ = new WheelContactPoints().TryGetContacts(instance!, game.AssetStore.LoadContext, new Vector3[4]);
            var tyres = WheelTyreModel.TryGetCached(instance!.Model);
            Assert.NotNull(tyres);

            var pose = Matrix4x4.CreateRotationZ(MathF.PI / 2f) * Matrix4x4.CreateTranslation(550f * S, 150f * S, 5f * S);
            AssertFootprintAllocatesNothing(instance, tyres!, pose, expected: true);

            // A tyre bound to a bone the instance does not have makes the footprint fail on its first tyre.
            var outOfRange = new WheelTyreModel([new WheelTyreModel.TyreMesh(1000, [Vector3.Zero], new WheelTyreModel.TyreBound(Vector3.Zero, 1f))]);
            AssertFootprintAllocatesNothing(instance, outOfRange, pose, expected: false);
        });
    }

    [GameFact(SageGame.CncGenerals)]
    public void Dozer_ImportedEntry_HasRestEnvelope()
    {
        WithLoadedGame(game =>
        {
            var dozer = StartDrawable(game, DozerDefinitionName);
            var instance = FirstW3dModelInstance(dozer);
            Assert.NotNull(instance);

            var entry = WheelTyreModel.GetOrImport(instance!.Model, game.AssetStore.LoadContext);
            Assert.True(entry.HasRestEnvelope);

            var restContacts = entry.RestContacts!;
            Assert.Equal(4, restContacts.Length);
            Assert.All(entry.EffectiveRadii!, radius => Assert.InRange(radius, 3.31f * S, 3.34f * S));

            for (var index = 0; index < restContacts.Length; index++)
            {
                Assert.Equal(0.026f * S, restContacts[index].Z, 0.0005f * S);
            }
        });
    }

    [GameFact(SageGame.CncGenerals)]
    public void RestEnvelope_RejectsDegenerateTyres_KeepsValidRings()
    {
        WithLoadedGame(game =>
        {
            var dozer = StartDrawable(game, DozerDefinitionName);
            var instance = FirstW3dModelInstance(dozer);
            Assert.NotNull(instance);

            var entry = WheelTyreModel.GetOrImport(instance!.Model, game.AssetStore.LoadContext);
            Assert.Equal(4, entry.Tyres.Count);
            Assert.True(entry.HasRestEnvelope);

            var boneIndices = entry.Tyres.Select(tyre => tyre.BoneIndex).ToArray();

            // Valid square rings on the dozer's tire bones: every degenerate case below swaps only the first tyre.
            var validRings = boneIndices
                .Select(boneIndex => new WheelTyreModel.TyreMesh(boneIndex, SquareRing(), new WheelTyreModel.TyreBound(Vector3.Zero, 1f)))
                .ToArray();

            var withBadBone = (WheelTyreModel.TyreMesh[])validRings.Clone();
            withBadBone[0] = new WheelTyreModel.TyreMesh(int.MaxValue, SquareRing(), new WheelTyreModel.TyreBound(Vector3.Zero, 1f));
            var badBone = WheelTyreModel.TryComputeRestEnvelope(instance.Model, withBadBone, out _, out _);
            Assert.False(badBone);
            Console.WriteLine($"r3-g10 pose-envelope: bone index {int.MaxValue} rejected: {badBone}");

            var withEmptyVertices = (WheelTyreModel.TyreMesh[])validRings.Clone();
            withEmptyVertices[0] = new WheelTyreModel.TyreMesh(boneIndices[0], [], new WheelTyreModel.TyreBound(Vector3.Zero, 1f));
            var emptyVertices = WheelTyreModel.TryComputeRestEnvelope(instance.Model, withEmptyVertices, out _, out _);
            Assert.False(emptyVertices);
            Console.WriteLine($"r3-g10 pose-envelope: empty vertex ring rejected: {emptyVertices}");

            var repeatedPoint = new[] { Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.Zero };
            var withZeroRadius = (WheelTyreModel.TyreMesh[])validRings.Clone();
            withZeroRadius[0] = new WheelTyreModel.TyreMesh(boneIndices[0], repeatedPoint, new WheelTyreModel.TyreBound(Vector3.Zero, 1f));
            var zeroRadius = WheelTyreModel.TryComputeRestEnvelope(instance.Model, withZeroRadius, out _, out _);
            Assert.False(zeroRadius);
            Console.WriteLine($"r3-g10 pose-envelope: zero-radius point ring rejected: {zeroRadius}");

            var accepted = WheelTyreModel.TryComputeRestEnvelope(instance.Model, validRings, out var contacts, out var radii);
            Assert.True(accepted);
            Assert.Equal(4, contacts.Length);
            Assert.All(radii, radius => Assert.InRange(radius, 2f - 1e-4f, 2f + 1e-4f));

            // Each contact is the ring's bottom corners' mean (0, 0, -2 in vertex space) posed by the bone
            // chain: x/y at the hub, i.e. the measured axle offsets.
            for (var index = 0; index < validRings.Length; index++)
            {
                var rest = RestChain(instance.Model.BoneHierarchy.Bones[validRings[index].BoneIndex]);
                var expected = Vector3.Transform(new Vector3(0f, 0f, -2f), rest);

                Assert.InRange(contacts[index].X, expected.X - 1e-3f, expected.X + 1e-3f);
                Assert.InRange(contacts[index].Y, expected.Y - 1e-3f, expected.Y + 1e-3f);
                Assert.InRange(contacts[index].Z, expected.Z - 1e-3f, expected.Z + 1e-3f);

                Assert.InRange(contacts[index].X, RearAxleForward - (0.05f * S), FrontAxleForward + (0.05f * S));
                Assert.InRange(contacts[index].Y, LeftLateral - (0.05f * S), RightLateral + (0.05f * S));
            }

            Console.WriteLine($"r3-g10 pose-envelope: four synthetic square rings accepted, radii {radii.Min().ToString("F4", CultureInfo.InvariantCulture)}..{radii.Max().ToString("F4", CultureInfo.InvariantCulture)}");

            var threeTyres = validRings.Take(3).ToArray();
            var rejected = WheelTyreModel.TryComputeRestEnvelope(instance.Model, threeTyres, out _, out _);
            Assert.False(rejected);
            Console.WriteLine($"r3-g10 pose-envelope: three-tyre list rejected: {rejected}");
        });
    }

    /// <summary>An octagon-free synthetic ring: a box with bottom corners at z -2, top at z +2, 8 vertices.</summary>
    private static Vector3[] SquareRing()
    {
        var corners = new Vector3[8];
        var index = 0;

        foreach (var x in new[] { -2f, 2f })
        {
            foreach (var y in new[] { -1f, 1f })
            {
                foreach (var z in new[] { -2f, 2f })
                {
                    corners[index++] = new Vector3(x, y, z);
                }
            }
        }

        return corners;
    }

    /// <summary>Bind-pose transform of a bone relative to the model root (mirrors WheelTyreModel.RestChain).</summary>
    private static Matrix4x4 RestChain(ModelBone bone)
    {
        var rest = bone.Transform.Matrix;

        for (var parent = bone.Parent; parent != null; parent = parent.Parent)
        {
            rest *= parent.Transform.Matrix;
        }

        return rest;
    }

    /// <summary>Warms the footprint, then asserts that 10,000 calls allocate no managed memory on this thread.</summary>
    private static void AssertFootprintAllocatesNothing(ModelInstance instance, WheelTyreModel tyres, in Matrix4x4 pose, bool expected)
    {
        for (var warm = 0; warm < 1000; warm++)
        {
            _ = Drawable.TryGetTyreFootprint(instance, tyres, pose, out _, out _);
        }

        var result = false;
        var before = GC.GetAllocatedBytesForCurrentThread();

        for (var call = 0; call < 10000; call++)
        {
            result = Drawable.TryGetTyreFootprint(instance, tyres, pose, out _, out _);
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(expected, result);
        Assert.Equal(0L, allocated);
    }

    private static void AssertBoundsEnclose(Game game, string definitionName, int? expectedTyres)
    {
        var drawable = StartDrawable(game, definitionName);
        var instance = FirstW3dModelInstance(drawable);
        Assert.NotNull(instance);

        // Humvee may not resolve four contacts; the import and its cache entry happen either way.
        _ = new WheelContactPoints().TryGetContacts(instance!, game.AssetStore.LoadContext, new Vector3[4]);

        var entry = WheelTyreModel.TryGetCached(instance!.Model);
        Assert.NotNull(entry);

        if (expectedTyres is { } count)
        {
            Assert.Equal(count, entry!.Tyres.Count);
        }

        foreach (var tyre in entry!.Tyres)
        {
            Assert.True(float.IsFinite(tyre.Bound.Radius), $"tyre on bone {tyre.BoneIndex} has a non-finite bound.");

            foreach (var vertex in tyre.Vertices)
            {
                Assert.True(
                    Vector3.Distance(vertex, tyre.Bound.Centre) <= tyre.Bound.Radius,
                    $"tyre on bone {tyre.BoneIndex}: vertex {vertex} lies outside its bound.");
            }
        }
    }

    private static Vector3[] ResolveContacts(Game game, ModelInstance instance)
    {
        var contacts = new Vector3[4];
        Assert.True(new WheelContactPoints().TryGetContacts(instance, game.AssetStore.LoadContext, contacts), "the dozer must resolve four tyre contacts.");

        return contacts;
    }

    private static void WithLoadedGame(Action<Game> body)
    {
        var scratchRoot = Path.Combine(Path.GetTempPath(), "opencode", "r3-g8-wheel-tyre-model", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratchRoot);

        try
        {
            var payloadDir = StagePayload(Path.Combine(scratchRoot, "payload"));
            var package = Path.Combine(scratchRoot, "package");

            Convert(payloadDir, package, withRules: false);

            var userRoot = Path.Combine(scratchRoot, "user");
            Directory.CreateDirectory(userRoot);

            using var game = new Game(
                InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
                preferredBackend: null,
                new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = userRoot },
                window: null);

            game.LoadMap(package, [], GameType.SinglePlayer);
            body(game);
        }
        finally
        {
            Directory.Delete(scratchRoot, recursive: true);
        }
    }

    private static GameObject StartDrawable(Game game, string definitionName)
    {
        var player = game.Scene3D.LocalPlayer ?? game.Scene3D.Players[0];
        player.DisableAI();

        var definition = game.AssetStore.ObjectDefinitions.GetByName(definitionName);
        Assert.NotNull(definition);

        var drawable = game.Scene3D.GameObjects.CreateObject(definition!, player);
        var startZ = game.TerrainLogic.GetGroundHeight(550f * S, 150f * S);
        drawable.SetTranslation(new Vector3(550f * S, 150f * S, startZ));

        game.VictorySystem.ConditionRule = new NeverDefeatedVictoryConditionRule();
        game.StartRun();
        game.EnableFixedLogicTimestep();

        while (game.Scene2D.WndWindowManager.OpenWindowCount > 0)
        {
            game.Scene2D.WndWindowManager.PopWindow();
        }

        for (var frame = 0; frame < 5; frame++)
        {
            Step(game, drawable);
        }

        return drawable;
    }

    /// <summary>One logic frame and one render, with the camera framing the object as the tyre recorder does.</summary>
    private static void Step(Game game, GameObject drawable)
    {
        game.Update(Array.Empty<InputMessage>());

        var position = drawable.Translation;
        var eye = new Vector3(position.X - (40f * S), position.Y - (50f * S), position.Z + (45f * S));
        var look = new Vector3(position.X, position.Y - (6f * S), position.Z - (3f * S));
        game.Scene3D.Camera.SetLookAt(eye, look, Vector3.UnitZ);
        game.Panel.EnsureFrame(new Rectangle(0, 0, 1280, 800));
        game.Render();
    }

    private static ModelInstance? FirstW3dModelInstance(GameObject gameObject)
    {
        if (gameObject.Client is not Drawable drawable)
        {
            return null;
        }

        foreach (var module in drawable.DrawModules)
        {
            if (module is W3dModelDraw w3dModule)
            {
                return w3dModule.ActiveModelInstanceOrNull;
            }
        }

        return null;
    }

    // ------------------------------------------------------------------
    // Fixture helpers (copied from WheelContactPointsTests).
    // ------------------------------------------------------------------

    private static string StagePayload(string payloadDir)
    {
        var diagnostics = new GeoDiagnosticBag();
        var writer = GeneratedMapPayloadWriter.Create(payloadDir, [], diagnostics);
        Assert.NotNull(writer);
        Assert.False(diagnostics.HasErrors);

        var palette = new MaterialPalette(["grass", "dirt"]);
        var descriptors = new List<PayloadChunkDescriptor>();

        for (var cy = 0; cy < 2; cy++)
        {
            for (var cx = 0; cx < 2; cx++)
            {
                var heights = new float[ChunkLayout.StoredPointsPerChunkAxis * ChunkLayout.StoredPointsPerChunkAxis];

                for (var sy = 0; sy < ChunkLayout.StoredPointsPerChunkAxis; sy++)
                {
                    for (var sx = 0; sx < ChunkLayout.StoredPointsPerChunkAxis; sx++)
                    {
                        heights[(sy * ChunkLayout.StoredPointsPerChunkAxis) + sx] =
                            PayloadHeight((cx * ChunkLayout.IntervalsPerChunk) + sx - 1, (cy * ChunkLayout.IntervalsPerChunk) + sy - 1);
                    }
                }

                var terrain = writer.WriteTerrain(new TerrainChunk(cx, cy, heights));
                var materials = writer.WriteMaterial(new MaterialChunk(cx, cy, palette, new byte[ChunkLayout.PointsPerChunkAxis * ChunkLayout.PointsPerChunkAxis]));
                var masks = writer.WriteMask(new TerrainMaskChunk(cx, cy, new byte[ChunkLayout.PointsPerChunkAxis * ChunkLayout.PointsPerChunkAxis]));
                Assert.NotNull(terrain);
                Assert.NotNull(materials);
                Assert.NotNull(masks);

                descriptors.Add(new PayloadChunkDescriptor(cx, cy, terrain!, materials!, masks!, null));
            }
        }

        // One straight two-point bridge line crossing the gorge, in payload game units.
        var bridgeEndpoints = new (double X, double Y)[] { (550d, 300d), (550d, 1000d) };
        var features = new List<GeneratedFeature>
        {
            new(
                GeneratedFeatureKind.Annotation,
                new GeoLineString([new GeoPosition(new Vector2d(bridgeEndpoints[0].X, bridgeEndpoints[0].Y)), new GeoPosition(new Vector2d(bridgeEndpoints[1].X, bridgeEndpoints[1].Y))]),
                "vectors",
                "bridge-a",
                "vectors/bridge-a#0",
                -1),
        };

        var transform = new GeospatialMapTransform(
            [CoordinateSystemId.Wgs84],
            CoordinateSystemId.Utm(31, northernHemisphere: true),
            new Vector2d(500000d, 6000000d),
            metersPerGameUnit: 1d,
            verticalDatum: "EGM96",
            verticalOriginMeters: 0d,
            verticalExaggeration: 1d);
        var grid = new PayloadGridDefinition(
            2,
            2,
            transform,
            new GeoPolygon(new GeoRing(
            [
                new GeoPosition(new Vector2d(500000d, 6000000d)),
                new GeoPosition(new Vector2d(512560d, 6000000d)),
                new GeoPosition(new Vector2d(512560d, 6012560d)),
                new GeoPosition(new Vector2d(500000d, 6012560d)),
                new GeoPosition(new Vector2d(500000d, 6000000d)),
            ])),
            null,
            new SlopeThresholds(45d, 15d));
        var metadata = new GeneratedMapPayloadMetadata(grid, palette, features, new string('7', 64), [], descriptors);
        var payloadSha256Hex = writer.WriteMetadata(metadata);
        Assert.NotNull(payloadSha256Hex);

        var report = new GeneratedMapPayloadReport(
            [new PayloadDiagnostic("GEO-VAL-001", GeoStage.Validate, GeoSeverity.Info, "Control points matched.")],
            new PayloadTerrainGenerationSummary(SamplingSummary(), 0, 0, 0),
            new PayloadMaskGenerationSummary(45d, 15d, 1d, 4, 0, 0, 0, 0, 0, 0, 0, 0),
            new PayloadFeatureGenerationSummary(
                features.Count,
                [.. Enum.GetValues<GeneratedFeatureKind>().Select(kind => new PayloadFeatureKindCount(kind, features.Count(feature => feature.Kind == kind)))]),
            [new PayloadValidationCheck("payload", "chunk-inventory", PayloadValidationStatus.Passed, message: "Inventory complete.")],
            payloadSha256Hex);
        Assert.True(writer.WriteReport(report));
        Assert.True(writer.TryCommit());

        return payloadDir;
    }

    private static float PayloadHeight(long latticeX, long latticeY)
    {
        // Plane terrain with a north-south gorge strip the bridge crosses.
        var gorge = Math.Abs(latticeY - 64) < 4 ? -80f : 0f;

        return 1000f + (1.25f * latticeX) + (0.5f * latticeY) + gorge;
    }

    private static PayloadSamplingSummary SamplingSummary()
    {
        return new PayloadSamplingSummary(
            0,
            0,
            0,
            0,
            [.. Enum.GetValues<SampleKernel>().Select(kernel => new PayloadKernelSampleCount(kernel, 0))],
            new PayloadObservedRanges(
                gsdRatioX: new PayloadObservedRange(0.98d, 1.02d),
                gsdRatioY: new PayloadObservedRange(0.97d, 1.03d)));
    }

    private static void Convert(string payloadDir, string packageDir, bool withRules)
    {
        var diagnostics = new GeoDiagnosticBag();
        using var reader = GeneratedMapPayloadReader.Open(payloadDir, diagnostics);
        Assert.NotNull(reader);
        Assert.False(diagnostics.HasErrors);

        var textureMap = PreviewTextureMap.FromJson(
            """{"grass":"GrassType1","dirt":"DirtMediumType1"}""",
            new FixedTerrainTextureCatalog(["GrassType1", "DirtMediumType1"]),
            new GeoDiagnosticBag());
        Assert.NotNull(textureMap);

        var result = GeneratedMapPackageConverter.Convert(
            reader!,
            "r3-g8-wheel-tyre-model",
            packageDir,
            textureMap,
            bridgeRules: withRules ? [new BridgeRule("vectors")] : null);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
    }

    private sealed class FixedTerrainTextureCatalog(string[] names) : ITerrainTextureCatalog
    {
        public IReadOnlyCollection<string> TerrainTextureNames => names;
    }
}
