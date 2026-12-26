using Panopticon.Content.Importing.Units.Packages;
using Panopticon.IO;

namespace Panopticon.Mods.BuiltIn;

public static class PanopticonEngineContent
{
    // Empty: the engine host declares no InitFile entries because construction needs no rule files.
    public const string SubsystemLegend = "";

    public static FileSystem CreateFileSystem() => new UnitPackageMemoryFileSystem();
}
