using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using Panopticon.Content;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Data.Sav;
using Panopticon.Graphics.Rendering;
using Panopticon.Graphics.Shaders;
using Panopticon.IO;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Simulation.GeneratedBuildings;
using Panopticon.Tests;
using Panopticon.Tests.Content.Importing;
using Panopticon.Tests.Data;
using Panopticon.Tests.Simulation.GeneratedBuildings.Integrity;
using Veldrid;
using Xunit;

namespace Panopticon.Tests.Logic.Object;

// WP1100 game-level coverage: live collapse and destruction reach the renderer through the Game wiring, and a restored save
// renders its collapsed sections and destroyed buildings absent without replaying events. The layer holds one structured
// building (six sections, two triangles each, in one chunk) and one unstructured neighbour in the same chunk.
[Collection("SerialGameTests")]
public sealed class GeneratedBuildingDestructionVisibilityTests : IDisposable
{
    private const string StructuredId = "sedan-test/S1";
    private const string NeighbourId = "sedan-test/N1";
    private const int SectionCount = 6;
    private const int StructuredIndexCount = 36;
    private const int IndexCount = 48;
    private const int DestructionFrameBudget = 2000;
    private const int Triangles = IndexCount / 3;

    private static readonly Vector3 Center = new(1200f, 1200f, 0f);

    private Game? _game;

    [GameFact(SageGame.CncGenerals)]
    public void LiveCollapseAndDestruction_HideTheirRanges_ThroughGameWiring()
    {
        using var graphics = new TestGraphicsContext();
        var layer = Layer();
        using var renderer = CreateRenderer(graphics, layer, out var buffer, out _);
        using var game = _game = CreateGame();
        AttachRenderer(game, renderer);
        GeneratedBuildingObjects.Materialize(game, layer);

        var building = Find(game, StructuredId);
        var neighbour = Find(game, NeighbourId);
        var body = (GeneratedBuildingBody)building.BodyModule;
        Assert.Equal(SectionCount, body.IntegritySectionCount);
        Assert.Equal(Expected(game), ReadIndices(graphics, buffer));

        // Light loads collapse sections one at a time; each collapse must hide exactly that section.
        for (var frame = 0; frame < DestructionFrameBudget && !AnySectionCollapsed(body); frame++)
        {
            body.AttemptDamage(new DamageInfoInput { DamageType = DamageType.Explosion, Amount = 200f, ImpactPosition = ImpactAt(0), ShockWaveRadius = 0.1f });
            Step(game, 1);
        }

        Assert.True(AnySectionCollapsed(body));
        Assert.False(building.IsDestroyed);
        Assert.Equal(Expected(game), ReadIndices(graphics, buffer));

        // Heavy loads reach every section; the last collapse destroys the object and must hide the whole building.
        for (var frame = 0; frame < DestructionFrameBudget && !building.IsDestroyed; frame++)
        {
            body.AttemptDamage(new DamageInfoInput { DamageType = DamageType.Explosion, Amount = 1_000_000f, ImpactPosition = ImpactAt(0) });
            Step(game, 1);
        }

        Assert.True(building.IsDestroyed);
        Assert.Equal(Expected(game), ReadIndices(graphics, buffer));
        Assert.Equal(new ushort[StructuredIndexCount], ReadIndices(graphics, buffer)[..StructuredIndexCount]);

        // The unstructured neighbour never takes integrity damage; its object destruction hides it.
        neighbour.Destroy();
        Assert.Equal(new ushort[IndexCount - StructuredIndexCount], ReadIndices(graphics, buffer)[StructuredIndexCount..]);
    }

    [GameFact(SageGame.CncGenerals)]
    public void SaveWithCollapsedSections_RestoresWithThoseSectionsAbsent()
    {
        var layer = Layer();
        var bytes = SaveAfter(layer, game =>
        {
            var body = (GeneratedBuildingBody)Find(game, StructuredId).BodyModule;
            Damage(game, body, 200f, untilAnySectionCollapsed: true);
        });

        using var graphics = new TestGraphicsContext();
        using var renderer = CreateRenderer(graphics, layer, out var buffer, out _);
        using var game = _game = CreateGame();
        AttachRenderer(game, renderer);
        GeneratedBuildingObjects.Materialize(game, layer);

        LoadSave(game, bytes);

        var body = (GeneratedBuildingBody)Find(game, StructuredId).BodyModule;
        Assert.True(AnySectionCollapsed(body));
        Assert.Contains(Enumerable.Range(0, SectionCount), s => body.GetSectionState(s) == GeneratedSectionState.Standing);
        Assert.Equal(Expected(game), ReadIndices(graphics, buffer));
    }

    [GameFact(SageGame.CncGenerals)]
    public void SaveWithDestroyedBuilding_RestoresWithTheBuildingAbsent()
    {
        var layer = Layer();
        var bytes = SaveAfter(layer, game =>
        {
            var building = Find(game, StructuredId);
            Damage(game, (GeneratedBuildingBody)building.BodyModule, 1_000_000f, untilAnySectionCollapsed: false);
            Assert.True(building.IsDestroyed);
        });

        using var graphics = new TestGraphicsContext();
        using var renderer = CreateRenderer(graphics, layer, out var buffer, out _);
        using var game = _game = CreateGame();
        AttachRenderer(game, renderer);
        GeneratedBuildingObjects.Materialize(game, layer);

        LoadSave(game, bytes);

        Assert.DoesNotContain(game.GameLogic.Objects, o => o.BodyModule is GeneratedBuildingBody body && body.SourceId == StructuredId);
        Assert.Equal(Expected(game), ReadIndices(graphics, buffer));
        Assert.Equal(new ushort[StructuredIndexCount], ReadIndices(graphics, buffer)[..StructuredIndexCount]);
    }

    // Builds a game, materializes the layer, runs the scenario, and returns the saved logic state.
    private byte[] SaveAfter(BuildingLayerSet layer, Action<Game> scenario)
    {
        using var game = _game = CreateGame();
        GeneratedBuildingObjects.Materialize(game, layer);
        scenario(game);

        using var stream = new MemoryStream();
        using (var writer = new StateWriter(stream, game))
        {
            SaveFile.Persist(writer, SaveFile.IsLogicChunk);
        }

        return stream.ToArray();
    }

    // Loads through the same entry point as the save menu, so the Game's post-load sync runs.
    private static void LoadSave(Game game, byte[] bytes)
    {
        var directory = Path.Combine(Path.GetTempPath(), "opencode", "wp1100", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "wp1100.sav");
            File.WriteAllBytes(path, bytes);
            game.LoadSaveFile(new FileSystemEntry(new DiskFileSystem(directory), path, (uint)bytes.Length, () => File.OpenRead(path)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void Damage(Game game, GeneratedBuildingBody body, float amount, bool untilAnySectionCollapsed)
    {
        for (var frame = 0; frame < DestructionFrameBudget; frame++)
        {
            if (untilAnySectionCollapsed ? AnySectionCollapsed(body) : body.IntegrityState == GeneratedBuildingState.Destroyed)
            {
                return;
            }

            body.AttemptDamage(new DamageInfoInput { DamageType = DamageType.Explosion, Amount = amount, ImpactPosition = ImpactAt(0), ShockWaveRadius = untilAnySectionCollapsed ? 0.1f : 0f });
            Step(game, 1);
        }

        throw new InvalidOperationException("The scenario did not reach its damage state within the frame budget.");
    }

    // WP1161: loads that damage one section (without collapsing any) show on that section's triangles through the Game wiring.
    [GameFact(SageGame.CncGenerals)]
    public void LiveDamage_ShowsOnlyOnTheDamagedSectionsTriangles()
    {
        using var graphics = new TestGraphicsContext();
        var layer = Layer();
        using var renderer = CreateRenderer(graphics, layer, out var index, out var texCoords);
        using var game = _game = CreateGame();
        AttachRenderer(game, renderer);
        GeneratedBuildingObjects.Materialize(game, layer);
        var body = (GeneratedBuildingBody)Find(game, StructuredId).BodyModule;

        DamageUntil(game, body, () => AnySectionDamaged(body));

        Assert.False(AnySectionCollapsed(body));
        var levels = ReadTriangleLevels(graphics, index, texCoords);
        Assert.Equal(ExpectedTriangleLevels(game), levels);
        Assert.Contains(levels, level => level > 0);
    }

    // WP1161: the damage look survives a save. The restored body's levels are rebuilt, and the renderer shows them.
    [GameFact(SageGame.CncGenerals)]
    public void SaveWithDamagedSection_RestoresWithItsDamageLook()
    {
        var layer = Layer();
        var bytes = SaveAfter(layer, game => DamageUntil(game, (GeneratedBuildingBody)Find(game, StructuredId).BodyModule, () => AnySectionDamaged((GeneratedBuildingBody)Find(game, StructuredId).BodyModule)));

        using var graphics = new TestGraphicsContext();
        using var renderer = CreateRenderer(graphics, layer, out var index, out var texCoords);
        using var game = _game = CreateGame();
        AttachRenderer(game, renderer);
        GeneratedBuildingObjects.Materialize(game, layer);

        LoadSave(game, bytes);

        var body = (GeneratedBuildingBody)Find(game, StructuredId).BodyModule;
        Assert.True(AnySectionDamaged(body));
        Assert.False(AnySectionCollapsed(body));
        Assert.Equal(ExpectedTriangleLevels(game), ReadTriangleLevels(graphics, index, texCoords));
    }

    // Expected per-triangle levels from the logic state: structured triangles take their section's level, the rest are Intact.
    private static uint[] ExpectedTriangleLevels(Game game)
    {
        var body = (GeneratedBuildingBody)Find(game, StructuredId).BodyModule;
        var levels = new uint[Triangles];
        for (var section = 0; section < SectionCount; section++)
        {
            levels[section * 2] = (uint)body.GetSectionDamageLevel(section);
            levels[(section * 2) + 1] = (uint)body.GetSectionDamageLevel(section);
        }

        return levels;
    }

    // Per-triangle level read back from the GPU; all three vertices of a triangle must agree.
    private static uint[] ReadTriangleLevels(TestGraphicsContext graphics, DeviceBuffer index, DeviceBuffer texCoords)
    {
        var indices = ReadBack<ushort>(graphics, index, IndexCount);
        var vertices = ReadBack<MeshShaderResources.MeshVertex.TexCoords>(graphics, texCoords, (int)(texCoords.SizeInBytes / System.Runtime.InteropServices.Marshal.SizeOf<MeshShaderResources.MeshVertex.TexCoords>()));
        var levels = new uint[Triangles];
        for (var t = 0; t < Triangles; t++)
        {
            var first = (uint)Math.Round(vertices[indices[3 * t]].UV1.X);
            for (var k = 1; k < 3; k++)
            {
                Assert.Equal(first, (uint)Math.Round(vertices[indices[(3 * t) + k]].UV1.X));
            }

            levels[t] = first;
        }

        return levels;
    }

    private static void DamageUntil(Game game, GeneratedBuildingBody body, Func<bool> done)
    {
        for (var frame = 0; frame < DestructionFrameBudget && !done(); frame++)
        {
            body.AttemptDamage(new DamageInfoInput { DamageType = DamageType.Explosion, Amount = 20f, ImpactPosition = ImpactAt(0), ShockWaveRadius = 0.1f });
            Step(game, 1);
        }

        Assert.True(done(), "The scenario did not reach its damage state within the frame budget.");
    }

    private static bool AnySectionDamaged(GeneratedBuildingBody body) =>
        Enumerable.Range(0, body.IntegritySectionCount).Any(s => body.GetSectionDamageLevel(s) != GeneratedSectionDamageLevel.Intact);

    // Expected index buffer from the logic state: a collapsed section or a destroyed object zeroes its triangles.
    private static ushort[] Expected(Game game)
    {
        var expected = Enumerable.Range(0, IndexCount).Select(i => (ushort)i).ToArray();
        var structured = game.GameLogic.Objects.FirstOrDefault(o => o.BodyModule is GeneratedBuildingBody body && body.SourceId == StructuredId);
        if (structured is null)
        {
            Array.Clear(expected, 0, StructuredIndexCount);
        }
        else
        {
            var body = (GeneratedBuildingBody)structured.BodyModule;
            for (var section = 0; section < SectionCount; section++)
            {
                if (body.GetSectionState(section) == GeneratedSectionState.Collapsed)
                {
                    Array.Clear(expected, section * 6, 6);
                }
            }
        }

        return expected;
    }

    private static bool AnySectionCollapsed(GeneratedBuildingBody body) =>
        Enumerable.Range(0, body.IntegritySectionCount).Any(s => body.GetSectionState(s) == GeneratedSectionState.Collapsed);

    private static GameObject Find(Game game, string identity) =>
        game.GameLogic.Objects.Single(o => o.BodyModule is GeneratedBuildingBody body && body.SourceId == identity);

    private static void AttachRenderer(Game game, GeneratedBuildingRenderer renderer) =>
        typeof(Game).GetField("_generatedBuildingRenderer", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(game, renderer);

    private static void Step(Game game, int frames)
    {
        for (var i = 0; i < frames; i++)
        {
            game.Update([]);
        }
    }

    private static Vector3 ImpactAt(int storey)
    {
        var cellX = (int)Math.Floor(Center.X / SyntheticBuildingStructure.CellSizeMeters);
        var cellY = (int)Math.Floor(Center.Y / SyntheticBuildingStructure.CellSizeMeters);
        return SyntheticBuildingStructure.CellCentre(cellX, storey, baseZMeters: Center.Z, cellY: cellY);
    }

    // Renderer over the layer; the index buffer of its single segment is the third device buffer the renderer creates.
    // Creation order per segment: vertex, texture coordinates, index. The texture coordinates carry each vertex's damage level.
    private static GeneratedBuildingRenderer CreateRenderer(TestGraphicsContext graphics, BuildingLayerSet layer, out DeviceBuffer buffer, out DeviceBuffer texCoords)
    {
        var created = new List<IDisposable>();
        GeneratedBuildingRenderer.TestSegmentHandlesCreated = handles => created.AddRange(handles);
        try
        {
            var renderer = new GeneratedBuildingRenderer(
                new GraphicsLoadContext(graphics.Device, graphics.StandardResources, graphics.ShaderResources, graphics.ShaderSetStore),
                layer);
            var devices = created.OfType<DeviceBuffer>().ToList();
            buffer = devices[2];
            texCoords = devices[1];
            return renderer;
        }
        finally
        {
            GeneratedBuildingRenderer.TestSegmentHandlesCreated = null;
        }
    }

    private static BuildingLayerSet Layer()
    {
        var cellX = (int)Math.Floor(Center.X / SyntheticBuildingStructure.CellSizeMeters);
        var cellY = (int)Math.Floor(Center.Y / SyntheticBuildingStructure.CellSizeMeters);
        var row = SyntheticBuildingStructure.Row(2, [[100], [100]], firstCellX: cellX, cellY: cellY);

        // Row's sections are per cell (storey 0, storey 1, roof), two triangles each in part P.
        var sections = row.Sections
            .Select((section, k) => new BuildingSection(section.Id, section.Kind, section.CellX, section.CellY, section.Storey, [new BuildingMeshRange(0, k * 6, 6)], section.MaskCells))
            .ToArray();
        var structure = new BuildingStructure(row.StoreyCount, row.StoreyHeight, row.CellSize, row.MaterialClass, row.MaterialRule, sections, row.Elements);

        var structured = Building("S1", "P", structure, [new BuildingMeshRange(0, 0, StructuredIndexCount)], halfLength: 30d);
        var neighbour = Building("N1", "N", structure: null, [new BuildingMeshRange(0, StructuredIndexCount, IndexCount - StructuredIndexCount)], halfLength: 20d);
        return new BuildingLayerSet([structured, neighbour], [new BuildingMeshChunk(0, 0, [Segment()])]);
    }

    private static GeneratedBuilding Building(string featureId, string partId, BuildingStructure? structure, IReadOnlyList<BuildingMeshRange> ranges, double halfLength)
    {
        const double HalfWidth = 15d;
        static double ToGameUnits(double meters) => meters / UnitConversionPolicy.GeneralsFeetToMeters;

        var positions = new List<VectorPosition>
        {
            new(ToGameUnits(Center.X - halfLength), ToGameUnits(Center.Y - HalfWidth), null),
            new(ToGameUnits(Center.X + halfLength), ToGameUnits(Center.Y - HalfWidth), null),
            new(ToGameUnits(Center.X + halfLength), ToGameUnits(Center.Y + HalfWidth), null),
            new(ToGameUnits(Center.X - halfLength), ToGameUnits(Center.Y + HalfWidth), null),
        };
        positions.Add(positions[0]);

        var heightMeters = SyntheticBuildingStructure.StoreyHeightMeters * 2;
        var footprint = new VectorPolygonGeometry(new VectorRing(positions), []);
        return new GeneratedBuilding(
            "sedan-test",
            featureId,
            new Dictionary<string, string>(),
            heightMeters: heightMeters,
            heightSource: "SourceAttribute",
            heightGameUnits: ToGameUnits(heightMeters),
            roofRule: "Flat",
            roofFallbackReason: null,
            materialVariant: 0,
            seatMethod: "Test",
            supportMinZ: ToGameUnits(Center.Z),
            supportMaxZ: ToGameUnits(Center.Z),
            sinkGameUnits: 1,
            baseZ: ToGameUnits(Center.Z),
            eaveZ: ToGameUnits(Center.Z + heightMeters),
            parts: [new BuildingPart(partId, footprint, 0, 0, ranges)],
            structure: structure);
    }

    private static BuildingMeshSegment Segment()
    {
        var vertices = new BuildingVertex[IndexCount];
        for (var i = 0; i < vertices.Length; i++)
        {
            vertices[i] = new BuildingVertex(i, i * 0.5, 0, 0, 0, -1);
        }

        var indices = Enumerable.Range(0, IndexCount).Select(i => (uint)i).ToArray();
        return new BuildingMeshSegment(0, vertices, indices, 0, 0, 0, 200, 200, 100);
    }

    private static ushort[] ReadIndices(TestGraphicsContext graphics, DeviceBuffer buffer) =>
        ReadBack<ushort>(graphics, buffer, IndexCount);

    private static T[] ReadBack<T>(TestGraphicsContext graphics, DeviceBuffer buffer, int count)
        where T : unmanaged
    {
        var device = graphics.Device;
        var sizeInBytes = (uint)(count * System.Runtime.InteropServices.Marshal.SizeOf<T>());
        using var readback = device.ResourceFactory.CreateBuffer(new BufferDescription(sizeInBytes, BufferUsage.Staging));
        using var commands = device.ResourceFactory.CreateCommandList();
        commands.Begin();
        commands.CopyBuffer(buffer, 0, readback, 0, sizeInBytes);
        commands.End();
        device.SubmitCommands(commands);
        device.WaitForIdle();

        var view = device.Map<T>(readback, MapMode.Read);
        var result = new T[view.Count];
        for (var i = 0; i < view.Count; i++)
        {
            result[i] = view[i];
        }

        device.Unmap(readback);
        return result;
    }

    private Game CreateGame()
    {
        var installation = InstalledFilesTestData.GetInstallation(SageGame.CncGenerals);

        Platform.Start();
        var game = new Game(installation, null, new Configuration { NoAudio = true, SkipStartingBuildings = true }, null);

        var playerSettings = new PlayerSetting[]
        {
            new(0, "FactionAmerica", new ColorRgb(255, 0, 0), 0, PlayerOwner.EasyAi, "USA"),
            new(1, "FactionChina", new ColorRgb(0, 255, 0), 0, PlayerOwner.EasyAi, "China"),
            new(2, "FactionGLA", new ColorRgb(0, 0, 255), 0, PlayerOwner.EasyAi, "GLA"),
        };
        game.StartSkirmishOrMultiPlayerGame("maps/alpine assault/alpine assault.map", new EchoConnection(), playerSettings, 1, isMultiPlayer: false);
        game.StartRun();
        game.VictorySystem.ConditionRule = new NeverDefeatedVictoryConditionRule();
        foreach (var player in game.Scene3D.Players)
        {
            player.DisableAI();
        }

        game.EnableFixedLogicTimestep();
        return game;
    }

    public void Dispose()
    {
        _game?.Dispose();
        GC.SuppressFinalize(this);
    }
}
