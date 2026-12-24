using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Data;
using Panopticon.Gui;
using Panopticon.Gui.CommandListOverlay;
using Panopticon.Gui.ControlBar;

namespace Panopticon.Content.Importing.RiseOfLegends;

internal sealed class RiseOfLegendsDefinition : IGameDefinition
{
    public const string BigsDirectoryName = "BIGS";
    public static RiseOfLegendsDefinition Instance { get; } = new();
    public SageGame Game => SageGame.RiseOfLegends;
    public string DisplayName => "Rise of Legends";
    public IGameDefinition? BaseGame => null;
    public string Identifier => "rise_of_legends";
    public IEnumerable<RegistryKeyPath> RegistryKeys => [];
    public IEnumerable<RegistryKeyPath> LanguageRegistryKeys => [];
    public SteamInstallationDefinition? Steam => null;
    public IMainMenuSource MainMenu => throw NotSupported(nameof(MainMenu));
    public IControlBarSource? ControlBar => null;
    public ICommandListOverlaySource? CommandListOverlay => null;
    public bool LauncherImagePrefixLang => throw NotSupported(nameof(LauncherImagePrefixLang));
    public string LauncherImagePath => throw NotSupported(nameof(LauncherImagePath));
    public string LauncherExecutable => throw NotSupported(nameof(LauncherExecutable));
    public uint ScriptingTicksPerSecond => throw NotSupported(nameof(ScriptingTicksPerSecond));
    public string GetLocalizedStringsPath(string language) => throw NotSupported(nameof(GetLocalizedStringsPath));
    public OnDemandAssetLoadStrategy CreateAssetLoadStrategy() => throw NotSupported(nameof(CreateAssetLoadStrategy));
    public Scene25D CreateScene25D(IScene3D scene3D, AssetStore assetStore) => throw NotSupported(nameof(CreateScene25D));

    public bool Probe(string directory) => Probe(directory, null);
    public bool Probe(string directory, ExternalImportDiagnostics? diagnostics)
    {
        if (!Directory.Exists(directory)) return Missing(BigsDirectoryName, diagnostics);
        var bigs = Directory.EnumerateDirectories(directory, "*", SearchOption.TopDirectoryOnly)
            .Where(p => Path.GetFileName(p).Equals(BigsDirectoryName, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (bigs.Length == 0) return Missing(BigsDirectoryName + " (installed game tree required)", diagnostics);
        if (bigs.Length > 1)
        {
            diagnostics?.Add(ExternalImportStatus.Failed, "case_collision", BigsDirectoryName);
            return false;
        }

        if (!Directory.EnumerateFiles(bigs[0], "*", SearchOption.AllDirectories)
                .Any(p => Path.GetExtension(p).Equals(".big", StringComparison.OrdinalIgnoreCase)))
            return Missing(BigsDirectoryName + "/*.big (installed game tree required, installer-only roots are unsupported)", diagnostics);
        return true;
    }

    private static bool Missing(string path, ExternalImportDiagnostics? diagnostics)
    {
        diagnostics?.Add(ExternalImportStatus.Failed, "asset_missing", path);
        return false;
    }

    private NotSupportedException NotSupported(string member) =>
        new($"Rise of Legends '{Identifier}' is locator-only and does not support '{member}'.");
}
