#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Loaders;
using Panopticon.Data.Ini;
using Panopticon.Graphics;
using Panopticon.IO;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Terrain;
using Panopticon.Terrain.Roads;

namespace Panopticon.Content.Importing.MapSources;

/// <summary>
/// One content source's lookup scope for a map load: the store and file system its references
/// resolve through. A borrowed store belongs to the host: its textures load through the host's own
/// texture collection, so the host cache and its loader stay authoritative and nothing loaded there
/// is disposed here. An isolated store is data-only, owned by this instance, and popped on dispose;
/// its textures load directly from the source's file system.
/// </summary>
internal sealed class MapSourceContent : IDisposable
{
    private static readonly string[] IsolatedIniPaths =
    [
        "Data/INI/Terrain.ini",
        "Data/INI/Roads.ini",
        "Data/INI/Water.ini",
        "Data/INI/PlayerTemplate.ini",
        "Data/INI/Object.ini",
    ];

    private static readonly string[] TextureExtensions = [".dds", ".tga", ".jpg"];

    private readonly Dictionary<(string Name, string Role), TextureAsset?> _textures = new();
    private readonly List<TextureAsset> _ownedTextures = [];
    private readonly AssetLoadContext _graphicsContext;
    private readonly ScopedAssetCollection<TextureAsset>? _hostTextures;
    private readonly OnDemandTextureLoader _textureLoader;
    private bool _disposed;

    private MapSourceContent(
        ContentSource source,
        AssetStore store,
        FileSystem fileSystem,
        AssetLoadContext graphicsContext,
        ScopedAssetCollection<TextureAsset>? hostTextures,
        bool ownsStore)
    {
        Source = source;
        Store = store;
        FileSystem = fileSystem;
        _graphicsContext = graphicsContext;
        _hostTextures = hostTextures;
        _textureLoader = new OnDemandTextureLoader(true, PathResolvers.StandardTexture, ColourSpaceOf(graphicsContext));
        OwnsStore = ownsStore;
    }

    public ContentSource Source { get; }

    public AssetStore Store { get; }

    public FileSystem FileSystem { get; }

    /// <summary>True when this instance created <see cref="Store"/> and must pop its scope.</summary>
    public bool OwnsStore { get; }

    /// <summary>Wraps a store owned by the host. Textures resolve through the host's texture collection.</summary>
    internal static MapSourceContent Borrow(ContentSource source, AssetStore hostStore, FileSystem fileSystem)
    {
        return new MapSourceContent(source, hostStore, fileSystem, hostStore.LoadContext, hostStore.Textures, ownsStore: false);
    }

    /// <summary>
    /// Builds a data-only store over a separate map provider's file system. Only the five data INI files
    /// are parsed; the host store is never merged into and no graphics device is created.
    /// </summary>
    internal static MapSourceContent Isolate(ContentSource source, FileSystem mapFileSystem, SageGame game, AssetStore hostStore)
    {
        var store = new AssetStore(
            game,
            mapFileSystem,
            language: null,
            graphicsDevice: null,
            standardGraphicsResources: null,
            shaderResources: null,
            shaderSetStore: null,
            OnDemandAssetLoadStrategy.None);

        store.RootUnitSource = source;
        store.PushScope();

        try
        {
            foreach (var path in IsolatedIniPaths)
            {
                var entry = mapFileSystem.GetFile(path);
                if (entry is null)
                {
                    continue;
                }

                new IniParser(entry, store, game, new IniDataContext(), Encoding.ASCII).ParseFile();
            }
        }
        catch
        {
            store.PopScope();
            throw;
        }

        return new MapSourceContent(source, store, mapFileSystem, hostStore.LoadContext, hostTextures: null, ownsStore: true);
    }

    /// <summary>True when a texture of this name has a file under the source's file system. Loads nothing.</summary>
    internal bool TextureExists(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        foreach (var path in PathResolvers.StandardTexture.GetPaths(name, _graphicsContext.Language ?? string.Empty))
        {
            foreach (var extension in TextureExtensions)
            {
                if (FileSystem.GetFile(Path.ChangeExtension(path, extension)) is not null)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Texture of a name and role. A borrowed source returns the host collection's instance, which the host owns.
    /// An isolated source loads from its own file system and caches each role variant separately until dispose.
    /// Returns null after dispose, without a graphics device, or when no file matches.
    /// </summary>
    internal TextureAsset? LoadTexture(string name, string role = "")
    {
        if (_disposed)
        {
            return null;
        }

        if (_hostTextures is not null)
        {
            return _hostTextures.GetByName(name, role);
        }

        if (_textures.TryGetValue((name, role), out var cached))
        {
            return cached;
        }

        TextureAsset? texture = null;
        if (_graphicsContext.GraphicsDevice is not null)
        {
            var context = new AssetLoadContext(
                FileSystem,
                _graphicsContext.Language,
                _graphicsContext.GraphicsDevice,
                _graphicsContext.StandardGraphicsResources,
                _graphicsContext.ShaderResources,
                _graphicsContext.ShaderSetStore,
                Store);

            texture = _textureLoader.Load(name, role, context);
            if (texture is not null)
            {
                _ownedTextures.Add(texture);
            }
        }

        _textures[(name, role)] = texture;
        return texture;
    }

    /// <summary>A lazy texture reference of a name and role that loads through <see cref="LoadTexture"/>.</summary>
    internal LazyAssetReference<TextureAsset> BindTexture(string name, string role = "")
    {
        return new LazyAssetReference<TextureAsset>(name, () => LoadTexture(name, role)!);
    }

    internal TerrainTexture? FindTerrainTexture(string name) => Store.TerrainTextures.FindLoaded(name);

    internal ObjectDefinition? FindObject(string name) => Store.ObjectDefinitions.FindLoaded(name);

    internal RoadTemplate? FindRoad(string name) => Store.RoadTemplates.FindLoaded(name);

    internal PlayerTemplate? FindPlayerTemplate(string name) => Store.PlayerTemplates.FindLoaded(name);

    /// <summary>Raw bytes of a file under this source's file system, or null when absent.</summary>
    internal byte[]? ReadFile(string path)
    {
        var entry = FileSystem.GetFile(path);
        if (entry is null)
        {
            return null;
        }

        using var stream = entry.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Host-collection textures are not in this list; only textures loaded directly from this source are disposed.
        foreach (var texture in _ownedTextures)
        {
            texture.Dispose();
        }

        _ownedTextures.Clear();
        _textures.Clear();

        if (OwnsStore)
        {
            Store.PopScope();
        }
    }

    private static ColourSpaceMode ColourSpaceOf(AssetLoadContext context)
    {
        return context.StandardGraphicsResources?.Settings.ColourSpaceMode ?? ColourSpaceMode.LegacyGamma;
    }
}
