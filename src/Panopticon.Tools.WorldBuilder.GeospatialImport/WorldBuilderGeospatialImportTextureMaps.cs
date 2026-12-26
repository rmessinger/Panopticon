using System.Collections.Generic;
using System.IO;
using Panopticon.Content;
using Panopticon.Data;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Preview;
using Panopticon.Mods.Generals;

namespace Panopticon.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Texture-map loading of the WorldBuilder geospatial import command. The default map is the
/// Generals default (<see cref="GeneralsMapDefaults.DefaultGeospatialTextureMapJson"/>), shared with
/// the GeoImport CLI, so the editor command can run without a texture file. A file map is bound to
/// 1 MiB so a bad input cannot be streamed whole. The terrain texture catalog always comes from the
/// installed game.
/// </summary>
public static class WorldBuilderGeospatialImportTextureMaps
{
    /// <summary>Bound on an accepted textures file, matching the CLI's encoded UTF-8 bound.</summary>
    public const int MaxTexturesFileBytes = 1024 * 1024;

    public const string TexturesFileTooLarge = "WB-GEO-IMPORT-007";

    public const string TexturesFileUnreadable = "WB-GEO-IMPORT-008";

    /// <summary>
    /// Parses the Generals default texture map (<see cref="GeneralsMapDefaults.DefaultGeospatialTextureMapJson"/>)
    /// against the installation's terrain textures.
    /// </summary>
    public static PreviewTextureMap? CreateDefault(GameInstallation installation, GeoDiagnosticBag diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);

        return Parse(GeneralsMapDefaults.DefaultGeospatialTextureMapJson, installation, diagnostics);
    }

    /// <summary>
    /// Reads and parses a textures file whose length is at most
    /// <see cref="MaxTexturesFileBytes"/>; an oversized or unreadable file yields an error
    /// diagnostic and null instead of an exception.
    /// </summary>
    public static PreviewTextureMap? CreateFromFile(string path, GameInstallation installation, GeoDiagnosticBag diagnostics)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(diagnostics);

        string json;

        try
        {
            var length = new FileInfo(path).Length;

            if (length > MaxTexturesFileBytes)
            {
                diagnostics.Add(new GeoDiagnostic(
                    TexturesFileTooLarge,
                    GeoStage.Write,
                    GeoSeverity.Error,
                    $"The textures file '{path}' is {length} bytes; the bound is {MaxTexturesFileBytes} bytes."));

                return null;
            }

            json = File.ReadAllText(path);
        }
        catch (IOException exception)
        {
            AddUnreadable(diagnostics, path, exception);

            return null;
        }
        catch (UnauthorizedAccessException exception)
        {
            AddUnreadable(diagnostics, path, exception);

            return null;
        }

        return Parse(json, installation, diagnostics);
    }

    private static PreviewTextureMap? Parse(string json, GameInstallation installation, GeoDiagnosticBag diagnostics)
    {
        return PreviewTextureMap.FromJson(json, new InstallationTextureCatalog(installation), diagnostics);
    }

    private static void AddUnreadable(GeoDiagnosticBag diagnostics, string path, Exception exception)
    {
        diagnostics.Add(new GeoDiagnostic(
            TexturesFileUnreadable,
            GeoStage.Write,
            GeoSeverity.Error,
            $"The textures file '{path}' could not be read: {exception.Message}"));
    }

    /// <summary>Adapter over the installation's TerrainTexture block names for PreviewTextureMap.FromJson.</summary>
    private sealed class InstallationTextureCatalog : ITerrainTextureCatalog
    {
        private readonly IReadOnlyList<string> _names;

        public InstallationTextureCatalog(GameInstallation installation)
        {
            _names = TerrainTextureCatalog.LoadNames(installation);
        }

        public IReadOnlyCollection<string> TerrainTextureNames => _names;
    }
}
