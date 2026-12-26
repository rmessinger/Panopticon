#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Nif;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Importing.Units.Ee2;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.IO;

namespace Panopticon.Content.Providers;

/// <summary>
/// Empire Earth II content mounted for a game: the database, graphics and texture archives. Publishing
/// runs the EE2 unit pipeline (adapter, resolution, materialization, visual install, publication) into
/// the game's source-scoped collections under the <c>ee2</c> source.
/// </summary>
public sealed class Ee2ModelProvider : LoadedModelProvider
{
    public const string DefaultDisplayName = "Empire Earth II";
    public const string DatabaseArchive = "zips/db.zip";
    public const string GraphicsArchive = "zips/graphics.zip";
    public const string TexturesArchive = "zips/textures.zip";

    private const string PatchArchivePattern = "db_*.zip";

    private readonly Game _game;
    private readonly FileSystem _database;
    private readonly FileSystem _graphics;
    private readonly FileSystem _textures;
    private readonly FileSystem _visuals;
    private readonly IReadOnlyList<string> _patchArchives;

    private Ee2ModelProvider(
        Game game,
        FileSystem database,
        FileSystem graphics,
        FileSystem textures,
        IReadOnlyList<string> patchArchives)
        : base(ContentSource.Ee2)
    {
        _game = game;
        _database = database;
        _graphics = graphics;
        _textures = textures;
        _visuals = new CompositeFileSystem(graphics, textures);
        _patchArchives = patchArchives;
    }

    /// <summary>
    /// Mounts the three archives under an EE2 installation root. A missing archive throws, naming the
    /// provider and the file, and nothing mounted stays open.
    /// </summary>
    public static Ee2ModelProvider Open(Game game, string root, string displayName = DefaultDisplayName)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentException.ThrowIfNullOrWhiteSpace(root);

        var mounted = new List<FileSystem>();
        try
        {
            var database = Mount(root, DatabaseArchive, displayName, mounted);
            var graphics = Mount(root, GraphicsArchive, displayName, mounted);
            var textures = Mount(root, TexturesArchive, displayName, mounted);

            // Patch archives beside db.zip are reported, never composed.
            var zips = Path.Combine(root, "zips");
            IReadOnlyList<string> patches = Directory.Exists(zips)
                ? Directory.EnumerateFiles(zips, PatchArchivePattern)
                    .Select(path => Path.GetFileName(path)!)
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .ToArray()
                : [];

            return new Ee2ModelProvider(game, database, graphics, textures, patches);
        }
        catch
        {
            foreach (var fileSystem in mounted)
            {
                fileSystem.Dispose();
            }

            throw;
        }
    }

    /// <summary>
    /// Opens already-constructed source file systems. The provider takes ownership and disposes them.
    /// </summary>
    public static Ee2ModelProvider Open(
        Game game,
        FileSystem database,
        FileSystem graphics,
        FileSystem textures,
        IEnumerable<string>? patchArchives = null)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(graphics);
        ArgumentNullException.ThrowIfNull(textures);

        return new Ee2ModelProvider(game, database, graphics, textures, patchArchives?.ToArray() ?? []);
    }

    /// <summary>Runs the EE2 unit pipeline and publishes its definitions under the <c>ee2</c> source.</summary>
    public Ee2PublishResult Publish(Ee2PublishRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        // Explicit row keys publish through the full db/Units inventory; bounded profiles keep
        // their explicit DDF paths.
        var sourceFiles = request.RowKeys.Count > 0
            ? Ee2SourceFiles.FromDatabase(_database, _graphics, _patchArchives)
            : new Ee2SourceFiles(_database, _graphics, request.DdfPaths, Ee2SourceFiles.DefaultUnitTablePath);

        var adapter = new Ee2UnitAdapter(sourceFiles, new Ee2ImportPolicy(
            request.Epoch,
            request.Region,
            request.ExcludedMechanics,
            RpsDamageTypes: request.RpsDamageTypes));
        var set = request.RowKeys.Count > 0 ? adapter.ReadRows(request.RowKeys) : adapter.Read(request.UnitTypes);
        var resolution = UnitImportResolution.Resolve(set, UnitCapabilityRegistry.CreateDefault());
        var diagnostics = new List<ImportDiagnostic>(resolution.Diagnostics);
        if (!resolution.Succeeded)
        {
            return new Ee2PublishResult(diagnostics, [], null);
        }

        var publisher = new UnitContentPublisher(_game.AssetStore);

        // Three scales stay distinct and are never conflated:
        // 1. Authored profile compatibility scale: scenario-chosen (12 in capture-mixed-source-ee2.json, converted by similarity: 12 * 0.3048 = 3.6576 m per source distance).
        // 2. Reference presentation anchor: 18.2505 * 0.3048 = 5.5627524 m per source distance (derived in Ee2ReferenceScale as 50 model units * 0.1 m * 3.6501).
        // 3. True physical source calibration: 5 m per tile (50 model units * 0.1 m/unit). Not substituted silently.
        var metersPerSourceDistance = request.GameUnitsPerSourceDistance > 0
            ? UnitConversionPolicy.ScaleEe2SourceDistance(request.GameUnitsPerSourceDistance)
            : (double?)null;
        var policy = new UnitConversionPolicy(_game.SageGame, metersPerSourceDistance: metersPerSourceDistance);
        var damageEffects = request.DamageEffects.ToDictionary(
            pair => new ContentId(set.Source, ContentKind.Unit, pair.Key), pair => pair.Value);
        var impactEffectDamageTypes = request.ImpactEffectDamageTypes.ToDictionary(
            pair => new ContentId(set.Source, ContentKind.Unit, pair.Key), pair => pair.Value);
        var content = UnitRuntimeMaterializer.Materialize(resolution, new UnitMaterializationContext(
            policy, publisher.Lookup, visualStore: _game.AssetStore, damageEffects: damageEffects,
            damageEffectLookup: name => _game.AssetStore.DamageFXs.GetByName(name),
            impactEffectDamageTypes: impactEffectDamageTypes));
        diagnostics.AddRange(content.Diagnostics);
        if (!content.Succeeded)
        {
            return new Ee2PublishResult(diagnostics, content.Conversions, null);
        }

        var sourceContext = new AssetImportContext(_visuals, language: null);

        // The model scale is applied once, at install: the imported model's root bone binds carry
        // game units, so the runtime world matrix stays unscaled. Converted by similarity.
        var modelScale = request.GameUnitsPerSourceModelUnit is { } scale
            ? (float)UnitConversionPolicy.ScaleEe2SourceModelUnit(scale)
            : 1f;
        var installer = new ImportedVisualInstaller(
            new NifModelImporter(),
            new NifAnimationImporter(),
            sourceContext,
            _game.AssetStore.LoadContext,
            modelScale,
            new Ee2TexcacheTextureProvider(_visuals));
        var publication = publisher.Publish(content, installer);
        diagnostics.AddRange(publication.Diagnostics);

        return new Ee2PublishResult(diagnostics, content.Conversions, publication.Published);
    }

    protected override void ReleaseResources()
    {
        _database.Dispose();
        _graphics.Dispose();
        _textures.Dispose();
    }

    private static FileSystem Mount(string root, string relativePath, string displayName, List<FileSystem> mounted)
    {
        var path = Path.Combine(root, relativePath);
        if (!File.Exists(path))
        {
            throw new InvalidOperationException(
                $"Model provider '{displayName}' (ee2) cannot load '{relativePath}': the file was not found under '{root}'.");
        }

        var archive = new ZipFileSystem(path);
        mounted.Add(archive);
        return archive;
    }
}
