using System;
using System.Text;
using Panopticon.Content;
using Panopticon.Data.Ini;
using Panopticon.FX;
using Panopticon.IO;
using Panopticon.Tests.Content;
using Xunit;

namespace Panopticon.Tests.FX;

public class FXNuggetDistanceTests
{
    private static FXList ParseFxList(string contents, SageGame game = SageGame.CncGenerals)
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(@"Data\INI\TestDistance.ini", contents);
        var assetStore = new AssetStore(game, fileSystem, null, null, null, null, null, OnDemandAssetLoadStrategy.None);
        assetStore.PushScope();
        var parser = new IniParser(fileSystem.GetFile(@"Data\INI\TestDistance.ini")!, assetStore, game, new IniDataContext(), Encoding.UTF8);
        parser.ParseFile();
        return assetStore.FXLists.GetByName("TestDistanceFX");
    }

    [Fact]
    public void ParticleDistancesAreConvertedAtParseBoundary()
    {
        var list = ParseFxList("""
            FXList TestDistanceFX
              ParticleSystem
                Offset = X:1 Y:2 Z:3
                Height = 10 20
                Radius = 15 30
                TargetOffset = X:4 Y:5 Z:6
                Count = 7
              End
            End
            """);
        var nugget = Assert.IsType<ParticleSystemFXNugget>(Assert.Single(list.Nuggets));
        Assert.Equal(new System.Numerics.Vector3(.3048f, .6096f, .9144f), nugget.Offset);
        Assert.Equal(3.048f, nugget.Height.Low);
        Assert.Equal(6.096f, nugget.Height.High);
        Assert.Equal(Panopticon.Mathematics.DistributionType.Uniform, nugget.Height.DistributionType);
        Assert.Equal(4.572f, nugget.Radius.Low);
        Assert.Equal(9.144f, nugget.Radius.High);
        Assert.Equal(Panopticon.Mathematics.DistributionType.Uniform, nugget.Radius.DistributionType);
        Assert.Equal(new System.Numerics.Vector3(1.2192f, 1.524f, 1.8288f), nugget.TargetOffset);
        Assert.Equal(7, nugget.Count);
    }

    [Fact]
    public void ScorchAndLightPulseDistancesAreConvertedWithoutChangingOtherFields()
    {
        var list = ParseFxList("""
            FXList TestDistanceFX
              TerrainScorch
                Radius = 15
                RandomRange = X:10 Y:20
              End
              LightPulse
                Radius = 30
                RadiusAsPercentOfObjectSize = 25%
                IncreaseTime = 100
                DecreaseTime = 200
              End
            End
            """);
        var scorch = Assert.IsType<TerrainScorchFXNugget>(list.Nuggets[0]);
        Assert.Equal(4.572f, scorch.Radius);
        Assert.Equal(new System.Numerics.Vector2(3.048f, 6.096f), scorch.RandomRange);
        var pulse = Assert.IsType<LightPulseFXNugget>(list.Nuggets[1]);
        Assert.Equal(9.144f, (float)pulse.Radius!.Value);
        Assert.Equal(.25f, (float)pulse.RadiusAsPercentOfObjectSize!.Value);
        Assert.Equal(TimeSpan.FromMilliseconds(100), pulse.IncreaseTime);
        Assert.Equal(TimeSpan.FromMilliseconds(200), pulse.DecreaseTime);
    }

    [Fact]
    public void CursorDistancesAreConvertedAndOtherFieldsArePreserved()
    {
        var list = ParseFxList("""
            FXList TestDistanceFX
              CursorParticleSystem
                BurstCount = 8
                ParticleLife = 10 10
                SystemLife = 20 20
                DriftVelX = 1 2
                DriftVelY = 3 4
              End
            End
            """, SageGame.Bfme);
        var nugget = Assert.IsType<CursorParticleSystemFXNugget>(Assert.Single(list.Nuggets));
        Assert.Equal(.3048f, nugget.DriftVelX.Low);
        Assert.Equal(.6096f, nugget.DriftVelX.High);
        Assert.Equal(.9144f, nugget.DriftVelY.Low);
        Assert.Equal(1.2192f, nugget.DriftVelY.High);
        Assert.Equal(8, nugget.BurstCount);
        Assert.Equal(10f, nugget.ParticleLife.Low);
        Assert.Equal(20f, nugget.SystemLife.Low);
    }

    [Fact]
    public void ShakerDecalAndBuffDistancesAreConverted()
    {
        var list = ParseFxList("""
            FXList TestDistanceFX
              CameraShakerVolume
                Radius = 40
                Duration_Seconds = 2.5
                Amplitude_Degrees = 3
              End
              DynamicDecal
                Size = 20
                Offset = X:1 Y:2
                StartingDelay = 4
                Lifetime = 50
                OpacityStart = 10
                OpacityFadeTimeOne = 11
                OpacityPeak = 12
                OpacityPeakTime = 13
                OpacityFadeTimeTwo = 14
                OpacityEnd = 15
              End
              BuffNugget
                Extrusion = 10
                BuffLifeTime = 400
              End
            End
            """);
        var shaker = Assert.IsType<CameraShakerVolumeFXNugget>(list.Nuggets[0]);
        Assert.Equal(12.192f, shaker.Radius);
        Assert.Equal(2.5f, shaker.Duration);
        Assert.Equal(3f, shaker.Amplitude);
        var decal = Assert.IsType<DynamicDecalFXNugget>(list.Nuggets[1]);
        Assert.Equal(6.096f, decal.Size);
        Assert.Equal(new System.Numerics.Vector2(.3048f, .6096f), decal.Offset);
        Assert.Equal(4, decal.StartingDelay);
        Assert.Equal(50, decal.Lifetime);
        Assert.Equal(10, decal.OpacityStart);
        Assert.Equal(11, decal.OpacityFadeTimeOne);
        Assert.Equal(12, decal.OpacityPeak);
        Assert.Equal(13, decal.OpacityPeakTime);
        Assert.Equal(14, decal.OpacityFadeTimeTwo);
        Assert.Equal(15, decal.OpacityEnd);
        var buff = Assert.IsType<BuffNugget>(list.Nuggets[2]);
        Assert.Equal(3.048f, buff.Extrusion);
        Assert.Equal(400, buff.BuffLifeTime);
    }

    [Fact]
    public void TracerDistancesAreConvertedWithoutChangingOtherFields()
    {
        var list = ParseFxList("""
            FXList TestDistanceFX
              Tracer
                Length = 20
                Width = 0.5
                Speed = 600
                DecayAt = 0.5
                Probability = 0.5
              End
            End
            """);
        var nugget = Assert.IsType<TracerFXNugget>(Assert.Single(list.Nuggets));
        Assert.Equal(6.096f, nugget.Length);
        Assert.Equal(.1524f, nugget.Width);
        Assert.Equal(182.88f, (float)nugget.Speed);
        Assert.Equal(.5f, nugget.DecayAt);
        Assert.Equal(.5f, nugget.Probability);
    }
}
