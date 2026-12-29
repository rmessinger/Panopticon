#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Data.Map;
using Panopticon.Geospatial.Preview;
using Panopticon.Logic.Map;
using Panopticon.Scripting;
using Panopticon.Tools.GeoImport;
using Panopticon.Tools.WorldBuilder.Core;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// WP1055 SidesList byte stability for generated packages. Section-level tests read and re-serialize
/// SidesList bytes. Package-level tests open, save, and reopen generated packages through EditorMap.
/// Pre-change sections are the Sedan proof bytes captured before the change, stored as fixtures.
/// </summary>
public sealed class GeneratedPackageSidesListStabilityTests
{
    private const string SkirmishArgument = "FactionAmerica:100,100;FactionGLA:300,300";

    private const string SidesListMember = "retained/SidesList.bin";

    private const string FirstSaveFixture = "first-save.bin";

    private const string AmericaOwner = "PlyrAmerica";

    private const string GlaOwner = "PlyrGLA";

    private const int ResaveCount = 3;

    private static readonly string[] Factions = ["FactionAmerica", "FactionGLA"];

    private static readonly string[] TeamStringProperties =
    [
        nameof(Team.OnCreateScript),
        nameof(Team.OnIdleScript),
        nameof(Team.OnUnitDestroyedScript),
        nameof(Team.OnDestroyedScript),
        nameof(Team.EnemySightedScript),
        nameof(Team.AllClearScript),
        nameof(Team.Description),
        nameof(Team.ProductionCondition),
        nameof(Team.Transport),
        nameof(Team.ReinforcementOrigin),
    ];

    private static readonly GeoImportCliOptions FakeCatalog = new()
    {
        TerrainTextureCatalogResolver = () => new FixedTerrainTextureCatalog(["GrassType1", "AsphaltType1"]),
    };

    [Fact]
    public void SkirmishSection_ReadBackReserializesToStoredBytes()
    {
        var section = LegacyMapPackageImporter.CreateSkirmishSidesSection(Factions);
        var model = MapBackendReaders.ReadSidesList(section, mapHasAssetList: false);

        Assert.Equal(section.Bytes.ToArray(), SedanPackageProofSidesList.RetainLikeSave(model));
    }

    [Fact]
    public void AuthoredTeamStrings_ReadBackUnderTheSameProperties_AndReserializeExactly()
    {
        var model = SidesList.CreateSkirmish(Factions);
        var defaultTeam = TeamOwnedBy(model, AmericaOwner);
        var extraTeam = new Team { Name = "teamAuthoredExtra", Owner = GlaOwner, IsSingleton = false };
        model.Teams.Add(extraTeam);

        SetStrings(defaultTeam, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [nameof(Team.OnCreateScript)] = "ScrCreateA",
            [nameof(Team.OnDestroyedScript)] = "ScrDestroyedA",
            [nameof(Team.Description)] = "Authored description A",
        });
        SetStrings(extraTeam, new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [nameof(Team.OnIdleScript)] = "ScrIdleB",
            [nameof(Team.OnUnitDestroyedScript)] = "ScrUnitB",
            [nameof(Team.EnemySightedScript)] = "ScrSightB",
            [nameof(Team.AllClearScript)] = "ScrClearB",
            [nameof(Team.ProductionCondition)] = "ProdB",
            [nameof(Team.Transport)] = "TransportB",
            [nameof(Team.ReinforcementOrigin)] = "OriginB",
        });

        var stored = SedanPackageProofSidesList.RetainLikeSave(model);
        var read = SedanPackageProofSidesList.ReadModel(stored);

        Assert.Equal(StringsOf(defaultTeam), StringsOf(read.Teams.Single(team => team.Name == defaultTeam.Name)));
        Assert.Equal(StringsOf(extraTeam), StringsOf(read.Teams.Single(team => team.Name == extraTeam.Name)));
        Assert.Equal(stored, SedanPackageProofSidesList.RetainLikeSave(read));
    }

    [Fact]
    public void AuthoredPlayerScriptList_ReadBackAndReserializesExactly()
    {
        var model = SidesList.CreateSkirmish(Factions);
        var player = model.Players.Single(candidate => candidate.Name == AmericaOwner);
        var scripts = ScriptList.Create();
        SetProperty(scripts, nameof(ScriptList.Scripts), new[] { BuildScript("ScrPlayerStart") });
        player.Scripts = scripts;

        var stored = SedanPackageProofSidesList.RetainLikeSave(model);
        var read = SedanPackageProofSidesList.ReadModel(stored);

        Assert.Equal("ScrPlayerStart", read.Players.Single(candidate => candidate.Name == AmericaOwner).Scripts.Scripts.Single().Name);
        Assert.Equal(stored, SedanPackageProofSidesList.RetainLikeSave(read));
    }

    [Fact]
    public void ImportAuthoredPackageWithoutSidesList_NoEditResavesAreByteStable()
    {
        var root = NewScratchRoot();

        try
        {
            var packageDir = BuildPackage(root, skirmish: false);

            EditorMap.OpenPackage(packageDir).Save();
            var firstMembers = HashMembers(packageDir);

            for (var resave = 0; resave < ResaveCount; resave++)
            {
                EditorMap.OpenPackage(packageDir).Save();

                Assert.Empty(DiffMembers(firstMembers, HashMembers(packageDir)));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void OrdinarySave_SidesListSectionCarriesNoTrailer()
    {
        var root = NewScratchRoot();

        try
        {
            var packageDir = BuildPackage(root, skirmish: true);
            var mapFile = MapPackageConverter.ToMapFile(new PackageReader(packageDir).Read());
            var ordinaryDir = Path.Combine(root, "ordinary");

            MapPackageConverter.SavePackage(mapFile, ordinaryDir);

            var bytes = File.ReadAllBytes(Path.Combine(ordinaryDir, SidesListMember));
            Assert.Equal(6 + BitConverter.ToUInt32(bytes, 2), (uint)bytes.Length);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void TrailerLessSection_ReadsThroughThePositionalFallback()
    {
        var bytes = LoadFixture(FirstSaveFixture);

        Assert.Equal(6 + BitConverter.ToUInt32(bytes, 2), (uint)bytes.Length);

        var model = MapBackendReaders.ReadSidesList(new RetainedSection(SidesList.AssetName, 3, bytes, Sha256Hex(bytes)), mapHasAssetList: false);

        Assert.NotEmpty(model.Players);
    }

    [Fact]
    public void TrailerLessSkirmishSection_NoEditResavesKeepTheStoredBytes()
    {
        var root = NewScratchRoot();

        try
        {
            var packageDir = BuildPackage(root, skirmish: false);
            var stored = LegacyMapPackageImporter.CreateSkirmishSidesSection(Factions).Bytes.ToArray();
            var payload = stored[..(6 + (int)BitConverter.ToUInt32(stored, 2))];
            ReplaceSidesList(packageDir, payload);

            for (var resave = 0; resave < ResaveCount; resave++)
            {
                EditorMap.OpenPackage(packageDir).Save();

                Assert.Equal(payload, File.ReadAllBytes(Path.Combine(packageDir, SidesListMember)));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SkirmishDefaultSides_NoEditResavesAreByteStable_AllMembers()
    {
        var root = NewScratchRoot();

        try
        {
            var packageDir = BuildPackage(root, skirmish: false);
            var document = EditorMap.OpenPackage(packageDir);
            document.MapFile.SidesList = SidesList.CreateSkirmish(Factions);
            document.Save();

            var firstSides = File.ReadAllBytes(Path.Combine(packageDir, SidesListMember));
            Assert.True(RetainedSidesListNames.HasTrailer(firstSides));
            var firstMembers = HashMembers(packageDir);

            for (var resave = 0; resave < ResaveCount; resave++)
            {
                EditorMap.OpenPackage(packageDir).Save();

                Assert.Equal(firstSides, File.ReadAllBytes(Path.Combine(packageDir, SidesListMember)));
                Assert.Empty(DiffMembers(firstMembers, HashMembers(packageDir)));
            }

            Assert.Equal(new[] { string.Empty, "PlyrCivilian", AmericaOwner, GlaOwner }, EditorMap.OpenPackage(packageDir).MapFile.SidesList!.Players.Select(player => player.Name).ToArray());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void AuthoredSides_ValuesReadBack_NoEditResavesIdentical_AndARealEditSurvives()
    {
        var root = NewScratchRoot();

        try
        {
            var packageDir = BuildPackage(root, skirmish: false);

            var model = SidesList.CreateSkirmish(Factions);
            var america = TeamOwnedBy(model, AmericaOwner);
            var gla = TeamOwnedBy(model, GlaOwner);
            america.OnCreateScript = "ScrAmericaCreate";
            america.OnDestroyedScript = "ScrAmericaDestroyed";
            america.Description = "America description";
            gla.OnIdleScript = "ScrGlaIdle";
            gla.AllClearScript = "ScrGlaClear";
            var extra = new Team
            {
                Name = "teamAuthoredExtra",
                Owner = GlaOwner,
                IsSingleton = false,
                EnemySightedScript = "ScrExtraSighted",
                OnUnitDestroyedScript = "ScrExtraUnit",
                Transport = "TransportExtra",
                ProductionCondition = "ProdExtra",
                ReinforcementOrigin = "OriginExtra",
            };
            model.Teams.Add(extra);

            var scripts = ScriptList.Create();
            SetProperty(scripts, nameof(ScriptList.Scripts), new[] { BuildScript("ScrAmericaScript") });
            SetProperty(scripts, nameof(ScriptList.ScriptGroups), new[] { BuildScriptGroup("GroupAmerica", "ScrAmericaInGroup") });
            model.Players.Single(player => player.Name == AmericaOwner).Scripts = scripts;

            var expectedAmerica = StringsOf(america);
            var expectedGla = StringsOf(gla);
            var expectedExtra = StringsOf(extra);
            var glaName = gla.Name;

            var document = EditorMap.OpenPackage(packageDir);
            document.MapFile.SidesList = model;
            document.Save();

            var firstSides = File.ReadAllBytes(Path.Combine(packageDir, SidesListMember));
            Assert.True(RetainedSidesListNames.HasTrailer(firstSides));
            var firstMembers = HashMembers(packageDir);

            var reopened = EditorMap.OpenPackage(packageDir).MapFile.SidesList!;
            Assert.Equal(expectedAmerica, StringsOf(reopened.Teams.Single(team => team.Name == america.Name)));
            Assert.Equal(expectedGla, StringsOf(reopened.Teams.Single(team => team.Name == glaName)));
            Assert.Equal(expectedExtra, StringsOf(reopened.Teams.Single(team => team.Name == extra.Name)));

            var readScripts = reopened.Players.Single(player => player.Name == AmericaOwner).Scripts;
            Assert.Equal("ScrAmericaScript", readScripts.Scripts.Single().Name);
            Assert.Equal("GroupAmerica", readScripts.ScriptGroups.Single().Name);
            Assert.Equal("ScrAmericaInGroup", readScripts.ScriptGroups.Single().Scripts.Single().Name);

            for (var resave = 0; resave < ResaveCount; resave++)
            {
                EditorMap.OpenPackage(packageDir).Save();

                Assert.Equal(firstSides, File.ReadAllBytes(Path.Combine(packageDir, SidesListMember)));
                Assert.Empty(DiffMembers(firstMembers, HashMembers(packageDir)));
            }

            var edit = EditorMap.OpenPackage(packageDir);
            edit.MapFile.SidesList!.Teams.Single(team => team.Name == glaName).OnIdleScript = "ScrGlaIdleEdited";
            edit.Save();

            Assert.Equal("ScrGlaIdleEdited", EditorMap.OpenPackage(packageDir).MapFile.SidesList!.Teams.Single(team => team.Name == glaName).OnIdleScript);

            var editedSides = File.ReadAllBytes(Path.Combine(packageDir, SidesListMember));
            var editedMembers = HashMembers(packageDir);

            for (var resave = 0; resave < ResaveCount; resave++)
            {
                EditorMap.OpenPackage(packageDir).Save();

                Assert.Equal(editedSides, File.ReadAllBytes(Path.Combine(packageDir, SidesListMember)));
                Assert.Empty(DiffMembers(editedMembers, HashMembers(packageDir)));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("first-save")]
    [InlineData("resave")]
    [InlineData("second-resave")]
    public void PreChangeSidesFixture_NoEditResavesKeepTheStoredBytes(string fixtureName)
    {
        var root = NewScratchRoot();

        try
        {
            var packageDir = BuildPackage(root, skirmish: false);
            var fixture = LoadFixture(fixtureName + ".bin");
            ReplaceSidesList(packageDir, fixture);

            for (var resave = 0; resave < ResaveCount; resave++)
            {
                EditorMap.OpenPackage(packageDir).Save();

                Assert.Equal(fixture, File.ReadAllBytes(Path.Combine(packageDir, SidesListMember)));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PreChangeSidesFixture_ExistingKeyEdit_SurvivesReopenWithoutTrailer()
    {
        const string edited = "EditedHome";
        var root = NewScratchRoot();

        try
        {
            var packageDir = BuildPackage(root, skirmish: false);
            ReplaceSidesList(packageDir, LoadFixture(FirstSaveFixture));

            var document = EditorMap.OpenPackage(packageDir);
            var teamName = document.MapFile.SidesList!.Teams[0].Name;
            document.MapFile.SidesList!.Teams[0].Home = edited;
            document.Save();

            var saved = File.ReadAllBytes(Path.Combine(packageDir, SidesListMember));
            Assert.False(RetainedSidesListNames.HasTrailer(saved));
            Assert.Equal(edited, EditorMap.OpenPackage(packageDir).MapFile.SidesList!.Teams.Single(team => team.Name == teamName).Home);

            for (var resave = 0; resave < ResaveCount; resave++)
            {
                EditorMap.OpenPackage(packageDir).Save();

                Assert.Equal(saved, File.ReadAllBytes(Path.Combine(packageDir, SidesListMember)));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Known limit: adding a previously absent optional property to a pre-change package saves, but the reopen throws.</summary>
    [Fact]
    public void KnownLimit_PreChangeSidesFixture_AddedOptionalKey_SavesButReopenThrows()
    {
        var root = NewScratchRoot();

        try
        {
            var packageDir = BuildPackage(root, skirmish: false);
            ReplaceSidesList(packageDir, LoadFixture(FirstSaveFixture));

            var document = EditorMap.OpenPackage(packageDir);
            document.MapFile.SidesList!.Players[1].StartMoney = 4321;
            document.Save();

            Assert.False(RetainedSidesListNames.HasTrailer(File.ReadAllBytes(Path.Combine(packageDir, SidesListMember))));
            Assert.Throws<ArgumentException>(() => EditorMap.OpenPackage(packageDir));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Known limit: a sparse team script added to a pre-change package saves, and the value reads back as null.</summary>
    [Fact]
    public void KnownLimit_PreChangeSidesFixture_SparseTeamScript_ReadsBackNull()
    {
        var root = NewScratchRoot();

        try
        {
            var packageDir = BuildPackage(root, skirmish: false);
            ReplaceSidesList(packageDir, LoadFixture(FirstSaveFixture));

            var document = EditorMap.OpenPackage(packageDir);
            var teamName = document.MapFile.SidesList!.Teams[0].Name;
            document.MapFile.SidesList!.Teams[0].OnCreateScript = "ScrSparse";
            document.Save();

            Assert.Null(EditorMap.OpenPackage(packageDir).MapFile.SidesList!.Teams.Single(team => team.Name == teamName).OnCreateScript);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SkirmishSectionIntoNonSkirmishPackage_FirstSaveAndNoEditResavesAreIdentical(bool withTrailer)
    {
        var root = NewScratchRoot();

        try
        {
            var packageDir = BuildPackage(root, skirmish: false);
            var section = LegacyMapPackageImporter.CreateSkirmishSidesSection(Factions).Bytes.ToArray();
            var stored = withTrailer ? section : section[..(6 + (int)BitConverter.ToUInt32(section, 2))];
            ReplaceSidesList(packageDir, stored);

            EditorMap.OpenPackage(packageDir).Save();
            Assert.Equal(stored, File.ReadAllBytes(Path.Combine(packageDir, SidesListMember)));
            var firstMembers = HashMembers(packageDir);

            for (var resave = 0; resave < ResaveCount; resave++)
            {
                EditorMap.OpenPackage(packageDir).Save();

                Assert.Equal(stored, File.ReadAllBytes(Path.Combine(packageDir, SidesListMember)));
                Assert.Empty(DiffMembers(firstMembers, HashMembers(packageDir)));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }


    [Fact]
    public void TrailerBearingPackage_MovedTeamValue_SurvivesReopenAndResaves()
    {
        const string teamName = "teamMoveTest";
        const string value = "ScrMoveValue";
        var root = NewScratchRoot();

        try
        {
            var packageDir = BuildPackage(root, skirmish: false);
            ReplaceSidesList(packageDir, LegacyMapPackageImporter.CreateSkirmishSidesSection(Factions).Bytes.ToArray());

            var document = EditorMap.OpenPackage(packageDir);
            document.MapFile.SidesList!.Teams.Add(new Team { Name = teamName, Owner = GlaOwner, IsSingleton = false, OnCreateScript = value });
            document.Save();

            Assert.True(RetainedSidesListNames.HasTrailer(File.ReadAllBytes(Path.Combine(packageDir, SidesListMember))));

            var reopened = EditorMap.OpenPackage(packageDir);
            var moved = reopened.MapFile.SidesList!.Teams.Single(team => team.Name == teamName);
            moved.OnCreateScript = null;
            moved.OnIdleScript = value;
            reopened.Save();

            var final = EditorMap.OpenPackage(packageDir).MapFile.SidesList!.Teams.Single(team => team.Name == teamName);
            Assert.Null(final.OnCreateScript);
            Assert.Equal(value, final.OnIdleScript);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Trailer_DataSizeBeyondTheBytes_Throws()
    {
        var bytes = SkirmishPayload();
        BitConverter.GetBytes(0xFFFFFFF0u).CopyTo(bytes, 2);

        AssertInvalidSection(bytes);
    }

    [Fact]
    public void Trailer_TrailingBytesThatAreNotATrailer_Throw()
    {
        var bytes = SkirmishPayload().Concat(Enumerable.Range(1, 15).Select(value => (byte)value)).ToArray();

        AssertInvalidSection(bytes);
    }

    [Fact]
    public void Trailer_WrongTrailerVersion_Throws()
    {
        var bytes = SkirmishSection();
        BitConverter.GetBytes((ushort)2).CopyTo(bytes, bytes.Length - 14);

        AssertInvalidSection(bytes);
    }

    [Fact]
    public void Trailer_TableLengthNotMatchingTheGap_Throws()
    {
        var bytes = SkirmishSection();
        BitConverter.GetBytes(BitConverter.ToUInt32(bytes, bytes.Length - 12) + 1).CopyTo(bytes, bytes.Length - 12);

        AssertInvalidSection(bytes);
    }

    [Fact]
    public void Trailer_ImplausibleEntryCount_Throws()
    {
        AssertInvalidSection(Assemble(SkirmishPayload(), BitConverter.GetBytes(5000u)));
    }

    [Fact]
    public void Trailer_NonSequentialIndex_Throws()
    {
        AssertInvalidSection(Assemble(SkirmishPayload(), Table(("alpha", 2u), ("beta", 3u))));
    }

    [Fact]
    public void Trailer_DuplicateName_Throws()
    {
        AssertInvalidSection(Assemble(SkirmishPayload(), Table(("alpha", 2u), ("alpha", 1u))));
    }

    [Fact]
    public void Trailer_TableNotFullyConsumed_Throws()
    {
        var table = Table(("alpha", 1u)).Concat(new byte[] { 0 }).ToArray();

        AssertInvalidSection(Assemble(SkirmishPayload(), table));
    }

    [Fact]
    public void Trailer_PayloadIndexAbsentFromTheTable_Throws()
    {
        AssertInvalidSection(Assemble(SkirmishPayload(), Table()));
    }

    [Fact]
    public void Trailer_ValidSection_ReadsItsNamesAuthoritatively()
    {
        var section = LegacyMapPackageImporter.CreateSkirmishSidesSection(Factions);
        var model = MapBackendReaders.ReadSidesList(section, mapHasAssetList: false);

        Assert.Equal(new[] { "", "PlyrCivilian", "PlyrAmerica", "PlyrGLA" }, model.Players.Select(player => player.Name).ToArray());
        Assert.Equal(section.Bytes.ToArray(), SedanPackageProofSidesList.RetainLikeSave(model));
    }

    private static byte[] SkirmishSection() => LegacyMapPackageImporter.CreateSkirmishSidesSection(Factions).Bytes.ToArray();

    private static byte[] SkirmishPayload()
    {
        var section = SkirmishSection();

        return section[..(6 + (int)BitConverter.ToUInt32(section, 2))];
    }

    private static byte[] Table(params (string Name, uint Index)[] entries)
    {
        using var stream = new MemoryStream();

        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write((uint)entries.Length);

            foreach (var (name, index) in entries)
            {
                writer.Write(name);
                writer.Write(index);
            }
        }

        return stream.ToArray();
    }

    /// <summary>Builds payload + table + footer; the footer fields default to a valid trailer.</summary>
    private static byte[] Assemble(byte[] payload, byte[] table, ushort trailerVersion = 1, uint? tableLength = null)
    {
        using var stream = new MemoryStream();
        stream.Write(payload);
        stream.Write(table);

        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(trailerVersion);
            writer.Write(tableLength ?? (uint)table.Length);
            writer.Write(Encoding.ASCII.GetBytes("SLNAMES1"));
        }

        return stream.ToArray();
    }

    private static void AssertInvalidSection(byte[] bytes)
    {
        var section = new RetainedSection(SidesList.AssetName, 3, bytes, Sha256Hex(bytes));

        Assert.Throws<InvalidDataException>(() => MapBackendReaders.ReadSidesList(section, mapHasAssetList: false));
    }

    private static ScriptGroup BuildScriptGroup(string name, string scriptName)
    {
        var group = (ScriptGroup)RuntimeHelpers.GetUninitializedObject(typeof(ScriptGroup));
        group.Version = 1;
        SetProperty(group, nameof(ScriptGroup.Name), name);
        SetProperty(group, nameof(ScriptGroup.IsSubroutine), false);
        SetProperty(group, nameof(ScriptGroup.Scripts), new[] { BuildScript(scriptName) });
        SetProperty(group, nameof(ScriptGroup.Groups), Array.Empty<ScriptGroup>());

        return group;
    }

    [Fact]
    public void AuthoredSidesListAsset_RoundTripsWithItsNamesAndScripts()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Data", "Map", "Assets", "SidesList.map");
        MapFile map;

        using (var stream = File.OpenRead(path))
        {
            map = MapFile.FromStream(stream);
        }

        Assert.Null(map.AssetList);
        Assert.True(map.SidesList.Version < 5, $"SidesList version {map.SidesList.Version} keeps its teams in a separate chunk.");

        var stored = SedanPackageProofSidesList.RetainLikeSave(map.SidesList);
        var read = SedanPackageProofSidesList.ReadModel(stored);

        Assert.Equal(stored, SedanPackageProofSidesList.RetainLikeSave(read));
        Assert.Equal(map.SidesList.Teams.Select(StringsOf), read.Teams.Select(StringsOf));
        Assert.Equal(map.SidesList.Players.Select(ScriptSummary), read.Players.Select(ScriptSummary));
    }

    private static IReadOnlyList<string> ScriptSummary(Player player)
    {
        var lines = new List<string> { $"player '{player.Name}'" };

        foreach (var script in player.Scripts.Scripts)
        {
            lines.Add($"script '{script.Name}' or={script.OrConditions.Length} true={script.ActionsIfTrue.Length} false={script.ActionsIfFalse.Length}");
        }

        foreach (var group in player.Scripts.ScriptGroups)
        {
            lines.Add($"group '{group.Name}' scripts={group.Scripts.Length} groups={group.Groups.Length}");
        }

        return lines;
    }

    private static Team TeamOwnedBy(SidesList model, string owner)
    {
        var existing = model.Teams.FirstOrDefault(team => team.Owner == owner && team.IsSingleton);

        if (existing is not null)
        {
            return existing;
        }

        var created = new Team { Name = "team" + owner, Owner = owner, IsSingleton = true };
        model.Teams.Add(created);

        return created;
    }

    private static void SetStrings(Team team, IReadOnlyDictionary<string, string?> values)
    {
        foreach (var (name, value) in values)
        {
            SetProperty(team, name, value);
        }
    }

    private static IReadOnlyList<(string Name, string? Value)> StringsOf(Team team) =>
        TeamStringProperties
            .OrderBy(name => name, StringComparer.Ordinal)
            .Select(name => (name, (string?)typeof(Team).GetProperty(name)!.GetValue(team)))
            .ToArray();

    private static Script BuildScript(string name)
    {
        var script = (Script)RuntimeHelpers.GetUninitializedObject(typeof(Script));
        script.Version = 3;
        SetProperty(script, nameof(Script.Name), name);
        SetProperty(script, nameof(Script.Comment), string.Empty);
        SetProperty(script, nameof(Script.ConditionsComment), string.Empty);
        SetProperty(script, nameof(Script.ActionsComment), string.Empty);
        SetProperty(script, nameof(Script.SequentialTargetName), string.Empty);
        SetProperty(script, nameof(Script.OrConditions), Array.Empty<ScriptOrCondition>());
        SetProperty(script, nameof(Script.ActionsIfTrue), Array.Empty<ScriptAction>());
        SetProperty(script, nameof(Script.ActionsIfFalse), Array.Empty<ScriptAction>());
        script.IsActive = true;

        return script;
    }

    private static void SetProperty(object target, string name, object? value)
    {
        var property = target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"{target.GetType().Name} has no property {name}.");

        property.SetValue(target, value);
    }

    private static byte[] LoadFixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Content", "Importing", "MapSources", "Package", "Fixtures", "sides-list", name));

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string BuildPackage(string root, bool skirmish)
    {
        using var fixture = Card24ProofFixture.Create();
        var payloadDir = Path.Combine(root, "payload");
        var packageDir = Path.Combine(root, skirmish ? "package-skirmish" : "package-plain");

        RunCli(["import", "--manifest", fixture.ManifestPath, "--out", payloadDir]);

        var arguments = new List<string> { "package", "--payload", payloadDir, "--textures", fixture.TexturesJsonPath, "--out", packageDir };

        if (skirmish)
        {
            arguments.AddRange(["--skirmish", SkirmishArgument]);
        }

        RunCli([.. arguments]);

        return packageDir;
    }

    /// <summary>Replaces the retained SidesList member and updates its manifest entry (byte length and SHA-256).</summary>
    private static void ReplaceSidesList(string packageDir, byte[] payload)
    {
        File.WriteAllBytes(Path.Combine(packageDir, SidesListMember), payload);

        var manifestPath = Path.Combine(packageDir, MapPackageFormat.ManifestFileName);
        var manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!;
        var entry = FindRetainedEntry(manifest, SidesList.AssetName) ?? AddRetainedEntry(manifest);

        entry["byteLength"] = payload.Length;
        entry["sha256"] = Sha256Hex(payload);
        File.WriteAllText(manifestPath, manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Appends a SidesList entry cloned from the manifest's first retained entry; only the section fields are replaced.</summary>
    private static JsonObject AddRetainedEntry(JsonNode manifest)
    {
        var array = FindRetainedArray(manifest)
            ?? throw new InvalidOperationException("The manifest has no retained entries to clone.");
        var clone = JsonNode.Parse(array[0]!.ToJsonString())!.AsObject();

        clone["sectionName"] = SidesList.AssetName;
        clone["sectionVersion"] = 3;
        clone["path"] = SidesListMember;
        array.Add(clone);

        return clone;
    }

    private static JsonArray? FindRetainedArray(JsonNode? node)
    {
        switch (node)
        {
            case JsonArray array when array.Count > 0 && array[0] is JsonObject first && first["sectionName"] is not null:
                return array;
            case JsonArray array:
                foreach (var child in array)
                {
                    if (FindRetainedArray(child) is { } found)
                    {
                        return found;
                    }
                }

                return null;
            case JsonObject container:
                foreach (var child in container.Select(pair => pair.Value))
                {
                    if (FindRetainedArray(child) is { } found)
                    {
                        return found;
                    }
                }

                return null;
            default:
                return null;
        }
    }

    private static JsonObject? FindRetainedEntry(JsonNode? node, string sectionName)
    {
        switch (node)
        {
            case JsonObject candidate when candidate["sectionName"]?.GetValue<string>() == sectionName:
                return candidate;
            case JsonObject container:
                foreach (var child in container.Select(pair => pair.Value))
                {
                    if (FindRetainedEntry(child, sectionName) is { } found)
                    {
                        return found;
                    }
                }

                return null;
            case JsonArray array:
                foreach (var child in array)
                {
                    if (FindRetainedEntry(child, sectionName) is { } found)
                    {
                        return found;
                    }
                }

                return null;
            default:
                return null;
        }
    }

    private static string[] DiffMembers(Dictionary<string, string> expected, Dictionary<string, string> actual) =>
        expected.Keys
            .Union(actual.Keys, StringComparer.Ordinal)
            .Where(key => !expected.TryGetValue(key, out var before) || !actual.TryGetValue(key, out var after) || before != after)
            .OrderBy(key => key, StringComparer.Ordinal)
            .ToArray();

    private static Dictionary<string, string> HashMembers(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToDictionary(
                path => Path.GetRelativePath(root, path).Replace('\\', '/'),
                path => Sha256Hex(File.ReadAllBytes(path)),
                StringComparer.Ordinal);

    private static string NewScratchRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "opencode", "wp1055-sides", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void RunCli(string[] arguments)
    {
        using var standardOut = new StringWriter();
        using var errorOut = new StringWriter();

        var exit = GeoImportCli.Run(arguments, standardOut, errorOut, CancellationToken.None, FakeCatalog);

        Assert.True(exit == 0, $"GeoImport {arguments[0]} exited {exit}: {errorOut}");
        Assert.Equal(string.Empty, errorOut.ToString());
    }

    private sealed class FixedTerrainTextureCatalog(string[] names) : ITerrainTextureCatalog
    {
        public IReadOnlyCollection<string> TerrainTextureNames => names;
    }
}
