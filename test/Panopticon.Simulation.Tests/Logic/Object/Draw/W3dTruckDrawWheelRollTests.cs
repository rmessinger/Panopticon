using System;
using System.Numerics;
using Panopticon.Logic.Object;
using Xunit;

namespace Panopticon.Tests.Logic.Object.Draw;

public sealed class W3dTruckDrawWheelRollTests
{
    private static Vector3 Forward(float yawRadians, float distance) =>
        new(MathF.Cos(yawRadians) * distance, MathF.Sin(yawRadians) * distance, 0f);

    [Fact]
    public void ForwardTravel_AccumulatesProjectedDistance()
    {
        var odometer = new ForwardTravelOdometer();
        odometer.Add(Forward(0f, 1f), 0f);
        odometer.Add(Forward(MathF.PI / 2f, 2f), MathF.PI / 2f);

        Assert.InRange(odometer.Distance, 3f - 0.0001f, 3f + 0.0001f);
    }

    [Fact]
    public void ReverseTravel_SubtractsDistance()
    {
        var odometer = new ForwardTravelOdometer();
        odometer.Add(Forward(0f, 2f), 0f);
        odometer.Add(Forward(0f, -1f), 0f);

        Assert.InRange(odometer.Distance, 1f - 0.0001f, 1f + 0.0001f);
    }

    [Fact]
    public void PerpendicularTravel_AddsNothing()
    {
        var odometer = new ForwardTravelOdometer();
        var yaw = MathF.PI / 4f;
        odometer.Add(new Vector3(-MathF.Sin(yaw), MathF.Cos(yaw), 0f), yaw);
        odometer.Add(new Vector3(0f, 3f, 0f), 0f);

        Assert.Equal(0f, odometer.Distance, 4);
    }

    [Fact]
    public void ZeroDisplacement_AddsNothing()
    {
        var odometer = new ForwardTravelOdometer();

        for (var tick = 0; tick < 20; tick++)
        {
            odometer.Add(Vector3.Zero, MathF.PI / 3f);
        }

        Assert.Equal(0f, odometer.Distance, 4);
    }

    [Fact]
    public void LongRun_AccumulatesUnwrappedWithoutWrapping()
    {
        var odometer = new ForwardTravelOdometer();

        for (var tick = 0; tick < 200; tick++)
        {
            odometer.Add(Forward(0f, 10f), 0f);
        }

        Assert.InRange(odometer.Distance, 2000f - 0.01f, 2000f + 0.01f);
        Assert.True(odometer.Distance > 360f, "long-run accumulation must exceed a 360-degree-equivalent distance without wrapping.");
    }

    [Fact]
    public void TurningThenReversal_PerTickSumDiffersFromEndYawChord()
    {
        const float yawStep = 0.05f;
        const int arcTicks = 20;
        const int reverseTicks = 10;
        const float arcStep = 1f;
        const float reverseStep = -0.5f;

        var odometer = new ForwardTravelOdometer();
        var totalDisplacement = Vector3.Zero;

        for (var i = 1; i <= arcTicks; i++)
        {
            var yaw = i * yawStep;
            var displacement = Forward(yaw, arcStep);
            odometer.Add(displacement, yaw);
            totalDisplacement += displacement;
        }

        var afterArc = odometer.Distance;

        for (var i = arcTicks + 1; i <= arcTicks + reverseTicks; i++)
        {
            var yaw = i * yawStep;
            var displacement = Forward(yaw, reverseStep);
            odometer.Add(displacement, yaw);
            totalDisplacement += displacement;
        }

        // Independent per-tick sum over the same tick table: each tick's displacement dotted
        // with its own yaw at the moment the movement was applied.
        var expected = 0f;
        for (var i = 1; i <= arcTicks + reverseTicks; i++)
        {
            var yaw = i * yawStep;
            var step = i <= arcTicks ? arcStep : reverseStep;
            expected += (MathF.Cos(yaw) * step * MathF.Cos(yaw)) + (MathF.Sin(yaw) * step * MathF.Sin(yaw));
        }

        Assert.InRange(odometer.Distance - expected, -0.01f, 0.01f);

        // The old render-sampled end-yaw chord (total displacement dotted with the final yaw)
        // diverges on this trajectory; this control must discriminate the two approaches.
        var finalYaw = (arcTicks + reverseTicks) * yawStep;
        var chord = (totalDisplacement.X * MathF.Cos(finalYaw)) + (totalDisplacement.Y * MathF.Sin(finalYaw));
        Assert.True(
            MathF.Abs(chord - odometer.Distance) > 0.5f,
            $"chord {chord:F3} vs odometer {odometer.Distance:F3}: the control no longer discriminates the old chord approach.");

        Assert.True(odometer.Distance > 10f, $"final distance {odometer.Distance:F3} must exceed 10 (forward arc dominates).");
        Assert.True(
            odometer.Distance < afterArc,
            $"reversal ticks must reduce the distance: after arc {afterArc:F3}, final {odometer.Distance:F3}.");
    }

    [Fact]
    public void TireRollQuaternion_PositiveRollMovesTopOfTireForward()
    {
        // Model space: +X forward, +Z up, +Y the axle. A forward roll carries the top of the
        // tire toward +X, the same axis and sign as the engine's Rotate_Y.
        var top = Vector3.Transform(Vector3.UnitZ, W3dTruckDraw.TireRollQuaternion(2f));

        Assert.InRange(top.X, MathF.Sin(2f) - 1e-6f, MathF.Sin(2f) + 1e-6f);
        Assert.InRange(top.Z, MathF.Cos(2f) - 1e-6f, MathF.Cos(2f) + 1e-6f);
        Assert.Equal(0f, top.Y, 6);
    }

    [Fact]
    public void TireRollQuaternion_NegativeRollMovesTopOfTireBackward()
    {
        var top = Vector3.Transform(Vector3.UnitZ, W3dTruckDraw.TireRollQuaternion(-2f));

        Assert.True(top.X < 0f, $"reverse roll moved the tire top forward: {top}.");
        Assert.InRange(top.Z, MathF.Cos(2f) - 1e-6f, MathF.Cos(2f) + 1e-6f);
    }
}
