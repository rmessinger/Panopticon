using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content;
using Panopticon.Content.Loaders;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.IO;

namespace Panopticon.Tools.TestHarness;

/// <summary>
/// Outcome of registering one source's textures: the source file each resolved name came from,
/// the registered asset per (name, role) key, and the names that could not be registered.
/// </summary>
internal sealed record SageTextureInstallResult(
    IReadOnlyDictionary<string, string> SourcePaths,
    IReadOnlyDictionary<(string Name, string Role), TextureAsset> Assets,
    IReadOnlyList<string> Unresolved);

/// <summary>
/// Registers BFME-family textures under their bare source names in a host game's texture store.
/// Fixed-function materials look textures up by name plus role, and shader-family materials look
/// them up by name plus the cutout, plain, or data (normal map) role, so each name is registered under every role
/// materialization can request. Registration keeps the host install out of the lookup: a name
/// missing from the store is reported instead of falling through to the host's files.
/// </summary>
internal static class SageTextureInstaller
{
    /// <summary>Roles materialization requests: plain, opaque colour (fixed function), cutout coverage, and normal-map data.</summary>
    public static readonly IReadOnlyList<string> RequestedRoles =
    [
        string.Empty,
        OnDemandTextureLoader.OpaqueRole,
        OnDemandTextureLoader.CutoutRole,
        OnDemandTextureLoader.DataRole,
    ];

    // Mirrors the candidate extensions in OnDemandTextureLoader.Load, in the same order.
    private static readonly string[] PossibleFileExtensions = [".dds", ".tga", ".jpg"];

    /// <summary>Texture path resolver the installed game's on-demand texture loader uses.</summary>
    public static IPathResolver ResolverFor(SageGame game)
    {
        return game switch
        {
            SageGame.Bfme => PathResolvers.BfmeTexture,
            SageGame.Bfme2 or SageGame.Bfme2Rotwk => PathResolvers.Bfme2Texture,
            _ => throw new ArgumentOutOfRangeException(nameof(game), game, "Not a BFME-family game."),
        };
    }

    /// <summary>
    /// Device-free source lookup with the same path and extension order as the texture loader.
    /// Returns the install-relative path of the first file that exists, or null.
    /// </summary>
    public static string? FindSourcePath(IPathResolver resolver, FileSystem fileSystem, string name, string language)
    {
        foreach (var path in resolver.GetPaths(name, language))
        {
            foreach (var extension in PossibleFileExtensions)
            {
                var entry = fileSystem.GetFile(Path.ChangeExtension(path, extension));
                if (entry != null)
                {
                    return entry.FilePath;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Store key for a (name, role) pair: the bare name for the plain role, otherwise "role:name".
    /// <see cref="ScopedAssetCollection{TAsset}"/> hashes role variants the same way for lookups.
    /// </summary>
    public static string KeyFor(string name, string role)
    {
        return role.Length == 0 ? name : role + ":" + name;
    }

    /// <summary>
    /// Texture loader for the source files, in the host's colour space. Game sets its own strategy's
    /// ColourSpace from its graphics settings before it creates loaders, so the source strategy must
    /// do the same; otherwise colour textures skip sRGB decoding. Sets <paramref name="strategy"/>.ColourSpace.
    /// </summary>
    internal static OnDemandTextureLoader CreateSourceLoader(OnDemandAssetLoadStrategy strategy, ColourSpaceMode colourSpace)
    {
        ArgumentNullException.ThrowIfNull(strategy);

        strategy.ColourSpace = colourSpace;
        return strategy.CreateTextureLoader()
            ?? throw new InvalidOperationException("The load strategy has no texture loader.");
    }

    /// <summary>
    /// Loads each name from the source file system and registers it under every requested role.
    /// A name already present in the store is a collision with an earlier load (for example a host
    /// texture), so it is reported rather than reused. Names are matched case-insensitively,
    /// as the store does.
    /// </summary>
    public static SageTextureInstallResult Install(
        Game game,
        FileSystem sourceFileSystem,
        OnDemandAssetLoadStrategy strategy,
        IPathResolver resolver,
        string language,
        IEnumerable<string> textureNames)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(strategy);

        var loader = CreateSourceLoader(strategy, game.GraphicsSettings.ColourSpaceMode);
        var hostContext = game.AssetStore.LoadContext;
        var sourceContext = new AssetLoadContext(
            sourceFileSystem,
            language,
            game.GraphicsDevice,
            hostContext.StandardGraphicsResources,
            hostContext.ShaderResources,
            hostContext.ShaderSetStore,
            game.AssetStore);

        var sourcePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var assets = new Dictionary<(string Name, string Role), TextureAsset>(new KeyComparer());
        var unresolved = new List<string>();

        foreach (var name in textureNames.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var sourcePath = FindSourcePath(resolver, sourceFileSystem, name, language);
            if (sourcePath is null)
            {
                unresolved.Add($"{name}: no source file under the install");
                continue;
            }

            sourcePaths[name] = sourcePath;

            foreach (var role in RequestedRoles)
            {
                if (game.AssetStore.Textures.FindLoaded(name, role) is not null)
                {
                    unresolved.Add($"{name} (role '{role}'): already loaded in the host store; refusing to substitute it");
                    continue;
                }

                var loaded = loader.Load(name, role, sourceContext);
                if (loaded is null)
                {
                    unresolved.Add($"{name} (role '{role}'): the texture loader returned no texture for '{sourcePath}'");
                    continue;
                }

                // The loader's asset is dropped unregistered, so it never disposes the texture twice.
                var asset = new TextureAsset(loaded.Texture, KeyFor(name, role));
                game.AssetStore.Textures.Add(asset);
                assets[(name, role)] = asset;
            }
        }

        return new SageTextureInstallResult(
            sourcePaths,
            assets,
            unresolved);
    }

    private sealed class KeyComparer : IEqualityComparer<(string Name, string Role)>
    {
        public bool Equals((string Name, string Role) x, (string Name, string Role) y)
        {
            return string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.Role, y.Role, StringComparison.Ordinal);
        }

        public int GetHashCode((string Name, string Role) obj)
        {
            return HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name),
                StringComparer.Ordinal.GetHashCode(obj.Role));
        }
    }
}
