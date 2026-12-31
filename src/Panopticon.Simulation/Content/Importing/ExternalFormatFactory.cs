#nullable enable

using System;
using Panopticon.Content.Importing.Gltf;
using Panopticon.Content.Importing.RiseOfLegends;
using Panopticon.Content.Importing.Ron;
using Panopticon.Content.Importing.Shogun2;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.Content.Importing.Warscape;

namespace Panopticon.Content.Importing;

/// <summary>
/// Engine-owned mapping from a public format identifier to internal C1 importer instances.
/// One explicit entry per supported format; no process-global registry and no public
/// exposure of the internal importer interfaces.
/// </summary>
internal static class ExternalFormatFactory
{
    public static bool TryCreateModelImporter(
        string formatId,
        ExternalImporterOptions options,
        out IModelImporter? importer)
    {
        if (IsGltf(formatId))
        {
            importer = new GltfModelImporter(options.Gltf, options.GltfDiagnostics);
        }
        else if (formatId == Rmv2ModelImporter.FormatId)
        {
            importer = new Rmv2ModelImporter();
        }
        else if (formatId == ThreeKingdomsModelImporter.FormatId)
        {
            importer = new ThreeKingdomsModelImporter(options.Diagnostics);
        }
        else if (formatId == WarscapeRigidModelImporter.FormatId)
        {
            importer = new WarscapeRigidModelImporter(options.Diagnostics);
        }
        else if (formatId == WarscapeWeightedModelImporter.FormatId)
        {
            importer = new WarscapeWeightedModelImporter(options.Diagnostics);
        }
        else if (formatId == WarscapeAnimatableModelImporter.FormatId)
        {
            importer = new WarscapeAnimatableModelImporter(options.Diagnostics);
        }
        else if (formatId == WarscapeRigidAnimationImporter.FormatId)
        {
            importer = new WarscapeRigidAnimationImporter(options.Diagnostics);
        }
        else if (formatId == RonModelImporter.FormatId)
        {
            importer = new RonModelImporter(options.Diagnostics);
        }
        else if (formatId == RiseOfLegendsModelImporter.FormatId)
        {
            importer = new RiseOfLegendsModelImporter(options.Diagnostics);
        }
        else
        {
            importer = null;
        }

        return importer is not null;
    }

    public static bool TryCreateAnimationImporter(
        string formatId,
        ExternalImporterOptions options,
        out IAnimationImporter? importer)
    {
        if (IsGltf(formatId))
        {
            importer = new GltfAnimationImporter(options.Gltf, options.GltfDiagnostics);
        }
        else if (formatId == Shogun2AnimationImporter.FormatId)
        {
            importer = new Shogun2AnimationImporter();
        }
        else if (formatId == ThreeKingdomsAnimationImporter.FormatId)
        {
            importer = new ThreeKingdomsAnimationImporter();
        }
        else if (formatId == WarscapeAnimationImporter.FormatId)
        {
            importer = new WarscapeAnimationImporter(options.Diagnostics);
        }
        else if (formatId == WarscapeRigidAnimationImporter.FormatId)
        {
            importer = new WarscapeRigidAnimationImporter(options.Diagnostics);
        }
        else if (formatId == RonAnimationImporter.FormatId)
        {
            importer = new RonAnimationImporter(options.Diagnostics);
        }
        else if (formatId == RiseOfLegendsAnimationImporter.FormatId)
        {
            importer = new RiseOfLegendsAnimationImporter(options.Diagnostics);
        }
        else
        {
            importer = null;
        }

        return importer is not null;
    }

    private static bool IsGltf(string formatId)
    {
        return string.Equals(formatId, ExternalAssetInspection.GltfFormatId, StringComparison.Ordinal);
    }
}
