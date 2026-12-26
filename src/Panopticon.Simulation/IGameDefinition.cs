#nullable enable

using System.Collections.Generic;
using Panopticon.Content;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;
using Panopticon.Gui;
using Panopticon.Gui.CommandListOverlay;
using Panopticon.Gui.ControlBar;

namespace Panopticon;

public interface IGameDefinition
{
    SageGame Game { get; }
    ContentSource UnitSource { get; }
    /// <summary>Identity of this title as a content provider. A title whose unit definitions share its base game's source still has its own provider identity.</summary>
    ContentSource ProviderSource => UnitSource;
    /// <summary>Name of this host's user-data folder, or null to read it from GameData as the other installed titles do. Generals, Zero Hour and the Panopticon engine name their own.</summary>
    string? UserDataLeafName => null;
    /// <summary>True for a title whose content is an installation; false for a host that owns its content.</summary>
    bool RequiresInstallation => true;
    IBootUnitImport? CreateBootUnitImport() => null;
    string DisplayName { get; }
    IGameDefinition? BaseGame { get; }

    bool LauncherImagePrefixLang { get; }
    string? LauncherImagePath { get; }
    string LauncherExecutable { get; }

    IEnumerable<RegistryKeyPath> RegistryKeys { get; }
    IEnumerable<RegistryKeyPath> LanguageRegistryKeys { get; }

    SteamInstallationDefinition? Steam { get; }

    IMainMenuSource MainMenu { get; }
    IControlBarSource? ControlBar { get; }
    ICommandListOverlaySource? CommandListOverlay { get; }

    string Identifier { get; }

    uint ScriptingTicksPerSecond { get; }

    string GetLocalizedStringsPath(string language);

    OnDemandAssetLoadStrategy CreateAssetLoadStrategy();

    Scene25D CreateScene25D(IScene3D scene3D, AssetStore assetStore);

    /// <summary>
    /// Boot subsystem legend: the LoadSubsystem blocks whose InitFile entries the engine loads at
    /// startup. Titles that ship a legend read it from their installation; a host without one supplies
    /// its own text, so a host declares only the content it ships.
    /// </summary>
    SubsystemLegendSource SubsystemLegend => SubsystemLegendSource.FromInstallFile(@"Data\INI\Default\subsystemlegend.ini");

    // Case-insensitive because installs ship the executable in different casing on case-sensitive file systems.
    bool Probe(string directory) => InstallationFileProbe.GetMissingFiles(directory, [LauncherExecutable]).Count == 0;
}

public class SteamInstallationDefinition(uint steamAppId, string folderName)
{
    public readonly uint AppId = steamAppId;
    public readonly string FolderName = folderName;
}
