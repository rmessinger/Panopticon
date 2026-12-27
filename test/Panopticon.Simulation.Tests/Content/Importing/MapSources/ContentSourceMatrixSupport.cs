using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Panopticon.Content;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Providers;
using Panopticon.Data;
using Panopticon.Data.Ini;
using Panopticon.Data.Map;
using Panopticon.Graphics;
using Panopticon.IO;
using Panopticon.Logic.Map;
using Panopticon.Logic.Object;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tests.Content.Providers;
using Panopticon.Tests.Data.IndependentMaps;
using Xunit;

namespace Panopticon.Tests.Content.Importing.MapSources;

/// <summary>
/// Shared setup for the content source matrix: a portable catalog with no installation, sessions whose host and
/// map file systems record the paths they served, and the placement and capture checks. Reusable by cells that
/// need installed titles.
/// </summary>
internal static class ContentSourceMatrixSupport
{
    internal const string AltSourceId = "a6alt";
    internal const string AltEnvironmentVariable = "PANOPTICON_A6_ALT_MAP_PATH";

    // The map reference shared by both map sources and the host decoy. It addresses the package manifest, so
    // the load reads the directory through the same entry a provider or host lookup returns.
    internal const string SharedMapPath = "maps/shared/Shared/manifest.json";
    internal const string SharedPackageDirectory = "maps/shared/Shared";

    internal const string Ee2UnitName = "HeavyInfantry1UpgradeEpoch1";
    internal const string Ee2ModelRuntimeName = "ee2:lhi1_maceman_we";
    internal const string GltfModelRuntimeName = "gltfproof:animated-skin.glb";
    internal const string GltfClipRuntimeName = "gltfproof:animated-skin.glb#animation=0";

    // Close-up thresholds, fractions of the 1280x800 frame, measured with the colour classes of IndependentMapSession.
    internal const double CloseUpGroundMin = 0.05d;
    internal const double UnitNonTerrainMin = 0.0005d;

    internal static readonly ContentSource AltSource = new(AltSourceId, caseSensitiveNames: false);

    internal static readonly ContentSource GltfSource = new(GltfFixtureUnit.SourceId, caseSensitiveNames: true);

    internal static ContentProviderDescriptor AltMapProvider() =>
        ContentProviderDescriptor.ForPathSource(
            AltSource,
            "A6 alternate map source",
            ContentProviderCapabilities.Maps,
            AltEnvironmentVariable,
            ["Data/INI/Terrain.ini"]);

    /// <summary>The built-in catalog followed by <paramref name="mapProviders"/>, in the given order or reversed.</summary>
    internal static IReadOnlyList<ContentProviderDescriptor> Catalog(bool reversed, params ContentProviderDescriptor[] mapProviders)
    {
        var catalog = ContentProviderCatalog.All.Concat(mapProviders).ToList();
        if (reversed)
        {
            catalog.Reverse();
        }

        return catalog;
    }

    /// <summary>Environment variables as a lookup. Names not listed are unset.</summary>
    internal static IReadOnlyDictionary<string, string> Variables(params (string Name, string Value)[] values) =>
        values.ToDictionary(v => v.Name, v => v.Value, StringComparer.OrdinalIgnoreCase);

    /// <summary>Discovery with no locators and only the given environment variables set.</summary>
    internal static InstallationDiscovery PortableDiscovery(IReadOnlyList<ContentProviderDescriptor> catalog, IReadOnlyDictionary<string, string>? variables = null) =>
        new(catalog, [], name => variables is not null && variables.TryGetValue(name, out var value) ? value : null);

    /// <summary>Asserts that Generals, Zero Hour and EE2 are not configured in the portable discovery.</summary>
    internal static void AssertInstallsUnavailable(IReadOnlyList<ContentProviderDescriptor> catalog)
    {
        var discovery = PortableDiscovery(catalog);
        foreach (var id in new[] { "generals", "generals_zh", "ee2" })
        {
            var provider = catalog.Single(p => string.Equals(p.Source.Id, id, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(ContentProviderAvailability.NotConfigured, discovery.Discover(provider).Availability);
        }
    }

    /// <summary>
    /// Resolves an independent map selection through the real <see cref="ContentSelectionResolver"/>. The resolver
    /// alone chooses the map provider, by <paramref name="mapSource"/> id, from the discovered catalog.
    /// </summary>
    internal static ContentResolution ResolvePortableMap(
        IReadOnlyList<ContentProviderDescriptor> catalog,
        ContentSource mapSource,
        IReadOnlyDictionary<string, string> variables)
    {
        var resolver = new ContentSelectionResolver(PortableDiscovery(catalog, variables), catalog);
        return resolver.Resolve(new ContentSelection(mapProvider: mapSource, rulesHost: ContentSource.Panopticon));
    }

    /// <summary>
    /// A session on the engine host for a resolved selection. The host and the map provider keep the selected
    /// provider and its path; only their file systems are replaced by recording ones. The map provider's
    /// file system serves <see cref="ContentProviderDiscovery.Path"/>. <paramref name="hostOverlayRoot"/>, when set,
    /// shadows the host's own files, so a decoy in it is reachable only through the host.
    /// </summary>
    internal static PortableSession OpenSession(string userRoot, ContentResolution resolved, string? hostOverlayRoot = null)
    {
        var mapProvider = resolved.MapProvider ?? throw new InvalidOperationException("The resolution selects no map provider.");
        var mapRoot = mapProvider.Path ?? throw new InvalidOperationException($"Map provider '{mapProvider.Provider.Source.Id}' has no path.");

        var hostServed = new List<string>();
        var mapServed = new List<string>();

        var hostInstallation = new GameInstallation(
            PanopticonEngineDefinition.Instance,
            () => new ServedFileSystem(HostFileSystem(hostOverlayRoot), hostServed));

        var mapInstallation = new GameInstallation(
            PanopticonEngineDefinition.Instance,
            () => new ServedFileSystem(new DiskFileSystem(mapRoot), mapServed));

        var recorded = new ContentProviderDiscovery(
            mapProvider.Provider,
            ContentProviderAvailability.Available,
            mapInstallation,
            mapRoot,
            origin: mapProvider.Origin);

        var session = new ContentResolution(hostInstallation, resolved.RulesHostProvider!, recorded, resolved.ModelProviders, resolved.Catalog);

        var game = new Game(
            hostInstallation,
            null,
            new Configuration { NoAudio = true, UserDataRootPath = userRoot },
            null);
        game.UseContentResolution(session);

        return new PortableSession(game, hostServed, mapServed, userRoot);
    }

    /// <summary>Publishes the synthetic EE2 unit into the game's ee2 source, with no EE2 installation.</summary>
    internal static IDisposable PublishEe2Unit(Game game)
    {
        var provider = Ee2ModelProvider.Open(game, Ee2ModelProviderTests.Database(), Ee2ModelProviderTests.Graphics(), new MemoryFileSystem());
        var result = provider.Publish(Ee2ModelProviderTests.Request());
        Assert.True(result.Succeeded, string.Join("\n", result.Diagnostics.Select(d => d.ToString())));
        return provider;
    }

    /// <summary>A map object placed at a position in game units, with no properties and no angle.</summary>
    internal static PlacedObject ObjectAt(string stableId, double x, double y, Panopticon.Content.Importing.Maps.AssetReference type) =>
        new(
            stableId,
            new MapQuantity(x, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalXy),
            new MapQuantity(y, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalXy),
            new MapQuantity(0, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalZ),
            0.0,
            type,
            0,
            new Dictionary<string, MapPropertyValue>());

    /// <summary>Writes a map package into <paramref name="directory"/>.</summary>
    internal static void WritePackage(MapInterchange model, string directory) => SyntheticFlatMap.WritePackage(model, directory);

    /// <summary>Copies the fixture source for <paramref name="scratchRoot"/> and returns its source directory.</summary>
    internal static string CopySource(string scratchRoot) => Path.Combine(SyntheticFlatMapFixture.CopyTo(scratchRoot), "Source");

    /// <summary>Recolours every pixel of an uncompressed 32-bit TGA written by the fixture. The result differs from the original.</summary>
    internal static void RecolourTga(string path)
    {
        var bytes = File.ReadAllBytes(path);
        const int headerLength = 18;
        for (var offset = headerLength; offset + 3 < bytes.Length; offset += 4)
        {
            // Stored B, G, R, A.
            bytes[offset] = 40;
            bytes[offset + 1] = 200;
            bytes[offset + 2] = 40;
        }

        File.WriteAllBytes(path, bytes);
    }

    /// <summary>Parses a single object definition named <paramref name="name"/> with the real INI parser.</summary>
    internal static ObjectDefinition ParseObjectDefinition(string name)
    {
        var scratch = new MemoryFileSystem();
        scratch.AddFile("Data/INI/Object.ini", $"Object {name}\n  Side = {SyntheticFlatMap.SideName}\nEnd\n");
        var store = new AssetStore(SageGame.CncGenerals, scratch, null, null, null, null, null, OnDemandAssetLoadStrategy.None);
        store.PushScope();
        new IniParser(scratch.GetFile("Data/INI/Object.ini")!, store, SageGame.CncGenerals, new IniDataContext(), Encoding.ASCII).ParseFile();
        return store.ObjectDefinitions.GetByName(name);
    }

    /// <summary>A Generals-shaped host file system holding <c>HostObject</c>.</summary>
    internal static MemoryFileSystem GeneralsShapedFileSystem()
    {
        var fs = new MemoryFileSystem();
        fs.AddFile("Data/INI/Object.ini", "Object HostObject\n  Side = America\nEnd\n");
        return fs;
    }

    internal static AssetStore GeneralsShapedStore(FileSystem fs)
    {
        var store = new AssetStore(
            SageGame.CncGenerals,
            fs,
            language: null,
            graphicsDevice: null,
            standardGraphicsResources: null,
            shaderResources: null,
            shaderSetStore: null,
            OnDemandAssetLoadStrategy.None);
        store.PushScope();
        new IniParser(fs.GetFile("Data/INI/Object.ini")!, store, SageGame.CncGenerals, new IniDataContext(), Encoding.ASCII).ParseFile();
        return store;
    }

    /// <summary>The placed object of <paramref name="typeName"/> in a package, read as the game reads it.</summary>
    internal static MapObject ExpectedPlacement(string packageDirectory, string typeName)
    {
        var model = new PackageReader(packageDirectory).Read();
        return Assert.Single(RuntimeBridge.MaterializeMapObjects(model), o => o.TypeName == typeName);
    }

    /// <summary>
    /// The translation the scene gives a placed object: the position plus the rotated anchor offset, with the height
    /// of the terrain under it plus the placed Z. Mirrors GameObject.SetMapObjectProperties.
    /// </summary>
    internal static Vector3 ExpectedTranslation(Game game, MapObject placed, ObjectDefinition definition)
    {
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, placed.Angle);
        var anchor = Vector4.Transform(new Vector4(definition.RotationAnchorOffset.X, definition.RotationAnchorOffset.Y, 0f, 1f), rotation);
        var position = placed.Position + new Vector3(anchor.X, anchor.Y, anchor.Z);
        var height = game.Scene3D!.Terrain.HeightMap.GetHeight(position.X, position.Y) + placed.Position.Z;
        return new Vector3(position.X, position.Y, height);
    }

    internal static void AssertTranslation(Vector3 actual, Vector3 expected)
    {
        Assert.True(
            Vector3.Distance(actual, expected) <= 1e-3f,
            $"Translation {Describe(actual)} differs from the placed position {Describe(expected)}.");
    }

    internal static string Describe(Vector3 value) =>
        FormattableString.Invariant($"({value.X:F3}, {value.Y:F3}, {value.Z:F3})");

    /// <summary>Asserts the close-up frame shows terrain and non-terrain pixels, and that its PNG was written.</summary>
    internal static void AssertCloseUpShowsTerrainAndUnit(CapturedFrame frame, string fileName)
    {
        var colours = IndependentMapSession.ColourClasses.Compute(frame.PixelData);
        Assert.True(colours.Ground >= CloseUpGroundMin, $"Ground fraction {colours.Ground:P2} of the close-up is below {CloseUpGroundMin:P2}.");

        var share = IndependentMapSession.NonTerrainShare(frame);
        Assert.True(share >= UnitNonTerrainMin, $"Non-terrain share {share:P4} of the close-up is below {UnitNonTerrainMin:P2}.");

        var png = Path.Combine(IndependentMapSession.ProofDirectory(), fileName);
        Assert.True(File.Exists(png), "The capture PNG was not written.");
        Assert.True(new FileInfo(png).Length > 1000, $"The capture PNG {png} is too small.");
    }

    /// <summary>Runtime name of the model a unit's W3D draw module uses, as GltfFixtureUnitProofTests reads it.</summary>
    internal static string ModelStateModelName(W3dModelDrawModuleData draw)
    {
        return draw.ConditionStates
            .Where(state => !string.IsNullOrEmpty(state.Model?.Name))
            .Select(state => state.Model!.Name)
            .First();
    }

    /// <summary>Runtime name of the idle clip a unit's W3D draw module uses, as GltfFixtureUnitProofTests reads it.</summary>
    internal static string ModelIdleClipName(W3dModelDrawModuleData draw)
    {
        var idle = draw.AnimationStates.First(state =>
            state.IsIdleAnimation
            || string.Equals(state.StateName, "IDLE", StringComparison.OrdinalIgnoreCase));
        return idle.Animations
            .Select(animation => animation.Animation)
            .First(reference => !string.IsNullOrEmpty(reference?.Name))
            .Name;
    }

    private static FileSystem HostFileSystem(string? overlayRoot)
    {
        return overlayRoot is null
            ? PanopticonEngineContent.CreateFileSystem()
            : new CompositeFileSystem(new DiskFileSystem(overlayRoot), PanopticonEngineContent.CreateFileSystem());
    }

    /// <summary>A session: the game, its resolution, and the served-path logs of the host and the map provider.</summary>
    internal sealed class PortableSession : IDisposable
    {
        private readonly string _userRoot;

        internal PortableSession(Game game, List<string> hostServed, List<string> mapServed, string userRoot)
        {
            Game = game;
            HostServed = hostServed;
            MapServed = mapServed;
            _userRoot = userRoot;
        }

        internal Game Game { get; }

        /// <summary>Paths the engine host served, one entry per hit (not per request).</summary>
        internal IReadOnlyList<string> HostServed { get; }

        /// <summary>Paths the map provider served, one entry per hit (not per request).</summary>
        internal IReadOnlyList<string> MapServed { get; }

        public void Dispose()
        {
            Game.Dispose();
            if (Directory.Exists(_userRoot))
            {
                Directory.Delete(_userRoot, recursive: true);
            }
        }
    }

    /// <summary>Passes through to <paramref name="inner"/> and records each entry it returns: a hit, not a request.</summary>
    internal sealed class ServedFileSystem : FileSystem
    {
        private readonly FileSystem _inner;
        private readonly List<string> _served;

        public ServedFileSystem(FileSystem inner, List<string> served)
        {
            _inner = inner;
            _served = served;
            AddDisposable(inner);
        }

        public override FileSystemEntry? GetFile(string filePath)
        {
            var entry = _inner.GetFile(filePath);
            if (entry is not null)
            {
                _served.Add(NormalizeFilePath(entry.FilePath));
            }

            return entry;
        }

        public override IEnumerable<FileSystemEntry> GetFilesInDirectory(
            string directoryPath,
            string searchPattern = "*",
            SearchOption searchOption = SearchOption.TopDirectoryOnly)
        {
            var entries = _inner.GetFilesInDirectory(directoryPath, searchPattern, searchOption).ToList();
            foreach (var entry in entries)
            {
                _served.Add(NormalizeFilePath(entry.FilePath));
            }

            return entries;
        }
    }
}
