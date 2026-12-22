#nullable enable

using System;
using Panopticon.Content.Importing.Gltf;
using Panopticon.Content.Importing.Shogun2;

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
        GltfImportOptions options,
        GltfImportDiagnostics? diagnostics,
        out IModelImporter? importer)
    {
        if (IsGltf(formatId))
        {
            importer = new GltfModelImporter(options, diagnostics);
        }
        else if (formatId == Rmv2ModelImporter.FormatId)
        {
            importer = new Rmv2ModelImporter();
        }
        else
        {
            importer = null;
        }

        return importer is not null;
    }

    public static bool TryCreateAnimationImporter(
        string formatId,
        GltfImportOptions options,
        GltfImportDiagnostics? diagnostics,
        out IAnimationImporter? importer)
    {
        if (IsGltf(formatId))
        {
            importer = new GltfAnimationImporter(options, diagnostics);
        }
        else if (formatId == Shogun2AnimationImporter.FormatId)
        {
            importer = new Shogun2AnimationImporter();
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
