using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Map;
using Panopticon.Graphics;
using Panopticon.Logic.Map;
using Panopticon.Mathematics;
using Panopticon.Tests.Data;
using Panopticon.Tools.GeoImport;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>Reports roof and wall luminance against the untextured package instead of gating roof brightness.</summary>
internal static class SedanBuildingTexturesProofFlow
{
    private const string ImageryCache = "/mnt/pit2/panopticon/geo-proof/r5-g15-building-textures-v1/imagery-cache";
    private const string WaterSource = "sedan-proof-water";
    private const string BridgeSource = "sedan-proof-bridges";
    private const string RoadSource = "sedan-proof-roads";
    private const string RoadTemplateAttribute = "roadTemplate";
    private const int TextureSize = 1024;
    private const int RgbaBytes = TextureSize * TextureSize * 4;
    private const int FrameSize = 1600;
    private const int WaterSplatPixels = 2;
    private const int BuildingDilationRadius = 2;
    private const int SurfaceErosionRadius = 2;
    private const long MinimumChangedPixels = 2000;
    private const double MinimumOnBuildingShare = 0.90;

    // Proof distances are authored in legacy game units; scale to meters at the runtime call sites.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    private static readonly string[] TextureNames =
    [
        "wall_brick.rgba8",
        "wall_plaster.rgba8",
        "roof_slate.rgba8",
        "roof_clay.rgba8",
    ];

    private static readonly IReadOnlyDictionary<string, string> PinnedInputs = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Path.Combine(SedanBuildingTexturesProofFactAttribute.ShowcaseRoot, "manifest-showcase.json")] = "d60065ce84411cde96dbc79b21aed5eab0401225a5d15ea7f8bace6cb3ff41db",
        [Path.Combine(SedanBuildingTexturesProofFactAttribute.ShowcaseRoot, "textures-roads.json")] = "8dcbe5f15307e4105f14d3d84f40ac5d6e4fda51caa8730a241456d145883b96",
        [Path.Combine(SedanBuildingTexturesProofFactAttribute.MaterialDirectory, "materials.json")] = "e17d29b6239ffc1801ba2efed5c86431410e328c757976664d8bffe513951ece",
        [Path.Combine(SedanBuildingTexturesProofFactAttribute.MaterialDirectory, "LICENSES.md")] = "024979117aac10c9247e60cdec87d46ec34c9b30eac0b29b48253aa9d0769c25",
        [Path.Combine(SedanBuildingTexturesProofFactAttribute.MaterialDirectory, "Bricks097_basecolor.jpg")] = "5696a29a9f43efa2b3ca3bbc7ba3105a2a72a3343a1eceeaa76400cdef461af7",
        [Path.Combine(SedanBuildingTexturesProofFactAttribute.MaterialDirectory, "Plaster001_basecolor.jpg")] = "8cac8b7439bdd8d4695c64302c8f1f57af5ecff57c4754d0f04601bd0eb80ce5",
        [Path.Combine(SedanBuildingTexturesProofFactAttribute.MaterialDirectory, "RoofingTiles003_basecolor.jpg")] = "c521e33828696dfc678f7720784e982457bdf96e9dd12186cf24a74d72e3ee52",
        [Path.Combine(SedanBuildingTexturesProofFactAttribute.MaterialDirectory, "RoofingTiles013A_basecolor.jpg")] = "bcf5575b8ec1417f61e39d974b41d7f4c32b8e6ae642613b93620c0235ab23bb",
    };

    public static void Run()
    {
        var run = Environment.GetEnvironmentVariable(SedanBuildingTexturesProofFactAttribute.OutputVariable)!.Trim();
        Assert.False(Directory.Exists(run) && Directory.EnumerateFileSystemEntries(run).Any(), $"Refusing to reuse a non-empty run directory: {run}");
        var receipts = Path.Combine(run, "receipts");
        Directory.CreateDirectory(receipts);
        var inputHashes = VerifyInputs();

        var payload = Path.Combine(run, "payload");
        var plain = Path.Combine(run, "package-plain");
        var textured = Path.Combine(run, "package-textured");
        var output = new List<string>
        {
            RunCli(["import", "--manifest", Path.Combine(SedanBuildingTexturesProofFactAttribute.ShowcaseRoot, "manifest-showcase.json"), "--out", payload, "--imagery-cache", ImageryCache]),
            RunCli(PackageArguments(payload, plain)),
            RunCli(PackageArguments(payload, textured).Concat(["--building-textures", SedanBuildingTexturesProofFactAttribute.MaterialDirectory]).ToArray()),
        };
        File.WriteAllText(Path.Combine(receipts, "cli.txt"), string.Concat(output));

        var baselineMembers = Members(SedanBuildingTexturesProofFactAttribute.BaselinePackage);
        var plainMembers = Members(plain);
        AssertBaselineIdentity(baselineMembers, plainMembers);
        var texturedMembers = Members(textured);
        var delta = AssertTextureOnlyDelta(plainMembers, texturedMembers, plain, textured);
        var plainModel = new PackageReader(plain).Read();
        var texturedModel = new PackageReader(textured).Read();
        var modelSummary = AssertModels(plainModel, texturedModel);
        var resaveIdentical = AssertResave(texturedModel, textured, Path.Combine(run, "package-resaved"));
        WritePackageReceipt(receipts, inputHashes, baselineMembers, delta, modelSummary, texturedModel, resaveIdentical);
        var frames = Path.Combine(run, "frames");
        var user = Path.Combine(run, "user");
        Directory.CreateDirectory(frames);
        Directory.CreateDirectory(user);
        var shots = SelectShots(((BuildingLayerSet)texturedModel.Buildings!).Buildings);
        var renderResult = CaptureInstalled(frames, user, plain, textured, texturedModel, shots);
        WriteJson(Path.Combine(receipts, "renders.json"), renderResult.Receipt);
        Assert.Equal(4, renderResult.TexturedTextureCount);
    }

    private static CameraShot[] SelectShots(IReadOnlyList<GeneratedBuilding> buildings)
    {
        var details = buildings.SelectMany(building => building.Parts.Select(part =>
        {
            var polygon = Assert.IsType<VectorPolygonGeometry>(part.Footprint);
            var points = polygon.OuterRing.Positions;
            Assert.NotEmpty(points);
            var minX = points.Min(point => point.X);
            var maxX = points.Max(point => point.X);
            var minY = points.Min(point => point.Y);
            var maxY = points.Max(point => point.Y);
            var area = Math.Abs(points.Select((point, index) =>
            {
                var next = points[(index + 1) % points.Count];
                return (point.X * next.Y) - (next.X * point.Y);
            }).Sum()) / 2d;
            return new DetailTarget(
                building,
                part,
                polygon,
                area,
                points.Average(point => point.X),
                points.Average(point => point.Y),
                Math.Max(maxX - minX, maxY - minY));
        })).ToArray();

        DetailTarget Largest(Func<DetailTarget, bool> predicate) =>
            details.Where(predicate)
                .OrderByDescending(target => target.Area)
                .ThenBy(target => target.Building.FeatureId, StringComparer.Ordinal)
                .ThenBy(target => target.Part.PartStableId, StringComparer.Ordinal)
                .First();

        var slate = Largest(target => target.Building.RoofRule == "Gabled");
        var clay = Largest(target => target.Building.RoofRule == "Gabled" && target.Building.MaterialVariant is 1 or 3);
        var walls = Largest(target => target.Building.HeightMeters >= 15 && target.Building.MaterialVariant is 1 or 3);
        var streetBrick = Largest(target => target.Building.FeatureId == "BATIMENT0000002275657432");
        Assert.Equal("BATIMENT0000002275657211", slate.Building.FeatureId);
        Assert.Equal("BATIMENT0000002275657458", clay.Building.FeatureId);
        Assert.Equal("BATIMENT0000002275658576", walls.Building.FeatureId);
        Assert.Equal("Gabled", streetBrick.Building.RoofRule);
        Assert.Contains(streetBrick.Building.MaterialVariant, new[] { 1, 3 });
        Assert.Equal(13d, streetBrick.Building.HeightMeters);

        return
        [
            new CameraShot("aerial", 4500f, -0.6283f, new Vector2(1804.462f, 1804.4622f), null, null),
            new CameraShot("town-closeup", 700f, null, new Vector2(1580f, 600f), null, null),
            Detail("detail-slate", slate),
            Detail("detail-clay", clay),
            Detail("detail-walls", walls),
            new CameraShot("street-brick", 70f, MathF.PI / 5f, new Vector2(2100f, 580f), streetBrick.Building.FeatureId, streetBrick),
        ];
    }

    private static CameraShot Detail(string name, DetailTarget target) =>
        new(name, Math.Clamp((float)(target.Extent * 0.7d), 260f, 450f), null,
            new Vector2((float)target.CentreX, (float)target.CentreY), target.Building.FeatureId, target);

    private static InstalledRenderResult CaptureInstalled(
        string frames,
        string user,
        string plain,
        string textured,
        MapInterchange texturedModel,
        CameraShot[] shots)
    {
        using var game = new Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = user },
            window: null);
        var plainCaptures = new List<Capture>();

        game.LoadMap(plain, [], GameType.SinglePlayer);
        Assert.Equal(0, BoundTextureCount(game));
        foreach (var shot in shots)
        {
            plainCaptures.Add(Shoot(game, shot, Path.Combine(frames, $"{shot.Name}-plain.png")));
        }

        game.LoadMap(textured, [], GameType.SinglePlayer);
        var texturedTextureCount = BoundTextureCount(game);
        var shotResults = new List<object>();
        var triggers = MapFile.FromInterchange(texturedModel).PolygonTriggers!.Triggers
            .Where(trigger => trigger.IsWater).ToArray();
        var manualProjectionResults = new List<bool>();
        for (var index = 0; index < shots.Length; index++)
        {
            var shot = shots[index];
            var capture = Shoot(game, shot, Path.Combine(frames, $"{shot.Name}-textured.png"));
            AssertSameCamera(plainCaptures[index].ViewProjection, capture.ViewProjection, shot.Name);
            var classes = SedanBuildingTexturesProofSurfaces.Classify(
                ((BuildingLayerSet)texturedModel.Buildings!).MeshChunks,
                game.Scene3D.Camera.ViewProjection,
                game.Scene3D.Camera.WorldToScreenPoint,
                out var manualProjectionAgrees);
            manualProjectionResults.Add(manualProjectionAgrees);
            var water = WaterSurface(game, triggers);
            var buildingMask = DilateBuildingMask(classes);
            var difference = Compare(plainCaptures[index].Pixels, capture.Pixels, buildingMask, water);
            Assert.True(difference.Changed >= MinimumChangedPixels,
                $"{shot.Name}: changed only {difference.Changed} counted pixels (minimum {MinimumChangedPixels}); frames {plainCaptures[index].Path}, {capture.Path}.");
            Assert.True(difference.OnBuildingShare >= MinimumOnBuildingShare,
                $"{shot.Name}: on-building share {difference.OnBuildingShare:P2} is below {MinimumOnBuildingShare:P0}; changed={difference.Changed}, offBuildings={difference.OffBuildings}.");
            var plainSurface = MeasureSurfaces(plainCaptures[index].Pixels, classes);
            var texturedSurface = MeasureSurfaces(capture.Pixels, classes);
            var surfacePath = Path.Combine(frames, $"{shot.Name}-surface-classes.png");
            var gatePath = Path.Combine(frames, $"{shot.Name}-gate-masks.png");
            WriteSurfaceDiagnostic(surfacePath, capture.Pixels, classes);
            WriteGateDiagnostic(gatePath, capture.Pixels, plainCaptures[index].Pixels, buildingMask, water);
            var focusBounds = FocusBounds(game, shot, shots.Single(item => item.Name == "detail-walls").Target!);
            shotResults.Add(new
            {
                name = shot.Name,
                height = shot.Height,
                pitch = shot.Pitch,
                lookAt = new { x = shot.LookAt.X, y = shot.LookAt.Y },
                targetFeatureId = shot.TargetFeatureId,
                plain = new { path = plainCaptures[index].Path, sha256 = plainCaptures[index].Sha256 },
                textured = new { path = capture.Path, sha256 = capture.Sha256 },
                focusBounds,
                surfaces = new
                {
                    plain = SurfaceReceipt(plainSurface),
                    textured = SurfaceReceipt(texturedSurface),
                },
                difference = new
                {
                    changed = difference.Changed,
                    onBuildings = difference.OnBuildings,
                    onBuildingShare = difference.OnBuildingShare,
                    waterExcluded = difference.WaterExcluded,
                    offBuildings = difference.OffBuildings,
                },
                diagnosticFrames = new { surfaceClasses = surfacePath, gateMasks = gatePath },
            });
        }

        return new InstalledRenderResult(new
        {
            frameSize = FrameSize,
            packages = new { plain = Path.GetFullPath(plain), textured = Path.GetFullPath(textured) },
            rendererTextures = new { plain = 0, textured = texturedTextureCount },
            gates = new
            {
                minimumChangedPixels = MinimumChangedPixels,
                minimumOnBuildingShare = MinimumOnBuildingShare,
                buildingMaskDilationRadiusPixels = BuildingDilationRadius,
                waterMaskSplatHalfSizePixels = WaterSplatPixels,
                surfaceClassErosionRadiusPixels = SurfaceErosionRadius,
                roofLuminance = "report-only",
                roofLuminanceReason = "Untinted R3-01 base colours render under the engine's object lighting; the slate map averages 0.20 sRGB and the R3-01 reference shows slate roofs near 0.07 luminance, so dark roofs are the intended look and luminance is reported, not gated.",
            },
            shots = shotResults,
            manualProjectionAgrees = manualProjectionResults,
        }, texturedTextureCount);
    }

    private static bool[] WaterSurface(Game game, PolygonTrigger[] triggers)
    {
        var camera = game.Scene3D.Camera;
        var mask = new bool[FrameSize * FrameSize];
        foreach (var trigger in triggers)
        {
            var z = trigger.Points.Select(point => point.Z).Distinct().Single();
            // Trigger points are runtime meters; the step is one legacy game unit.
            for (var x = (float)trigger.Points.Min(point => point.X); x <= trigger.Points.Max(point => point.X); x += 1f * S)
            {
                for (var y = (float)trigger.Points.Min(point => point.Y); y <= trigger.Points.Max(point => point.Y); y += 1f * S)
                {
                    var position = new Vector2(x, y);
                    if (!Contains(trigger, position))
                    {
                        continue;
                    }

                    var screen = camera.WorldToScreenPoint(new Vector3(position, z));
                    if (screen.Z is < 0 or > 1)
                    {
                        continue;
                    }

                    Splat(mask, (int)MathF.Round(screen.X), (int)MathF.Round(screen.Y), WaterSplatPixels);
                }
            }
        }

        return mask;
    }

    private static bool Contains(PolygonTrigger trigger, Vector2 point)
    {
        var inside = false;
        var points = trigger.Points;
        for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
        {
            var a = points[i];
            var b = points[j];
            if ((a.Y > point.Y) != (b.Y > point.Y)
                && point.X < ((float)(b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y)) + a.X)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static void Splat(bool[] mask, int x, int y, int half)
    {
        if (x < -half || y < -half || x >= FrameSize + half || y >= FrameSize + half)
        {
            return;
        }

        for (var row = Math.Max(0, y - half); row <= Math.Min(FrameSize - 1, y + half); row++)
        {
            for (var column = Math.Max(0, x - half); column <= Math.Min(FrameSize - 1, x + half); column++)
            {
                mask[(row * FrameSize) + column] = true;
            }
        }
    }

    private static bool[] DilateBuildingMask(byte[] classes)
    {
        var mask = new bool[classes.Length];
        for (var pixel = 0; pixel < classes.Length; pixel++)
        {
            if (classes[pixel] == 0)
            {
                continue;
            }

            var x = pixel % FrameSize;
            var y = pixel / FrameSize;
            for (var row = Math.Max(0, y - BuildingDilationRadius); row <= Math.Min(FrameSize - 1, y + BuildingDilationRadius); row++)
            {
                for (var column = Math.Max(0, x - BuildingDilationRadius); column <= Math.Min(FrameSize - 1, x + BuildingDilationRadius); column++)
                {
                    mask[(row * FrameSize) + column] = true;
                }
            }
        }

        return mask;
    }

    private static DifferenceResult Compare(byte[] plain, byte[] textured, bool[] buildingMask, bool[] waterMask)
    {
        long changed = 0;
        long onBuildings = 0;
        long waterExcluded = 0;
        for (var pixel = 0; pixel < buildingMask.Length; pixel++)
        {
            var offset = pixel * 4;
            if (plain[offset] == textured[offset] && plain[offset + 1] == textured[offset + 1] && plain[offset + 2] == textured[offset + 2])
            {
                continue;
            }

            if (!buildingMask[pixel] && waterMask[pixel])
            {
                waterExcluded++;
                continue;
            }

            changed++;
            if (buildingMask[pixel])
            {
                onBuildings++;
            }
        }

        var offBuildings = changed - onBuildings;
        return new DifferenceResult(changed, onBuildings, offBuildings, waterExcluded, changed == 0 ? 0d : (double)onBuildings / changed);
    }

    private static SurfaceStats MeasureSurfaces(byte[] pixels, byte[] classes)
    {
        long roofPixels = 0;
        long wallPixels = 0;
        long nearBlackRoofPixels = 0;
        double roofLuminance = 0;
        double wallLuminance = 0;
        for (var y = SurfaceErosionRadius; y < FrameSize - SurfaceErosionRadius; y++)
        {
            for (var x = SurfaceErosionRadius; x < FrameSize - SurfaceErosionRadius; x++)
            {
                var pixel = (y * FrameSize) + x;
                var category = classes[pixel];
                if (category == 0 || !SameClassNeighborhood(classes, x, y, category))
                {
                    continue;
                }

                var offset = pixel * 4;
                var luminance = ((0.2126 * pixels[offset]) + (0.7152 * pixels[offset + 1]) + (0.0722 * pixels[offset + 2])) / 255d;
                if (category == 2)
                {
                    roofPixels++;
                    roofLuminance += luminance;
                    if (luminance < 0.08)
                    {
                        nearBlackRoofPixels++;
                    }
                }
                else
                {
                    wallPixels++;
                    wallLuminance += luminance;
                }
            }
        }

        return new SurfaceStats(
            roofPixels,
            roofPixels == 0 ? 0 : roofLuminance / roofPixels,
            roofPixels == 0 ? 0 : (double)nearBlackRoofPixels / roofPixels,
            wallPixels,
            wallPixels == 0 ? 0 : wallLuminance / wallPixels);
    }

    private static bool SameClassNeighborhood(byte[] classes, int x, int y, byte category)
    {
        for (var row = y - SurfaceErosionRadius; row <= y + SurfaceErosionRadius; row++)
        {
            for (var column = x - SurfaceErosionRadius; column <= x + SurfaceErosionRadius; column++)
            {
                if (classes[(row * FrameSize) + column] != category)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static object SurfaceReceipt(SurfaceStats stats) => new
    {
        roof = new { pixels = stats.RoofPixels, meanLuminance = stats.RoofMeanLuminance, nearBlackShare = stats.RoofNearBlackShare },
        wall = new { pixels = stats.WallPixels, meanLuminance = stats.WallMeanLuminance },
    };

    private static void WriteSurfaceDiagnostic(string path, byte[] pixels, byte[] classes)
    {
        using var image = Image.LoadPixelData<Bgra32>(pixels, FrameSize, FrameSize);
        image.Mutate(context => context.Brightness(0.35f));
        image.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < FrameSize; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (var x = 0; x < FrameSize; x++)
                {
                    var category = classes[(y * FrameSize) + x];
                    if (category == 1)
                    {
                        row[x] = new Bgra32(255, 140, 0, 255);
                    }
                    else if (category == 2)
                    {
                        row[x] = new Bgra32(70, 130, 255, 255);
                    }
                }
            }
        });
        image.SaveAsPng(path);
    }

    private static void WriteGateDiagnostic(string path, byte[] textured, byte[] plain, bool[] buildingMask, bool[] waterMask)
    {
        using var image = Image.LoadPixelData<Bgra32>(textured, FrameSize, FrameSize);
        image.Mutate(context => context.Brightness(0.35f));
        image.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < FrameSize; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (var x = 0; x < FrameSize; x++)
                {
                    var pixel = (y * FrameSize) + x;
                    var offset = pixel * 4;
                    if (plain[offset] == textured[offset] && plain[offset + 1] == textured[offset + 1] && plain[offset + 2] == textured[offset + 2])
                    {
                        continue;
                    }

                    if (buildingMask[pixel])
                    {
                        row[x] = new Bgra32(60, 220, 60, 255);
                    }
                    else if (waterMask[pixel])
                    {
                        row[x] = new Bgra32(0, 220, 220, 255);
                    }
                    else
                    {
                        row[x] = new Bgra32(255, 40, 40, 255);
                    }
                }
            }
        });
        image.SaveAsPng(path);
    }

    private static int BoundTextureCount(Game game)
    {
        var renderer = typeof(Game).GetField("_generatedBuildingRenderer", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(game);
        Assert.NotNull(renderer);
        var property = renderer.GetType().GetProperty("BoundTextureCount", BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (int)property.GetValue(renderer)!;
    }

    private static Capture Shoot(Game game, CameraShot shot, string path)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            var view = game.Scene3D.TacticalView;
            view.InitHeightForMap();
            view.SetAngleAndPitchToDefault();
            view.SnapHeightAboveGround(shot.Height * S);
            if (shot.Pitch is { } pitch)
            {
                view.SetPitch(pitch);
            }

            view.LookAt(new Vector3(shot.LookAt * S, 0f));
            for (var frame = 0; frame < 3; frame++)
            {
                game.Panel.EnsureFrame(new Panopticon.Mathematics.Rectangle(0, 0, FrameSize, FrameSize));
                game.Render();
            }
        }

        var framebuffer = game.Panel.Framebuffer.ColorTargets[0].Target;
        var pixels = FrameCapturer.Capture(game.GraphicsDevice, framebuffer).PixelData;
        FrameCapturer.CaptureToPng(game.GraphicsDevice, framebuffer, path);
        return new Capture(path, Sha256(File.ReadAllBytes(path)), pixels, game.Scene3D.Camera.ViewProjection);
    }

    private static object FocusBounds(Game game, CameraShot shot, DetailTarget walls)
    {
        // Points are package geometry in legacy game units; the camera and the terrain take meters.
        Vector3 ToWorld(Vector3 point) => new(point.X * S, point.Y * S, point.Z * S);
        float GroundHeight(Vector2 point) => game.TerrainLogic.GetGroundHeight(point.X * S, point.Y * S) / S;
        var points = new List<Vector3>();
        if (shot.Name == "aerial")
        {
            var centre = new Vector2(1580f, 600f);
            var offsets = new[] { new Vector2(-150, -150), new Vector2(0, -150), new Vector2(150, -150),
                new Vector2(150, 0), new Vector2(150, 150), new Vector2(0, 150), new Vector2(-150, 150),
                new Vector2(-150, 0), Vector2.Zero };
            points.AddRange(offsets.Select(offset =>
            {
                var position = centre + offset;
                return new Vector3(position, GroundHeight(position));
            }));
        }
        else
        {
            var target = shot.Name == "town-closeup" ? walls : shot.Target!;
            foreach (var point in target.Polygon.OuterRing.Positions)
            {
                points.Add(new Vector3((float)point.X, (float)point.Y, (float)target.Building.BaseZ));
                points.Add(new Vector3((float)point.X, (float)point.Y, (float)target.Building.EaveZ));
            }
        }

        var projected = points.Select(point => game.Scene3D.Camera.WorldToScreenPoint(ToWorld(point))).ToArray();
        Assert.NotEmpty(projected);
        var x0 = Math.Clamp((int)MathF.Floor(projected.Min(point => point.X)), 0, FrameSize - 1);
        var y0 = Math.Clamp((int)MathF.Floor(projected.Min(point => point.Y)), 0, FrameSize - 1);
        var x1 = Math.Clamp((int)MathF.Ceiling(projected.Max(point => point.X)), 0, FrameSize - 1);
        var y1 = Math.Clamp((int)MathF.Ceiling(projected.Max(point => point.Y)), 0, FrameSize - 1);
        Assert.True(x1 >= x0 && y1 >= y0, $"{shot.Name}: focus bounds are empty.");
        return new { x0, y0, x1, y1 };
    }

    private static void AssertSameCamera(Matrix4x4 expected, Matrix4x4 actual, string shot)
    {
        float[] left = [expected.M11, expected.M12, expected.M13, expected.M14, expected.M21, expected.M22, expected.M23, expected.M24, expected.M31, expected.M32, expected.M33, expected.M34, expected.M41, expected.M42, expected.M43, expected.M44];
        float[] right = [actual.M11, actual.M12, actual.M13, actual.M14, actual.M21, actual.M22, actual.M23, actual.M24, actual.M31, actual.M32, actual.M33, actual.M34, actual.M41, actual.M42, actual.M43, actual.M44];
        for (var index = 0; index < left.Length; index++)
        {
            var tolerance = 1e-4f * MathF.Max(1f, MathF.Abs(left[index]));
            Assert.True(MathF.Abs(left[index] - right[index]) <= tolerance,
                $"{shot}: camera element {index} moved from {left[index]} to {right[index]} (tolerance {tolerance}).");
        }
    }

    private static string[] PackageArguments(string payload, string package) =>
    [
        "package", "--payload", payload, "--textures", Path.Combine(SedanBuildingTexturesProofFactAttribute.ShowcaseRoot, "textures-roads.json"),
        "--out", package, "--name", "sedan-showcase", "--water-source", WaterSource, "--bridge-source", BridgeSource,
        "--road-source", RoadSource, "--road-template-attribute", RoadTemplateAttribute,
    ];

    private static Dictionary<string, string> VerifyInputs()
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (path, expected) in PinnedInputs)
        {
            var actual = Sha256(File.ReadAllBytes(path));
            Assert.True(expected == actual, $"Pinned input digest differs: {Path.GetFileName(path)} expected {expected}, actual {actual}");
            hashes[path] = actual;
        }

        return hashes;
    }

    private static void AssertBaselineIdentity(SortedDictionary<string, string> baseline, SortedDictionary<string, string> plain)
    {
        var differences = baseline.Keys.Union(plain.Keys, StringComparer.Ordinal)
            .Where(path => !baseline.TryGetValue(path, out var a) || !plain.TryGetValue(path, out var b) || a != b)
            .Order(StringComparer.Ordinal)
            .Take(10)
            .ToArray();
        Assert.True(differences.Length == 0, $"Plain package differs from frozen baseline: {string.Join(", ", differences)}");
        Assert.Equal(52, baseline.Count);
    }

    private static DeltaSummary AssertTextureOnlyDelta(
        SortedDictionary<string, string> plain,
        SortedDictionary<string, string> textured,
        string plainPath,
        string texturedPath)
    {
        var changed = plain.Keys.Intersect(textured.Keys, StringComparer.Ordinal)
            .Where(path => plain[path] != textured[path])
            .Order(StringComparer.Ordinal).ToArray();
        var added = textured.Keys.Except(plain.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var removed = plain.Keys.Except(textured.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var expectedChanged = plain.Keys.Where(path => path == "manifest.json" || path.StartsWith("buildings/chunk-", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        var expectedAdded = textured.Keys.Where(path => path.StartsWith("buildings/textures/", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();

        Assert.Empty(removed);
        Assert.Equal(expectedChanged, changed);
        Assert.Equal(expectedAdded, added);
        Assert.Equal(5, added.Length);
        Assert.DoesNotContain(changed, path => path == "buildings/buildings.json"
            || path.StartsWith("layers/", StringComparison.Ordinal)
            || path.StartsWith("retained/", StringComparison.Ordinal)
            || path.StartsWith("vectors/", StringComparison.Ordinal)
            || path.StartsWith("companions/", StringComparison.Ordinal));

        var plainManifest = JsonNode.Parse(File.ReadAllText(Path.Combine(plainPath, "manifest.json")))!.AsObject();
        var texturedManifest = JsonNode.Parse(File.ReadAllText(Path.Combine(texturedPath, "manifest.json")))!.AsObject();
        var plainBuildings = plainManifest["buildings"]!.DeepClone().AsObject();
        var texturedBuildings = texturedManifest["buildings"]!.DeepClone().AsObject();
        plainManifest.Remove("buildings");
        texturedManifest.Remove("buildings");
        Assert.Equal(SerializeNode(plainManifest), SerializeNode(texturedManifest));
        StripTextureMetadata(plainBuildings);
        StripTextureMetadata(texturedBuildings);
        Assert.Equal(SerializeNode(plainBuildings), SerializeNode(texturedBuildings));
        return new DeltaSummary(added, changed, removed);
    }

    private static void StripTextureMetadata(JsonObject buildings)
    {
        buildings.Remove("textures");
        buildings.Remove("textureBindings");
        if (buildings["meshChunks"] is JsonArray meshes)
        {
            foreach (var mesh in meshes.OfType<JsonObject>())
            {
                mesh.Remove("byteLength");
                mesh.Remove("sha256");
            }
        }
    }

    private static ModelSummary AssertModels(
        Panopticon.Content.Importing.Maps.MapInterchange plain,
        Panopticon.Content.Importing.Maps.MapInterchange textured)
    {
        var plainBuildings = Assert.IsType<Panopticon.Content.Importing.Maps.BuildingLayerSet>(plain.Buildings);
        var buildings = Assert.IsType<Panopticon.Content.Importing.Maps.BuildingLayerSet>(textured.Buildings);
        Assert.Null(plainBuildings.Textures);
        var textures = Assert.IsType<Panopticon.Content.Importing.Maps.BuildingTextureSet>(buildings.Textures);
        Assert.Equal(TextureNames.Append("provenance.json"), textures.Files.Select(file => file.Name));
        foreach (var file in textures.Files.Take(4))
        {
            Assert.Equal("rgba8", file.Encoding);
            Assert.Equal(TextureSize, file.Width);
            Assert.Equal(TextureSize, file.Height);
            Assert.Equal(RgbaBytes, file.Bytes.Length);
        }

        var provenanceFile = textures.Files[4];
        Assert.Equal("json", provenanceFile.Encoding);
        Assert.Equal(8, textures.Bindings.Count);
        Assert.Equal(Enumerable.Range(0, 8), textures.Bindings.Select(binding => binding.MaterialVariant).Order());
        var expectedTileSizes = new[] { 2.5, 2.5, 2.5, 2.5, 1.5, 1.0, 1.5, 1.0 };
        foreach (var binding in textures.Bindings)
        {
            Assert.Contains(binding.Texture, TextureNames);
            Assert.Equal(expectedTileSizes[binding.MaterialVariant], binding.TileSizeMeters);
        }

        var eaveVertices = buildings.MeshChunks.SelectMany(chunk => chunk.Segments)
            .Where(segment => segment.MaterialVariant < 4)
            .SelectMany(segment => segment.Vertices)
            .Where(vertex => buildings.Buildings.Any(building => Math.Abs(vertex.Z - building.EaveZ) < 1e-4))
            .ToArray();
        Assert.NotEmpty(eaveVertices);
        Assert.Contains(eaveVertices, vertex => Math.Abs(vertex.V) > 0);

        using var provenance = JsonDocument.Parse(provenanceFile.Bytes);
        var root = provenance.RootElement;
        Assert.Equal("CC0-1.0", root.GetProperty("license").GetString());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("licenseText").GetString()));
        var conversion = root.GetProperty("conversion");
        Assert.Equal(TextureSize, conversion.GetProperty("size").GetInt32());
        Assert.Contains("Lanczos3", conversion.GetProperty("method").GetString(), StringComparison.OrdinalIgnoreCase);
        var provenanceTextures = root.GetProperty("textures").EnumerateArray().ToArray();
        Assert.Equal(4, provenanceTextures.Length);
        var sourceDigests = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["wall_brick.rgba8"] = PinnedInputs[Path.Combine(SedanBuildingTexturesProofFactAttribute.MaterialDirectory, "Bricks097_basecolor.jpg")],
            ["wall_plaster.rgba8"] = PinnedInputs[Path.Combine(SedanBuildingTexturesProofFactAttribute.MaterialDirectory, "Plaster001_basecolor.jpg")],
            ["roof_slate.rgba8"] = PinnedInputs[Path.Combine(SedanBuildingTexturesProofFactAttribute.MaterialDirectory, "RoofingTiles003_basecolor.jpg")],
            ["roof_clay.rgba8"] = PinnedInputs[Path.Combine(SedanBuildingTexturesProofFactAttribute.MaterialDirectory, "RoofingTiles013A_basecolor.jpg")],
        };
        var materialRoles = new Dictionary<string, (string AssetId, double TileMeters, string TextureDigest)>(StringComparer.Ordinal)
        {
            ["wall_brick.rgba8"] = ("Bricks097", 2.5, "3bb1b6362e20a15b489ad2a436e8faf8c55e65ad5e611af9a9f8457231ae3b50"),
            ["wall_plaster.rgba8"] = ("Plaster001", 2.5, "9ba6f02d28c5a50a5a48ffe9ffcd484ada390e7d28fc5a79ef6c1a58fdce4ac6"),
            ["roof_slate.rgba8"] = ("RoofingTiles003", 1.5, "ea1ac27c679e8fd79f0569d8a2ae49574525577572bc913eebc73a74fe140a27"),
            ["roof_clay.rgba8"] = ("RoofingTiles013A", 1.0, "9eb9ff7d7aed8e76b972caff6dc78d9dd3558e52394966d54df2585726206ffb"),
        };
        var textureSummary = provenanceTextures.Select(item =>
        {
            var name = item.GetProperty("name").GetString()!;
            var file = textures.Files.Single(texture => texture.Name == name);
            var sourceDigest = item.GetProperty("sourceSha256").GetString()!;
            var digest = item.GetProperty("sha256").GetString()!;
            var role = materialRoles[name];
            Assert.False(string.IsNullOrWhiteSpace(item.GetProperty("assetId").GetString()));
            Assert.Equal(role.AssetId, item.GetProperty("assetId").GetString());
            Assert.Equal(role.TileMeters, item.GetProperty("sourceTileMeters").GetDouble());
            Assert.Equal(sourceDigests[name], sourceDigest);
            Assert.Equal(Sha256(file.Bytes), digest);
            Assert.Equal(role.TextureDigest, digest);
            return new TextureReceipt(name, role.AssetId, sourceDigest, role.TileMeters, digest);
        }).ToArray();
        var bindingEntries = root.GetProperty("bindings").EnumerateArray().ToArray();
        Assert.Equal(8, bindingEntries.Length);
        foreach (var binding in bindingEntries)
        {
            Assert.Equal(new[] { "materialVariant", "texture", "tileSizeMeters" },
                binding.EnumerateObject().Select(property => property.Name).OrderBy(name => name, StringComparer.Ordinal));
        }

        return new ModelSummary(buildings.Buildings.Count, buildings.MeshChunks.Count,
            buildings.MeshChunks.SelectMany(chunk => chunk.Segments).Sum(segment => segment.Indices.Count / 3),
            textures.Bindings.OrderBy(binding => binding.MaterialVariant).Select(binding => new BindingReceipt(
                binding.MaterialVariant, binding.Texture, binding.TileSizeMeters)).ToArray(),
            root.GetProperty("license").GetString()!,
            new { size = conversion.GetProperty("size").GetInt32(), method = conversion.GetProperty("method").GetString() },
            textureSummary);
    }

    private static bool AssertResave(Panopticon.Content.Importing.Maps.MapInterchange model, string textured, string resaved)
    {
        var result = LegacyMapPackageImporter.Import(model, resaved);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        var original = Members(textured).Where(pair => pair.Key.StartsWith("buildings/", StringComparison.Ordinal))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var saved = Members(resaved).Where(pair => pair.Key.StartsWith("buildings/", StringComparison.Ordinal))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        Assert.Equal(original.OrderBy(pair => pair.Key), saved.OrderBy(pair => pair.Key));
        return true;
    }

    private static void WritePackageReceipt(
        string receipts,
        Dictionary<string, string> inputHashes,
        SortedDictionary<string, string> baseline,
        DeltaSummary delta,
        ModelSummary model,
        Panopticon.Content.Importing.Maps.MapInterchange textured,
        bool resaveIdentical)
    {
        var texturedBuildings = textured.Buildings!;
        WriteJson(Path.Combine(receipts, "packages.json"), new
        {
            inputs = inputHashes.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new { path = pair.Key, sha256 = pair.Value }),
            baselineIdentical = true,
            baselineFileCount = baseline.Count,
            deltaAdded = delta.Added,
            deltaChanged = delta.Changed,
            deltaRemoved = delta.Removed,
            manifestEqualOutsideBuildings = true,
            buildingsMetadataIdentical = true,
            bindings = model.Bindings.Select(binding => new
            {
                materialVariant = binding.MaterialVariant,
                texture = binding.Texture,
                tileSizeMeters = binding.TileSizeMeters,
            }),
            provenance = new
            {
                license = model.License,
                conversion = model.Conversion,
                textures = model.Textures.Select(texture => new
                {
                    name = texture.Name,
                    sourceSha256 = texture.SourceSha256,
                    sha256 = texture.Sha256,
                }),
            },
            resaveIdentical,
            buildingCount = model.BuildingCount,
            meshChunkCount = model.MeshChunkCount,
            triangleCount = model.TriangleCount,
            textureFileCount = texturedBuildings.Textures!.Files.Count,
        });
    }

    private static SortedDictionary<string, string> Members(string package) =>
        new(Directory.EnumerateFiles(package, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(package, path).Replace('\\', '/'), path => Sha256(File.ReadAllBytes(path))),
            StringComparer.Ordinal);

    private static string RunCli(string[] arguments)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exit = GeoImportCli.Run(arguments, output, error, CancellationToken.None);
        Assert.True(exit == 0, $"GeoImport {arguments[0]} exited {exit}: {error}\n{output}");
        return output.ToString() + error;
    }

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string SerializeNode(JsonNode node) => node.ToJsonString(new JsonSerializerOptions { WriteIndented = false });

    private static void WriteJson(string path, object value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));

    private sealed record DeltaSummary(string[] Added, string[] Changed, string[] Removed);

    private sealed record BindingReceipt(int MaterialVariant, string Texture, double TileSizeMeters);

    private sealed record TextureReceipt(string Name, string AssetId, string SourceSha256, double SourceTileMeters, string Sha256);

    private sealed record ModelSummary(int BuildingCount, int MeshChunkCount, int TriangleCount, BindingReceipt[] Bindings, string License, object Conversion, TextureReceipt[] Textures);

    private sealed record DetailTarget(GeneratedBuilding Building, BuildingPart Part, VectorPolygonGeometry Polygon, double Area, double CentreX, double CentreY, double Extent);

    private sealed record CameraShot(string Name, float Height, float? Pitch, Vector2 LookAt, string? TargetFeatureId, DetailTarget? Target);

    private sealed record Capture(string Path, string Sha256, byte[] Pixels, Matrix4x4 ViewProjection);

    private sealed record DifferenceResult(long Changed, long OnBuildings, long OffBuildings, long WaterExcluded, double OnBuildingShare);

    private sealed record SurfaceStats(long RoofPixels, double RoofMeanLuminance, double RoofNearBlackShare, long WallPixels, double WallMeanLuminance);

    private sealed record InstalledRenderResult(object Receipt, int TexturedTextureCount);
}
