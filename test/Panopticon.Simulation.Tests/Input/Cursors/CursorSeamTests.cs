using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.Content;
using Panopticon.Data.Ani;
using Panopticon.Data.Ini;
using Panopticon.Graphics;
using Panopticon.Graphics.Cameras;
using Panopticon.Input.Cursors;
using Panopticon.IO;
using Panopticon.Tests.Content;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using Xunit;

namespace Panopticon.Tests.CursorSeam;

/// <summary>
/// X3-3 cursor seam: DPI-aware native-size selection, the Enhanced/Legacy source policy, the
/// optional cursor pack, and 8-way scroll lookup. Synthetic .cur/.ani fixtures and an in-memory
/// file system only; no SDL cursor is created, so the tests run without a video subsystem.
/// </summary>
public class CursorSeamTests
{
    private const string MouseIniPath = @"Data\INI\Mouse.ini";

    // Name, Image stem, and Directions for the 37 Generals MouseCursor definitions. Only the
    // mapping is recorded here; the INI text is generated from it at test time.
    private static readonly (string Name, string Image, int Directions)[] MouseCursorDefinitions =
    {
        ("Normal", "SCCPointer", 1),
        ("Arrow", "SCCPointer", 1),
        ("Scroll", "SCCScroll", 8),
        ("Target", "SCCAttack", 1),
        ("Move", "SCCMove", 1),
        ("AttackMove", "SCCAttMov", 1),
        ("AttackObj", "SCCAttack", 1),
        ("ForceAttackObj", "SCCAttack", 1),
        ("ForceAttackGround", "SCCAttack", 1),
        ("Select", "SCCSelect", 1),
        ("GenericInvalid", "SCCNoAction", 1),
        ("EnterFriendly", "SCCEnter", 1),
        ("EnterAggressive", "SCCExit", 1),
        ("CaptureBuilding", "SCCHostile2", 1),
        ("SnipeVehicle", "SCCSniper", 1),
        ("FireBomb", "SCCHostile", 1),
        ("Defector", "SCCFriendly", 1),
        ("LaserGuidedMissiles", "SCCHostile", 1),
        ("TankHunterTNTAttack", "SCCTNTAttack", 1),
        ("StabAttack", "SCCKnifeAttack", 1),
        ("Hack", "SCCCashHack", 1),
        ("StabAttackInvalid", "SCCNoKnife", 1),
        ("PlaceRemoteCharge", "SCCRemoteChg", 1),
        ("PlaceTimedCharge", "SCCTimedChg", 1),
        ("PlaceChargeInvalid", "SCCNoBomb", 1),
        ("SetRallyPoint", "SCCRallyPnt", 1),
        ("Dock", "SCCEnter", 1),
        ("GetRepaired", "SCCEnter", 1),
        ("GetHealed", "SCCEnter", 1),
        ("DoRepair", "SCCRepair", 1),
        ("ResumeConstruction", "SCCResumeC", 1),
        ("FireFlame", "SCCHostile", 1),
        ("PlaceBeacon", "SCCPlaceBeacon", 1),
        ("DisguiseAsVehicle", "SCCHostile3", 1),
        ("Waypoint", "SCCWaypoint", 1),
        ("OutRange", "SCCAttack", 1),
        ("ParticleUplinkCannon", "SCCSDIUplink", 1),
    };

    // The 52 files in the Generals Data/Cursors directory, exact on-disk casing.
    private static readonly string[] CursorArtFileNames =
    {
        "SCCAttMov.ani", "SCCAttMov_S.ani", "SCCAttack_S.ani", "SCCCashHack.ani", "SCCEnter.ani",
        "SCCEnter_S.ani", "SCCExit.ani", "SCCFriendly.ani", "SCCFriendly_S.ani", "SCCGuard.ani",
        "SCCHeal.ani", "SCCHostile.ani", "SCCHostile2.ani", "SCCHostile3.ani", "SCCHostile_S.ani",
        "SCCKnifeAttack.ani", "SCCMove_S.ani", "SCCNoAction.ani", "SCCNoAction_S.ani", "SCCNoBomb.ani",
        "SCCNoEntry.ani", "SCCNoEntry_S.ani", "SCCNoKnife.ani", "SCCOutrange.ani", "SCCPlace.ani",
        "SCCPlaceBeacon.ani", "SCCRallyPnt.ani", "SCCRallyPnt_S.ani", "SCCRemoteChg.ani", "SCCRepair.ani",
        "SCCResumeC.ani", "SCCSDIUplink.ani", "SCCScroll4.ani", "SCCScroll5.ani", "SCCScroll6.ani",
        "SCCScroll7.ani", "SCCSelect.ani", "SCCSell.ani", "SCCSniper.ani", "SCCSpyDrone.ani",
        "SCCStop.ani", "SCCTNTAttack.ani", "SCCTimedChg.ani", "SCCWaypoint.ani", "SCCWaypoint_S.ani",
        "sccattack.ani", "sccmove.ani", "sccpointer.ani", "sccscroll0.ani", "sccscroll1.ani",
        "sccscroll2.ani", "sccscroll3.ani",
    };

    private static readonly string[] ScrollFileNames =
    {
        "sccscroll0.ani", "sccscroll1.ani", "sccscroll2.ani", "sccscroll3.ani",
        "SCCScroll4.ani", "SCCScroll5.ani", "SCCScroll6.ani", "SCCScroll7.ani",
    };

    public static TheoryData<string, string> LegacyMouseCursorFiles => new()
    {
        { "Normal", "sccpointer.ani" },
        { "Arrow", "sccpointer.ani" },
        { "Scroll", "sccscroll0.ani" },
        { "Target", "sccattack.ani" },
        { "Move", "sccmove.ani" },
        { "AttackMove", "SCCAttMov.ani" },
        { "AttackObj", "sccattack.ani" },
        { "ForceAttackObj", "sccattack.ani" },
        { "ForceAttackGround", "sccattack.ani" },
        { "Select", "SCCSelect.ani" },
        { "GenericInvalid", "SCCNoAction.ani" },
        { "EnterFriendly", "SCCEnter.ani" },
        { "EnterAggressive", "SCCExit.ani" },
        { "CaptureBuilding", "SCCHostile2.ani" },
        { "SnipeVehicle", "SCCSniper.ani" },
        { "FireBomb", "SCCHostile.ani" },
        { "Defector", "SCCFriendly.ani" },
        { "LaserGuidedMissiles", "SCCHostile.ani" },
        { "TankHunterTNTAttack", "SCCTNTAttack.ani" },
        { "StabAttack", "SCCKnifeAttack.ani" },
        { "Hack", "SCCCashHack.ani" },
        { "StabAttackInvalid", "SCCNoKnife.ani" },
        { "PlaceRemoteCharge", "SCCRemoteChg.ani" },
        { "PlaceTimedCharge", "SCCTimedChg.ani" },
        { "PlaceChargeInvalid", "SCCNoBomb.ani" },
        { "SetRallyPoint", "SCCRallyPnt.ani" },
        { "Dock", "SCCEnter.ani" },
        { "GetRepaired", "SCCEnter.ani" },
        { "GetHealed", "SCCEnter.ani" },
        { "DoRepair", "SCCRepair.ani" },
        { "ResumeConstruction", "SCCResumeC.ani" },
        { "FireFlame", "SCCHostile.ani" },
        { "PlaceBeacon", "SCCPlaceBeacon.ani" },
        { "DisguiseAsVehicle", "SCCHostile3.ani" },
        { "Waypoint", "SCCWaypoint.ani" },
        { "OutRange", "sccattack.ani" },
        { "ParticleUplinkCannon", "SCCSDIUplink.ani" },
    };

    [Theory]
    [InlineData(1.0f, 32)]
    [InlineData(1.25f, 40)]
    [InlineData(1.5f, 48)]
    [InlineData(2.0f, 64)]
    [InlineData(0.01f, 1)]
    public void TargetPixelSizeRoundsWindowScaleTimesBaseSize(float windowScale, int expected)
    {
        Assert.Equal(expected, Cursor.GetTargetPixelSize(windowScale));
    }

    [Fact]
    public void LegacyOriginalAtOneXIsByteIdenticalWithoutResample()
    {
        var image = FirstImage(BuildIconBlob(new[] { SquareEntry(32, 10, 14) }));

        var frame = Cursor.PrepareFrame(image, Cursor.GetTargetPixelSize(1.0f));

        Assert.False(frame.WasResized);
        Assert.Equal(32, frame.Width);
        Assert.Equal(32, frame.Height);
        Assert.Equal(10, frame.HotspotX);
        Assert.Equal(14, frame.HotspotY);
        Assert.Equal(image.PixelsBgra, frame.Pixels);
    }

    [Fact]
    public void LegacyOriginalAtTwoXMatchesPreChangeImageSharpResize()
    {
        var image = FirstImage(BuildIconBlob(new[] { SquareEntry(32, 10, 14) }));

        var frame = Cursor.PrepareFrame(image, Cursor.GetTargetPixelSize(2.0f));

        Assert.True(frame.WasResized);
        Assert.Equal(64, frame.Width);
        Assert.Equal(64, frame.Height);
        Assert.Equal(20, frame.HotspotX);
        Assert.Equal(28, frame.HotspotY);
        Assert.Equal(64 * 64 * 4, frame.Pixels.Length);
        Assert.Equal(ExpectedPreChangeResize(image, 64, 64), frame.Pixels);
    }

    [Theory]
    [InlineData(false, 1.0f, 32, 1, 2)]
    [InlineData(false, 1.5f, 48, 3, 4)]
    [InlineData(false, 2.0f, 64, 5, 6)]
    [InlineData(true, 1.0f, 32, 1, 2)]
    [InlineData(true, 1.5f, 48, 3, 4)]
    [InlineData(true, 2.0f, 64, 5, 6)]
    public void EnhancedMultiSizeSelectsNativeSizeWithoutResample(
        bool animated, float windowScale, int expectedSize, int expectedHotX, int expectedHotY)
    {
        var entry = animated
            ? CreateEntry("multi.ani", BuildAni(new[] { MultiSizeBlob(), MultiSizeBlob() }))
            : CreateEntry("multi.cur", MultiSizeBlob());

        var targetPixelSize = Cursor.GetTargetPixelSize(windowScale);
        var cursor = CursorFile.FromFileSystemEntry(entry, targetPixelSize);
        var frame = Cursor.PrepareFrame(cursor.Images[0], targetPixelSize);

        Assert.False(frame.WasResized);
        Assert.Equal(expectedSize, frame.Width);
        Assert.Equal(expectedSize, frame.Height);
        Assert.Equal(expectedHotX, frame.HotspotX);
        Assert.Equal(expectedHotY, frame.HotspotY);
    }

    [Fact]
    public void EnhancedNinetySixPixelOnlyCursorResizesToSixtyFourWithScaledHotspot()
    {
        var entry = CreateEntry("big.cur", BuildIconBlob(new[] { SquareEntry(96, 48, 90) }));
        var targetPixelSize = Cursor.GetTargetPixelSize(2.0f);

        var cursor = CursorFile.FromFileSystemEntry(entry, targetPixelSize);
        Assert.Equal(96u, cursor.Images[0].Width);

        var frame = Cursor.PrepareFrame(cursor.Images[0], targetPixelSize);

        Assert.True(frame.WasResized);
        Assert.Equal(64, frame.Width);
        Assert.Equal(64, frame.Height);
        Assert.Equal(32, frame.HotspotX);
        Assert.Equal(60, frame.HotspotY);
        Assert.Equal(64 * 64 * 4, frame.Pixels.Length);
    }

    [Fact]
    public void PrepareFrameRejectsNullImageAndNonPositiveTargetSize()
    {
        var image = FirstImage(BuildIconBlob(new[] { SquareEntry(32, 0, 0) }));

        Assert.Throws<ArgumentNullException>(() => Cursor.PrepareFrame(null!, 32));
        Assert.Throws<ArgumentOutOfRangeException>(() => Cursor.PrepareFrame(image, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Cursor.PrepareFrame(image, -1));
    }

    [Fact]
    public void LegacyPolicyWithPackPathNeverCallsPackFactoryOrReadsPackFiles()
    {
        var files = CreateFilesWithCursorArt();
        var factoryCalls = 0;
        using var manager = CreateManager(
            files,
            GraphicsSettings.Legacy().WithCursorPackPath("packs/cursors"),
            packFactory: _ =>
            {
                factoryCalls++;
                throw new InvalidOperationException("Legacy must not open a pack.");
            });

        AssertResolvesFromFileSystem(manager.ResolveCursorEntry("Target"), files, "sccattack.ani");
        AssertResolvesFromFileSystem(manager.ResolveCursorEntry("Select"), files, "SCCSelect.ani");
        Assert.Equal(0, factoryCalls);
    }

    [Fact]
    public void LegacyPolicyIgnoresEnhancedDefaultSource()
    {
        var files = CreateFilesWithCursorArt();
        using var manager = CreateManager(
            files,
            GraphicsSettings.Legacy(),
            enhancedDefault: new ThrowingFileSystem());

        AssertResolvesFromFileSystem(manager.ResolveCursorEntry("Select"), files, "SCCSelect.ani");
        AssertResolvesFromFileSystem(manager.ResolveCursorEntry("Move"), files, "sccmove.ani");
    }

    [Fact]
    public void EnhancedPolicyWithoutPackPathNeverCallsPackFactory()
    {
        var files = CreateFilesWithCursorArt();
        var factoryCalls = 0;
        using var manager = CreateManager(
            files,
            GraphicsSettings.Enhanced(),
            packFactory: _ =>
            {
                factoryCalls++;
                throw new InvalidOperationException("No pack path is configured.");
            });

        AssertResolvesFromFileSystem(manager.ResolveCursorEntry("Target"), files, "sccattack.ani");
        Assert.Equal(0, factoryCalls);
    }

    [Fact]
    public void EnhancedWhitespacePackPathNeverCallsPackFactory()
    {
        var files = CreateFilesWithCursorArt();
        var factoryCalls = 0;
        using var manager = CreateManager(
            files,
            GraphicsSettings.Enhanced().WithCursorPackPath("   "),
            packFactory: _ =>
            {
                factoryCalls++;
                throw new InvalidOperationException("Whitespace is not a pack path.");
            });

        AssertResolvesFromFileSystem(manager.ResolveCursorEntry("Target"), files, "sccattack.ani");
        Assert.Equal(0, factoryCalls);
    }

    [Fact]
    public void EnhancedPackDirectoryProbesAniThenCurThenFallsBackPerCursor()
    {
        var packRoot = CreateTempPackDirectory("SCCAttack.ani", "SCCAttack.cur", "SCCMove.cur");
        try
        {
            var files = CreateFilesWithCursorArt();
            using var manager = CreateManager(
                files,
                GraphicsSettings.Enhanced().WithCursorPackPath(packRoot));

            AssertResolvesFromDisk(manager.ResolveCursorEntry("Target"), "SCCAttack.ani");
            AssertResolvesFromDisk(manager.ResolveCursorEntry("AttackObj"), "SCCAttack.ani");
            AssertResolvesFromDisk(manager.ResolveCursorEntry("Move"), "SCCMove.cur");
            AssertResolvesFromFileSystem(manager.ResolveCursorEntry("Select"), files, "SCCSelect.ani");
        }
        finally
        {
            Directory.Delete(packRoot, recursive: true);
        }
    }

    [Fact]
    public void SwitchingToLegacyIgnoresThePackDirectory()
    {
        var packRoot = CreateTempPackDirectory("SCCAttack.ani", "SCCMove.cur");
        try
        {
            var files = CreateFilesWithCursorArt();
            using var manager = CreateManager(
                files,
                GraphicsSettings.Enhanced().WithCursorPackPath(packRoot));

            AssertResolvesFromDisk(manager.ResolveCursorEntry("Target"), "SCCAttack.ani");

            manager.ApplyGraphicsSettings(GraphicsSettings.Legacy().WithCursorPackPath(packRoot));

            Assert.Equal(CursorMappingPolicy.Legacy, manager.CursorPolicy);
            AssertResolvesFromFileSystem(manager.ResolveCursorEntry("Target"), files, "sccattack.ani");
            AssertResolvesFromFileSystem(manager.ResolveCursorEntry("Move"), files, "sccmove.ani");
        }
        finally
        {
            Directory.Delete(packRoot, recursive: true);
        }
    }

    [Fact]
    public void MissingPackDirectoryFallsBackToDefaultSource()
    {
        var missingRoot = Path.Combine(Path.GetTempPath(), "panopticon-x3-missing-" + Guid.NewGuid().ToString("N"));
        var files = CreateFilesWithCursorArt();
        using var manager = CreateManager(
            files,
            GraphicsSettings.Enhanced().WithCursorPackPath(missingRoot));

        AssertResolvesFromFileSystem(manager.ResolveCursorEntry("Target"), files, "sccattack.ani");
    }

    [Fact]
    public void PackFactoryIsCalledOncePerPackAndLowercaseNamesResolve()
    {
        var packFiles = new MemoryFileSystem();
        packFiles.AddFile("sccattack.cur", Array.Empty<byte>());
        var factoryCalls = 0;

        var files = CreateFilesWithCursorArt();
        using var manager = CreateManager(
            files,
            GraphicsSettings.Enhanced().WithCursorPackPath("packs/cursors"),
            packFactory: path =>
            {
                factoryCalls++;
                Assert.Equal("packs/cursors", path);
                return packFiles;
            });

        AssertResolvesFromFileSystem(manager.ResolveCursorEntry("Target"), packFiles, "sccattack.cur");
        AssertResolvesFromFileSystem(manager.ResolveCursorEntry("AttackObj"), packFiles, "sccattack.cur");
        AssertResolvesFromFileSystem(manager.ResolveCursorEntry("Select"), files, "SCCSelect.ani");
        Assert.Equal(1, factoryCalls);
    }

    [Fact]
    public void EnhancedDefaultSourceIsUsedWhenPackMissesAndFallsBackPerCursor()
    {
        var enhancedDefault = new MemoryFileSystem();
        enhancedDefault.AddFile("SCCSelect.ani", Array.Empty<byte>());

        var files = CreateFilesWithCursorArt();
        using var manager = CreateManager(
            files,
            GraphicsSettings.Enhanced(),
            enhancedDefault: enhancedDefault);

        AssertResolvesFromFileSystem(manager.ResolveCursorEntry("Select"), enhancedDefault, "SCCSelect.ani");
        AssertResolvesFromFileSystem(manager.ResolveCursorEntry("Target"), files, "sccattack.ani");
    }

    [Fact]
    public void LegacyPolicyIgnoresEnhancedDefaultSourceEvenWhenItHoldsTheCursor()
    {
        var enhancedDefault = new MemoryFileSystem();
        enhancedDefault.AddFile("SCCSelect.ani", Array.Empty<byte>());

        var files = CreateFilesWithCursorArt();
        using var manager = CreateManager(
            files,
            GraphicsSettings.Legacy(),
            enhancedDefault: enhancedDefault);

        AssertResolvesFromFileSystem(manager.ResolveCursorEntry("Select"), files, "SCCSelect.ani");
    }

    [Fact]
    public void ScrollDirectionsResolveToAllEightOriginalFiles()
    {
        var files = CreateFilesWithCursorArt();
        using var manager = CreateManager(files, GraphicsSettings.Legacy());

        var resolved = Enumerable.Range(0, 8)
            .Select(direction => manager.ResolveCursorEntry("Scroll", direction))
            .ToArray();

        Assert.All(resolved, entry => Assert.NotNull(entry));
        Assert.Equal(ScrollFileNames, resolved.Select(entry => Path.GetFileName(entry!.FilePath)).ToArray());
        Assert.Equal(8, resolved.Select(entry => entry!.FilePath).Distinct().Count());
    }

    [Theory]
    [InlineData("Scroll0")]
    [InlineData("scroll0")]
    [InlineData("Scroll3")]
    [InlineData("scroll3")]
    [InlineData("SCROLL7")]
    public void ScrollDirectionSuffixResolvesToTheMatchingFile(string cursorName)
    {
        var files = CreateFilesWithCursorArt();
        using var manager = CreateManager(files, GraphicsSettings.Legacy());

        var digit = cursorName[^1] - '0';
        var entry = manager.ResolveCursorEntry(cursorName);

        Assert.Equal(ScrollFileNames[digit], Path.GetFileName(entry!.FilePath), ignoreCase: false);
    }

    [Fact]
    public void ScrollWithoutDirectionDefaultsToDirectionZero()
    {
        var files = CreateFilesWithCursorArt();
        using var manager = CreateManager(files, GraphicsSettings.Legacy());

        AssertResolvesFromFileSystem(manager.ResolveCursorEntry("Scroll"), files, "sccscroll0.ani");
    }

    [Theory]
    [InlineData(8)]
    [InlineData(-1)]
    [InlineData(100)]
    public void OutOfRangeScrollDirectionThrows(int directionIndex)
    {
        var files = CreateFilesWithCursorArt();
        using var manager = CreateManager(files, GraphicsSettings.Legacy());

        Assert.Throws<ArgumentOutOfRangeException>(() => manager.ResolveCursorEntry("Scroll", directionIndex));
    }

    [Fact]
    public void OutOfRangeScrollSuffixThrows()
    {
        var files = CreateFilesWithCursorArt();
        using var manager = CreateManager(files, GraphicsSettings.Legacy());

        Assert.Throws<ArgumentOutOfRangeException>(() => manager.ResolveCursorEntry("Scroll8"));
    }

    [Fact]
    public void ScrollDirectionIsIgnoredForNonDirectionalCursors()
    {
        var files = CreateFilesWithCursorArt();
        using var manager = CreateManager(files, GraphicsSettings.Legacy());

        AssertResolvesFromFileSystem(manager.ResolveCursorEntry("Target", 5), files, "sccattack.ani");
    }

    [Theory]
    [InlineData(1f, 0f, 0)]
    [InlineData(1f, 1f, 1)]
    [InlineData(0f, 1f, 2)]
    [InlineData(-1f, 1f, 3)]
    [InlineData(-1f, 0f, 4)]
    [InlineData(-1f, -1f, 5)]
    [InlineData(0f, -1f, 6)]
    [InlineData(1f, -1f, 7)]
    public void ScrollDirectionIndexMapsEveryCompassVector(float dx, float dy, int expected)
    {
        Assert.Equal(expected, LookAtTranslator.GetScrollDirectionIndex(dx, dy));
    }

    [Theory]
    [MemberData(nameof(LegacyMouseCursorFiles))]
    public void LegacyResolvesEveryGeneralsMouseCursorToItsOriginalFile(string cursorName, string expectedFile)
    {
        var files = CreateFilesWithCursorArt();
        using var manager = CreateManager(files, GraphicsSettings.Legacy());

        AssertResolvesFromFileSystem(manager.ResolveCursorEntry(cursorName), files, expectedFile);
    }

    [Fact]
    public void LegacyRegressionTableCoversEveryMouseCursorBlock()
    {
        var files = CreateFilesWithCursorArt();
        var assetStore = CreateAssetStore(files);

        var tableNames = LegacyMouseCursorFiles.Select(row => (string)row[0]).ToArray();
        var parsedNames = assetStore.MouseCursors.Select(cursor => cursor.Name).ToArray();

        Assert.Equal(37, parsedNames.Length);
        Assert.Equal(
            parsedNames.OrderBy(name => name, StringComparer.Ordinal).ToArray(),
            tableNames.OrderBy(name => name, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void MissingCursorFileResolvesToNullWithoutThrowing()
    {
        var files = new MemoryFileSystem();
        files.AddFile(MouseIniPath, BuildMouseIni());
        using var manager = CreateManager(files, GraphicsSettings.Legacy());

        Assert.Null(manager.ResolveCursorEntry("Arrow"));
        Assert.Null(manager.ResolveCursorEntry("Scroll", 2));
    }

    [Fact]
    public void UnknownCursorNameResolvesToNull()
    {
        var files = CreateFilesWithCursorArt();
        using var manager = CreateManager(files, GraphicsSettings.Legacy());

        Assert.Null(manager.ResolveCursorEntry("NoSuchCursor"));
    }

    [Fact]
    public void NullCursorNameResolvesToNullWithoutThrowing()
    {
        var files = CreateFilesWithCursorArt();
        using var manager = CreateManager(files, GraphicsSettings.Legacy());

        Assert.Null(manager.ResolveCursorEntry(null!));
    }

    [Fact]
    public void EmptyCursorNameResolvesToNull()
    {
        var files = CreateFilesWithCursorArt();
        using var manager = CreateManager(files, GraphicsSettings.Legacy());

        Assert.Null(manager.ResolveCursorEntry(string.Empty));
    }

    [Fact]
    public void ApplyGraphicsSettingsUpdatesPolicyAndPack()
    {
        var files = CreateFilesWithCursorArt();
        using var manager = CreateManager(files, GraphicsSettings.Legacy());

        manager.ApplyGraphicsSettings(GraphicsSettings.Enhanced().WithCursorPackPath("packs/cursors"));

        Assert.Equal(CursorMappingPolicy.Enhanced, manager.CursorPolicy);
        Assert.Equal("packs/cursors", manager.CursorPackPath);
    }

    [Fact]
    public void NullGraphicsSettingsDefaultsToLegacy()
    {
        var files = CreateFilesWithCursorArt();
        using var manager = new CursorManager(CreateAssetStore(files), files, null, null);

        Assert.Equal(CursorMappingPolicy.Legacy, manager.CursorPolicy);
        Assert.Null(manager.CursorPackPath);
    }

    [Fact]
    public void ApplyGraphicsSettingsRejectsNull()
    {
        var files = CreateFilesWithCursorArt();
        using var manager = CreateManager(files, GraphicsSettings.Legacy());

        Assert.Throws<ArgumentNullException>(() => manager.ApplyGraphicsSettings(null!));
    }

    private static void AssertResolvesFromFileSystem(FileSystemEntry? entry, FileSystem expectedFileSystem, string expectedFileName)
    {
        Assert.NotNull(entry);
        Assert.Same(expectedFileSystem, entry!.FileSystem);
        Assert.Equal(expectedFileName, Path.GetFileName(entry.FilePath));
    }

    private static void AssertResolvesFromDisk(FileSystemEntry? entry, string expectedFileName)
    {
        Assert.NotNull(entry);
        Assert.IsType<DiskFileSystem>(entry!.FileSystem);
        Assert.Equal(expectedFileName, Path.GetFileName(entry.FilePath));
    }

    private static CursorManager CreateManager(
        MemoryFileSystem files,
        GraphicsSettings settings,
        Func<string, FileSystem>? packFactory = null,
        FileSystem? enhancedDefault = null)
    {
        return new CursorManager(CreateAssetStore(files), files, null, settings, packFactory, enhancedDefault);
    }

    private static AssetStore CreateAssetStore(MemoryFileSystem files)
    {
        var assetStore = new AssetStore(
            SageGame.CncGenerals,
            files,
            language: null,
            graphicsDevice: null,
            standardGraphicsResources: null,
            shaderResources: null,
            shaderSetStore: null,
            OnDemandAssetLoadStrategy.None);
        assetStore.PushScope();

        var parser = new IniParser(
            files.GetFile(MouseIniPath)!,
            assetStore,
            SageGame.CncGenerals,
            new IniDataContext(),
            Encoding.UTF8);
        parser.ParseFile();

        return assetStore;
    }

    private static string BuildMouseIni()
    {
        var builder = new StringBuilder();
        foreach (var (name, image, directions) in MouseCursorDefinitions)
        {
            builder.Append("MouseCursor ").Append(name).Append('\n');
            builder.Append("  Image = ").Append(image).Append('\n');
            if (directions > 1)
            {
                builder.Append("  Directions = ").Append(directions).Append('\n');
            }

            builder.Append("End\n\n");
        }

        return builder.ToString();
    }

    private static MemoryFileSystem CreateFilesWithCursorArt()
    {
        var files = new MemoryFileSystem();
        files.AddFile(MouseIniPath, BuildMouseIni());
        foreach (var name in CursorArtFileNames)
        {
            files.AddFile(Path.Combine("Data", "Cursors", name), Array.Empty<byte>());
        }

        return files;
    }

    private static string CreateTempPackDirectory(params string[] fileNames)
    {
        var root = Path.Combine(Path.GetTempPath(), "panopticon-x3-cursor-pack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        foreach (var name in fileNames)
        {
            File.WriteAllBytes(Path.Combine(root, name), Array.Empty<byte>());
        }

        return root;
    }

    /// <summary>
    /// Reproduces the pre-X3-3 scaling path: an ImageSharp Bgra32 resize to the exact target size,
    /// copied out as BGRA bytes.
    /// </summary>
    private static byte[] ExpectedPreChangeResize(CursorImage image, int width, int height)
    {
        using var source = Image.LoadPixelData<Bgra32>(image.PixelsBgra, (int)image.Width, (int)image.Height);
        source.Mutate(x => x.Resize(width, height));

        var bytes = new byte[width * height * 4];
        source.CopyPixelDataTo(bytes);
        return bytes;
    }

    private static CursorImage FirstImage(byte[] blob, int targetPixelSize = 32)
    {
        var entry = CreateEntry("single.cur", blob);
        return CursorFile.FromFileSystemEntry(entry, targetPixelSize).Images[0];
    }

    private static byte[] MultiSizeBlob()
    {
        return BuildIconBlob(new[]
        {
            SquareEntry(32, 1, 2),
            SquareEntry(48, 3, 4),
            SquareEntry(64, 5, 6),
        });
    }

    private sealed record IconEntrySpec(byte RawWidth, byte RawHeight, byte[] Data, ushort HotspotX, ushort HotspotY);

    /// <summary>File system that fails the test if any cursor lookup reaches it.</summary>
    private sealed class ThrowingFileSystem : FileSystem
    {
        public override FileSystemEntry? GetFile(string filePath)
        {
            throw new InvalidOperationException($"Unexpected access: {filePath}");
        }

        public override IEnumerable<FileSystemEntry> GetFilesInDirectory(
            string directoryPath,
            string searchPattern = "*",
            SearchOption searchOption = SearchOption.TopDirectoryOnly)
        {
            throw new InvalidOperationException($"Unexpected directory access: {directoryPath}");
        }
    }

    private static IconEntrySpec SquareEntry(int size, ushort hotspotX, ushort hotspotY)
    {
        var raw = (byte)size;
        return new IconEntrySpec(raw, raw, EncodePng(size, size, Solid(size, size, 200, 100, 50, 255)), hotspotX, hotspotY);
    }

    private static FileSystemEntry CreateEntry(string filePath, byte[] bytes)
    {
        return new FileSystemEntry(null!, filePath, (uint)bytes.Length, () => new MemoryStream(bytes, writable: false));
    }

    private static byte[] BuildIconBlob(IReadOnlyList<IconEntrySpec> entries)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write((ushort)0);
            writer.Write((ushort)2);
            writer.Write((ushort)entries.Count);

            var dataOffset = 6 + (16 * entries.Count);
            foreach (var entry in entries)
            {
                writer.Write(entry.RawWidth);
                writer.Write(entry.RawHeight);
                writer.Write((byte)0);
                writer.Write((byte)0);
                writer.Write(entry.HotspotX);
                writer.Write(entry.HotspotY);
                writer.Write((uint)entry.Data.Length);
                writer.Write((uint)dataOffset);
                dataOffset += entry.Data.Length;
            }

            foreach (var entry in entries)
            {
                writer.Write(entry.Data);
            }
        }

        return stream.ToArray();
    }

    private static byte[] BuildAni(IReadOnlyList<byte[]> frameBlobs)
    {
        var parts = new List<byte[]>
        {
            Encoding.ASCII.GetBytes("ACON"),
            Chunk("anih", AnihPayload(frameBlobs.Count)),
            Chunk("LIST", Concat(Encoding.ASCII.GetBytes("fram"), frameBlobs.SelectMany(b => Chunk("icon", b)).ToArray())),
        };

        return Chunk("RIFF", Concat(parts.ToArray()));
    }

    private static byte[] AnihPayload(int numFrames)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(36u);
            writer.Write((uint)numFrames);
            writer.Write((uint)numFrames);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write(0u);
            writer.Write(1u);
            writer.Write(10u);
            writer.Write(1u);
        }

        return stream.ToArray();
    }

    private static byte[] Chunk(string fourCc, byte[] payload)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(Encoding.ASCII.GetBytes(fourCc));
            writer.Write((uint)payload.Length);
            writer.Write(payload);
            if (payload.Length % 2 != 0)
            {
                writer.Write((byte)0);
            }
        }

        return stream.ToArray();
    }

    private static byte[] Concat(params byte[][] parts)
    {
        return parts.SelectMany(p => p).ToArray();
    }

    private static byte[] EncodePng(int width, int height, byte[] rgba)
    {
        using var image = Image.LoadPixelData<Rgba32>(rgba, width, height);
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return stream.ToArray();
    }

    private static byte[] Solid(int width, int height, byte red, byte green, byte blue, byte alpha)
    {
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < rgba.Length; i += 4)
        {
            rgba[i + 0] = red;
            rgba[i + 1] = green;
            rgba[i + 2] = blue;
            rgba[i + 3] = alpha;
        }

        return rgba;
    }
}
