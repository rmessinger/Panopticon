using System.Collections.Generic;
using System.IO;
using Panopticon.Content;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Importing.Units.Generals;
using Panopticon.Data;
using Panopticon.Gui;
using Panopticon.Gui.CommandListOverlay;
using Panopticon.Gui.ControlBar;
using Panopticon.Gui.Wnd;
using Panopticon.Mods.Generals.Gui;

namespace Panopticon.Mods.Generals;

public class GeneralsDefinition : IGameDefinition
{
    public static readonly string[] RequiredInstallFiles = ["generals.exe", "INI.big"];

    public SageGame Game => SageGame.CncGenerals;
    public ContentSource UnitSource { get; } = ContentSource.Generals;
    public string UserDataLeafName => "Command and Conquer Generals Data";
    public IBootUnitImport CreateBootUnitImport() => new GeneralsBootUnitImport(Game, new UnitContentStaging());
    public string DisplayName => "Command & Conquer (tm): Generals";
    public IGameDefinition BaseGame => null;

    public bool LauncherImagePrefixLang => false;
    public string LauncherImagePath => "Install_Final.bmp";

    public IEnumerable<RegistryKeyPath> RegistryKeys { get; } = new[]
    {
        new RegistryKeyPath(@"SOFTWARE\Electronic Arts\EA Games\Generals", "InstallPath")
    };

    public IEnumerable<RegistryKeyPath> LanguageRegistryKeys { get; } = new[]
    {
        new RegistryKeyPath(@"SOFTWARE\Electronic Arts\EA Games\Generals", "Language")
    };

    public SteamInstallationDefinition Steam { get; } = new(2229870, "Command and Conquer Generals");

    public string Identifier { get; } = "cnc_generals";

    public IMainMenuSource MainMenu { get; } = new WndMainMenuSource(@"Menus\MainMenu.wnd");
    public IControlBarSource ControlBar { get; } = new GeneralsControlBarSource();
    public ICommandListOverlaySource CommandListOverlay => null;

    public uint ScriptingTicksPerSecond => 30;

    public string GetLocalizedStringsPath(string language) => Path.Combine("Data", language, "generals");

    public OnDemandAssetLoadStrategy CreateAssetLoadStrategy()
    {
        return OnDemandAssetLoadStrategy.CreateW3d(PathResolvers.W3d, PathResolvers.GeneralsTexture);
    }

    public Scene25D CreateScene25D(IScene3D scene3D, AssetStore assetStore) => new GeneralsScene25D(scene3D, assetStore);

    public SubsystemLegendSource SubsystemLegend => SubsystemLegendSource.FromBuiltInText(Panopticon.Content.SubsystemLoader.GeneralsSubsystemLegendIni);

    public bool Probe(string directory)
    {
        return InstallationFileProbe.GetMissingFiles(directory, RequiredInstallFiles).Count == 0;
    }

    public static GeneralsDefinition Instance { get; } = new GeneralsDefinition();

    public string LauncherExecutable => "generals.exe";
}
