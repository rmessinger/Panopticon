using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Content.Importing.W3d;
using Panopticon.Mathematics;
using Panopticon.Tools.TestHarness;
using Xunit;

namespace Panopticon.Tests.Content.Importing;

/// <summary>
/// Synthetic checks of the BFME-family comparison-scale placement (OP #1353): the factor enters
/// the scale-comparison layout through ComparisonScale only, a dropped or identity factor cannot
/// pass, and the layout scales BFME-family subjects about the origin while leaving the Generals
/// reference unscaled, ordered on Y with the gap and centred on the origin.
/// </summary>
public sealed class BfmeFamilyScalePlacementTests
{
    private static readonly AxisAlignedBoundingBox SoldierBounds = new(new Vector3(-1, -2, -0.05f), new Vector3(1, 2, 21.68f));

    private static readonly AxisAlignedBoundingBox RangerBounds = new(new Vector3(-1, -1, -0.06f), new Vector3(1, 1, 14.6f));

    [Fact]
    public void ComparisonScale_IsOneForReferenceAndTheFactorOtherwise()
    {
        Assert.Equal(1f, SageW3dProofScenario.ComparisonScale(isReference: true));
        Assert.Equal(BfmeFamilyScale.ToGeneralsUnits, SageW3dProofScenario.ComparisonScale(isReference: false), 6);

        // In-range and not 1, so a dropped or identity factor cannot pass this placement test.
        Assert.InRange(BfmeFamilyScale.ToGeneralsUnits, 0.6f, 0.75f);
        Assert.NotEqual(1f, BfmeFamilyScale.ToGeneralsUnits);
    }

    [Fact]
    public void PlaceScaleComparison_ScalesBfmeFamilyAboutTheOriginAndLeavesTheReferenceUnscaled()
    {
        const float gap = 1f;
        const float f = BfmeFamilyScale.ToGeneralsUnits;
        var worlds = SageW3dProofScenario.PlaceScaleComparison([(SoldierBounds, false), (RangerBounds, true)], gap);
        Assert.Equal(2, worlds.Count);

        // The reference is translated in Y only: a unit direction stays unit and the bounds keep their exact size.
        var ranger = AxisAlignedBoundingBox.Transform(RangerBounds, worlds[1]);
        Assert.Equal(1f, Vector3.TransformNormal(Vector3.UnitX, worlds[1]).Length(), 5);
        Assert.Equal(RangerBounds.Max.X - RangerBounds.Min.X, ranger.Max.X - ranger.Min.X, 5);
        Assert.Equal(RangerBounds.Max.Y - RangerBounds.Min.Y, ranger.Max.Y - ranger.Min.Y, 5);
        Assert.Equal(RangerBounds.Max.Z - RangerBounds.Min.Z, ranger.Max.Z - ranger.Min.Z, 5);

        // The BFME-family subject carries exactly the factor as a uniform scale about the origin.
        var soldier = AxisAlignedBoundingBox.Transform(SoldierBounds, worlds[0]);
        Assert.Equal(f, Vector3.TransformNormal(Vector3.UnitX, worlds[0]).Length(), 5);
        Assert.Equal(SoldierBounds.Min.Z * f, Vector3.Transform(new Vector3(0f, 0f, SoldierBounds.Min.Z), worlds[0]).Z, 5);
        Assert.Equal(SoldierBounds.Max.Z * f, Vector3.Transform(new Vector3(0f, 0f, SoldierBounds.Max.Z), worlds[0]).Z, 5);
        Assert.Equal(4f * f, soldier.Max.Y - soldier.Min.Y, 5);
        Assert.Equal(2f, ranger.Max.Y - ranger.Min.Y, 5);

        // Subjects line up on Y separated by the gap, origins stay on the ground, and the line is centred.
        Assert.Equal(soldier.Max.Y + gap, ranger.Min.Y, 5);
        var total = 4f * f + gap + 2f;
        Assert.Equal(-total / 2f, MathF.Min(soldier.Min.Y, ranger.Min.Y), 5);
        Assert.Equal(0f, Vector3.Transform(Vector3.Zero, worlds[0]).Z, 5);
        Assert.Equal(0f, Vector3.Transform(Vector3.Zero, worlds[1]).Z, 5);
    }

    [Fact]
    public void PlaceScaleComparison_OrdersAndGapsEverySubject()
    {
        const float gap = 1f;
        const float f = BfmeFamilyScale.ToGeneralsUnits;
        var subjects = new List<(AxisAlignedBoundingBox Bounds, bool IsReference)>
        {
            (SoldierBounds, false),
            (RangerBounds, true),
            (SoldierBounds, false),
        };

        var worlds = SageW3dProofScenario.PlaceScaleComparison(subjects, gap);
        Assert.Equal(3, worlds.Count);
        Assert.Equal(f, Vector3.TransformNormal(Vector3.UnitX, worlds[0]).Length(), 5);
        Assert.Equal(1f, Vector3.TransformNormal(Vector3.UnitX, worlds[1]).Length(), 5);
        Assert.Equal(f, Vector3.TransformNormal(Vector3.UnitX, worlds[2]).Length(), 5);

        var transformed = new List<AxisAlignedBoundingBox>();
        for (var i = 0; i < subjects.Count; i++)
        {
            transformed.Add(AxisAlignedBoundingBox.Transform(subjects[i].Bounds, worlds[i]));
        }

        for (var i = 1; i < transformed.Count; i++)
        {
            Assert.Equal(transformed[i - 1].Max.Y + gap, transformed[i].Min.Y, 5);
        }
    }
}
