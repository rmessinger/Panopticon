using System.Numerics;
using Panopticon.Graphics;
using Panopticon.Graphics.ParticleSystems;
using Panopticon.Graphics.ProjectileStreams;
using Panopticon.Graphics.Tracers;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Veldrid;
using Xunit;

namespace Panopticon.Tests.Graphics.PresentationEffects;

/// <summary>
/// The effect managers refuse to create visuals while <see cref="IGame.PresentationEffectsEnabled"/>
/// is off. Templates here have no emitters, so the particle path needs no graphics device.
/// </summary>
public sealed class PresentationEffectsManagerTests
{
    private static readonly Matrix4x4 Identity = Matrix4x4.Identity;

    private static ParticleSystem.GetMatrixReferenceDelegate IdentityMatrix() => () => ref Identity;

    private static (PresentationTestGame Game, PresentationTestScene Scene) Create(bool effectsEnabled)
    {
        var game = new PresentationTestGame(SageGame.CncGenerals) { PresentationEffectsEnabled = effectsEnabled };
        return (game, new PresentationTestScene(game));
    }

    [Fact]
    public void ParticleSystems_EffectsOff_CreateReturnsNullForBothOverloads()
    {
        var (game, scene) = Create(effectsEnabled: false);
        var manager = new ParticleSystemManager(scene, game.AssetStore.LoadContext);
        var template = new FXParticleSystemTemplate("OffFx");

        Assert.Null(manager.Create(template, Matrix4x4.Identity));
        Assert.Null(manager.Create(template, IdentityMatrix(), () => 1f, () => Vector3.Zero));

        Assert.Empty(manager.Systems);
    }

    [Fact]
    public void ParticleSystems_EffectsOn_CreateKeepsSystemForBothOverloads()
    {
        var (game, scene) = Create(effectsEnabled: true);
        var manager = new ParticleSystemManager(scene, game.AssetStore.LoadContext);
        var template = new FXParticleSystemTemplate("OnFx");

        var byMatrix = manager.Create(template, Matrix4x4.Identity);
        var byReference = manager.Create(template, IdentityMatrix(), () => 1f, () => Vector3.Zero);

        Assert.NotNull(byMatrix);
        Assert.NotNull(byReference);
        Assert.Equal(2, manager.Systems.Count);
        Assert.Same(byMatrix, manager.Systems[0]);
        Assert.Same(byReference, manager.Systems[1]);
    }

    [Fact]
    public void Tracers_EffectsOff_CreateAndCreateTrackingAddNothing()
    {
        var (game, scene) = Create(effectsEnabled: false);
        var manager = new TracerManager(scene, game.AssetStore.LoadContext);
        var color = new ColorRgb(255, 255, 255);

        manager.Create(Vector3.Zero, Vector3.UnitX, color, 10f, 1f, 300f, 1f);
        // Null projectile: the flag must refuse before the projectile is read.
        manager.CreateTracking(null!, color, 10f, 1f);

        Assert.Equal(0, manager.Count);
    }

    [Fact]
    public void Tracers_EffectsOn_CreateKeepsTracer()
    {
        var (game, scene) = Create(effectsEnabled: true);
        var manager = new TracerManager(scene, game.AssetStore.LoadContext);

        manager.Create(Vector3.Zero, Vector3.UnitX, new ColorRgb(255, 255, 255), 10f, 1f, 300f, 1f);

        Assert.Equal(1, manager.Count);
    }

    [GraphicsFact]
    public void ProjectileStreams_EffectsOff_CreateAddsNothing()
    {
        using var device = GraphicsDeviceUtility.CreateGraphicsDevice(null, null);
        using var texture = device.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            1, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled));
        var (game, scene) = Create(effectsEnabled: false);
        var manager = new ProjectileStreamManager(scene, game.AssetStore.LoadContext);

        // Null projectile: the flag must refuse before the projectile is read.
        manager.Create(null!, new W3dProjectileStreamDrawModuleData(), texture);

        Assert.Equal(0, manager.Count);
    }
}
