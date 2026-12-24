#nullable enable

using Panopticon.Content.Importing.Gltf;

namespace Panopticon.Content.Importing;

/// <summary>
/// Family-neutral inputs for <see cref="ExternalFormatFactory"/>. The glTF branch reads
/// <see cref="Gltf"/> and <see cref="GltfDiagnostics"/>; other families read
/// <see cref="Diagnostics"/>. Existing GLTF behavior is unchanged when both optional sinks
/// are null.
/// </summary>
/// <param name="Gltf">Options for the glTF importers.</param>
/// <param name="GltfDiagnostics">Optional glTF-family diagnostics sink.</param>
/// <param name="Diagnostics">Optional family-neutral diagnostics sink.</param>
internal sealed record ExternalImporterOptions(
    GltfImportOptions Gltf,
    GltfImportDiagnostics? GltfDiagnostics,
    ExternalImportDiagnostics? Diagnostics);
