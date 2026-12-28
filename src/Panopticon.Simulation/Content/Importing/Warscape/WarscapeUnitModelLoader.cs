#nullable enable

using System;
using System.IO;
using Panopticon.Content.Importing;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Loads a unit's soldier model: the unit resolver names the LOD files, and the first of them is imported. No other LOD
/// and no other model is substituted. A failure is rethrown with the unit key and the file, keeping the exception type
/// and the inner exception.
/// </summary>
internal sealed class WarscapeUnitModelLoader
{
    private readonly FileSystem _fileSystem;
    private readonly WarscapeUnitResolver _resolver;
    private readonly WarscapeWeightedModelImporter _importer;

    public WarscapeUnitModelLoader(FileSystem fileSystem, WarscapeTitle title, ExternalImportDiagnostics? diagnostics)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        _fileSystem = fileSystem;
        _resolver = new WarscapeUnitResolver(fileSystem, title);
        _importer = new WarscapeWeightedModelImporter(diagnostics);
    }

    /// <summary>
    /// Imports the soldier model of <paramref name="unitKey"/>. <paramref name="faction"/> selects the NAPOLEON uniform and
    /// is required for that title. An unbound unit throws <see cref="InvalidDataException"/> with the reason.
    /// </summary>
    public ImportedModel LoadSoldier(string unitKey, string? faction = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(unitKey);

        BindingOutcome<WarscapeUnitBinding> outcome;
        try
        {
            outcome = _resolver.Resolve(unitKey, faction);
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException($"unit '{unitKey}': {exception.Message}", exception);
        }

        if (!outcome.IsBound)
        {
            throw new InvalidDataException($"unit '{unitKey}': {outcome.Reason}");
        }

        string path = outcome.Value!.Lods[0].File.Path;
        try
        {
            ImportedModel? model = _importer.ImportModel(path, new AssetImportContext(_fileSystem, null));
            return model ?? throw new InvalidDataException($"file '{path}' is not in the packs");
        }
        catch (NotSupportedException exception)
        {
            throw new NotSupportedException(Prefix(unitKey, path, exception.Message), exception);
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException(Prefix(unitKey, path, exception.Message), exception);
        }
    }

    private static string Prefix(string unitKey, string path, string reason)
    {
        return $"unit '{unitKey}': soldier model file '{path}': {reason}";
    }
}
