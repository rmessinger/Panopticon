using System;
using System.Numerics;
using Panopticon.Graphics.Tracers;
using Panopticon.Mathematics;
using Panopticon.Tests.Graphics.PresentationEffects;
using Xunit;

namespace Panopticon.Tests.Graphics.Tracers;

public sealed class TracerManagerTests
{
    private static readonly ColorRgb White = new(255, 255, 255);

    private static (PresentationTestGame Game, PresentationTestScene Scene) Create()
    {
        var game = new PresentationTestGame(SageGame.CncGenerals) { PresentationEffectsEnabled = true };
        return (game, new PresentationTestScene(game));
    }

    [Fact]
    public void Tracer_ZeroSpeedUsesDefaultOf91Point44MetresPerSecond()
    {
        var (game, scene) = Create();
        var manager = new TracerManager(scene, game.AssetStore.LoadContext);

        manager.Create(Vector3.Zero, Vector3.UnitX, White, 10f, 1f, 0f, 1f);

        Assert.Equal(91.44f, manager.SpeedAt(0), 3);
    }

    [Fact]
    public void Tracer_SurvivesJustBelowMaxFlightDistanceAndIsRemovedJustPast()
    {
        var (game, scene) = Create();
        var manager = new TracerManager(scene, game.AssetStore.LoadContext);
        manager.Create(Vector3.Zero, Vector3.UnitX, White, 10f, 1f, 100f, 1f);

        // The first update only records the clock; the second travels 1.2191 s at 100 m/s.
        manager.Update(new TimeInterval(TimeSpan.FromSeconds(1), TimeSpan.Zero));
        manager.Update(new TimeInterval(TimeSpan.FromSeconds(2.2191), TimeSpan.FromSeconds(1.2191)));

        Assert.Equal(1, manager.Count);
        Assert.Equal(121.91f, manager.TraveledAt(0), 2);

        // 0.0002 s more takes it to 121.93 m, just past the 121.92 m (400 ft) limit.
        manager.Update(new TimeInterval(TimeSpan.FromSeconds(2.2193), TimeSpan.FromSeconds(0.0002)));

        Assert.Equal(0, manager.Count);
    }

    [Fact]
    public void Tracer_ZeroLengthAndWidthClampToMinimums()
    {
        var (game, scene) = Create();
        var manager = new TracerManager(scene, game.AssetStore.LoadContext);

        manager.Create(Vector3.Zero, Vector3.UnitX, White, 0f, 0f, 100f, 1f);

        Assert.Equal(0.03048f, manager.LengthAt(0), 5);
        Assert.Equal(0.01524f, manager.WidthAt(0), 5);
    }

    [Fact]
    public void Tracer_RetailSizedLengthAndWidthAreUnchanged()
    {
        var (game, scene) = Create();
        var manager = new TracerManager(scene, game.AssetStore.LoadContext);

        // Retail Length 10 ft and Width 0.3 ft.
        manager.Create(Vector3.Zero, Vector3.UnitX, White, 3.048f, 0.09144f, 100f, 1f);

        Assert.Equal(3.048f, manager.LengthAt(0), 5);
        Assert.Equal(0.09144f, manager.WidthAt(0), 5);
    }
}
