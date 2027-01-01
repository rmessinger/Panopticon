using System;
using System.Numerics;
using System.Reflection;
using Panopticon.Client;
using Panopticon.Logic.Object;
using Panopticon.Tests.Data;
using Xunit;

namespace Panopticon.Tests.Logic.Object.Update;

[Collection("SerialGameTests")]
public sealed class JetAIUpdatePoseCostTests
{
    private const int MaximumTicks = 8000;

    [GameFact(SageGame.CncGenerals)]
    public void CruiseFrame_DoesNoVertexPasses()
    {
        using var scene = new JetAIUpdateTestScene();
        var jet = scene.CreateJet(0, 1.524f);
        var update = (JetAIUpdate)jet.Object.AIUpdate!;
        var airfield = (Drawable)update.Base!.Client!;
        update.SetTargetPoint(jet.Object.Translation + new Vector3(200, 60, 0));
        var airborne = false;
        for (var tick = 0; tick < MaximumTicks && !airborne; tick++)
        {
            scene.Game.Update([]);
            airborne = GetHeightAboveTerrain(scene, jet.Object) > 30;
        }

        Assert.True(airborne, "the jet never reached cruise height");
        var passes = jet.Drawable.JetVertexPasses + airfield.JetVertexPasses;
        var collections = jet.Drawable.JetMeshCollections;
        _ = jet.Drawable.BuildPosedRenderMatrix(JetAIUpdateTestScene.World(jet.Object));

        Assert.Equal(passes, jet.Drawable.JetVertexPasses + airfield.JetVertexPasses);
        // One collection for the render lift and one for the constrained pose; no vertex pass either way.
        Assert.True(jet.Drawable.JetMeshCollections - collections <= 2,
            $"cruise frame collected airframe meshes {jet.Drawable.JetMeshCollections - collections} times");
    }

    [GameFact(SageGame.CncGenerals)]
    public void ParkedUnchangedFrame_DoesNoVertexPassesAndReturnsSameMatrix()
    {
        using var scene = new JetAIUpdateTestScene();
        var jet = scene.CreateJet(0, 1.524f);
        var airfield = (Drawable)((JetAIUpdate)jet.Object.AIUpdate!).Base!.Client!;
        for (var tick = 0; tick < 150; tick++)
        {
            scene.Game.Update([]);
        }

        var world = JetAIUpdateTestScene.World(jet.Object);
        var first = jet.Drawable.BuildPosedRenderMatrix(world);
        var jetPasses = jet.Drawable.JetVertexPasses;
        var airfieldPasses = airfield.JetVertexPasses;
        var second = jet.Drawable.BuildPosedRenderMatrix(world);

        Assert.Equal(jetPasses, jet.Drawable.JetVertexPasses);
        Assert.Equal(airfieldPasses, airfield.JetVertexPasses);
        AssertSameBits(first, second);
    }

    [GameFact(SageGame.CncGenerals)]
    public void RotationFrame_CollectsOncePerPoseEvaluation()
    {
        using var scene = new JetAIUpdateTestScene();
        var jet = scene.CreateJet(0, 1.524f);
        var update = (JetAIUpdate)jet.Object.AIUpdate!;
        var airfield = (Drawable)update.Base!.Client!;
        update.SetTargetPoint(jet.Object.Translation + new Vector3(200, 60, 0));
        var observed = 0;
        for (var tick = 0; tick < MaximumTicks && observed < 3; tick++)
        {
            scene.Game.Update([]);
            var pitched = jet.Drawable.LastJetUnconstrainedPitch > 0.02f && GetHeightAboveTerrain(scene, jet.Object) < 3;
            var jetCollections = jet.Drawable.JetMeshCollections;
            var airfieldCollections = airfield.JetMeshCollections;
            _ = jet.Drawable.BuildPosedRenderMatrix(JetAIUpdateTestScene.World(jet.Object));
            if (!pitched)
            {
                continue;
            }

            observed++;
            // One evaluation for the render lift and one for the constrained pose; each collects once.
            var jetDelta = jet.Drawable.JetMeshCollections - jetCollections;
            var airfieldDelta = airfield.JetMeshCollections - airfieldCollections;
            Assert.True(jetDelta <= 2, $"rotation frame collected jet meshes {jetDelta} times");
            Assert.True(airfieldDelta <= 2, $"rotation frame resolved the airfield surface {airfieldDelta} times");
        }

        Assert.True(observed > 0, "the jet never pitched near the ground");
    }

    [GameFact(SageGame.CncGenerals)]
    public void TerrainEditUnderParkedJet_InvalidatesPoseMemo()
    {
        using var scene = new JetAIUpdateTestScene();
        var jet = scene.CreateJet(0, 1.524f);
        for (var tick = 0; tick < 150; tick++)
        {
            scene.Game.Update([]);
        }

        var world = JetAIUpdateTestScene.World(jet.Object);
        _ = jet.Drawable.BuildPosedRenderMatrix(world);
        var heightMap = scene.Game.GameEngine.Terrain.HeightMap;
        var origin = Vector3.Transform(Vector3.Zero, world);
        var tile = heightMap.GetTilePosition(new Vector2(origin.X, origin.Y))!.Value;
        heightMap.SetHeight(tile.X, tile.Y, heightMap.GetHeight(tile.X, tile.Y) + 0.25f);

        var passes = jet.Drawable.JetVertexPasses;
        var edited = jet.Drawable.BuildPosedRenderMatrix(world);
        Assert.True(jet.Drawable.JetVertexPasses > passes, "the terrain edit under the jet did not invalidate the pose memo");

        AssertSameBits(edited, WithoutMemo(jet.Drawable, world));
    }

    [GameFact(SageGame.CncGenerals)]
    public void PhysicsPitchChange_InvalidatesConstrainedPoseMemo()
    {
        using var scene = new JetAIUpdateTestScene();
        var jet = scene.CreateJet(0, 1.524f);
        for (var tick = 0; tick < 150; tick++)
        {
            scene.Game.Update([]);
        }

        var world = JetAIUpdateTestScene.World(jet.Object);
        var drawable = jet.Drawable;
        var unposed = drawable.BuildRenderMatrix(world);
        var level = MakePhysics(0, 0, 0, 0);
        var pitched = MakePhysics(0, 0, 0.05f, 0);
        var levelUnconstrained = ComposePhysics(unposed, level);
        var pitchedUnconstrained = ComposePhysics(unposed, pitched);

        InvokeConstrain(drawable, unposed, level, levelUnconstrained, out var first);
        var passes = drawable.JetVertexPasses;
        InvokeConstrain(drawable, unposed, level, levelUnconstrained, out var second);
        Assert.Equal(passes, drawable.JetVertexPasses);
        AssertSameBits(first, second);

        var changed = InvokeConstrain(drawable, unposed, pitched, pitchedUnconstrained, out var afterPitch);
        Assert.True(drawable.JetVertexPasses > passes, "a changed physics pitch did not invalidate the constrained-pose memo");

        Drawable.JetPoseMemoEnabled = false;
        try
        {
            var fresh = InvokeConstrain(drawable, unposed, pitched, pitchedUnconstrained, out var freshPose);
            Assert.Equal(fresh, changed);
            AssertSameBits(afterPitch, freshPose);
        }
        finally
        {
            Drawable.JetPoseMemoEnabled = true;
        }
    }

    [GameFact(SageGame.CncGenerals)]
    public void JetTenMetresAboveGround_IsLiftedOverHigherTerrainUnderAirframe()
    {
        using var scene = new JetAIUpdateTestScene();
        var jet = scene.CreateJet(12, 1.524f, withBase: false);
        var heightMap = scene.Game.GameEngine.Terrain.HeightMap;
        var origin = jet.Object.Translation;
        var ground = heightMap.GetHeight(origin.X, origin.Y);
        var centre = heightMap.GetTilePosition(new Vector2(origin.X, origin.Y))!.Value;

        // A pit one or two cells wide holds the origin at ground level, and a ring around it rises 13 m above that
        // ground. The origin is more than 10 m above the ground it sits on, but the airframe reaches the ring.
        for (var x = centre.X - 12; x <= centre.X + 12; x++)
        {
            for (var y = centre.Y - 12; y <= centre.Y + 12; y++)
            {
                if (Math.Max(Math.Abs(x - centre.X), Math.Abs(y - centre.Y)) >= 2)
                {
                    heightMap.SetHeight(x, y, ground + 13f);
                }
            }
        }

        var world = JetAIUpdateTestScene.World(jet.Object);
        var unlifted = (jet.Drawable.InstanceMatrix * world).M43;
        var rendered = jet.Drawable.BuildRenderMatrix(world).M43;
        Assert.True(
            rendered - unlifted > 0f,
            $"jet 12 m above the origin ground was not lifted over the raised ring: unlifted M43={unlifted:R}, rendered M43={rendered:R}");
    }

    private static float GetHeightAboveTerrain(JetAIUpdateTestScene scene, GameObject jet)
    {
        var translation = jet.Translation;
        return translation.Z - scene.Game.GameEngine.Terrain.HeightMap.GetHeight(translation.X, translation.Y);
    }

    private static Matrix4x4 WithoutMemo(Drawable drawable, in Matrix4x4 world)
    {
        Drawable.JetPoseMemoEnabled = false;
        try
        {
            return drawable.BuildPosedRenderMatrix(world);
        }
        finally
        {
            Drawable.JetPoseMemoEnabled = true;
        }
    }

    private static object MakePhysics(float yaw, float roll, float pitch, float z)
    {
        var type = typeof(Drawable).GetNestedType("PhysicsTransformInfo", BindingFlags.NonPublic)!;
        var info = Activator.CreateInstance(type)!;
        type.GetField("TotalYaw")!.SetValue(info, yaw);
        type.GetField("TotalRoll")!.SetValue(info, roll);
        type.GetField("TotalPitch")!.SetValue(info, pitch);
        type.GetField("TotalZ")!.SetValue(info, z);
        return info;
    }

    private static Matrix4x4 ComposePhysics(in Matrix4x4 unposed, object physics)
    {
        var type = physics.GetType();
        var yaw = (float)type.GetField("TotalYaw")!.GetValue(physics)!;
        var roll = (float)type.GetField("TotalRoll")!.GetValue(physics)!;
        var pitch = (float)type.GetField("TotalPitch")!.GetValue(physics)!;
        var z = (float)type.GetField("TotalZ")!.GetValue(physics)!;
        return Matrix4x4.CreateRotationZ(yaw)
            * Matrix4x4.CreateRotationX(-roll)
            * Matrix4x4.CreateRotationY(pitch)
            * Matrix4x4.CreateTranslation(0, 0, z)
            * unposed;
    }

    private static bool InvokeConstrain(Drawable drawable, in Matrix4x4 unposed, object physics, in Matrix4x4 unconstrained, out Matrix4x4 constrained)
    {
        var method = typeof(Drawable).GetMethod("TryConstrainJetPose", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var minHeight = 1.524f;
        object?[] arguments = [unposed, physics, unconstrained, minHeight, null];
        var result = (bool)method.Invoke(drawable, arguments)!;
        constrained = (Matrix4x4)arguments[4]!;
        return result;
    }

    private static void AssertSameBits(in Matrix4x4 expected, in Matrix4x4 actual)
    {
        Assert.Equal(Bits(expected), Bits(actual));
    }

    private static int[] Bits(in Matrix4x4 m)
    {
        return
        [
            BitConverter.SingleToInt32Bits(m.M11), BitConverter.SingleToInt32Bits(m.M12), BitConverter.SingleToInt32Bits(m.M13), BitConverter.SingleToInt32Bits(m.M14),
            BitConverter.SingleToInt32Bits(m.M21), BitConverter.SingleToInt32Bits(m.M22), BitConverter.SingleToInt32Bits(m.M23), BitConverter.SingleToInt32Bits(m.M24),
            BitConverter.SingleToInt32Bits(m.M31), BitConverter.SingleToInt32Bits(m.M32), BitConverter.SingleToInt32Bits(m.M33), BitConverter.SingleToInt32Bits(m.M34),
            BitConverter.SingleToInt32Bits(m.M41), BitConverter.SingleToInt32Bits(m.M42), BitConverter.SingleToInt32Bits(m.M43), BitConverter.SingleToInt32Bits(m.M44),
        ];
    }
}
