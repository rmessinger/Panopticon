using System;
using System.Linq;
using System.Numerics;
using Panopticon.FX;
using Panopticon.Graphics.ParticleSystems;
using Panopticon.Logic;
using Panopticon.Mathematics;
using Panopticon.Network;
using Panopticon.Terrain;
using Panopticon.Tests.Data;
using Xunit;

namespace Panopticon.Tests.Terrain;

[Collection("SerialGameTests")]
public sealed class CraterEjectaBurstInstalledTests
{
    [GameFact(SageGame.CncGenerals)]
    public void Crater_CreatesOneMortarDebrisAndOneMortarDustAtTheCentreOnTheDeformedSurface()
    {
        RunOnAlpineAssault(game =>
        {
            var manager = game.Scene3D.ParticleSystemManager;
            var heightMap = game.Scene3D.Terrain.HeightMap;
            var debrisBefore = Count(manager, "MortarDebris");
            var dustBefore = Count(manager, "MortarDust");

            var centre = Centre(heightMap, 40, 40);
            var heightBefore = heightMap.GetHeight(centre.X, centre.Y);
            game.TerrainLogic.ApplyDeformation(new TerrainDeformationStamp(centre, 15f, 1.5f));

            Assert.Equal(debrisBefore + 1, Count(manager, "MortarDebris"));
            Assert.Equal(dustBefore + 1, Count(manager, "MortarDust"));

            var heightAfter = heightMap.GetHeight(centre.X, centre.Y);
            var debris = Newest(manager, "MortarDebris");
            var dust = Newest(manager, "MortarDust");

            Assert.InRange(debris.EmitterPosition.X, centre.X - HeightMap.HorizontalScale, centre.X + HeightMap.HorizontalScale);
            Assert.InRange(debris.EmitterPosition.Y, centre.Y - HeightMap.HorizontalScale, centre.Y + HeightMap.HorizontalScale);
            Assert.Equal(heightAfter, debris.EmitterPosition.Z, 3);
            Assert.True(debris.EmitterPosition.Z < heightBefore);
            Assert.Equal(1.0f, debris.BurstScale, 3);

            Assert.InRange(dust.EmitterPosition.X, centre.X - HeightMap.HorizontalScale, centre.X + HeightMap.HorizontalScale);
            Assert.InRange(dust.EmitterPosition.Y, centre.Y - HeightMap.HorizontalScale, centre.Y + HeightMap.HorizontalScale);
            Assert.Equal(heightAfter, dust.EmitterPosition.Z, 3);
            Assert.True(dust.EmitterPosition.Z < heightBefore);
            Assert.Equal(1.0f, dust.BurstScale, 3);

            manager.Update(new TimeInterval(TimeSpan.Zero, TimeSpan.Zero));
            Assert.True(debris.CurrentParticleCount > 0);
        });
    }

    [GameFact(SageGame.CncGenerals)]
    public void LargerCrater_ScalesTheBurstProportionally_WithinTheClamp()
    {
        RunOnAlpineAssault(game =>
        {
            var manager = game.Scene3D.ParticleSystemManager;
            var heightMap = game.Scene3D.Terrain.HeightMap;

            var cases = new (int LatticeX, int LatticeY, float Radius, float ExpectedScale)[]
            {
                (40, 40, 3.048f, 0.35f),
                (60, 40, 15f, 1.0f),
                (80, 40, 22.5f, 1.5f),
                (100, 40, 60f, 1.5f),
            };

            foreach (var (latticeX, latticeY, radius, expectedScale) in cases)
            {
                var centre = Centre(heightMap, latticeX, latticeY);
                game.TerrainLogic.ApplyDeformation(new TerrainDeformationStamp(centre, radius, 1.5f));

                Assert.Equal(expectedScale, Newest(manager, "MortarDebris").BurstScale, 3);
            }
        });
    }

    [GameFact(SageGame.CncGenerals)]
    public void TwiceTheRadius_DoublesParticleSizeAndVelocity()
    {
        RunOnAlpineAssault(game =>
        {
            var manager = game.Scene3D.ParticleSystemManager;
            var template = game.AssetStore.FXParticleSystemTemplates.GetByName("MortarDebris");
            var gravity = ((FXParticleDefaultPhysics)template.Physics).Gravity;
            var origin = Matrix4x4.CreateTranslation(0f, 0f, 1000f);
            var time = new TimeInterval(TimeSpan.Zero, TimeSpan.Zero);

            ParticleSystem single;
            ParticleSystem doubled;

            using (ParticleSystemUtility.BeginSeedScope(77))
            {
                single = manager.Create(template, origin, 1f);
                single.Update(time);
            }

            using (ParticleSystemUtility.BeginSeedScope(77))
            {
                doubled = manager.Create(template, origin, 2f);
                doubled.Update(time);
            }

            try
            {
                var singleSlots = single.Particles.ToArray();
                var doubledSlots = doubled.Particles.ToArray();

                Assert.Equal(doubledSlots.Length, singleSlots.Length);

                var live = 0;

                for (var i = 0; i < singleSlots.Length; i++)
                {
                    var a = singleSlots[i];
                    var b = doubledSlots[i];

                    if (a.Dead)
                    {
                        Assert.True(b.Dead);
                        continue;
                    }

                    live++;

                    Assert.Equal(2f * a.Size, b.Size, 3);
                    Assert.Equal(2f * a.SizeRate, b.SizeRate, 3);

                    // xunit 2.9.3 has no Assert.Equal(Vector3, Vector3, precision) overload, so the
                    // briefed velocity comparison is asserted per component at the same precision.
                    Assert.Equal(2f * a.Velocity.X, b.Velocity.X, 3);
                    Assert.Equal(2f * a.Velocity.Y, b.Velocity.Y, 3);
                    // Update integrates the new particles once in the same call, so Z also carries the
                    // unscaled stock gravity.
                    Assert.Equal(2f * (a.Velocity.Z - gravity), b.Velocity.Z - gravity, 3);
                }

                Assert.Equal(25, live);
            }
            finally
            {
                manager.Remove(single);
                manager.Remove(doubled);
            }
        });
    }

    [GameFact(SageGame.CncGenerals)]
    public void MissingTemplate_AddsNoSystemOnTheInstalledGame()
    {
        RunOnAlpineAssault(game =>
        {
            var manager = game.Scene3D.ParticleSystemManager;
            var heightMap = game.Scene3D.Terrain.HeightMap;
            var debrisBefore = Count(manager, "MortarDebris");
            var dustBefore = Count(manager, "MortarDust");

            var extra = 0;

            using var extraBurst = new CraterEjectaBurst(game.TerrainLogic, _ => null, (_, _, _) => extra++);

            var centre = Centre(heightMap, 40, 40);
            game.TerrainLogic.ApplyDeformation(new TerrainDeformationStamp(centre, 15f, 1.5f));

            Assert.Equal(0, extra);
            Assert.Equal(debrisBefore + 1, Count(manager, "MortarDebris"));
            Assert.Equal(dustBefore + 1, Count(manager, "MortarDust"));
        });
    }

    private static void RunOnAlpineAssault(Action<Game> body)
    {
        Platform.Start();
        try
        {
            using var game = new Game(InstalledFilesTestData.GetInstallation(SageGame.CncGenerals), null,
                new Configuration { NoAudio = true, SkipStartingBuildings = true }, null);
            game.StartSkirmishOrMultiPlayerGame("maps/alpine assault/alpine assault.map", new EchoConnection(),
                [new PlayerSetting(0, "FactionAmerica", new ColorRgb(255, 0, 0), 0, PlayerOwner.EasyAi, "USA")], 1, false);
            body(game);
        }
        finally
        {
            Platform.Stop();
        }
    }

    private static Vector2 Centre(HeightMap heightMap, int latticeX, int latticeY)
    {
        var position = heightMap.GetPosition(latticeX, latticeY);
        return new Vector2(position.X, position.Y);
    }

    private static ParticleSystem Newest(ParticleSystemManager manager, string name)
    {
        return manager.Systems.Last(system => system.Template.Name == name);
    }

    private static int Count(ParticleSystemManager manager, string name)
    {
        return manager.Systems.Count(system => system.Template.Name == name);
    }
}
