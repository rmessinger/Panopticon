using System;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.Content;
using Panopticon.Data.Ani;
using Panopticon.Data.Ini;
using Panopticon.Graphics;
using Panopticon.Input.Cursors;
using Panopticon.IO;
using Panopticon.Tests.Content;
using Xunit;

namespace Panopticon.Tests.CursorSeam;

/// <summary>
/// X3-4 built-in <c>Enhanced</c> cursor art: the 28 embedded <c>.ani</c> files, their resolution
/// through <see cref="CursorManager"/> under <see cref="GraphicsSettings.Enhanced"/>, and a source
/// guard over the in-repo SVG set. Legacy resolution is checked against the same 37 Generals
/// definitions used by <c>CursorSeamTests</c>.
/// </summary>
public class EnhancedCursorArtTests
{
    private const string MouseIniPath = @"Data\INI\Mouse.ini";

    private static readonly int[] NativeSizes = { 32, 48, 64 };

    // Name, Image stem, and Directions for the 37 Generals MouseCursor definitions.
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

    // File stem, unique frame count, sequence length, per-step rate in jiffies, and the 64 px
    // hotspot. Smaller sizes use floor(hotspot * size / 64), as documented in the Enhanced README.
    private static readonly (string Name, int Unique, int Sequence, uint[] Rates, uint HotX64, uint HotY64)[] EnhancedCursorSpecs =
    {
        ("pointer", 1, 0, Static(), 8, 6),
        ("scroll0", 1, 0, Static(), 32, 32),
        ("scroll1", 1, 0, Static(), 32, 32),
        ("scroll2", 1, 0, Static(), 32, 32),
        ("scroll3", 1, 0, Static(), 32, 32),
        ("scroll4", 1, 0, Static(), 32, 32),
        ("scroll5", 1, 0, Static(), 32, 32),
        ("scroll6", 1, 0, Static(), 32, 32),
        ("scroll7", 1, 0, Static(), 32, 32),
        ("select", 5, 8, new uint[] { 14, 4, 4, 4, 4, 4, 4, 4 }, 32, 32),
        ("move", 5, 8, Repeat(8, 4), 32, 32),
        ("no-action", 1, 0, Static(), 32, 32),
        ("attack", 5, 8, Repeat(8, 4), 32, 32),
        ("attack-move", 5, 8, Repeat(8, 4), 32, 32),
        ("force-attack", 5, 8, Repeat(8, 4), 32, 32),
        ("guard", 4, 6, Repeat(6, 6), 32, 32),
        ("enter", 4, 6, Repeat(6, 5), 32, 32),
        ("repair", 5, 8, Repeat(8, 4), 12, 12),
        ("capture", 4, 6, Repeat(6, 6), 32, 32),
        ("gather", 4, 6, Repeat(6, 6), 32, 32),
        ("sell", 1, 0, Static(), 32, 32),
        ("rally", 5, 8, Repeat(8, 5), 32, 48),
        ("waypoint", 4, 6, Repeat(6, 6), 32, 32),
        ("place-valid", 1, 0, Static(), 32, 32),
        ("place-invalid", 1, 0, Static(), 32, 32),
        ("ability-valid", 5, 8, Repeat(8, 4), 32, 32),
        ("ability-invalid", 1, 0, Static(), 32, 32),
        ("minimap", 1, 0, Static(), 32, 32),
    };

    // Canonical Enhanced names resolve directly to their embedded .ani file. Generals image stems do not alias.
    public static TheoryData<string, string> EnhancedReachableCursors => new()
    {
        { "pointer", "pointer.ani" },
        { "select", "select.ani" },
        { "move", "move.ani" },
        { "attack", "attack.ani" },
        { "attack-move", "attack-move.ani" },
        { "no-action", "no-action.ani" },
        { "enter", "enter.ani" },
        { "repair", "repair.ani" },
        { "capture", "capture.ani" },
        { "rally", "rally.ani" },
        { "waypoint", "waypoint.ani" },
        { "ability-valid", "ability-valid.ani" },
    };

    public static TheoryData<string, int> EnhancedCursorSizes()
    {
        var data = new TheoryData<string, int>();
        foreach (var spec in EnhancedCursorSpecs)
        {
            foreach (var size in NativeSizes)
            {
                data.Add(spec.Name, size);
            }
        }

        return data;
    }

    public static TheoryData<string> EnhancedCursorNames() => new(EnhancedCursorSpecs.Select(spec => spec.Name));

    public static TheoryData<string> MouseCursorNames() => new(MouseCursorDefinitions.Select(definition => definition.Name));

    public static TheoryData<int> ScrollDirections() => new(Enumerable.Range(0, 8));

    [Fact]
    public void EnhancedFileSystemExposesExactly28CursorFiles()
    {
        var entries = EnhancedCursorFileSystem.Instance.GetFilesInDirectory(string.Empty, "*.ani").ToList();

        Assert.Equal(28, entries.Count);
        Assert.Equal(
            EnhancedCursorSpecs.Select(spec => spec.Name + ".ani").OrderBy(name => name, StringComparer.Ordinal),
            entries.Select(entry => entry.FilePath).OrderBy(name => name, StringComparer.Ordinal));
    }

    [Theory]
    [MemberData(nameof(EnhancedCursorSizes))]
    public void EnhancedCursorLoadsAtNativeSizeWithoutResampling(string name, int size)
    {
        var spec = EnhancedCursorSpecs.Single(candidate => candidate.Name == name);
        var file = CursorFile.FromFileSystemEntry(GetEnhancedEntry(name), size);

        Assert.NotEmpty(file.Images);
        foreach (var image in file.Images)
        {
            Assert.Equal((uint)size, image.Width);
            Assert.Equal((uint)size, image.Height);
            Assert.True(image.HotspotX < (uint)size, $"{name}@{size} hotspot X {image.HotspotX}");
            Assert.True(image.HotspotY < (uint)size, $"{name}@{size} hotspot Y {image.HotspotY}");
            Assert.Equal(spec.HotX64 * (uint)size / 64u, image.HotspotX);
            Assert.Equal(spec.HotY64 * (uint)size / 64u, image.HotspotY);
            Assert.True(HasVisiblePixels(image), $"{name}@{size} has no visible pixels");

            var prepared = Cursor.PrepareFrame(image, size);
            Assert.False(prepared.WasResized, $"{name}@{size} was resized");
            Assert.Equal(size, prepared.Width);
            Assert.Equal(size, prepared.Height);
        }
    }

    [Theory]
    [MemberData(nameof(EnhancedCursorNames))]
    public void EnhancedCursorAnimationMatchesSpec(string name)
    {
        var spec = EnhancedCursorSpecs.Single(candidate => candidate.Name == name);
        var file = CursorFile.FromFileSystemEntry(GetEnhancedEntry(name), 32);

        Assert.Equal(spec.Unique, file.Images.Length);
        Assert.Equal(spec.Sequence, file.AnimationFrames.Length);

        for (var i = 0; i < spec.Sequence; i++)
        {
            var expected = TimeSpan.FromSeconds(spec.Rates[i] / 60.0);
            var actual = file.AnimationFrames[i].Duration;
            Assert.True(
                Math.Abs((actual - expected).TotalMilliseconds) < 0.5,
                $"{name} step {i}: expected {expected}, actual {actual}");
        }

        if (spec.Sequence == 0)
        {
            return;
        }

        // Palindromic sequence: 0 .. N-1 .. 1 for N unique frames.
        var cycle = 2 * (spec.Unique - 1);
        for (var i = 0; i < spec.Sequence; i++)
        {
            var phase = i % cycle;
            var expectedIndex = phase < spec.Unique ? phase : cycle - phase;
            Assert.Equal((uint)expectedIndex, file.AnimationFrames[i].FrameIndex);
        }
    }

    [Theory]
    [MemberData(nameof(EnhancedReachableCursors))]
    public void EnhancedPolicyResolvesCanonicalNamesToBuiltInArt(string cursorName, string expectedFileName)
    {
        var files = CreateFilesWithMouseArt();
        using var manager = CreateManager(files, GraphicsSettings.Enhanced());

        AssertResolvesFromEnhanced(manager.ResolveCursorEntry(cursorName), expectedFileName);
    }

    [Fact]
    public void EnhancedFileSystemResolvesOnlyCanonicalFileNames()
    {
        Assert.NotNull(EnhancedCursorFileSystem.Instance.GetFile("pointer.ani"));
        Assert.Null(EnhancedCursorFileSystem.Instance.GetFile("sccpointer.ani"));
        Assert.Null(EnhancedCursorFileSystem.Instance.GetFile("SCCPointer.ani"));
        Assert.Null(EnhancedCursorFileSystem.Instance.GetFile("sccfriendly.ani"));
        Assert.Null(EnhancedCursorFileSystem.Instance.GetFile("scchostile.ani"));
    }

    [Theory]
    [MemberData(nameof(ScrollDirections))]
    public void EnhancedPolicyResolvesScrollDirectionsToBuiltInArt(int direction)
    {
        var files = CreateFilesWithMouseArt();
        using var manager = CreateManager(files, GraphicsSettings.Enhanced());

        AssertResolvesFromEnhanced(manager.ResolveCursorEntry("Scroll", direction), $"scroll{direction}.ani");
    }

    [Theory]
    [MemberData(nameof(MouseCursorNames))]
    public void LegacyPolicyResolvesEveryMouseCursorToOriginalArtOnly(string cursorName)
    {
        Assert.Equal(37, MouseCursorDefinitions.Length);

        var files = CreateFilesWithMouseArt();
        using var manager = CreateManager(files, GraphicsSettings.Legacy());

        AssertResolvesFromOriginal(manager.ResolveCursorEntry(cursorName), files);
    }

    [Fact]
    public void LegacyPolicyResolvesAllScrollDirectionsToOriginalArtOnly()
    {
        var files = CreateFilesWithMouseArt();
        using var manager = CreateManager(files, GraphicsSettings.Legacy());

        for (var direction = 0; direction < 8; direction++)
        {
            AssertResolvesFromOriginal(manager.ResolveCursorEntry("Scroll", direction), files);
        }
    }

    [Fact]
    public void EnhancedPackOverridesOnlyCursorsItContainsAndLegacyIgnoresIt()
    {
        var packRoot = CreateTempPackDirectory("SCCPointer.cur");
        try
        {
            var files = CreateFilesWithMouseArt();
            using var manager = CreateManager(
                files,
                GraphicsSettings.Enhanced().WithCursorPackPath(packRoot));

            var arrow = manager.ResolveCursorEntry("Arrow");
            Assert.NotNull(arrow);
            Assert.IsType<DiskFileSystem>(arrow!.FileSystem);
            Assert.Equal("SCCPointer.cur", Path.GetFileName(arrow.FilePath));

            AssertResolvesFromEnhanced(manager.ResolveCursorEntry("Move"), "move.ani");

            manager.ApplyGraphicsSettings(GraphicsSettings.Legacy().WithCursorPackPath(packRoot));

            AssertResolvesFromOriginal(manager.ResolveCursorEntry("Arrow"), files, "SCCPointer.ani");
            AssertResolvesFromOriginal(manager.ResolveCursorEntry("Move"), files, "SCCMove.ani");
        }
        finally
        {
            Directory.Delete(packRoot, recursive: true);
        }
    }

    [Fact]
    public void EnhancedArtSourcesAreLicensedAndSelfContained()
    {
        var root = FindRepositoryRoot();
        var enhancedDirectory = Path.Combine(root, "src", "Panopticon.Simulation", "Content", "Cursors", "Enhanced");
        var svgDirectory = Path.Combine(enhancedDirectory, "svg");
        var script = Path.Combine(root, "scripts", "build-enhanced-cursors.py");

        Assert.True(File.Exists(Path.Combine(enhancedDirectory, "README.md")), "Enhanced README.md is missing");
        Assert.True(File.Exists(script), "scripts/build-enhanced-cursors.py is missing");

        var svgFiles = Directory.GetFiles(svgDirectory, "*.svg");
        Assert.Equal(21, svgFiles.Length);

        var totalBytes = svgFiles.Sum(path => new FileInfo(path).Length);
        Assert.True(totalBytes < 50_000, $"SVG source total is {totalBytes} bytes");

        foreach (var path in svgFiles)
        {
            var text = File.ReadAllText(path);
            Assert.Contains("Panopticon", text);
            Assert.Contains("GPL-3.0", text);
        }

        var forbiddenTerms = new[] { "game-icons", "bibata", "kenney" };
        foreach (var path in svgFiles.Append(script))
        {
            var text = File.ReadAllText(path);
            foreach (var term in forbiddenTerms)
            {
                Assert.False(text.Contains(term, StringComparison.OrdinalIgnoreCase), $"{path} contains '{term}'");
            }
        }
    }

    private static uint[] Static() => Array.Empty<uint>();

    private static uint[] Repeat(int count, uint rate) => Enumerable.Repeat(rate, count).ToArray();

    private static FileSystemEntry GetEnhancedEntry(string name)
    {
        var entry = EnhancedCursorFileSystem.Instance.GetFile(name + ".ani");
        Assert.NotNull(entry);
        return entry!;
    }

    private static bool HasVisiblePixels(CursorImage image)
    {
        // BGRA: the alpha byte is every fourth byte starting at index 3.
        for (var i = 3; i < image.PixelsBgra.Length; i += 4)
        {
            if (image.PixelsBgra[i] != 0)
            {
                return true;
            }
        }

        return false;
    }

    private static void AssertResolvesFromEnhanced(FileSystemEntry? entry, string expectedFileName)
    {
        Assert.NotNull(entry);
        Assert.Same(EnhancedCursorFileSystem.Instance, entry!.FileSystem);
        Assert.Equal(expectedFileName, Path.GetFileName(entry.FilePath));
    }

    private static void AssertResolvesFromOriginal(FileSystemEntry? entry, FileSystem files)
    {
        Assert.NotNull(entry);
        Assert.Same(files, entry!.FileSystem);
        Assert.NotSame(EnhancedCursorFileSystem.Instance, entry.FileSystem);
        Assert.Equal(Path.Combine("Data", "Cursors"), Path.GetDirectoryName(entry.FilePath));
    }

    private static void AssertResolvesFromOriginal(FileSystemEntry? entry, FileSystem files, string expectedFileName)
    {
        AssertResolvesFromOriginal(entry, files);
        Assert.Equal(expectedFileName, Path.GetFileName(entry!.FilePath));
    }

    private static CursorManager CreateManager(MemoryFileSystem files, GraphicsSettings settings)
    {
        return new CursorManager(
            CreateAssetStore(files),
            files,
            null,
            settings,
            packFileSystemFactory: null,
            enhancedDefaultFileSystem: EnhancedCursorFileSystem.Instance);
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

    private static MemoryFileSystem CreateFilesWithMouseArt()
    {
        var files = new MemoryFileSystem();
        files.AddFile(MouseIniPath, BuildMouseIni());

        foreach (var (_, image, directions) in MouseCursorDefinitions)
        {
            if (directions > 1)
            {
                for (var direction = 0; direction < directions; direction++)
                {
                    files.AddFile(Path.Combine("Data", "Cursors", image + direction + ".ani"), Array.Empty<byte>());
                }
            }
            else
            {
                files.AddFile(Path.Combine("Data", "Cursors", image + ".ani"), Array.Empty<byte>());
            }
        }

        return files;
    }

    private static string CreateTempPackDirectory(params string[] fileNames)
    {
        var root = Path.Combine(Path.GetTempPath(), "panopticon-x3-enhanced-pack-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        foreach (var name in fileNames)
        {
            File.WriteAllBytes(Path.Combine(root, name), Array.Empty<byte>());
        }

        return root;
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "LICENSE.md")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException($"No LICENSE.md found above {AppContext.BaseDirectory}");
    }
}
