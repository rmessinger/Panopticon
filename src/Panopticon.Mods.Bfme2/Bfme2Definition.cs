using System.Collections.Generic;
using System.IO;
using Panopticon.Content;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;
using Panopticon.Gui;
using Panopticon.Gui.Apt;
using Panopticon.Gui.CommandListOverlay;
using Panopticon.Gui.ControlBar;
using Panopticon.Mods.Bfme;
using Panopticon.Mods.Bfme.Gui;

namespace Panopticon.Mods.Bfme2;

public class Bfme2Definition : IGameDefinition
{
    public SageGame Game => SageGame.Bfme2;
    public ContentSource UnitSource { get; } = new("bfme2", caseSensitiveNames: false);
    public string DisplayName => "The Lord of the Rings (tm): The Battle for Middle-earth (tm) II";
    public IGameDefinition? BaseGame => null;

    public bool LauncherImagePrefixLang => true;
    public string LauncherImagePath => "Splash.jpg";

    public IEnumerable<RegistryKeyPath> RegistryKeys { get; } = new[]
    {
        new RegistryKeyPath(@"SOFTWARE\Electronic Arts\Electronic Arts\The Battle for Middle-earth II", "InstallPath")
    };

    public IEnumerable<RegistryKeyPath> LanguageRegistryKeys { get; } = new[]
    {
        new RegistryKeyPath(@"SOFTWARE\Electronic Arts\Electronic Arts\The Battle for Middle-earth II", "Language")
    };

    public SteamInstallationDefinition? Steam { get; } = null;

    public string Identifier { get; } = "bfme2";

    public IMainMenuSource MainMenu { get; } = new AptMainMenuSource("MainMenu.apt");
    public IControlBarSource ControlBar { get; } = new AptControlBarSource();
    public ICommandListOverlaySource CommandListOverlay { get; } = new RadialUnitOverlaySource();

    public uint ScriptingTicksPerSecond => 5;

    public string GetLocalizedStringsPath(string language) => language == "German"
        ? "lotr"
        : Path.Combine("data", "lotr");

    public OnDemandAssetLoadStrategy CreateAssetLoadStrategy()
    {
        return OnDemandAssetLoadStrategy.CreateW3d(PathResolvers.Bfme2W3d, PathResolvers.Bfme2Texture);
    }

    public Scene25D CreateScene25D(IScene3D scene3D, AssetStore assetStore) => new(scene3D, assetStore);

    public static Bfme2Definition Instance { get; } = new Bfme2Definition();

    public string LauncherExecutable => "lotrbfme2.exe";
}
