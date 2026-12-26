using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;
using Panopticon.Mods.Bfme;
using Panopticon.Mods.Bfme2;
using Panopticon.Mods.Generals;

namespace Panopticon.Mods.BuiltIn;

public static class ContentProviderCatalog
{
    public static readonly ContentSource GeneralsZeroHour = new("generals_zh", caseSensitiveNames: false);
    public static readonly ContentSource Bfme = new("bfme", caseSensitiveNames: false);
    public static readonly ContentSource Bfme2 = new("bfme2", caseSensitiveNames: false);
    public static readonly ContentSource Bfme2Rotwk = new("bfme2_rotwk", caseSensitiveNames: false);

    private const ContentProviderCapabilities TitleCapabilities = ContentProviderCapabilities.Models | ContentProviderCapabilities.Maps | ContentProviderCapabilities.Rules;

    public static ContentProviderDescriptor PanopticonEngine { get; } = ContentProviderDescriptor.ForEngineHost(
        ContentSource.Panopticon,
        "Panopticon engine",
        PanopticonEngineDefinition.Instance,
        PanopticonEngineContent.CreateFileSystem);

    public static IReadOnlyList<ContentProviderDescriptor> All { get; } =
    [
        PanopticonEngine,
        ContentProviderDescriptor.ForDefinition(
            ContentSource.Generals,
            GeneralsDefinition.Instance,
            TitleCapabilities,
            GeneralsDefinition.RequiredInstallFiles),
        ContentProviderDescriptor.ForDefinition(
            GeneralsZeroHour,
            GeneralsZeroHourDefinition.Instance,
            TitleCapabilities,
            GeneralsZeroHourDefinition.RequiredInstallFiles,
            requiredBaseSourceId: ContentSource.Generals.Id),
        ContentProviderDescriptor.ForDefinition(
            Bfme,
            BfmeDefinition.Instance,
            TitleCapabilities,
            [BfmeDefinition.Instance.LauncherExecutable]),
        ContentProviderDescriptor.ForDefinition(
            Bfme2,
            Bfme2Definition.Instance,
            TitleCapabilities,
            [Bfme2Definition.Instance.LauncherExecutable]),
        ContentProviderDescriptor.ForDefinition(
            Bfme2Rotwk,
            Bfme2RotwkDefinition.Instance,
            TitleCapabilities,
            [Bfme2RotwkDefinition.Instance.LauncherExecutable],
            requiredBaseSourceId: Bfme2.Id),
        ContentProviderDescriptor.ForPathSource(
            ContentSource.Ee2,
            "Empire Earth II",
            ContentProviderCapabilities.Models,
            "EMPIRE_EARTH_II_PATH",
            ["zips/graphics.zip"]),
    ];

    public static ContentProviderDescriptor? Find(string sourceId)
    {
        ArgumentNullException.ThrowIfNull(sourceId);

        return All.FirstOrDefault(provider => string.Equals(provider.Source.Id, sourceId, StringComparison.OrdinalIgnoreCase));
    }

    // The engine host also names CncGenerals, so only installation-backed title providers match.
    public static ContentProviderDescriptor? FromGame(SageGame game)
    {
        return All.FirstOrDefault(provider => provider.RequiresInstallation && provider.Definition is { } definition && definition.Game == game);
    }
}
