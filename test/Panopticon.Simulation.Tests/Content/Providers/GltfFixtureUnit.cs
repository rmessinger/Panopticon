using System;
using System.IO;
using System.Linq;
using Panopticon.Content;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Gltf;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.IO;
using Xunit;

namespace Panopticon.Tests.Content.Providers;

/// <summary>The committed glTF fixture unit published into a game's store for the map scene proofs.</summary>
internal static class GltfFixtureUnit
{
    internal const string SourceId = "gltfproof";
    internal const string AnimatedUnitName = "AnimatedSoldier";
    internal const string AnimatedModelKey = "animated-skin.glb";
    internal const string AnimatedClipKey = "animated-skin.glb#animation=0";

    private static string FixtureRoot => Path.Combine(AppContext.BaseDirectory, "Content", "Importing", "Gltf", "Fixtures");

    /// <summary>Publishes the committed glTF fixture unit AnimatedSoldier of source gltfproof, with its idle clip, into a game's store, for maps that place it.</summary>
    public static PublishedUnitContent PublishAnimatedSoldier(Game game)
    {
        return Publish(game, AnimatedUnitName, AnimatedModelKey, AnimatedClipKey);
    }

    private static PublishedUnitContent Publish(Game game, string unitName, string modelKey, string idleClipKey)
    {
        var source = new ContentSource(SourceId, caseSensitiveNames: true);
        var provenance = new Provenance(source.Id, "fixture.ini", 1);
        var visualId = new ContentId(source, ContentKind.VisualState, $"{unitName}Art");
        var unitId = new ContentId(source, ContentKind.Unit, unitName);
        var clips = VisualStateRecord.RequiredStates.ToDictionary(
            state => state,
            _ => Authored.Of(idleClipKey));
        var visual = new VisualStateRecord(visualId, provenance)
        {
            ModelKey = Authored.Of(modelKey),
            StateAnimations = clips,
        };
        var unit = new UnitRecord(unitId, provenance)
        {
            MaxHealth = Authored.Of(new Quantity(100, QuantityUnit.HitPoints)),
            Visual = Authored.Of(visualId),
        };
        var set = new UnitContentSet(source, [unit, visual], [unitId]);

        var store = game.AssetStore;
        var publisher = new UnitContentPublisher(store);
        var files = new DiskFileSystem(FixtureRoot);
        var installer = new ImportedVisualInstaller(
            new GltfModelImporter(GltfImportOptions.Default),
            new GltfAnimationImporter(GltfImportOptions.Default),
            new AssetImportContext(files, language: null),
            store.LoadContext);

        var resolution = UnitImportResolution.Resolve(set, UnitCapabilityRegistry.CreateDefault());
        Assert.True(resolution.Succeeded, string.Join("\n", resolution.Diagnostics.Where(d => d.IsError)));
        var content = UnitRuntimeMaterializer.Materialize(
            resolution,
            new UnitMaterializationContext(new UnitConversionPolicy(SageGame.CncGenerals), publisher.Lookup, visualStore: store));

        var result = publisher.Publish(content, installer);
        Assert.True(result.Succeeded, string.Join("\n", result.Diagnostics));
        return result.Published!;
    }
}
