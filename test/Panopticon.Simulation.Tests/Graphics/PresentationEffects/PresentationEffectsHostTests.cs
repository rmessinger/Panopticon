using System.Numerics;
using Panopticon.Graphics.ParticleSystems;
using Panopticon.Graphics.Tracers;
using Panopticon.Logic;
using Panopticon.Mathematics;
using Panopticon.Simulation;
using Xunit;

namespace Panopticon.Tests.Graphics.PresentationEffects;

/// <summary>
/// SimulationHost turns presentation effects off unless the caller opts in, and a hosted run
/// leaves the effect managers empty.
/// </summary>
public sealed class PresentationEffectsHostTests
{
    [Fact]
    public void NotHosted_EffectsStayOn()
    {
        var game = new PresentationTestGame(SageGame.CncGenerals);

        Assert.True(game.PresentationEffectsEnabled);
    }

    [Fact]
    public void Host_DefaultTurnsEffectsOff()
    {
        var game = new PresentationTestGame(SageGame.CncGenerals);

        _ = new SimulationHost(game.GameEngine, new RtsSimulationDomainModel(game.GameEngine));

        Assert.False(game.PresentationEffectsEnabled);
    }

    [Fact]
    public void Host_OptInKeepsEffectsOn()
    {
        var game = new PresentationTestGame(SageGame.CncGenerals);

        _ = new SimulationHost(game.GameEngine, new RtsSimulationDomainModel(game.GameEngine), presentationEffectsEnabled: true);

        Assert.True(game.PresentationEffectsEnabled);
    }

    [Fact]
    public void HostedRun_CreatesNoEffects()
    {
        var game = new PresentationTestGame(SageGame.CncGenerals);
        var scene = new PresentationTestScene(game);
        var particles = new ParticleSystemManager(scene, game.AssetStore.LoadContext);
        var tracers = new TracerManager(scene, game.AssetStore.LoadContext);
        var host = new SimulationHost(game.GameEngine, new RtsSimulationDomainModel(game.GameEngine));

        host.Run(25);

        // Effects requested after the hosted steps are still refused: the flag holds for the run.
        Assert.Null(particles.Create(new FXParticleSystemTemplate("HostedFx"), Matrix4x4.Identity));
        tracers.Create(Vector3.Zero, Vector3.UnitX, new ColorRgb(255, 255, 255), 10f, 1f, 300f, 1f);

        Assert.Empty(particles.Systems);
        Assert.Equal(0, tracers.Count);
    }
}
