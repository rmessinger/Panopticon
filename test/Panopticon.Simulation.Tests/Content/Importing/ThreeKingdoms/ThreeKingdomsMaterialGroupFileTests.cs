#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.FileFormats.Pack;
using Xunit;

namespace Panopticon.Simulation.Tests.Content.Importing.ThreeKingdoms;

public sealed class ThreeKingdomsMaterialGroupFileTests
{
    private const string Alive4 = "mount/horse/materials/hair_weighted4.xml.material";
    private const string Dead4 = "mount/horse/materials/hair_weighted4_dead.xml.material";
    private const string Alive2 = "mount/horse/materials/hair_weighted2.xml.material";
    private const string Dead2 = "mount/horse/materials/hair_weighted2_dead.xml.material";

    // Mirrors the order in the installed horse_hair_alpha_black_01_alpha_on.xml.matgroup: dead before live, four before two.
    private const string Shaped = """
        <groups>
          <group>
            <flags>four_bones,dead</flags>
            <mask>four_bones,dead</mask>
            <path>mount\horse\materials\hair_weighted4_dead.xml.material</path>
          </group>
          <group>
            <flags>four_bones</flags>
            <mask>four_bones</mask>
            <path>mount/horse/materials/hair_weighted4.xml.material</path>
          </group>
          <group>
            <flags>two_bones,dead</flags>
            <mask>two_bones,dead</mask>
            <path>mount/horse/materials/hair_weighted2_dead.xml.material</path>
          </group>
          <group>
            <flags>two_bones</flags>
            <mask>two_bones</mask>
            <path>mount/horse/materials/hair_weighted2.xml.material</path>
          </group>
        </groups>
        """;

    private static ThreeKingdomsMaterialGroupFile Read(string xml, string path = "test.xml.matgroup")
    {
        return ThreeKingdomsMaterialGroupFile.Read(new MemoryStream(Encoding.UTF8.GetBytes(xml)), path);
    }

    private static bool AlwaysMounted(string target)
    {
        return target is not null;
    }

    [Fact]
    public void ReadsEveryGroupInFileOrderWithFlagsMaskAndNormalizedPath()
    {
        ThreeKingdomsMaterialGroupFile file = Read(Shaped);

        Assert.Equal(4, file.Groups.Count);
        Assert.Equal(new[] { 0, 1, 2, 3 }, file.Groups.Select(group => group.Index).ToArray());
        ThreeKingdomsMaterialGroup first = file.Groups[0];
        Assert.Equal(new[] { "four_bones", "dead" }, first.Flags);
        Assert.Equal(new[] { "four_bones", "dead" }, first.Mask);
        Assert.Equal(Dead4, first.Path);
        Assert.Equal(Alive2, file.Groups[3].Path);
    }

    [Fact]
    public void FormatFourMeshSelectsLiveFourBoneGroup()
    {
        ThreeKingdomsMaterialGroupChoice choice = Read(Shaped).Select("four_bones", AlwaysMounted);

        Assert.Equal(ThreeKingdomsMaterialGroupOutcome.Selected, choice.Outcome);
        Assert.Equal(Alive4, choice.Path);
        Assert.Single(choice.Candidates);
    }

    [Fact]
    public void FormatThreeMeshSelectsLiveTwoBoneGroup()
    {
        ThreeKingdomsMaterialGroupChoice choice = Read(Shaped).Select("two_bones", AlwaysMounted);

        Assert.Equal(ThreeKingdomsMaterialGroupOutcome.Selected, choice.Outcome);
        Assert.Equal(Alive2, choice.Path);
    }

    [Fact]
    public void StaticMeshWithoutBoneFlagHasNoCandidateWhenEveryGroupIsWeighted()
    {
        ThreeKingdomsMaterialGroupChoice choice = Read(Shaped).Select(null, AlwaysMounted);

        Assert.Equal(ThreeKingdomsMaterialGroupOutcome.NoCandidate, choice.Outcome);
        Assert.Null(choice.Path);
    }

    [Fact]
    public void DeadOnlyGroupsGiveNoCandidate()
    {
        const string xml = """
            <groups>
              <group><flags>four_bones,dead</flags><mask>four_bones,dead</mask><path>a.xml.material</path></group>
            </groups>
            """;

        ThreeKingdomsMaterialGroupChoice choice = Read(xml).Select("four_bones", AlwaysMounted);

        Assert.Equal(ThreeKingdomsMaterialGroupOutcome.NoCandidate, choice.Outcome);
    }

    [Fact]
    public void TwoDistinctLiveTargetsAreAmbiguousAndNeverPicked()
    {
        const string xml = """
            <groups>
              <group><flags>four_bones</flags><mask>four_bones</mask><path>a.xml.material</path></group>
              <group><flags>four_bones</flags><mask>four_bones</mask><path>b.xml.material</path></group>
            </groups>
            """;

        ThreeKingdomsMaterialGroupChoice choice = Read(xml).Select("four_bones", AlwaysMounted);

        Assert.Equal(ThreeKingdomsMaterialGroupOutcome.Ambiguous, choice.Outcome);
        Assert.Null(choice.Path);
        Assert.Equal(2, choice.Candidates.Count);
    }

    [Fact]
    public void RepeatedSameTargetIsNotAmbiguous()
    {
        const string xml = """
            <groups>
              <group><flags>four_bones</flags><mask>four_bones</mask><path>a.xml.material</path></group>
              <group><flags>four_bones</flags><mask>four_bones</mask><path>a.xml.material</path></group>
            </groups>
            """;

        ThreeKingdomsMaterialGroupChoice choice = Read(xml).Select("four_bones", AlwaysMounted);

        Assert.Equal(ThreeKingdomsMaterialGroupOutcome.Selected, choice.Outcome);
        Assert.Equal("a.xml.material", choice.Path);
    }

    [Fact]
    public void MissingTargetIsReportedAndNotSubstituted()
    {
        // Only the dead-free four-bone target is missing; the dead group and the two-bone group must not be used instead.
        ThreeKingdomsMaterialGroupChoice choice = Read(Shaped).Select("four_bones", target => target != Alive4);

        Assert.Equal(ThreeKingdomsMaterialGroupOutcome.TargetMissing, choice.Outcome);
        Assert.Equal(Alive4, choice.Path);
    }

    [Fact]
    public void FlagTokensAreTrimmedAndOrderIndependent()
    {
        const string xml = """
            <groups>
              <group><flags> dead , four_bones </flags><mask>x</mask><path>a.xml.material</path></group>
              <group><flags>two_bones , four_bones</flags><mask>x</mask><path>b.xml.material</path></group>
            </groups>
            """;

        ThreeKingdomsMaterialGroupChoice choice = Read(xml).Select("four_bones", AlwaysMounted);

        Assert.Equal(ThreeKingdomsMaterialGroupOutcome.Selected, choice.Outcome);
        Assert.Equal("b.xml.material", choice.Path);
    }

    [Fact]
    public void WrongRootNamesPathInException()
    {
        var error = Assert.Throws<InvalidDataException>(() => Read("<material><path>a</path></material>", "bad.xml.matgroup"));

        Assert.Contains("bad.xml.matgroup", error.Message);
        Assert.Contains("groups", error.Message);
    }

    [Fact]
    public void GroupWithoutPathNamesIndexAndPath()
    {
        const string xml = "<groups><group><flags>four_bones</flags></group></groups>";

        var error = Assert.Throws<InvalidDataException>(() => Read(xml, "nopath.xml.matgroup"));

        Assert.Contains("nopath.xml.matgroup", error.Message);
        Assert.Contains("group 0", error.Message);
    }

    [Fact]
    public void InvalidXmlThrowsInvalidDataWithPath()
    {
        var error = Assert.Throws<InvalidDataException>(() => Read("<groups><group>", "torn.xml.matgroup"));

        Assert.Contains("torn.xml.matgroup", error.Message);
    }

    [Fact]
    public void EmptyFlagsAndMaskAreAllowed()
    {
        const string xml = "<groups><group><path>a.xml.material</path></group></groups>";

        ThreeKingdomsMaterialGroupFile file = Read(xml);

        Assert.Empty(file.Groups[0].Flags);
        Assert.Empty(file.Groups[0].Mask);
        Assert.Equal(ThreeKingdomsMaterialGroupOutcome.NoCandidate, file.Select("four_bones", AlwaysMounted).Outcome);
        Assert.Equal(ThreeKingdomsMaterialGroupOutcome.Selected, file.Select(null, AlwaysMounted).Outcome);
    }
}
