#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;
using Panopticon.Gui;
using Panopticon.Gui.CommandListOverlay;
using Panopticon.Gui.ControlBar;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Ron;

/// <summary>
/// Locator-only Rise of Nations game definition. It resolves an operator-supplied install root
/// through <c>RON_PATH</c> by probing <see cref="VersionMarkerPath"/> and one
/// <see cref="ArtDirectoryPath"/> directory, both case-insensitively and without requiring the
/// launcher executable or any payload decoding. Missing markers are reported as classified
/// <c>asset_missing</c> diagnostics and case-fold duplicates as <c>case_collision</c> entries
/// naming every colliding path instead of being resolved arbitrarily. Nothing beyond the
/// locator is implemented: the definition is not runnable, declares no runtime, UI,
/// asset-strategy, Steam, registry, or base-game support, and is deliberately absent from
/// <c>Panopticon.Mods.BuiltIn</c>.
/// </summary>
internal sealed class RonDefinition : IGameDefinition
{
    public const string VersionMarkerPath = "Data/current_version.xml";
    public const string ArtDirectoryPath = "art";

    public static RonDefinition Instance { get; } = new RonDefinition();

    public SageGame Game => SageGame.RiseOfNations;
    public ContentSource UnitSource { get; } = new("ron", caseSensitiveNames: false);
    public string DisplayName => "Rise of Nations";
    public IGameDefinition? BaseGame => null;

    public bool LauncherImagePrefixLang => throw NotSupported(nameof(LauncherImagePrefixLang));
    public string LauncherImagePath => throw NotSupported(nameof(LauncherImagePath));
    public string LauncherExecutable => "riseofnations.exe";

    public IEnumerable<RegistryKeyPath> RegistryKeys { get; } = [];
    public IEnumerable<RegistryKeyPath> LanguageRegistryKeys { get; } = [];

    public SteamInstallationDefinition? Steam => null;

    public IMainMenuSource MainMenu => throw NotSupported(nameof(MainMenu));
    public IControlBarSource? ControlBar => null;
    public ICommandListOverlaySource? CommandListOverlay => null;

    public string Identifier => "ron";

    public uint ScriptingTicksPerSecond => throw NotSupported(nameof(ScriptingTicksPerSecond));

    public string GetLocalizedStringsPath(string language) => throw NotSupported(nameof(GetLocalizedStringsPath));

    public OnDemandAssetLoadStrategy CreateAssetLoadStrategy() => throw NotSupported(nameof(CreateAssetLoadStrategy));

    public Scene25D CreateScene25D(IScene3D scene3D, AssetStore assetStore) => throw NotSupported(nameof(CreateScene25D));

    public bool Probe(string directory) => Probe(directory, diagnostics: null);

    /// <summary>
    /// Probes one candidate install root: <see cref="VersionMarkerPath"/> must resolve through
    /// the case-insensitive <see cref="RonAssetIndex"/> to exactly one file, and one
    /// case-insensitively named top-level <see cref="ArtDirectoryPath"/> directory must exist.
    /// When <paramref name="diagnostics"/> is given, every missing marker is reported as a
    /// failed <see cref="RonUnitCatalog.AssetMissingReason"/> entry naming the normalized marker
    /// path, and every case-fold duplicate as one failed
    /// <see cref="RonUnitCatalog.CaseCollisionReason"/> entry per colliding path.
    /// </summary>
    public bool Probe(string directory, ExternalImportDiagnostics? diagnostics)
    {
        if (!Directory.Exists(directory))
        {
            return false;
        }

        var markerFound = ProbeVersionMarker(directory, diagnostics);
        var artFound = ProbeArtDirectory(directory, diagnostics);

        return markerFound && artFound;
    }

    private static bool ProbeVersionMarker(string directory, ExternalImportDiagnostics? diagnostics)
    {
        var entries = new RonAssetIndex(new DiskFileSystem(directory)).Resolve(VersionMarkerPath);

        if (entries.Count == 0)
        {
            diagnostics?.Add(ExternalImportStatus.Failed, RonUnitCatalog.AssetMissingReason, VersionMarkerPath);
            return false;
        }

        if (entries.Count > 1)
        {
            ReportCaseCollisions(entries.Select(entry => entry.FilePath), diagnostics);
            return false;
        }

        return true;
    }

    private static bool ProbeArtDirectory(string directory, ExternalImportDiagnostics? diagnostics)
    {
        var matches = Directory.EnumerateDirectories(directory, "*", SearchOption.TopDirectoryOnly)
            .Where(path => string.Equals(Path.GetFileName(path), ArtDirectoryPath, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matches.Count == 0)
        {
            diagnostics?.Add(ExternalImportStatus.Failed, RonUnitCatalog.AssetMissingReason, ArtDirectoryPath);
            return false;
        }

        if (matches.Count > 1)
        {
            ReportCaseCollisions(matches.Select(path => Path.GetFileName(path)!), diagnostics);
            return false;
        }

        return true;
    }

    private static void ReportCaseCollisions(IEnumerable<string> paths, ExternalImportDiagnostics? diagnostics)
    {
        if (diagnostics == null)
        {
            return;
        }

        foreach (var path in paths)
        {
            diagnostics.Add(ExternalImportStatus.Failed, RonUnitCatalog.CaseCollisionReason, RonPathNormalizer.Normalize(path));
        }
    }

    private NotSupportedException NotSupported(string member)
    {
        return new NotSupportedException($"Rise of Nations '{Identifier}' does not support '{member}': the C14a definition is locator-only.");
    }
}
