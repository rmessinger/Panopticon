using System;
using System.IO;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Data.Map;

namespace Panopticon.Tools.WorldBuilder.Core;

/// <summary>
/// Holds the live in-memory map state for the editor session.
/// Wraps MapFile and tracks dirty state / file path.
/// </summary>
public sealed class EditorMap
{
    public MapFile MapFile { get; private set; }

    public string? FilePath { get; private set; }

    public bool IsDirty { get; private set; }

    /// <summary>Whether this map was loaded from or saved as an H3 package directory container.</summary>
    public bool IsPackage { get; private set; }

    /// <summary>Conversion context preserving scoped references and layout tags for package round trips.</summary>
    public PackageConversionContext? PackageContext { get; set; }

    /// <summary>Content of the companion map.ini file; written on save.</summary>
    public string MapIniContent { get; set; } = string.Empty;

    /// <summary>Content of the companion map.str string table file; written on save.</summary>
    public string MapStrContent { get; set; } = string.Empty;

    private readonly UndoRedoStack<IMapEdit> _undoStack = new();

    public UndoRedoStack<IMapEdit> UndoStack => _undoStack;

    private EditorMap(MapFile mapFile, string? filePath, bool isPackage = false)
    {
        MapFile = mapFile;
        FilePath = filePath;
        IsPackage = isPackage;
    }

    /// <summary>Creates a new blank map from a freshly-constructed MapFile.</summary>
    public static EditorMap CreateNew(MapFile mapFile)
    {
        return new EditorMap(mapFile, filePath: null)
        {
            IsDirty = true,
        };
    }

    /// <summary>Opens an existing .map file from disk.</summary>
    public static EditorMap Open(MapFile mapFile, string filePath)
    {
        return new EditorMap(mapFile, filePath)
        {
            IsDirty = false,
            MapIniContent = ReadCompanionIfExists(filePath + MapIniExtension),
            MapStrContent = ReadCompanionIfExists(filePath + MapStrExtension),
        };
    }

    /// <summary>
    /// Opens an existing H3 map package directory from disk.
    /// Rejects archive-addressed paths and populates companion members.
    /// </summary>
    public static EditorMap OpenPackage(string packageDirectory)
    {
        var result = MapPackageConverter.OpenPackage(packageDirectory);

        return new EditorMap(result.MapFile, packageDirectory, isPackage: true)
        {
            IsDirty = false,
            MapIniContent = result.MapIniContent,
            MapStrContent = result.MapStrContent,
            PackageContext = result.Context,
        };
    }

    /// <summary>
    /// Opens an existing H3 map package from a FileSystemEntry.
    /// Rejects archive-addressed entries with an UnsupportedAddressing diagnostic.
    /// </summary>
    public static EditorMap OpenPackage(Panopticon.IO.FileSystemEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var result = MapPackageConverter.OpenPackage(entry.FilePath, entry);

        return new EditorMap(result.MapFile, entry.FilePath, isPackage: true)
        {
            IsDirty = false,
            MapIniContent = result.MapIniContent,
            MapStrContent = result.MapStrContent,
            PackageContext = result.Context,
        };
    }

    /// <summary>
    /// Materializes an H3 map package as a new dirty, unsaved document: FilePath is null and
    /// IsPackage and IsDirty are true, so the first save goes through SaveAsPackage or SaveAs.
    /// Package content is read fully into memory; the directory may be deleted afterwards.
    /// Generated-only package members are retained in the package context and re-emitted by
    /// SaveAsPackage.
    /// </summary>
    public static EditorMap OpenPackageAsUnsaved(string packageDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);

        var result = MapPackageConverter.OpenPackageWithRetainedGeneratedContent(packageDirectory);

        return new EditorMap(result.MapFile, filePath: null, isPackage: true)
        {
            IsDirty = true,
            MapIniContent = result.MapIniContent,
            MapStrContent = result.MapStrContent,
            PackageContext = result.Context,
        };
    }

    /// <summary>Saves the map to disk at the current FilePath.</summary>
    public void Save()
    {
        if (FilePath is null)
        {
            throw new InvalidOperationException("Cannot save without a file path; use SaveAs.");
        }

        if (IsPackage)
        {
            MapPackageConverter.SavePackage(MapFile, FilePath, MapIniContent, MapStrContent, PackageContext);
            IsDirty = false;
            return;
        }

        using (var stream = File.Create(FilePath))
        {
            MapFile.WriteTo(stream);
        }

        // WI-A5-34: companions are written only when non-empty; the .map stream stays
        // authoritative for map data. SaveAs re-targets them through FilePath; a stale
        // companion at the previous path is deliberately left in place.
        WriteCompanion(FilePath + MapIniExtension, MapIniContent);
        WriteCompanion(FilePath + MapStrExtension, MapStrContent);
        IsDirty = false;
    }

    private const string MapIniExtension = ".ini";
    private const string MapStrExtension = ".str";

    private static string ReadCompanionIfExists(string path) => File.Exists(path) ? File.ReadAllText(path) : string.Empty;

    private static void WriteCompanion(string path, string content)
    {
        if (content.Length > 0)
        {
            File.WriteAllText(path, content);
        }
    }

    /// <summary>Saves the map to a new legacy .map path and updates FilePath.</summary>
    public void SaveAs(string filePath)
    {
        if (PackageContext?.Generated is not null)
        {
            throw new InvalidOperationException("Cannot save a map with retained package content as a legacy .map file: it would drop the retained generated layers (materials, masks, imagery, vectors, buildings, mapped waypoints). Use SaveAsPackage.");
        }

        FilePath = filePath;
        IsPackage = false;
        Save();
    }

    /// <summary>Saves the map to an H3 package directory and updates FilePath.</summary>
    public void SaveAsPackage(string packageDirectory)
    {
        FilePath = packageDirectory;
        IsPackage = true;
        Save();
    }

    public void MarkDirty()
    {
        IsDirty = true;
    }
}
