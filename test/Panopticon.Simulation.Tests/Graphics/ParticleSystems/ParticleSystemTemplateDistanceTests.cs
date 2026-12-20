using System;
using System.IO;
using System.Numerics;
using System.Text;
using Panopticon.Content;
using Panopticon.Data.Ini;
using Panopticon.Graphics.ParticleSystems;
using Panopticon.Mathematics;
using Panopticon.Tests.Content;
using Panopticon.Tests.Data;
using Xunit;

namespace Panopticon.Tests.Graphics.ParticleSystems;

public sealed class ParticleSystemTemplateDistanceTests
{
    private const string LegacyParticleSystemsIni =
        """
        ParticleSystem MortarDebris
          Priority = WEAPON_EXPLOSION
          IsOneShot = No
          Shader = ALPHA
          Type = PARTICLE
          ParticleName = EXDrtExp01.tga
          AngleX = 0.00 0.00
          AngleY = 0.00 0.00
          AngleZ = -15.00 15.00
          AngularRateX = 0.00 0.00
          AngularRateY = 0.00 0.00
          AngularRateZ = 0.00 0.05
          AngularDamping = 0.99 0.99
          VelocityDamping = 1.00 1.00
          Gravity = -0.15
          Lifetime = 100.00 100.00
          SystemLifetime = 1
          Size = 1.00 1.50
          StartSizeRate = 0.00 0.00
          SizeRate = 0.70 3.00
          SizeRateDamping = 0.98 0.95
          Alpha1 = 1.00 1.00 0
          Alpha2 = 0.00 0.00 150
          Color1 = R:249 G:220 B:132 0
          Color2 = R:0 G:0 B:0 0
          ColorScale = -1.00 -1.00
          BurstDelay = 0.00 0.00
          BurstCount = 25.00 25.00
          InitialDelay = 0.00 0.00
          DriftVelocity = X:0.00 Y:0.00 Z:0.00
          VelocityType = CYLINDRICAL
          VelCylindricalRadial = 0.25 1.00
          VelCylindricalNormal = 0.50 5.00
          VolumeType = CYLINDER
          VolCylinderRadius = 0.50
          VolCylinderLength = 2.50
          IsHollow = No
          IsGroundAligned = No
          IsEmitAboveGroundOnly = No
          IsParticleUpTowardsEmitter = No
          WindMotion = Unused
          WindAngleChangeMin = 0.149924
          WindAngleChangeMax = 0.449946
          WindPingPongStartAngleMin = 0.000000
          WindPingPongStartAngleMax = 0.785398
          WindPingPongEndAngleMin = 5.497787
          WindPingPongEndAngleMax = 6.283185
        End

        ParticleSystem DistanceProbe
          Priority = WEAPON_EXPLOSION
          IsOneShot = No
          Shader = ALPHA
          Type = PARTICLE
          ParticleName = EXDrtExp01.tga
          AngleZ = -15.00 15.00
          VelocityDamping = 1.00 1.00
          Gravity = -0.15
          SlavePosOffset = X:10.0 Y:0.0 Z:20.0
          Lifetime = 100.00 100.00
          Size = 10.00 20.00
          StartSizeRate = 10.00 20.00
          SizeRate = 0.70 3.00
          SizeRateDamping = 0.98 0.95
          BurstDelay = 0.00 0.00
          BurstCount = 25.00 25.00
          InitialDelay = 0.00 0.00
          DriftVelocity = X:1.0 Y:2.0 Z:3.0
          VelocityType = ORTHO
          VelOrthoX = 1.00 2.00
          VelOrthoY = 3.00 4.00
          VelOrthoZ = 5.00 6.00
          VelHemispherical = 10.00 10.00
          VelOutward = 1.00 1.00
          VelOutwardOther = 2.00 2.00
          VelSpherical = 4.00 4.00
          VelCylindricalRadial = 0.25 1.00
          VelCylindricalNormal = 0.50 5.00
          VolumeType = LINE
          VolLineStart = X:1.0 Y:2.0 Z:3.0
          VolLineEnd = X:4.0 Y:5.0 Z:6.0
          VolCylinderRadius = 0.50
          VolCylinderLength = 2.50
          VolSphereRadius = 3.00
          VolBoxHalfSize = X:2.0 Y:4.0 Z:8.0
          IsHollow = No
          WindMotion = Unused
          WindStrength = 15.00
          WindFullStrengthDist = 100.00
          WindZeroStrengthDist = 200.00
        End
        """;

    private const string FxParticleSystemsIni =
        """
        FXParticleSystem FxDistanceCylinder
          System
            Priority = WEAPON_EXPLOSION
            Shader = ALPHA
            Type = PARTICLE
            ParticleName = EXDrtExp01.tga
            SlavePosOffset = X:10.0 Y:0.0 Z:20.0
            Lifetime = 100.00 100.00
            SystemLifetime = 1
            SortLevel = 0
            Size = 10.00 20.00
            StartSizeRate = 10.00 20.00
            BurstDelay = 0.00 0.00
            BurstCount = 25.00 25.00
            InitialDelay = 0.00 0.00
          End
          Update = DefaultUpdate
            SizeRate = 0.70 3.00
            SizeRateDamping = 0.98 0.95
            AngleZ = -15.00 15.00
            AngularRateZ = 0.00 0.05
            AngularDamping = 0.99 0.99
          End
          Physics = DefaultPhysics
            Gravity = -0.15
            VelocityDamping = 1.00 1.00
            DriftVelocity = X:1.0 Y:2.0 Z:3.0
          End
          Draw = DefaultDraw
          End
          Wind = DefaultWind
            WindMotion = Unused
            WindStrength = 15.00
            WindFullStrengthDist = 100.00
            WindZeroStrengthDist = 200.00
          End
          EmissionVelocity = CylindricalEmissionVelocity
            Radial = 0.25 1.00
            Normal = 0.50 5.00
          End
          EmissionVolume = CylinderEmissionVolume
            Radius = 0.50
            Length = 2.50
            Offset = X:1.0 Y:2.0 Z:3.0
            IsHollow = No
          End
        End

        FXParticleSystem FxDistanceRenderObject
          System
            Priority = WEAPON_EXPLOSION
            Shader = ALPHA
            Type = PARTICLE
            Lifetime = 100.00 100.00
            Size = 1.00 1.50
          End
          Update = RenderObjectUpdate
            StartSizeX = 10.00 20.00
            StartSizeY = 1.00 2.00
            StartSizeZ = 3.00 4.00
            SizeRateX = 0.50 1.50
            SizeRateY = 2.00 2.00
            SizeRateZ = 0.10 0.30
            SizeDampingX = 0.90 0.90
            SizeDampingY = 0.80 0.80
            SizeDampingZ = 0.70 0.70
            AngleX = -15.00 15.00
          End
          EmissionVelocity = OrthoEmissionVelocity
            X = 1.00 2.00
            Y = 3.00 4.00
            Z = 5.00 6.00
          End
          EmissionVolume = LineEmissionVolume
            StartPoint = X:1.0 Y:2.0 Z:3.0
            EndPoint = X:4.0 Y:5.0 Z:6.0
          End
        End

        FXParticleSystem FxDistanceOutward
          System
            Priority = WEAPON_EXPLOSION
            Shader = ALPHA
            Type = PARTICLE
            Lifetime = 100.00 100.00
          End
          EmissionVelocity = OutwardEmissionVelocity
            Speed = 7.00 7.00
            OtherSpeed = 8.00 8.00
          End
          EmissionVolume = BoxEmissionVolume
            HalfSize = X:2.0 Y:4.0 Z:8.0
          End
          Event = TerrainCollision
            HeightOffset = 2.00 3.00
          End
        End

        FXParticleSystem FxDistanceSphere
          System
            Priority = WEAPON_EXPLOSION
            Shader = ALPHA
            Type = PARTICLE
            Lifetime = 100.00 100.00
          End
          EmissionVelocity = SphericalEmissionVelocity
            Speed = 4.00 4.00
          End
          EmissionVolume = SphereEmissionVolume
            Radius = 3.00
          End
        End

        FXParticleSystem FxDistanceHemisphere
          System
            Priority = WEAPON_EXPLOSION
            Shader = ALPHA
            Type = PARTICLE
            Lifetime = 100.00 100.00
          End
          EmissionVelocity = HemisphericalEmissionVelocity
            Speed = 10.00 10.00
          End
          EmissionVolume = TerrainFireEmission
            Xoffset = 1.00 2.00
            Yoffset = 3.00 4.00
            Zoffset = 5.00 6.00
            CellEmissionChance = 0.50
          End
        End

        FXParticleSystem FxDistanceLightning
          System
            Priority = WEAPON_EXPLOSION
            Shader = ALPHA
            Type = PARTICLE
            Lifetime = 100.00 100.00
          End
          EmissionVolume = LightningEmission
            StartPoint = X:1.0 Y:2.0 Z:3.0
            EndPoint = X:4.0 Y:5.0 Z:6.0
          End
        End
        """;

    [Fact]
    public void ParticleSystem_MortarDebrisConvertsAtParseBoundary()
    {
        var template = ParseLegacyParticleSystemsIni().FXParticleSystemTemplates.GetByName("MortarDebris").LegacyTemplate!;

        Assert.Equal(-0.04572f, template.Gravity, 5);
        AssertVariable(template.Size, 0.3048f, 0.4572f);
        AssertVariable(template.StartSizeRate, 0f, 0f);
        AssertVariable(template.SizeRate, 0.21336f, 0.9144f);
        AssertVariable(template.VelCylindricalRadial, 0.0762f, 0.3048f);
        AssertVariable(template.VelCylindricalNormal, 0.1524f, 1.524f);
        Assert.Equal(0.1524f, template.VolCylinderRadius, 5);
        Assert.Equal(0.762f, template.VolCylinderLength, 5);
        AssertVector3(template.DriftVelocity, 0f, 0f, 0f);
    }

    [Fact]
    public void ParticleSystem_VolumesVelocitiesAndOffsetsConvertAtParseBoundary()
    {
        var template = ParseLegacyParticleSystemsIni().FXParticleSystemTemplates.GetByName("DistanceProbe").LegacyTemplate!;

        Assert.Equal(-0.04572f, template.Gravity, 5);
        AssertVector3(template.SlavePosOffset, 3.048f, 0f, 6.096f);
        AssertVariable(template.Size, 3.048f, 6.096f);
        AssertVariable(template.StartSizeRate, 3.048f, 6.096f);
        AssertVariable(template.SizeRate, 0.21336f, 0.9144f);
        AssertVector3(template.DriftVelocity, 0.3048f, 0.6096f, 0.9144f);
        AssertVariable(template.VelOrthoX, 0.3048f, 0.6096f);
        AssertVariable(template.VelOrthoY, 0.9144f, 1.2192f);
        AssertVariable(template.VelOrthoZ, 1.524f, 1.8288f);
        AssertVariable(template.VelHemispherical, 3.048f, 3.048f);
        AssertVariable(template.VelOutward, 0.3048f, 0.3048f);
        AssertVariable(template.VelOutwardOther, 0.6096f, 0.6096f);
        AssertVariable(template.VelSpherical, 1.2192f, 1.2192f);
        AssertVariable(template.VelCylindricalRadial, 0.0762f, 0.3048f);
        AssertVariable(template.VelCylindricalNormal, 0.1524f, 1.524f);
        AssertVector3(template.VolLineStart, 0.3048f, 0.6096f, 0.9144f);
        AssertVector3(template.VolLineEnd, 1.2192f, 1.524f, 1.8288f);
        Assert.Equal(0.1524f, template.VolCylinderRadius, 5);
        Assert.Equal(0.762f, template.VolCylinderLength, 5);
        Assert.Equal(0.9144f, template.VolSphereRadius, 5);
        AssertVector3(template.VolBoxHalfSize, 0.6096f, 1.2192f, 2.4384f);
        Assert.Equal(30.48f, template.WindFullStrengthDist, 5);
        Assert.Equal(60.96f, template.WindZeroStrengthDist, 5);
    }

    [Fact]
    public void ParticleSystem_DimensionlessFieldsAreUnchanged()
    {
        var store = ParseLegacyParticleSystemsIni();

        var mortar = store.FXParticleSystemTemplates.GetByName("MortarDebris").LegacyTemplate!;
        AssertVariable(mortar.AngleZ, -15f, 15f);
        AssertVariable(mortar.AngularRateZ, 0f, 0.05f);
        AssertVariable(mortar.AngularDamping, 0.99f, 0.99f);
        AssertVariable(mortar.VelocityDamping, 1f, 1f);
        AssertVariable(mortar.Lifetime, 100f, 100f);
        Assert.Equal(1, mortar.SystemLifetime);
        AssertVariable(mortar.SizeRateDamping, 0.98f, 0.95f);
        AssertVariable(mortar.ColorScale, -1f, -1f);
        AssertVariable(mortar.BurstDelay, 0f, 0f);
        AssertVariable(mortar.BurstCount, 25f, 25f);
        AssertVariable(mortar.InitialDelay, 0f, 0f);
        Assert.Equal(0.149924f, mortar.WindAngleChangeMin, 5);
        Assert.Equal(0.449946f, mortar.WindAngleChangeMax, 5);
        Assert.Equal(0.785398f, mortar.WindPingPongStartAngleMax, 5);

        var probe = store.FXParticleSystemTemplates.GetByName("DistanceProbe").LegacyTemplate!;
        AssertVariable(probe.AngleZ, -15f, 15f);
        AssertVariable(probe.VelocityDamping, 1f, 1f);
        AssertVariable(probe.Lifetime, 100f, 100f);
        AssertVariable(probe.SizeRateDamping, 0.98f, 0.95f);
        AssertVariable(probe.BurstCount, 25f, 25f);
        Assert.Equal(15f, probe.WindStrength, 5);
    }

    [Fact]
    public void LegacyTemplate_FxViewCarriesConvertedValuesWithoutRescaling()
    {
        var template = ParseLegacyParticleSystemsIni().FXParticleSystemTemplates.GetByName("MortarDebris");

        AssertVariable(template.Size, 0.3048f, 0.4572f);

        var velocity = (FXParticleEmissionVelocityCylinder)template.EmissionVelocity;
        AssertVariable(velocity.Radial, 0.0762f, 0.3048f);
        AssertVariable(velocity.Normal, 0.1524f, 1.524f);

        var volume = (FXParticleEmissionVolumeCylinder)template.EmissionVolume;
        Assert.Equal(0.1524f, volume.Radius, 5);
        Assert.Equal(0.762f, volume.Length, 5);

        Assert.Equal(-0.04572f, ((FXParticleDefaultPhysics)template.Physics).Gravity, 5);

        var update = (FXParticleUpdateDefault)template.Update;
        AssertVariable(update.SizeRate, 0.21336f, 0.9144f);
        AssertVariable(update.SizeRateDamping, 0.98f, 0.95f);
    }

    [Fact]
    public void FXParticleSystem_CylinderModulesConvertAtParseBoundary()
    {
        var template = ParseFxParticleSystemsIni().FXParticleSystemTemplates.GetByName("FxDistanceCylinder");

        AssertVector3(template.SlavePosOffset, 3.048f, 0f, 6.096f);
        AssertVariable(template.Size, 3.048f, 6.096f);
        AssertVariable(template.StartSizeRate, 3.048f, 6.096f);
        AssertVariable(template.Lifetime, 100f, 100f);
        AssertVariable(template.BurstCount, 25f, 25f);

        var update = (FXParticleUpdateDefault)template.Update;
        AssertVariable(update.SizeRate, 0.21336f, 0.9144f);
        AssertVariable(update.SizeRateDamping, 0.98f, 0.95f);
        AssertVariable(update.AngleZ, -15f, 15f);
        AssertVariable(update.AngularRateZ, 0f, 0.05f);
        AssertVariable(update.AngularDamping, 0.99f, 0.99f);

        var physics = (FXParticleDefaultPhysics)template.Physics;
        Assert.Equal(-0.04572f, physics.Gravity, 5);
        AssertVariable(physics.VelocityDamping, 1f, 1f);
        AssertVector3(physics.DriftVelocity, 0.3048f, 0.6096f, 0.9144f);

        Assert.Equal(30.48f, template.Wind.WindFullStrengthDist, 5);
        Assert.Equal(60.96f, template.Wind.WindZeroStrengthDist, 5);
        Assert.Equal(15f, template.Wind.WindStrength, 5);

        var velocity = (FXParticleEmissionVelocityCylinder)template.EmissionVelocity;
        AssertVariable(velocity.Radial, 0.0762f, 0.3048f);
        AssertVariable(velocity.Normal, 0.1524f, 1.524f);

        var volume = (FXParticleEmissionVolumeCylinder)template.EmissionVolume;
        Assert.Equal(0.1524f, volume.Radius, 5);
        Assert.Equal(0.762f, volume.Length, 5);
        AssertVector3(volume.Offset, 0.3048f, 0.6096f, 0.9144f);
    }

    [Fact]
    public void FXParticleSystem_RenderObjectLineAndLightningModulesConvertAtParseBoundary()
    {
        var store = ParseFxParticleSystemsIni();

        var renderObject = store.FXParticleSystemTemplates.GetByName("FxDistanceRenderObject");
        var update = (FXParticleUpdateRenderObject)renderObject.Update;
        AssertVariable(update.StartSizeX, 3.048f, 6.096f);
        AssertVariable(update.StartSizeY, 0.3048f, 0.6096f);
        AssertVariable(update.StartSizeZ, 0.9144f, 1.2192f);
        AssertVariable(update.SizeRateX, 0.1524f, 0.4572f);
        AssertVariable(update.SizeRateY, 0.6096f, 0.6096f);
        AssertVariable(update.SizeRateZ, 0.03048f, 0.09144f);
        AssertVariable(update.SizeDampingX, 0.9f, 0.9f);
        AssertVariable(update.SizeDampingY, 0.8f, 0.8f);
        AssertVariable(update.SizeDampingZ, 0.7f, 0.7f);
        AssertVariable(update.AngleX, -15f, 15f);
        AssertVariable(renderObject.Size, 0.3048f, 0.4572f);

        var ortho = (FXParticleEmissionVelocityOrtho)renderObject.EmissionVelocity;
        AssertVariable(ortho.X, 0.3048f, 0.6096f);
        AssertVariable(ortho.Y, 0.9144f, 1.2192f);
        AssertVariable(ortho.Z, 1.524f, 1.8288f);

        var line = (FXParticleEmissionVolumeLine)renderObject.EmissionVolume;
        AssertVector3(line.StartPoint, 0.3048f, 0.6096f, 0.9144f);
        AssertVector3(line.EndPoint, 1.2192f, 1.524f, 1.8288f);

        var lightning = store.FXParticleSystemTemplates.GetByName("FxDistanceLightning");
        var lightningVolume = (FXParticleEmissionVolumeLightning)lightning.EmissionVolume;
        AssertVector3(lightningVolume.StartPoint, 0.3048f, 0.6096f, 0.9144f);
        AssertVector3(lightningVolume.EndPoint, 1.2192f, 1.524f, 1.8288f);
    }

    [Fact]
    public void FXParticleSystem_OutwardSphereHemisphereAndEventModulesConvertAtParseBoundary()
    {
        var store = ParseFxParticleSystemsIni();

        var outward = store.FXParticleSystemTemplates.GetByName("FxDistanceOutward");
        var outwardVelocity = (FXParticleEmissionVelocityOutward)outward.EmissionVelocity;
        AssertVariable(outwardVelocity.Speed, 2.1336f, 2.1336f);
        AssertVariable(outwardVelocity.OtherSpeed, 2.4384f, 2.4384f);
        var box = (FXParticleEmissionVolumeBox)outward.EmissionVolume;
        AssertVector3(box.HalfSize, 0.6096f, 1.2192f, 2.4384f);
        var collision = (FXParticleEventCollision)outward.Event;
        AssertVariable(collision.HeightOffset, 0.6096f, 0.9144f);

        var sphere = store.FXParticleSystemTemplates.GetByName("FxDistanceSphere");
        var sphereVelocity = (FXParticleEmissionVelocitySphere)sphere.EmissionVelocity;
        AssertVariable(sphereVelocity.Speed, 1.2192f, 1.2192f);
        var sphereVolume = (FXParticleEmissionVolumeSphere)sphere.EmissionVolume;
        Assert.Equal(0.9144f, sphereVolume.Radius, 5);

        var hemisphere = store.FXParticleSystemTemplates.GetByName("FxDistanceHemisphere");
        var hemisphereVelocity = (FXParticleEmissionVelocityHemisphere)hemisphere.EmissionVelocity;
        AssertVariable(hemisphereVelocity.Speed, 3.048f, 3.048f);
        var terrainFire = (FXParticleEmissionVolumeTerrainFire)hemisphere.EmissionVolume;
        AssertVariable(terrainFire.Xoffset, 0.3048f, 0.6096f);
        AssertVariable(terrainFire.Yoffset, 0.9144f, 1.2192f);
        AssertVariable(terrainFire.Zoffset, 1.524f, 1.8288f);
        Assert.Equal(0.5f, terrainFire.CellEmissionChance, 5);
    }

    [Fact]
    public void FXParticleSystem_DimensionlessFieldsAreUnchanged()
    {
        var store = ParseFxParticleSystemsIni();

        var cylinder = store.FXParticleSystemTemplates.GetByName("FxDistanceCylinder");
        var update = (FXParticleUpdateDefault)cylinder.Update;
        AssertVariable(update.AngleZ, -15f, 15f);
        AssertVariable(update.AngularRateZ, 0f, 0.05f);
        AssertVariable(update.AngularDamping, 0.99f, 0.99f);
        AssertVariable(update.SizeRateDamping, 0.98f, 0.95f);
        AssertVariable(((FXParticleDefaultPhysics)cylinder.Physics).VelocityDamping, 1f, 1f);
        Assert.Equal(15f, cylinder.Wind.WindStrength, 5);
        AssertVariable(cylinder.Lifetime, 100f, 100f);
        AssertVariable(cylinder.BurstCount, 25f, 25f);

        var renderObject = (FXParticleUpdateRenderObject)store.FXParticleSystemTemplates.GetByName("FxDistanceRenderObject").Update;
        AssertVariable(renderObject.SizeDampingX, 0.9f, 0.9f);
        AssertVariable(renderObject.SizeDampingY, 0.8f, 0.8f);
        AssertVariable(renderObject.SizeDampingZ, 0.7f, 0.7f);
        AssertVariable(renderObject.AngleX, -15f, 15f);

        var terrainFire = (FXParticleEmissionVolumeTerrainFire)store.FXParticleSystemTemplates.GetByName("FxDistanceHemisphere").EmissionVolume;
        Assert.Equal(0.5f, terrainFire.CellEmissionChance, 5);
    }

    [GameFact(SageGame.CncGenerals)]
    public void InstalledMortarDebrisGravityIsMetric()
    {
        using var files = InstalledFilesTestData.GetInstallation(SageGame.CncGenerals).CreateFileSystem();
        var assets = new AssetStore(SageGame.CncGenerals, files, null, null, null, null, null, OnDemandAssetLoadStrategy.None);
        assets.PushScope();
        foreach (var file in files.GetFilesInDirectory("Data/INI", "*.ini", SearchOption.AllDirectories))
        {
            if (!file.FilePath.Contains("particlesystem", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            new IniParser(file, assets, SageGame.CncGenerals, new IniDataContext(), Encoding.UTF8).ParseFile();
        }

        var template = assets.FXParticleSystemTemplates.GetByName("MortarDebris");
        Assert.NotNull(template);
        Assert.NotNull(template.LegacyTemplate);
        Assert.Equal(-0.04572f, template.LegacyTemplate.Gravity, 5);
        Assert.Equal(-0.04572f, ((FXParticleDefaultPhysics)template.Physics).Gravity, 5);
    }

    private static AssetStore ParseParticleSystemsIni(string iniText)
    {
        var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(@"Data\INI\ParticleSystem.ini", iniText);
        var assetStore = new AssetStore(SageGame.CncGenerals, fileSystem, null, null, null, null, null, OnDemandAssetLoadStrategy.None);
        assetStore.PushScope();
        var parser = new IniParser(fileSystem.GetFile(@"Data\INI\ParticleSystem.ini")!, assetStore, SageGame.CncGenerals, new IniDataContext(), Encoding.UTF8);
        parser.ParseFile();
        return assetStore;
    }

    private static AssetStore ParseLegacyParticleSystemsIni() => ParseParticleSystemsIni(LegacyParticleSystemsIni);

    private static AssetStore ParseFxParticleSystemsIni() => ParseParticleSystemsIni(FxParticleSystemsIni);

    private static void AssertVariable(RandomVariable variable, float low, float high)
    {
        Assert.Equal(low, variable.Low, 5);
        Assert.Equal(high, variable.High, 5);
    }

    private static void AssertVector3(Vector3 vector, float x, float y, float z)
    {
        Assert.Equal(x, vector.X, 5);
        Assert.Equal(y, vector.Y, 5);
        Assert.Equal(z, vector.Z, 5);
    }
}
