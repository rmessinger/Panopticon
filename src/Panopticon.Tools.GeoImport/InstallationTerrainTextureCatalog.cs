using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Content;
using Panopticon.Content.Importing.Units;
using Panopticon.Data;
using Panopticon.Geospatial.Preview;
using Panopticon.Mods.BuiltIn;

namespace Panopticon.Tools.GeoImport;

/// <summary>
/// The real terrain texture catalog of the discovered Generals installation, loaded data-only
/// through the accepted <see cref="TerrainTextureCatalog"/>; no Game instance is created.
/// Used by the preview and package verbs to resolve texture maps; import and report never resolve it. The installation is chosen through <see cref="InstallationDiscovery"/>
/// and <see cref="ContentSelectionResolver"/>, so a missing, invalid or ambiguous installation fails
/// with the same provider-labelled diagnostics and corrective actions as the Launcher.
/// </summary>
internal sealed class InstallationTerrainTextureCatalog : ITerrainTextureCatalog
{
    private readonly IReadOnlyList<string> _names;

    private InstallationTerrainTextureCatalog(IReadOnlyList<string> names)
    {
        _names = names;
    }

    public IReadOnlyCollection<string> TerrainTextureNames => _names;

    /// <summary>Resolves the Generals provider with the default installation discovery and loads its catalog.</summary>
    /// <exception cref="InvalidOperationException">The Generals installation is not configured, invalid, or ambiguous.</exception>
    public static InstallationTerrainTextureCatalog FromDiscoveredGenerals()
    {
        return FromDiscoveredGenerals(InstallationDiscovery.CreateDefault(ContentProviderCatalog.All));
    }

    /// <summary>Resolves the Generals provider through <paramref name="discovery"/> and loads its catalog from the rules host.</summary>
    /// <exception cref="InvalidOperationException">Each resolution failure's message and corrective action, in one message.</exception>
    internal static InstallationTerrainTextureCatalog FromDiscoveredGenerals(InstallationDiscovery discovery)
    {
        ArgumentNullException.ThrowIfNull(discovery);

        var resolver = new ContentSelectionResolver(discovery, ContentProviderCatalog.All);
        var resolution = resolver.Resolve(new ContentSelection(ContentSource.Generals));

        if (!resolution.Succeeded)
        {
            throw new InvalidOperationException(
                string.Join(" ", resolution.Failures.Select(DescribeFailure)));
        }

        var installation = resolution.RulesHostInstallation
            ?? throw new InvalidOperationException("The Generals content selection resolved without a rules host installation.");

        return new InstallationTerrainTextureCatalog(TerrainTextureCatalog.LoadNames(installation));
    }

    // The provider id is named explicitly, so every failure states which content provider it concerns.
    private static string DescribeFailure(ContentResolutionFailure failure)
    {
        var providerId = failure.Provider?.Source.Id ?? ContentSource.Generals.Id;
        return $"Content provider '{providerId}': {failure.Message} {failure.CorrectiveAction}";
    }
}
