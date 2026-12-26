using System;
using System.Collections.Generic;
using Panopticon.Content;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;
using Panopticon.Gui;
using Panopticon.Gui.CommandListOverlay;
using Panopticon.Gui.ControlBar;

namespace Panopticon.Mods.BuiltIn;

/// <summary>
/// The built-in engine host. It needs no installation: its content is engine-owned and served from
/// memory. Game returns SageGame.CncGenerals as the rules dialect only, which is a deliberate
/// exception to keeping content origin separate from SageGame: the dialect selects the engine's format
/// and timing behavior, and this host reads no Generals files.
/// </summary>
public sealed class PanopticonEngineDefinition : IGameDefinition
{
    public static PanopticonEngineDefinition Instance { get; } = new();

    public SageGame Game => SageGame.CncGenerals;
    public ContentSource UnitSource { get; } = ContentSource.Panopticon;
    public string UserDataLeafName => "Panopticon Data";
    public string DisplayName => "Panopticon engine";
    public IGameDefinition? BaseGame => null;

    public bool LauncherImagePrefixLang => false;
    public string? LauncherImagePath => null;

    public string LauncherExecutable => throw new NotSupportedException($"{nameof(PanopticonEngineDefinition)} has no launcher executable.");

    public IEnumerable<RegistryKeyPath> RegistryKeys => [];
    public IEnumerable<RegistryKeyPath> LanguageRegistryKeys => [];

    public SteamInstallationDefinition? Steam => null;

    public IMainMenuSource MainMenu => NoOpMainMenuSource.Instance;
    public IControlBarSource? ControlBar => null;
    public ICommandListOverlaySource? CommandListOverlay => null;

    public string Identifier => "panopticon";

    public uint ScriptingTicksPerSecond => 30;

    public string GetLocalizedStringsPath(string language) => "Strings/panopticon";

    // Textures only: the engine content ships no W3D models or audio, so those loaders stay absent.
    public OnDemandAssetLoadStrategy CreateAssetLoadStrategy() => OnDemandAssetLoadStrategy.CreateTextureOnly(PathResolvers.StandardTexture);

    public Scene25D CreateScene25D(IScene3D scene3D, AssetStore assetStore) => new Scene25D(scene3D, assetStore);

    public SubsystemLegendSource SubsystemLegend => SubsystemLegendSource.FromBuiltInText(PanopticonEngineContent.SubsystemLegend);

    // Never an installation on disk.
    public bool Probe(string directory) => false;

    public bool RequiresInstallation => false;
}
