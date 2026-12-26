using System;
using Panopticon.Data;

namespace Panopticon.Mods.BuiltIn;

public static class LegacyContentSelection
{
    // A lone title supplies rules, maps and models. A base-game path is an explicit path for that title's base provider.
    public static ContentSelection FromTitle(SageGame game, string? gamePath = null, string? baseGamePath = null)
    {
        var title = ContentProviderCatalog.FromGame(game)
            ?? throw new ArgumentException($"No catalog title has game {game}.", nameof(game));

        var selection = new ContentSelection(title.Source, [title.Source], rulesHost: title.Source);
        if (!string.IsNullOrWhiteSpace(gamePath))
        {
            selection = selection.WithExplicitPath(title.Source, gamePath);
        }

        if (!string.IsNullOrWhiteSpace(baseGamePath) && title.RequiredBaseSourceId is { } baseSourceId)
        {
            var baseSource = ContentProviderCatalog.Find(baseSourceId)?.Source
                ?? throw new InvalidOperationException($"Required base '{baseSourceId}' is not in the catalog.");
            selection = selection.WithExplicitPath(baseSource, baseGamePath);
        }

        return selection;
    }

    // The caller supplies the persisted cnc_generals_path preference as gamePath.
    public static ContentSelection FromGeneralsPath(string? gamePath = null)
    {
        return FromTitle(SageGame.CncGenerals, gamePath);
    }
}
