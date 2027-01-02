using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Client;
using Panopticon.Graphics;
using Panopticon.Logic.Object;
using Panopticon.Tests.Data;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Logic.Object.Update;

[Collection("SerialGameTests")]
public sealed class JetAIUpdateAirfieldRefreshTests
{
    private readonly ITestOutputHelper _output;

    public JetAIUpdateAirfieldRefreshTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [GameTheory(SageGame.CncGenerals)]
    [InlineData("AmericaJetRaptor", "AmericaAirfield", 0)]
    [InlineData("ChinaJetMIG", "ChinaAirfield", 1)]
    public void HidingAirfieldMeshUnderParkedJet_ChangesAndRestoresJetLift(string jetName, string airfieldName, int playerIndex)
    {
        using var scene = new JetAIUpdateTestScene();
        var jet = scene.CreateJet(0, 1.524f, true, jetName, airfieldName, playerIndex);
        for (var tick = 0; tick < 150; tick++)
        {
            scene.Game.Update([]);
        }

        var update = (JetAIUpdate)jet.Object.AIUpdate!;
        var airfield = (Drawable)update.Base!.Client!;
        var world = JetAIUpdateTestScene.World(jet.Object);
        var resting = jet.Drawable.BuildPosedRenderMatrix(world).M43;

        var candidates = GetAirfieldMeshNames(airfield);
        var changed = new List<string>();
        var largestName = string.Empty;
        var largestDelta = 0f;
        foreach (var name in candidates)
        {
            airfield.HideSubObjectPermanently(name);
            var hidden = jet.Drawable.BuildPosedRenderMatrix(world).M43;
            airfield.ShowSubObjectPermanently(name);
            var restored = jet.Drawable.BuildPosedRenderMatrix(world).M43;
            Assert.True(
                BitConverter.SingleToInt32Bits(restored) == BitConverter.SingleToInt32Bits(resting),
                $"{jetName}: showing airfield mesh {name} left lift {restored:R}, resting lift was {resting:R}");

            var delta = hidden - resting;
            if (MathF.Abs(delta) > 0.001f)
            {
                changed.Add(name);
                if (MathF.Abs(delta) > MathF.Abs(largestDelta))
                {
                    largestDelta = delta;
                    largestName = name;
                }
            }
        }

        _output.WriteLine(
            $"{jetName} over {airfieldName}: resting lift={resting:R}; {candidates.Count} visible airfield meshes; {changed.Count} change the jet's lift when hidden; largest={largestDelta:R} from {largestName}");
        Assert.True(
            changed.Count > 0,
            $"{jetName}: hiding any of {candidates.Count} visible airfield meshes left the parked lift at {resting:R}");
    }

    private static List<string> GetAirfieldMeshNames(Drawable airfield)
    {
        var names = new List<string>();
        foreach (var drawModule in airfield.DrawModules)
        {
            if (drawModule is not W3dModelDraw modelDraw || modelDraw.ActiveModelInstanceOrNull is not { } instance)
            {
                continue;
            }

            foreach (var subObject in instance.Model.SubObjects)
            {
                if (subObject.RenderObject is ModelMesh mesh
                    && mesh.Skinned == false
                    && mesh.RigidTriangleIndices.Length > 0
                    && !names.Contains(subObject.Name))
                {
                    names.Add(subObject.Name);
                }
            }
        }

        return names;
    }
}
