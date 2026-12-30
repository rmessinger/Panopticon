using System;
using System.Numerics;
using Panopticon.Content;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.W3d;
using Panopticon.Data;
using Panopticon.Tests.Data;
using Panopticon.Tools.TestHarness;
using Xunit;

namespace Panopticon.Tests.Content.Importing;

/// <summary>
/// OP #1353 installed check of BfmeFamilyScale.ToGeneralsUnits on the real installs: the measured
/// Ranger head-bone ratio over each game's gumaarms_skn BAT_HEAD pivot matches the constant within
/// 0.5 percent, the overall bind-height cross-check within 3 percent, and the game's own model
/// importer applies no comparison scale. The RotWK file system resolves gumaarms_skn through its
/// BFME2 base archive. The Generals install is not listed on the attribute because GameFact skips
/// only when none of the listed games is installed; listing Generals too would run the test with
/// only the Generals install present and fail instead of skipping.
/// </summary>
public sealed class BfmeFamilyScaleInstalledTests
{
    [GameFact(SageGame.Bfme)]
    public void BfmeMeasuredHeadRatioMatchesToGeneralsUnits()
    {
        AssertMeasuredHeadRatio(SageGame.Bfme);
    }

    [GameFact(SageGame.Bfme2)]
    public void Bfme2MeasuredHeadRatioMatchesToGeneralsUnits()
    {
        AssertMeasuredHeadRatio(SageGame.Bfme2);
    }

    [GameFact(SageGame.Bfme2Rotwk)]
    public void RotwkMeasuredHeadRatioMatchesToGeneralsUnits()
    {
        AssertMeasuredHeadRatio(SageGame.Bfme2Rotwk);
    }

    private static void AssertMeasuredHeadRatio(SageGame game)
    {
        // Hand-written literal of BfmeFamilyScale.ToGeneralsUnits, kept so a changed constant is
        // noticed, same convention as the RoN tests.
        Assert.Equal(0.6834f, BfmeFamilyScale.ToGeneralsUnits);

        var generalsInstallation = InstalledFilesTestData.GetInstallation(SageGame.CncGenerals);
        var installation = InstalledFilesTestData.GetInstallation(game);
        using var generalsFileSystem = generalsInstallation.CreateFileSystem();
        using var gameFileSystem = installation.CreateFileSystem();

        var rangerHead = SageW3dProofScenario.ReadRawPivotHeight(
            generalsFileSystem,
            PathResolvers.W3d,
            SageW3dProofScenario.RangerModelName,
            SageW3dProofScenario.RangerHeadPivotName);
        var soldierHead = SageW3dProofScenario.ReadRawPivotHeight(
            gameFileSystem,
            SageW3dProofScenario.ModelResolverFor(game),
            SageW3dProofScenario.ScaleReferenceName(game),
            SageW3dProofScenario.ScaleReferenceHeadPivotName);
        var ratio = rangerHead / soldierHead;
        Assert.InRange(MathF.Abs(ratio / BfmeFamilyScale.ToGeneralsUnits - 1f), 0f, 0.005f);

        // Cross-check with the overall bind heights instead of the head pivots alone.
        var (rangerMin, rangerMax) = SageW3dProofScenario.ReadRawSourceZExtent(
            generalsFileSystem, PathResolvers.W3d, SageW3dProofScenario.RangerModelName);
        var (soldierMin, soldierMax) = SageW3dProofScenario.ReadRawSourceZExtent(
            gameFileSystem, SageW3dProofScenario.ModelResolverFor(game), SageW3dProofScenario.ScaleReferenceName(game));
        var overall = (rangerMax - rangerMin) / (soldierMax - soldierMin);
        Assert.InRange(MathF.Abs(overall / BfmeFamilyScale.ToGeneralsUnits - 1f), 0f, 0.03f);

        // The game's own importer applies only W3dLengths.ToMeters: no comparison scale at import.
        var imported = installation.Game.CreateAssetLoadStrategy().ModelImporter.ImportModel(
            SageW3dProofScenario.ScaleReferenceName(game),
            new AssetImportContext(gameFileSystem, SageW3dProofScenario.Language));
        Assert.NotNull(imported);
        Assert.All(imported.Skeleton.Bones, bone => Assert.Equal(1f, bone.BindScale));

        // BindTranslation is the local pivot translation, while ReadRawPivotHeight measures the
        // parent-composed world height (BAT_HEAD sits on a translated parent chain), so compose
        // the bind chain before comparing: the head's world bind height is the raw height in metres.
        var bones = imported.Skeleton.Bones;
        var cumulative = new Matrix4x4[bones.Count];
        var headIndex = -1;
        for (var i = 0; i < bones.Count; i++)
        {
            var bone = bones[i];
            var local = Matrix4x4.CreateScale(bone.BindScale)
                * Matrix4x4.CreateFromQuaternion(bone.BindRotation)
                * Matrix4x4.CreateTranslation(bone.BindTranslation);
            cumulative[i] = bone.ParentIndex < 0 ? local : local * cumulative[bone.ParentIndex];
            if (bone.Name.Equals(SageW3dProofScenario.ScaleReferenceHeadPivotName, StringComparison.OrdinalIgnoreCase))
            {
                headIndex = i;
            }
        }

        Assert.NotEqual(-1, headIndex);
        var headWorld = Vector3.Transform(Vector3.Zero, cumulative[headIndex]);
        Assert.InRange(MathF.Abs(headWorld.Z - soldierHead * 0.3048f), 0f, 1e-4f);
    }
}
