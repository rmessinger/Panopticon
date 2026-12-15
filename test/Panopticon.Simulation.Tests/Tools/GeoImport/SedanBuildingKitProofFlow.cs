using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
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

/// <summary>
/// Opt-in installed proof for the building kit on generated Sedan packages: builds plain,
/// textured and kit packages in a fresh run directory, gates byte identity against the
/// frozen plain and textured baselines, gates the kit-only delta and the placement counts,
/// then captures kit-off and kit-on frames in the installed game with a changed-pixel gate
/// and writes receipts/renders.json for the composite script.
/// </summary>
internal static class SedanBuildingKitProofFlow
{
    private const string WaterSource = "sedan-proof-water";
    private const string BridgeSource = "sedan-proof-bridges";
    private const string RoadSource = "sedan-proof-roads";
    private const string RoadTemplateAttribute = "roadTemplate";
    private const int TextureSize = 1024;
    private const int RgbaBytes = TextureSize * TextureSize * 4;
    private const int FrameSize = 1600;

    // Proof distances are authored in legacy game units; scale to meters at the runtime call sites.
    private const float S = (float)UnitConversionPolicy.GeneralsFeetToMeters;

    private const int WaterSplatPixels = 2;
    private const int BuildingDilationRadius = 2;
    private const long MinimumChangedPixels = 2000;
    private const double MinimumOnBuildingShare = 0.90;

    private static readonly string[] TextureNames =
    [
        "wall_brick.rgba8",
        "wall_plaster.rgba8",
        "roof_slate.rgba8",
        "roof_clay.rgba8",
    ];

    private static readonly string[] KitTextureNames = ["kit_door.rgba8", "kit_window.rgba8", "kit_chimney.rgba8"];

    private static readonly IReadOnlyDictionary<string, string> PinnedInputs = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Path.Combine(SedanBuildingKitProofFactAttribute.ShowcaseRoot, "manifest-showcase.json")] = "d60065ce84411cde96dbc79b21aed5eab0401225a5d15ea7f8bace6cb3ff41db",
        [Path.Combine(SedanBuildingKitProofFactAttribute.ShowcaseRoot, "textures-roads.json")] = "8dcbe5f15307e4105f14d3d84f40ac5d6e4fda51caa8730a241456d145883b96",
        [Path.Combine(SedanBuildingKitProofFactAttribute.MaterialDirectory, "materials.json")] = "1c6b252d0bd5ceae370b5f28e523df0a45e329511e58488f33c92bd4e1a3cef2",
        [Path.Combine(SedanBuildingKitProofFactAttribute.MaterialDirectory, "LICENSES.md")] = "024979117aac10c9247e60cdec87d46ec34c9b30eac0b29b48253aa9d0769c25",
        [Path.Combine(SedanBuildingKitProofFactAttribute.MaterialDirectory, "KIT-LICENSE.md")] = "22e30dc4d041179e42f30ae8f92e97c8596228654507ad23b8ef231121e6f0c8",
        [Path.Combine(SedanBuildingKitProofFactAttribute.MaterialDirectory, "Bricks097_basecolor.jpg")] = "5696a29a9f43efa2b3ca3bbc7ba3105a2a72a3343a1eceeaa76400cdef461af7",
        [Path.Combine(SedanBuildingKitProofFactAttribute.MaterialDirectory, "Plaster001_basecolor.jpg")] = "8cac8b7439bdd8d4695c64302c8f1f57af5ecff57c4754d0f04601bd0eb80ce5",
        [Path.Combine(SedanBuildingKitProofFactAttribute.MaterialDirectory, "RoofingTiles003_basecolor.jpg")] = "c521e33828696dfc678f7720784e982457bdf96e9dd12186cf24a74d72e3ee52",
        [Path.Combine(SedanBuildingKitProofFactAttribute.MaterialDirectory, "RoofingTiles013A_basecolor.jpg")] = "bcf5575b8ec1417f61e39d974b41d7f4c32b8e6ae642613b93620c0235ab23bb",
        [Path.Combine(SedanBuildingKitProofFactAttribute.MaterialDirectory, "kenney_door.png")] = "cb926c559b59358788e97835a3f69bce07fcbb9efb903fef6895c399becddbf5",
        [Path.Combine(SedanBuildingKitProofFactAttribute.MaterialDirectory, "kenney_window.png")] = "362d3bbd152df4ed93a32d03ab63fc71b0504897bcd899088336028f3e11937f",
        [Path.Combine(SedanBuildingKitProofFactAttribute.MaterialDirectory, "kenney_chimney.png")] = "07e28d7a86396fa4f1d7c43040f8e57e2374f6fa35b02bc48e70f9ccd4041c1a",
    };

    public static void Run()
    {
        var run = Environment.GetEnvironmentVariable(SedanBuildingKitProofFactAttribute.OutputVariable)!.Trim();
        Assert.False(Directory.Exists(run) && Directory.EnumerateFileSystemEntries(run).Any(), $"Refusing to reuse a non-empty run directory: {run}");
        var receipts = Path.Combine(run, "receipts");
        var frames = Path.Combine(run, "frames");
        var user = Path.Combine(run, "user");
        Directory.CreateDirectory(receipts);
        Directory.CreateDirectory(frames);
        Directory.CreateDirectory(user);
        var inputHashes = VerifyInputs();

        var payload = Path.Combine(run, "payload");
        var plain = Path.Combine(run, "package-plain");
        var textured = Path.Combine(run, "package-textured");
        var kit = Path.Combine(run, "package-kit");
        var (commandSeconds, kitOutput, texturedOutput) = BuildPackages(payload, plain, textured, kit, receipts);
        Assert.Contains("GEO-PKG-040", kitOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("GEO-PKG-040", texturedOutput, StringComparison.Ordinal);

        var plainMembers = Members(plain);
        AssertBaselineIdentity(Members(SedanBuildingKitProofFactAttribute.PlainBaselinePackage), plainMembers, 52, "plain");
        var texturedMembers = Members(textured);
        AssertBaselineIdentity(Members(SedanBuildingKitProofFactAttribute.TexturedBaselinePackage), texturedMembers, 57, "textured");
        var kitMembers = Members(kit);
        var delta = AssertKitDelta(texturedMembers, kitMembers);
        var manifestEqualOutsideBuildings = AssertManifestOutsideBuildings(textured, kit);
        var buildingsMetadataIdentical = AssertBuildingsMetadata(textured, kit);

        var kitModel = new PackageReader(kit).Read();
        var kitReceipt = AssertKitModel(kitModel, kit, textured);
        var resaveIdentical = AssertResave(kitModel, kit, Path.Combine(run, "package-resaved"));

        WritePackageReceipt(receipts, inputHashes, commandSeconds, plainMembers.Count, texturedMembers.Count, delta,
            manifestEqualOutsideBuildings, buildingsMetadataIdentical, kitReceipt, resaveIdentical);

        var shots = SelectShots(((BuildingLayerSet)kitModel.Buildings!).Buildings);
        var renderReceipt = CaptureInstalled(frames, user, textured, kit, kitModel, shots);
        WriteJson(Path.Combine(receipts, "renders.json"), renderReceipt);
    }

    private static (Dictionary<string, double> CommandSeconds, string KitOutput, string TexturedOutput) BuildPackages(
        string payload, string plain, string textured, string kit, string receipts)
    {
        var materialDirectory = SedanBuildingKitProofFactAttribute.MaterialDirectory;
        var commands = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["import"] =
            [
                "import", "--manifest", Path.Combine(SedanBuildingKitProofFactAttribute.ShowcaseRoot, "manifest-showcase.json"),
                "--out", payload, "--imagery-cache", SedanBuildingKitProofFactAttribute.ImageryCache,
            ],
            ["plain"] = PackageArguments(payload, plain, null),
            ["textured"] = PackageArguments(payload, textured, ["--building-textures", materialDirectory]),
            ["kit"] = PackageArguments(payload, kit, ["--building-textures", materialDirectory, "--building-kit"]),
        };
        var seconds = new Dictionary<string, double>(StringComparer.Ordinal);
        var log = new StringBuilder();
        string kitOutput = string.Empty;
        string texturedOutput = string.Empty;

        foreach (var (name, arguments) in commands)
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            using var error = new StringWriter(CultureInfo.InvariantCulture);
            var start = Stopwatch.GetTimestamp();
            var exit = GeoImportCli.Run(arguments, output, error, CancellationToken.None);
            var wallSeconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
            Assert.True(exit == 0, $"GeoImport {arguments[0]} exited {exit}: {error}\n{output}");
            seconds[name] = wallSeconds;
            log.AppendLine($"### {Timestamp()} geoimport {string.Join(' ', arguments)} ({wallSeconds.ToString("F2", CultureInfo.InvariantCulture)} s)");
            log.AppendLine(output.ToString());
            log.AppendLine(error.ToString());

            if (name == "kit")
            {
                kitOutput = output.ToString();
            }
            else if (name == "textured")
            {
                texturedOutput = output.ToString();
            }
        }

        File.WriteAllText(Path.Combine(receipts, "cli.txt"), log.ToString());
        return (seconds, kitOutput, texturedOutput);
    }

    private static string[] PackageArguments(string payload, string package, string[]? extras) =>
    [
        "package", "--payload", payload, "--textures", Path.Combine(SedanBuildingKitProofFactAttribute.ShowcaseRoot, "textures-roads.json"),
        "--out", package, "--name", "sedan-showcase", "--water-source", WaterSource, "--bridge-source", BridgeSource,
        "--road-source", RoadSource, "--road-template-attribute", RoadTemplateAttribute,
        .. extras ?? [],
    ];

    private static string Timestamp() =>
        DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);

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

    private static object CaptureInstalled(
        string frames,
        string user,
        string textured,
        string kit,
        MapInterchange kitModel,
        CameraShot[] shots)
    {
        using var game = new Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = user },
            window: null);
        var kitOffCaptures = new List<Capture>();

        game.LoadMap(textured, [], GameType.SinglePlayer);
        var kitOffTextureCount = BoundTextureCount(game);
        Assert.Equal(4, kitOffTextureCount);
        foreach (var shot in shots)
        {
            kitOffCaptures.Add(Shoot(game, shot, Path.Combine(frames, $"{shot.Name}-kit-off.png")));
        }

        game.LoadMap(kit, [], GameType.SinglePlayer);
        var kitOnTextureCount = BoundTextureCount(game);
        Assert.Equal(7, kitOnTextureCount);
        var triggers = MapFile.FromInterchange(kitModel).PolygonTriggers!.Triggers
            .Where(trigger => trigger.IsWater).ToArray();
        var kitChunks = ((BuildingLayerSet)kitModel.Buildings!).MeshChunks;
        var shotResults = new List<object>();
        for (var index = 0; index < shots.Length; index++)
        {
            var shot = shots[index];
            var capture = Shoot(game, shot, Path.Combine(frames, $"{shot.Name}-kit-on.png"));
            AssertSameCamera(kitOffCaptures[index].ViewProjection, capture.ViewProjection, shot.Name);
            var classes = SedanBuildingTexturesProofSurfaces.Classify(
                kitChunks,
                game.Scene3D.Camera.ViewProjection,
                game.Scene3D.Camera.WorldToScreenPoint,
                out _);
            var kitClasses = ClassifyKit(
                KitOnlyChunks(kitChunks),
                game.Scene3D.Camera.ViewProjection,
                game.Scene3D.Camera.WorldToScreenPoint);
            var water = WaterSurface(game, triggers);
            var buildingMask = DilateBuildingMask(classes);
            var difference = Compare(kitOffCaptures[index].Pixels, capture.Pixels, buildingMask, water);
            Assert.True(difference.Changed >= MinimumChangedPixels,
                $"{shot.Name}: changed only {difference.Changed} counted pixels (minimum {MinimumChangedPixels}); frames {kitOffCaptures[index].Path}, {capture.Path}.");
            Assert.True(difference.OnBuildingShare >= MinimumOnBuildingShare,
                $"{shot.Name}: on-building share {difference.OnBuildingShare:P2} is below {MinimumOnBuildingShare:P0}; changed={difference.Changed}, offBuildings={difference.OffBuildings}.");
            var (kitPixels, changedOnKit) = KitCoverage(kitOffCaptures[index].Pixels, capture.Pixels, kitClasses, buildingMask, water);
            var gatePath = Path.Combine(frames, $"{shot.Name}-gate-masks.png");
            WriteGateDiagnostic(gatePath, capture.Pixels, kitOffCaptures[index].Pixels, buildingMask, water);
            var focusBounds = FocusBounds(game, shot, shots.Single(item => item.Name == "detail-walls").Target!);
            shotResults.Add(new
            {
                name = shot.Name,
                height = shot.Height,
                pitch = shot.Pitch,
                lookAt = new { x = shot.LookAt.X, y = shot.LookAt.Y },
                targetFeatureId = shot.TargetFeatureId,
                off = new { path = kitOffCaptures[index].Path, sha256 = kitOffCaptures[index].Sha256 },
                on = new { path = capture.Path, sha256 = capture.Sha256 },
                focusBounds,
                kitPixels,
                difference = new
                {
                    changed = difference.Changed,
                    onBuildings = difference.OnBuildings,
                    onBuildingShare = difference.OnBuildingShare,
                    waterExcluded = difference.WaterExcluded,
                    offBuildings = difference.OffBuildings,
                    changedOnKit,
                },
                diagnosticFrames = new { gateMasks = gatePath },
            });
        }

        return new
        {
            frameSize = FrameSize,
            packages = new { kitOff = Path.GetFullPath(textured), kitOn = Path.GetFullPath(kit) },
            rendererTextures = new { kitOff = kitOffTextureCount, kitOn = kitOnTextureCount },
            gates = new
            {
                minimumChangedPixels = MinimumChangedPixels,
                minimumOnBuildingShare = MinimumOnBuildingShare,
                buildingMaskDilationRadiusPixels = BuildingDilationRadius,
                waterMaskSplatHalfSizePixels = WaterSplatPixels,
            },
            shots = shotResults,
        };
    }

    private static IReadOnlyList<BuildingMeshChunk> KitOnlyChunks(IReadOnlyList<BuildingMeshChunk> chunks) =>
        chunks.Select(chunk => new BuildingMeshChunk(
                chunk.ChunkX,
                chunk.ChunkY,
                chunk.Segments.Where(segment => segment.MaterialVariant >= GeneratedBuildingMaterialVariants.SurfaceVariantCount).ToArray()))
            .Where(chunk => chunk.Segments.Count > 0)
            .ToArray();

    // Copy of SedanBuildingTexturesProofSurfaces.Classify without the wall sanity gate: the
    // kit-only chunk list contains no wall segments to sample, so the 50-sample assertion
    // cannot apply. Kit segments all land in the non-wall class.
    private static byte[] ClassifyKit(
        IReadOnlyList<BuildingMeshChunk> chunks,
        Matrix4x4 viewProjection,
        Func<Vector3, Vector3> worldToScreen)
    {
        const byte kitClass = 2;
        var classes = new byte[FrameSize * FrameSize];
        var depth = Enumerable.Repeat(float.PositiveInfinity, classes.Length).ToArray();

        foreach (var segment in chunks.SelectMany(chunk => chunk.Segments))
        {
            for (var index = 0; index < segment.Indices.Count; index += 3)
            {
                var a = Project(segment.Vertices[(int)segment.Indices[index]], viewProjection, worldToScreen);
                var b = Project(segment.Vertices[(int)segment.Indices[index + 1]], viewProjection, worldToScreen);
                var c = Project(segment.Vertices[(int)segment.Indices[index + 2]], viewProjection, worldToScreen);
                if (!a.Valid || !b.Valid || !c.Valid)
                {
                    continue;
                }

                Rasterize(classes, depth, a, b, c, kitClass);
            }
        }

        return classes;
    }

    private static KitProjected Project(BuildingVertex vertex, Matrix4x4 viewProjection, Func<Vector3, Vector3> worldToScreen)
    {
        // Kit mesh vertices are package geometry in legacy units; the camera takes meters.
        var point = new Vector3((float)vertex.X * S, (float)vertex.Y * S, (float)vertex.Z * S);
        var clip = Vector4.Transform(new Vector4(point, 1f), viewProjection);
        var screen = worldToScreen(point);
        return new KitProjected(screen.X, screen.Y, screen.Z, clip.W, clip.W > 0.01f && screen.Z is >= 0f and <= 1f);
    }

    private static void Rasterize(byte[] classes, float[] depth, KitProjected a, KitProjected b, KitProjected c, byte category)
    {
        var minX = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))));
        var maxX = Math.Min(FrameSize - 1, (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))));
        var minY = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))));
        var maxY = Math.Min(FrameSize - 1, (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))));
        if (minX > maxX || minY > maxY)
        {
            return;
        }

        var area = KitEdge(a.X, a.Y, b.X, b.Y, c.X, c.Y);
        if (MathF.Abs(area) < 1e-8f)
        {
            return;
        }

        for (var y = minY; y <= maxY; y++)
        {
            for (var x = minX; x <= maxX; x++)
            {
                var px = x + 0.5f;
                var py = y + 0.5f;
                var wa = KitEdge(b.X, b.Y, c.X, c.Y, px, py) / area;
                var wb = KitEdge(c.X, c.Y, a.X, a.Y, px, py) / area;
                var wc = KitEdge(a.X, a.Y, b.X, b.Y, px, py) / area;
                if (wa < -1e-4f || wb < -1e-4f || wc < -1e-4f)
                {
                    continue;
                }

                var reciprocalW = (wa / a.W) + (wb / b.W) + (wc / c.W);
                if (reciprocalW <= 0f)
                {
                    continue;
                }

                var z = 1f / reciprocalW;
                var pixel = (y * FrameSize) + x;
                if (z < depth[pixel])
                {
                    depth[pixel] = z;
                    classes[pixel] = category;
                }
            }
        }
    }

    private static float KitEdge(float ax, float ay, float bx, float by, float px, float py) =>
        ((px - ax) * (by - ay)) - ((py - ay) * (bx - ax));

    private static (long KitPixels, long ChangedOnKit) KitCoverage(byte[] off, byte[] on, byte[] kitClasses, bool[] buildingMask, bool[] waterMask)
    {
        long kitPixels = 0;
        long changedOnKit = 0;
        for (var pixel = 0; pixel < kitClasses.Length; pixel++)
        {
            if (kitClasses[pixel] == 0)
            {
                continue;
            }

            kitPixels++;
            var offset = pixel * 4;
            var changed = off[offset] != on[offset] || off[offset + 1] != on[offset + 1] || off[offset + 2] != on[offset + 2];
            if (changed && !(buildingMask[pixel] == false && waterMask[pixel]))
            {
                changedOnKit++;
            }
        }

        return (kitPixels, changedOnKit);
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

    private static void AssertBaselineIdentity(SortedDictionary<string, string> baseline, SortedDictionary<string, string> members, int expectedCount, string name)
    {
        var differences = baseline.Keys.Union(members.Keys, StringComparer.Ordinal)
            .Where(path => !baseline.TryGetValue(path, out var a) || !members.TryGetValue(path, out var b) || a != b)
            .Order(StringComparer.Ordinal)
            .Take(10)
            .ToArray();
        Assert.True(differences.Length == 0, $"{name} package differs from frozen baseline: {string.Join(", ", differences)}");
        Assert.Equal(expectedCount, baseline.Count);
    }

    private static DeltaSummary AssertKitDelta(SortedDictionary<string, string> textured, SortedDictionary<string, string> kit)
    {
        var changed = textured.Keys.Intersect(kit.Keys, StringComparer.Ordinal)
            .Where(path => textured[path] != kit[path])
            .Order(StringComparer.Ordinal).ToArray();
        var added = kit.Keys.Except(textured.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var removed = textured.Keys.Except(kit.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var expectedChanged = textured.Keys
            .Where(path => path == "manifest.json"
                || path == "buildings/textures/provenance.json"
                || path.StartsWith("buildings/chunk-", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal).ToArray();

        Assert.Empty(removed);
        Assert.Equal(expectedChanged, changed);
        Assert.Equal(KitTextureNames.Select(name => $"buildings/textures/{name}").Order(StringComparer.Ordinal), added);
        return new DeltaSummary(added, changed, removed);
    }

    private static bool AssertManifestOutsideBuildings(string textured, string kit)
    {
        var texturedManifest = JsonNode.Parse(File.ReadAllText(Path.Combine(textured, "manifest.json")))!.AsObject();
        var kitManifest = JsonNode.Parse(File.ReadAllText(Path.Combine(kit, "manifest.json")))!.AsObject();
        var texturedBuildings = texturedManifest["buildings"]!.DeepClone().AsObject();
        var kitBuildings = kitManifest["buildings"]!.DeepClone().AsObject();
        texturedManifest.Remove("buildings");
        kitManifest.Remove("buildings");
        Assert.Equal(SerializeNode(texturedManifest), SerializeNode(kitManifest));
        return true;
    }

    private static bool AssertBuildingsMetadata(string textured, string kit)
    {
        var texturedBuildings = JsonNode.Parse(File.ReadAllText(Path.Combine(textured, "manifest.json")))!["buildings"]!.DeepClone().AsObject();
        var kitBuildings = JsonNode.Parse(File.ReadAllText(Path.Combine(kit, "manifest.json")))!["buildings"]!.DeepClone().AsObject();
        StripKitMetadata(texturedBuildings);
        StripKitMetadata(kitBuildings);
        Assert.Equal(SerializeNode(texturedBuildings), SerializeNode(kitBuildings));
        return true;
    }

    private static void StripKitMetadata(JsonObject buildings)
    {
        buildings.Remove("textures");
        buildings.Remove("textureBindings");
        if (buildings["meshChunks"] is JsonArray meshes)
        {
            foreach (var mesh in meshes.OfType<JsonObject>())
            {
                mesh.Remove("byteLength");
                mesh.Remove("sha256");
                mesh.Remove("segmentCount");
                mesh.Remove("vertexCount");
                mesh.Remove("indexCount");
            }
        }
    }

    private static KitModelReceipt AssertKitModel(MapInterchange kitModel, string kit, string textured)
    {
        var kitLayer = Assert.IsType<BuildingLayerSet>(kitModel.Buildings);
        var textures = Assert.IsType<BuildingTextureSet>(kitLayer.Textures);
        Assert.Equal([.. TextureNames, .. KitTextureNames, "provenance.json"], textures.Files.Select(file => file.Name));
        var kitSizes = new (int Width, int Height)[] { (425, 700), (425, 425), (116, 116) };
        for (var index = 0; index < 3; index++)
        {
            Assert.Equal(kitSizes[index], (textures.Files[4 + index].Width, textures.Files[4 + index].Height));
        }

        foreach (var file in textures.Files.Take(4))
        {
            Assert.Equal("rgba8", file.Encoding);
            Assert.Equal(RgbaBytes, file.Bytes.Length);
            Assert.Equal(File.ReadAllBytes(Path.Combine(textured, "buildings", "textures", file.Name)), file.Bytes);
        }

        Assert.Equal(11, textures.Bindings.Count);
        Assert.Equal((GeneratedBuildingMaterialVariants.KitDoorVariant, "kit_door.rgba8", 1.0),
            (textures.Bindings[GeneratedBuildingMaterialVariants.KitDoorVariant].MaterialVariant,
             textures.Bindings[GeneratedBuildingMaterialVariants.KitDoorVariant].Texture,
             textures.Bindings[GeneratedBuildingMaterialVariants.KitDoorVariant].TileSizeMeters));
        Assert.Equal((GeneratedBuildingMaterialVariants.KitWindowVariant, "kit_window.rgba8", 1.0),
            (textures.Bindings[GeneratedBuildingMaterialVariants.KitWindowVariant].MaterialVariant,
             textures.Bindings[GeneratedBuildingMaterialVariants.KitWindowVariant].Texture,
             textures.Bindings[GeneratedBuildingMaterialVariants.KitWindowVariant].TileSizeMeters));
        Assert.Equal((GeneratedBuildingMaterialVariants.KitChimneyVariant, "kit_chimney.rgba8", 0.6),
            (textures.Bindings[GeneratedBuildingMaterialVariants.KitChimneyVariant].MaterialVariant,
             textures.Bindings[GeneratedBuildingMaterialVariants.KitChimneyVariant].Texture,
             textures.Bindings[GeneratedBuildingMaterialVariants.KitChimneyVariant].TileSizeMeters));

        var segments = kitLayer.MeshChunks.SelectMany(chunk => chunk.Segments).ToArray();
        var triangles = new KitTriangleReceipt(
            segments.Where(segment => segment.MaterialVariant < GeneratedBuildingMaterialVariants.SurfaceVariantCount).Sum(segment => segment.Indices.Count / 3),
            segments.Where(segment => segment.MaterialVariant == GeneratedBuildingMaterialVariants.KitDoorVariant).Sum(segment => segment.Indices.Count / 3),
            segments.Where(segment => segment.MaterialVariant == GeneratedBuildingMaterialVariants.KitWindowVariant).Sum(segment => segment.Indices.Count / 3),
            segments.Where(segment => segment.MaterialVariant == GeneratedBuildingMaterialVariants.KitChimneyVariant).Sum(segment => segment.Indices.Count / 3),
            segments.Sum(segment => segment.Indices.Count / 3));
        Assert.Equal(40634, triangles.Surface);
        Assert.Equal(3326, triangles.Door);
        Assert.Equal(132344, triangles.Window);
        Assert.Equal(5690, triangles.Chimney);
        Assert.Equal(181994, triangles.Total);

        var provenanceFile = textures.Files.Single(file => file.Name == "provenance.json");
        using var provenance = JsonDocument.Parse(provenanceFile.Bytes);
        var kitElement = provenance.RootElement.GetProperty("kit");
        Assert.Equal("CC0-1.0", kitElement.GetProperty("license").GetString());
        Assert.Equal("a1d3e0ea60194b3fc3cc95b9d296af6551e879eef8a9497c914cc85705326cb6", kitElement.GetProperty("zipSha256").GetString());
        Assert.Equal(File.ReadAllText(Path.Combine(SedanBuildingKitProofFactAttribute.MaterialDirectory, "KIT-LICENSE.md")), kitElement.GetProperty("licenseText").GetString());
        var cells = new[] { new[] { 300, 310, 725, 1010 }, new[] { 300, 300, 725, 725 }, new[] { 6, 6, 122, 122 } };
        var kitTextureRecords = kitElement.GetProperty("textures").EnumerateArray().ToArray();
        Assert.Equal(3, kitTextureRecords.Length);
        for (var index = 0; index < 3; index++)
        {
            Assert.Equal(cells[index], kitTextureRecords[index].GetProperty("cellPx").EnumerateArray().Select(value => value.GetInt32()));
        }

        var placementElement = kitElement.GetProperty("placement");
        var placement = new KitPlacementReceipt(
            placementElement.GetProperty("doors").GetInt32(),
            placementElement.GetProperty("windows").GetInt32(),
            placementElement.GetProperty("chimneys").GetInt32(),
            placementElement.GetProperty("triangles").GetInt32(),
            SkipCounts(placementElement.GetProperty("doorSkips")),
            SkipCounts(placementElement.GetProperty("windowSkips")),
            SkipCounts(placementElement.GetProperty("chimneySkips")));
        Assert.Equal(1663, placement.Doors);
        Assert.Equal(66172, placement.Windows);
        Assert.Equal(569, placement.Chimneys);
        Assert.Equal(141360, placement.Triangles);
        AssertSkipCounts(placementElement.GetProperty("doorSkips"), new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["wall-too-low"] = 10,
            ["wall-too-short"] = 3,
        });
        AssertSkipCounts(placementElement.GetProperty("windowSkips"), new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["building-too-low"] = 46,
            ["door-span"] = 827,
            ["wall-too-short"] = 4058,
        });
        AssertSkipCounts(placementElement.GetProperty("chimneySkips"), new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["roof-not-gabled"] = 1107,
        });
        Assert.Equal(triangles.Door, placement.Doors * 2);
        Assert.Equal(triangles.Window, placement.Windows * 2);
        Assert.Equal(triangles.Chimney, placement.Chimneys * 10);

        return new KitModelReceipt(
            textures.Files.Select(file => new KitTextureFileReceipt(file.Name, file.Width, file.Height, file.Bytes.Length)).ToArray(),
            textures.Bindings.OrderBy(binding => binding.MaterialVariant).Select(binding => new BindingReceipt(
                binding.MaterialVariant, binding.Texture, binding.TileSizeMeters)).ToArray(),
            placement,
            triangles);
    }

    private static IReadOnlyDictionary<string, int> SkipCounts(JsonElement skips) =>
        skips.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.GetInt32(), StringComparer.Ordinal);

    private static void AssertSkipCounts(JsonElement skips, IReadOnlyDictionary<string, int> expected)
    {
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal),
            skips.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        foreach (var property in skips.EnumerateObject())
        {
            Assert.Equal(expected[property.Name], property.Value.GetInt32());
        }
    }

    private static bool AssertResave(MapInterchange model, string kit, string resaved)
    {
        var result = LegacyMapPackageImporter.Import(model, resaved);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        var original = Members(kit).Where(pair => pair.Key.StartsWith("buildings/", StringComparison.Ordinal))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var saved = Members(resaved).Where(pair => pair.Key.StartsWith("buildings/", StringComparison.Ordinal))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        Assert.Equal(original.OrderBy(pair => pair.Key), saved.OrderBy(pair => pair.Key));
        return true;
    }

    private static void WritePackageReceipt(
        string receipts,
        Dictionary<string, string> inputHashes,
        Dictionary<string, double> commandSeconds,
        int plainFileCount,
        int texturedFileCount,
        DeltaSummary delta,
        bool manifestEqualOutsideBuildings,
        bool buildingsMetadataIdentical,
        KitModelReceipt kit,
        bool resaveIdentical)
    {
        WriteJson(Path.Combine(receipts, "packages.json"), new
        {
            inputs = inputHashes.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new { path = pair.Key, sha256 = pair.Value }),
            commandSeconds,
            plainBaselineIdentical = true,
            plainBaselineFileCount = plainFileCount,
            texturedBaselineIdentical = true,
            texturedBaselineFileCount = texturedFileCount,
            delta = new { added = delta.Added, changed = delta.Changed, removed = delta.Removed },
            manifestEqualOutsideBuildings,
            buildingsMetadataIdentical,
            kit = new
            {
                placement = new
                {
                    doors = kit.Placement.Doors,
                    windows = kit.Placement.Windows,
                    chimneys = kit.Placement.Chimneys,
                    triangles = kit.Placement.Triangles,
                    doorSkips = kit.Placement.DoorSkips,
                    windowSkips = kit.Placement.WindowSkips,
                    chimneySkips = kit.Placement.ChimneySkips,
                },
                textures = kit.Textures,
                bindings = kit.Bindings.Select(binding => new
                {
                    materialVariant = binding.MaterialVariant,
                    texture = binding.Texture,
                    tileSizeMeters = binding.TileSizeMeters,
                }),
                triangles = new
                {
                    surface = kit.Triangles.Surface,
                    door = kit.Triangles.Door,
                    window = kit.Triangles.Window,
                    chimney = kit.Triangles.Chimney,
                    total = kit.Triangles.Total,
                },
                prototype = new
                {
                    windowsPlaced = 66172,
                    doorsPlaced = 1673,
                    chimneysPlaced = 559,
                    addedTriangles = 141280,
                    note = "windows equal the prototype; doors differ by the 10 wall-too-low skips; chimneys differ by 10 because production has no minimum-area gable rejection",
                },
            },
            resaveIdentical,
        });
    }

    private static SortedDictionary<string, string> Members(string package) =>
        new(Directory.EnumerateFiles(package, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(package, path).Replace('\\', '/'), path => Sha256(File.ReadAllBytes(path))),
            StringComparer.Ordinal);

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string SerializeNode(JsonNode node) => node.ToJsonString(new JsonSerializerOptions { WriteIndented = false });

    private static void WriteJson(string path, object value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));

    private sealed record DeltaSummary(string[] Added, string[] Changed, string[] Removed);

    private sealed record BindingReceipt(int MaterialVariant, string Texture, double TileSizeMeters);

    private sealed record KitTextureFileReceipt(string Name, int Width, int Height, long Bytes);

    private sealed record KitPlacementReceipt(
        int Doors,
        int Windows,
        int Chimneys,
        int Triangles,
        IReadOnlyDictionary<string, int> DoorSkips,
        IReadOnlyDictionary<string, int> WindowSkips,
        IReadOnlyDictionary<string, int> ChimneySkips);

    private sealed record KitTriangleReceipt(int Surface, int Door, int Window, int Chimney, int Total);

    private sealed record KitModelReceipt(
        IReadOnlyList<KitTextureFileReceipt> Textures,
        IReadOnlyList<BindingReceipt> Bindings,
        KitPlacementReceipt Placement,
        KitTriangleReceipt Triangles);

    private sealed record DetailTarget(GeneratedBuilding Building, BuildingPart Part, VectorPolygonGeometry Polygon, double Area, double CentreX, double CentreY, double Extent);

    private sealed record CameraShot(string Name, float Height, float? Pitch, Vector2 LookAt, string? TargetFeatureId, DetailTarget? Target);

    private sealed record Capture(string Path, string Sha256, byte[] Pixels, Matrix4x4 ViewProjection);

    private sealed record DifferenceResult(long Changed, long OnBuildings, long OffBuildings, long WaterExcluded, double OnBuildingShare);

    private readonly record struct KitProjected(float X, float Y, float Z, float W, bool Valid);
}
