using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Data.Map;
using Panopticon.FX;
using Panopticon.Graphics.ParticleSystems;
using Panopticon.Terrain;
using Xunit;

namespace Panopticon.Tests.FX;

public sealed class CraterEjectaBurstTests : MockedGameTest
{
    private const int MapSize = 40;

    private const ushort BaseElevation = 100;

    [Fact]
    public void Crater_PlaysDebrisThenDustAtTheCentreOnTheDeformedSurface_ScaledByRadius()
    {
        var data = InstallFlatMap();
        var debris = new FXParticleSystemTemplate("MortarDebris");
        var dust = new FXParticleSystemTemplate("MortarDust");
        var created = new List<(FXParticleSystemTemplate Template, Vector3 Position, float Scale)>();

        using var burst = new CraterEjectaBurst(
            Generals.TerrainLogic,
            name => name == "MortarDebris" ? debris : name == "MortarDust" ? dust : null,
            (template, position, scale) => created.Add((template, position, scale)));

        var centre = Lattice(20, 20);
        Generals.TerrainLogic.ApplyDeformation(new TerrainDeformationStamp(centre, 22.5f, 3f));

        Assert.Equal(2, created.Count);
        Assert.Same(debris, created[0].Template);
        Assert.Same(dust, created[1].Template);

        var deformedHeight = Generals.TerrainLogic.HeightMap.GetHeight(centre.X, centre.Y);

        foreach (var entry in new[] { created[0], created[1] })
        {
            Assert.Equal(centre.X, entry.Position.X, 3);
            Assert.Equal(centre.Y, entry.Position.Y, 3);
            Assert.Equal(deformedHeight, entry.Position.Z, 3);
            Assert.True(entry.Position.Z < (BaseElevation * data.VerticalScale));
            Assert.Equal(0.75f, entry.Scale, 3);
        }

        Generals.TerrainLogic.ApplyDeformation(new TerrainDeformationStamp(Lattice(10, 10), 7.5f, 3f));

        Assert.Equal(4, created.Count);
        Assert.Equal(0.25f, created[2].Scale, 3);
        Assert.Equal(0.25f, created[3].Scale, 3);
        Assert.Equal(3f * created[2].Scale, created[0].Scale, 3);
    }

    [Fact]
    public void MissingTemplate_CreatesNoSystem_AndRaisesNoException()
    {
        InstallFlatMap();
        var created = new List<(FXParticleSystemTemplate Template, Vector3 Position, float Scale)>();

        using var burst = new CraterEjectaBurst(
            Generals.TerrainLogic,
            _ => null,
            (template, position, scale) => created.Add((template, position, scale)));

        Generals.TerrainLogic.ApplyDeformation(new TerrainDeformationStamp(Lattice(20, 20), 22.5f, 3f));

        Assert.Empty(created);
        Assert.Null(Generals.GameEngine.ParticleSystems);
    }

    [Fact]
    public void HeadlessHost_CraterRaisesNoException_AndCreatesNoSystem()
    {
        InstallFlatMap();
        var centre = Lattice(20, 20);
        var before = Generals.TerrainLogic.HeightMap.GetHeight(centre.X, centre.Y);

        Generals.TerrainLogic.ApplyDeformation(new TerrainDeformationStamp(centre, 22.5f, 3f));

        var after = Generals.TerrainLogic.HeightMap.GetHeight(centre.X, centre.Y);
        Assert.True(after < before);

        var recorded = new List<(FXParticleSystemTemplate Template, Vector3 Position, float Scale)>();

        using var burst = new CraterEjectaBurst(
            Generals.TerrainLogic,
            _ => null,
            (template, position, scale) => recorded.Add((template, position, scale)));

        Generals.TerrainLogic.ApplyDeformation(new TerrainDeformationStamp(Lattice(10, 10), 7.5f, 3f));

        Assert.Empty(recorded);
    }

    [Fact]
    public void Dispose_Unsubscribes_FromCraterApplied()
    {
        InstallFlatMap();
        var debris = new FXParticleSystemTemplate("MortarDebris");
        var dust = new FXParticleSystemTemplate("MortarDust");
        var created = new List<(FXParticleSystemTemplate Template, Vector3 Position, float Scale)>();

        var burst = new CraterEjectaBurst(
            Generals.TerrainLogic,
            name => name == "MortarDebris" ? debris : name == "MortarDust" ? dust : null,
            (template, position, scale) => created.Add((template, position, scale)));

        Generals.TerrainLogic.ApplyDeformation(new TerrainDeformationStamp(Lattice(20, 20), 22.5f, 3f));
        Assert.Equal(2, created.Count);

        burst.Dispose();

        Generals.TerrainLogic.ApplyDeformation(new TerrainDeformationStamp(Lattice(10, 10), 7.5f, 3f));

        Assert.Equal(2, created.Count);
    }

    private HeightMapData InstallFlatMap()
    {
        var grid = new ushort[MapSize, MapSize];

        for (var y = 0; y < MapSize; y++)
        {
            for (var x = 0; x < MapSize; x++)
            {
                grid[x, y] = BaseElevation;
            }
        }

        var data = HeightMapData.Create(0, grid);
        Generals.TerrainLogic.SetHeightMapData(data);
        return data;
    }

    private static Vector2 Lattice(int x, int y)
    {
        return new Vector2(x * HeightMap.HorizontalScale, y * HeightMap.HorizontalScale);
    }
}
