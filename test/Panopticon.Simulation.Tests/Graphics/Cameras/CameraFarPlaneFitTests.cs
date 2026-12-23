using System.Numerics;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Graphics.Cameras;
using Panopticon.Mathematics;
using Xunit;

namespace Panopticon.Tests.Graphics.Cameras;

public class CameraFarPlaneFitTests
{
    [Fact]
    public void ExtendsFarPlaneToIncludeLargeMap()
    {
        var camera = new Camera(() => new Veldrid.Viewport { Width = 800, Height = 600 });
        var bounds = new AxisAlignedBoundingBox(Vector3.Zero, new Vector3(2200, 2322, 50));
        var center = bounds.GetCenter();
        var position = center + new Vector3(0, -2500, 3527);
        camera.SetLookAt(position, center, Vector3.UnitZ);

        Assert.False(camera.BoundingFrustum.Contains(center));
        Assert.True(Vector3.Distance(position, center) > camera.FarPlaneDistance);

        camera.EnsureFarPlaneReaches(bounds);

        Assert.True(camera.BoundingFrustum.Contains(center));
        Assert.True(camera.BoundingFrustum.Intersects(bounds));
        Assert.True(camera.FarPlaneDistance >= Vector3.Distance(position, new Vector3(0, 0, 0)));
    }

    [Fact]
    public void RetailMapLeavesDefaultFarPlaneAndProjectionUnchanged()
    {
        var camera = new Camera(() => new Veldrid.Viewport { Width = 800, Height = 600 });
        var bounds = new AxisAlignedBoundingBox(Vector3.Zero, new Vector3(1219, 1219, 50));
        camera.SetLookAt(new Vector3(609.5f, 609.5f, 1000), new Vector3(609.5f, 609.5f, 0), Vector3.UnitZ);
        var projection = camera.Projection;

        camera.EnsureFarPlaneReaches(bounds);

        Assert.Equal(12000f * (float)UnitConversionPolicy.GeneralsFeetToMeters, camera.FarPlaneDistance);
        Assert.Equal(projection, camera.Projection);
    }

    [Fact]
    public void EmptyBoundsLeaveFarPlaneUnchanged()
    {
        var camera = new Camera(() => new Veldrid.Viewport { Width = 800, Height = 600 });
        var farPlane = camera.FarPlaneDistance;
        camera.EnsureFarPlaneReaches(new AxisAlignedBoundingBox(Vector3.One, Vector3.Zero));
        Assert.Equal(farPlane, camera.FarPlaneDistance);
    }

    [Fact]
    public void FarPlaneOnlyGrows()
    {
        var camera = new Camera(() => new Veldrid.Viewport { Width = 800, Height = 600 });
        var bounds = new AxisAlignedBoundingBox(Vector3.Zero, new Vector3(2200, 2322, 50));
        var center = bounds.GetCenter();
        camera.SetLookAt(center + new Vector3(0, -2500, 3527), center, Vector3.UnitZ);
        camera.EnsureFarPlaneReaches(bounds);
        var grown = camera.FarPlaneDistance;
        camera.SetLookAt(new Vector3(1100, 1161, 100), Vector3.Zero, Vector3.UnitZ);
        camera.EnsureFarPlaneReaches(bounds);
        Assert.Equal(grown, camera.FarPlaneDistance);
    }
}
