using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Logic.Object;
using Panopticon.Simulation.GeneratedBuildings;
using Panopticon.Tests.Data;
using Panopticon.Tests.Tools.GeoImport;
using Panopticon.Tools.GeoImport;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Logic.Object;

// WP1098 AC1 through the real Game.LoadMap path: one object per building of the package layer.
[Collection("SerialGameTests")]
public sealed class GeneratedBuildingPackageLoadTests
{
    // Object boxes are fitted from package footprints; the rendered mesh is the same geometry in
    // runtime meters. Tolerance covers float rounding only.
    private const float BoundsTolerance = 0.05f;

    private readonly ITestOutputHelper _output;

    public GeneratedBuildingPackageLoadTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [GameFact(SageGame.CncGenerals)]
    public void PackageLoad_CreatesOneObjectPerBuilding_WithLayerIdentities()
    {
        using var fixture = CycleMapFixture.Create();
        var scratch = Path.Combine(Path.GetTempPath(), "opencode", "r3-g11-object-load", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);

        try
        {
            var package = BuildPackage(fixture, scratch);
            var layer = new PackageReader(package).Read().Buildings!;
            Assert.NotEmpty(layer.Buildings);

            using var game = LoadGame(package, scratch);
            var buildingObjects = game.Scene3D.GameObjects.Objects
                .Where(o => o.BodyModule is GeneratedBuildingBody)
                .ToArray();
            var bodies = buildingObjects
                .Select(o => ((GeneratedBuildingBody)o.BodyModule).SourceId)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToArray();
            var expected = layer.Buildings
                .Select(GeneratedBuildingObjects.IdentityOf)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToArray();

            Assert.Equal(expected, bodies);
            Assert.All(buildingObjects, gameObject =>
            {
                Assert.Equal(1f, gameObject.Definition.Scale);
                Assert.Equal(1f, gameObject.Transform.Scale);
            });
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void PackageLoad_BuildingBoxesMatchRenderedMeshBoundsInMeters()
    {
        using var fixture = CycleMapFixture.Create();
        var scratch = Path.Combine(Path.GetTempPath(), "opencode", "r3-g11-object-bounds", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);

        try
        {
            var package = BuildPackage(fixture, scratch);
            var layer = new PackageReader(package).Read().Buildings!;
            Assert.NotEmpty(layer.Buildings);
            var meshChunks = RuntimeBridge.MaterializeBuildingMeshes(layer);

            using var game = LoadGame(package, scratch);
            var objects = game.Scene3D.GameObjects.Objects
                .Where(o => o.BodyModule is GeneratedBuildingBody)
                .ToDictionary(o => ((GeneratedBuildingBody)o.BodyModule).SourceId, StringComparer.Ordinal);

            foreach (var building in layer.Buildings)
            {
                var identity = GeneratedBuildingObjects.IdentityOf(building);
                var gameObject = objects[identity];
                var vertices = RenderedVertices(building, meshChunks);
                Assert.NotEmpty(vertices);

                // Box local axes: X along the fitted length, Y along the width, Z up from the base.
                var inverse = Quaternion.Inverse(gameObject.Transform.Rotation);
                var local = vertices.Select(v => Vector3.Transform(v - gameObject.Translation, inverse)).ToArray();
                var shape = gameObject.Geometry.Shapes[0];

                var minX = local.Min(v => v.X);
                var maxX = local.Max(v => v.X);
                var minY = local.Min(v => v.Y);
                var maxY = local.Max(v => v.Y);
                var minZ = vertices.Min(v => v.Z);
                var maxZ = vertices.Max(v => v.Z);
                _output.WriteLine($"{identity}: X {minX:F3}..{maxX:F3} Y {minY:F3}..{maxY:F3} Z {minZ:F3}..{maxZ:F3} | box half {shape.MajorRadius:F3}x{shape.MinorRadius:F3} base {gameObject.Translation.Z:F3} height {shape.Height:F3}");

                Assert.True(Math.Abs(minX + shape.MajorRadius) <= BoundsTolerance && Math.Abs(maxX - shape.MajorRadius) <= BoundsTolerance, $"{identity}: length extent differs from box.");
                Assert.True(Math.Abs(minY + shape.MinorRadius) <= BoundsTolerance && Math.Abs(maxY - shape.MinorRadius) <= BoundsTolerance, $"{identity}: width extent differs from box.");
                Assert.True(Math.Abs(minZ - gameObject.Translation.Z) <= BoundsTolerance, $"{identity}: base {minZ} differs from box base {gameObject.Translation.Z}.");
                Assert.True(Math.Abs(maxZ - (gameObject.Translation.Z + shape.Height)) <= BoundsTolerance, $"{identity}: top {maxZ} differs from box top {gameObject.Translation.Z + shape.Height}.");
            }
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    private static List<Vector3> RenderedVertices(GeneratedBuilding building, IReadOnlyList<BuildingMeshChunk> meshChunks)
    {
        var vertices = new List<Vector3>();
        foreach (var part in building.Parts)
        {
            Assert.NotNull(part.MeshRanges);
            var chunk = meshChunks.Single(c => c.ChunkX == part.ChunkX && c.ChunkY == part.ChunkY);
            foreach (var range in part.MeshRanges!)
            {
                var segment = chunk.Segments[range.SegmentIndex];
                for (var i = range.FirstIndex; i < range.FirstIndex + range.IndexCount; i++)
                {
                    var vertex = segment.Vertices[(int)segment.Indices[i]];
                    vertices.Add(new Vector3((float)vertex.X, (float)vertex.Y, (float)vertex.Z));
                }
            }
        }

        return vertices;
    }

    private static string BuildPackage(CycleMapFixture fixture, string scratch)
    {
        var payload = Path.Combine(scratch, "payload");
        var texturesPath = Path.Combine(scratch, "textures.json");
        File.WriteAllText(texturesPath, "{\"grass\":\"GrassType1\",\"paved\":\"AsphaltType1\"}");
        RunCli(["import", "--manifest", fixture.ManifestPath, "--out", payload]);
        var package = Path.Combine(scratch, "package");
        RunCli(["package", "--payload", payload, "--textures", texturesPath, "--out", package]);
        return package;
    }

    private static Panopticon.Game LoadGame(string package, string scratch)
    {
        Directory.CreateDirectory(Path.Combine(scratch, "user"));
        var game = new Panopticon.Game(
            InstalledFilesTestData.GetInstallation(SageGame.CncGenerals),
            preferredBackend: null,
            new Configuration { NoAudio = true, SkipStartingBuildings = true, UserDataRootPath = Path.Combine(scratch, "user") },
            window: null);

        game.LoadMap(package, [], GameType.SinglePlayer);
        return game;
    }

    private static void RunCli(string[] arguments)
    {
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exit = GeoImportCli.Run(arguments, standardOut, errorOut, CancellationToken.None);

        Assert.True(exit == 0, $"GeoImport {arguments[0]} exited {exit}: {errorOut}");
    }
}
