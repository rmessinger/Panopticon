using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Data.Map;
using Panopticon.Logic.Map;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Portable facts for the SidesList serialization replay, the raw decode, and the per-team entry transition proof.
/// Every input is built through the repository writer; no operator data or installation is read.
/// </summary>
public sealed class SedanPackageProofSidesListTests
{
    private const string TeamPrefix = "team";
    private const string AllClearScript = "teamAllClearScript";
    private const string Description = "teamDescription";
    private const string ProductionCondition = "teamProductionCondition";
    private const string Transport = "teamTransport";
    private const string ReinforcementOrigin = "teamReinforcementOrigin";
    private const string OnDestroyedScript = "teamOnDestroyedScript";
    private const string EnemySightedScript = "teamEnemySightedScript";
    private const string Ranger = "AmericaInfantryRanger";

    private static readonly HashSet<string> FirstTransitionKeys = new(StringComparer.Ordinal) { AllClearScript, Description, ProductionCondition, Transport, ReinforcementOrigin };

    private static readonly HashSet<string> SecondTransitionKeys = new(StringComparer.Ordinal) { OnDestroyedScript, EnemySightedScript };

    [Fact]
    public void RepositoryReaderIsNotByteFaithful_ForASkirmishSidesList_Wp1055()
    {
        // The reader's key names do not reproduce the writer's asset-name table, so a read-back sides list re-serializes to different bytes; tracked by WP1055. The package proof therefore derives later models from the first-save model through the writer, never from the reader.
        var first = SedanPackageProofSidesList.RetainLikeSave(BuildBase(null));
        var second = SedanPackageProofSidesList.RetainLikeSave(SedanPackageProofSidesList.ReadModel(first));

        Assert.NotEqual(first, second);

        var shared = Math.Min(first.Length, second.Length);
        var firstDifference = Enumerable.Range(0, shared).First(offset => first[offset] != second[offset]);

        Assert.Equal(2, firstDifference);
        Assert.True(second.Length < first.Length, $"the read-back form is {second.Length} bytes, expected fewer than {first.Length}.");
    }

    [Fact]
    public void FirstTransition_PermittedEmptyStrings_Passes()
    {
        var result = Transition(BuildBase(null), BuildBase(ClearFirst), FirstTransitionKeys);

        Assert.True(result.Passed, Failures(result));

        foreach (var team in result.Teams)
        {
            Assert.True(FirstTransitionKeys.SetEquals(team.Removed.Select(entry => entry.KeyName)), "removed keys differ from the permitted first-transition set");
            Assert.All(team.Removed, entry => Assert.Equal(string.Empty, entry.ValueText));
        }
    }

    [Fact]
    public void SecondTransition_PermittedEmptyStrings_Passes()
    {
        var result = Transition(BuildBase(ClearFirst), BuildBase(ClearFirstAndSecond), SecondTransitionKeys);

        Assert.True(result.Passed, Failures(result));
    }

    [Fact]
    public void Transition_NonZeroCountRemoved_FailsClosed()
    {
        var permitted = new HashSet<string>(StringComparer.Ordinal) { "teamUnitMinCount2" };
        var result = Transition(BuildBase(t => { ClearFirst(t); t.UnitMinCount2 = 3; }), BuildBase(ClearFirst), permitted);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, failure => failure.Contains("teamUnitMinCount2", StringComparison.Ordinal) && failure.Contains("3", StringComparison.Ordinal));
    }

    [Fact]
    public void Transition_NonEmptyUnitTypeRemoved_FailsClosed()
    {
        var result = Transition(BuildBase(t => { ClearFirst(t); t.AllClearScript = Ranger; }), BuildBase(ClearFirst), FirstTransitionKeys);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, failure => failure.Contains(AllClearScript, StringComparison.Ordinal));
    }

    [Fact]
    public void Transition_UnrelatedTeamFieldChanged_FailsClosed()
    {
        // The reader rejects an owner that no longer matches its team (ValidateSides), so the later side is compared as built.
        var result = Transition(BuildBase(null), BuildBase(t => { ClearFirst(t); t.Owner = "PlyrCivilian"; }), FirstTransitionKeys);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, failure => failure.Contains("Owner", StringComparison.Ordinal));
    }

    [Fact]
    public void Transition_AddedEntry_FailsClosed()
    {
        var result = Transition(BuildBase(ClearFirst), BuildBase(t => { ClearFirst(t); t.UnitType4 = string.Empty; }), FirstTransitionKeys);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, failure => failure.Contains("added entry teamUnitType4", StringComparison.Ordinal));
    }

    [Fact]
    public void Transition_ChangedTypeOrValueForSameKey_FailsClosed()
    {
        var result = Transition(
            BuildBase(t => { ClearFirst(t); t.UnitType1 = string.Empty; }),
            BuildBase(t => { ClearFirst(t); t.UnitType1 = "X"; }),
            FirstTransitionKeys);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, failure => failure.Contains("changed entry teamUnitType1", StringComparison.Ordinal));
    }

    [Fact]
    public void Transition_PlayerDifference_FailsClosed()
    {
        var result = Transition(BuildBase(null), BuildBase(t => ClearFirst(t), faction: "FactionOther"), FirstTransitionKeys);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, failure => failure.Contains("Faction", StringComparison.Ordinal));
    }

    [Fact]
    public void Transition_RemovedEntryWhoseEarlierValueIsNull_FailsClosed()
    {
        // The earlier bytes store teamAllClearScript = "" while the earlier model reads it as absent: the disagreement must fail closed.
        var earlierBuild = BuildBase(null);
        var earlierBytes = SedanPackageProofSidesList.RetainLikeSave(earlierBuild);
        var earlierModel = BuildBase(t => t.AllClearScript = null);
        var laterBuild = BuildBase(ClearFirst);
        var laterBytes = SedanPackageProofSidesList.RetainLikeSave(laterBuild);
        var laterModel = laterBuild;

        var result = SedanPackageProofSidesList.Compare(
            SedanPackageProofSidesList.Decode(earlierBytes, earlierBuild),
            SedanPackageProofSidesList.Decode(laterBytes, laterBuild),
            earlierModel,
            laterModel,
            FirstTransitionKeys);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, failure => failure.Contains(AllClearScript, StringComparison.Ordinal));
    }

    [Fact]
    public void Decode_UndecodableBytes_ThrowsInvalidDataException()
    {
        byte[] garbage = [0x03, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0x00];
        var model = BuildBase(null);

        Assert.Throws<InvalidDataException>(() => SedanPackageProofSidesList.Decode(garbage, model));
    }

    [Fact]
    public void Decode_ReportsStoredOrderAndValues()
    {
        var model = BuildBase(null);
        var form = SedanPackageProofSidesList.Decode(SedanPackageProofSidesList.RetainLikeSave(model), model);
        var entries = form.Teams[0].Entries;

        Assert.Equal(2, form.Teams.Count);
        Assert.Equal(new[] { "teamName", "teamOwner", "teamIsSingleton", "teamHome" }, entries.Take(4).Select(entry => entry.KeyName).ToArray());
        Assert.Equal(AssetPropertyType.AsciiString, entries[0].Type);
        Assert.Equal(TeamPrefix, entries[0].ValueText);
        Assert.Equal(AssetPropertyType.Boolean, entries[2].Type);
        Assert.Equal("true", entries[2].ValueText);
        Assert.Equal(AllClearScript, entries[7].KeyName);
    }

    /// <summary>
    /// The skirmish sides the repository writer creates (neutral, civilian, and their two teams). Each team keeps the
    /// writer's defaults: the id, owner, singleton, and home entries, and the eight script and description strings.
    /// </summary>
    private static SidesList BuildBase(Action<Panopticon.Data.Map.Team>? edit, string faction = "FactionCivilian")
    {
        var model = SidesList.CreateSkirmish([]);

        foreach (var team in model.Teams)
        {
            edit?.Invoke(team);
        }

        model.Players[1].Faction = faction;

        return model;
    }

    private static void ClearFirst(Panopticon.Data.Map.Team team)
    {
        team.AllClearScript = null;
        team.Description = null;
        team.ProductionCondition = null;
        team.Transport = null;
        team.ReinforcementOrigin = null;
    }

    private static void ClearFirstAndSecond(Panopticon.Data.Map.Team team)
    {
        ClearFirst(team);
        team.OnDestroyedScript = null;
        team.EnemySightedScript = null;
    }

    /// <summary>
    /// Both sides are the writer's models, as the flow derives its later models. The reader is not used here: its read-back of a
    /// team with entries does not reproduce the stored bytes, so it cannot supply the later model.
    /// </summary>
    private static TeamEntryTransition Transition(SidesList earlierBuild, SidesList laterBuild, IReadOnlySet<string> permitted)
    {
        var earlierBytes = SedanPackageProofSidesList.RetainLikeSave(earlierBuild);
        var laterBytes = SedanPackageProofSidesList.RetainLikeSave(laterBuild);
        var laterModel = laterBuild;

        return SedanPackageProofSidesList.Compare(
            SedanPackageProofSidesList.Decode(earlierBytes, earlierBuild),
            SedanPackageProofSidesList.Decode(laterBytes, laterBuild),
            earlierBuild,
            laterModel,
            permitted);
    }

    private static string Failures(TeamEntryTransition result)
    {
        return string.Join(" | ", result.Failures);
    }
}
