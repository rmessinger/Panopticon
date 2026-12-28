using Panopticon.FileFormats.Pack;

namespace Panopticon.IO;

/// <summary>
/// A read-only file system over the .pack files directly under a data directory.
/// Packs mount in load order: base type ascending, then file name (case-insensitive, ordinal
/// tie-breaker). PFH0 packs also move after the PFH0 packs they depend on within the same base type;
/// see <see cref="PackLoadOrder"/>. A later pack overrides an earlier entry with the same normalized path.
/// </summary>
public sealed class PackFileSystem : FileSystem
{
    private readonly PackDirectory _rootDirectory = new PackDirectory();
    private readonly List<PackFile> _packs = new List<PackFile>();
    private readonly List<PackDiagnostic> _diagnostics = new List<PackDiagnostic>();

    public PackFileSystem(string dataDirectory)
    {
        ArgumentNullException.ThrowIfNull(dataDirectory);

        try
        {
            var (packs, diagnostics) = PackLoadOrder.Order(ReadPacks(dataDirectory));
            _packs.AddRange(packs);
            _diagnostics.AddRange(diagnostics);
            foreach (var pack in _packs)
            {
                AddPack(pack);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Packs in mount order. Later packs override earlier entries with the same path.</summary>
    public IReadOnlyList<PackFile> Packs => _packs;

    /// <summary>Dependency problems found while ordering PFH0 packs. Empty when every dependency resolves.</summary>
    public IReadOnlyList<PackDiagnostic> Diagnostics => _diagnostics;

    private List<PackFile> ReadPacks(string dataDirectory)
    {
        var packs = new List<PackFile>();
        foreach (var packPath in Directory.EnumerateFiles(dataDirectory))
        {
            if (!packPath.EndsWith(".pack", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var stream = AddDisposable(new FileStream(packPath, FileMode.Open, FileAccess.Read, FileShare.Read));
            packs.Add(PackFile.Read(stream, packPath));
        }

        packs.Sort(CompareLoadOrder);
        return packs;
    }

    private static int CompareLoadOrder(PackFile left, PackFile right)
    {
        var byType = left.BaseType.CompareTo(right.BaseType);
        if (byType != 0)
        {
            return byType;
        }

        var byName = string.Compare(Path.GetFileName(left.Path), Path.GetFileName(right.Path), StringComparison.OrdinalIgnoreCase);
        if (byName != 0)
        {
            return byName;
        }

        return string.CompareOrdinal(left.Path, right.Path);
    }

    private void AddPack(PackFile pack)
    {
        foreach (var entry in pack.Entries)
        {
            var directoryParts = entry.Path.Split('\\', '/');

            var directory = _rootDirectory;
            for (var i = 0; i < directoryParts.Length - 1; i++)
            {
                directory = directory.GetOrCreateDirectory(directoryParts[i]);
            }

            var fileName = directoryParts[directoryParts.Length - 1];

            directory.Files[fileName] = CreateFileSystemEntry(entry);
        }
    }

    public override IEnumerable<FileSystemEntry> GetFilesInDirectory(
        string directoryPath,
        string searchPattern = "*",
        SearchOption searchOption = SearchOption.TopDirectoryOnly)
    {
        var search = new SearchPattern(searchPattern);

        var directory = _rootDirectory;

        if (directoryPath != "")
        {
            var directoryParts = NormalizeFilePath(directoryPath).Split(Path.DirectorySeparatorChar);
            for (var i = 0; i < directoryParts.Length; i++)
            {
                if (!directory.Directories.TryGetValue(directoryParts[i], out directory))
                {
                    return Enumerable.Empty<FileSystemEntry>();
                }
            }
        }

        return GetFilesInDirectory(directory, search, searchOption);
    }

    private static IEnumerable<FileSystemEntry> GetFilesInDirectory(
        PackDirectory directory,
        SearchPattern searchPattern,
        SearchOption searchOption)
    {
        foreach (var (fileName, file) in directory.Files)
        {
            if (!searchPattern.Match(fileName))
            {
                continue;
            }

            yield return file;
        }

        if (searchOption == SearchOption.AllDirectories)
        {
            foreach (var subdirectory in directory.Directories.Values)
            {
                foreach (var file in GetFilesInDirectory(subdirectory, searchPattern, searchOption))
                {
                    yield return file;
                }
            }
        }
    }

    public override FileSystemEntry? GetFile(string filePath)
    {
        var directoryParts = NormalizeFilePath(filePath).Split(Path.DirectorySeparatorChar);

        var directory = _rootDirectory;
        for (var i = 0; i < directoryParts.Length - 1; i++)
        {
            if (!directory.Directories.TryGetValue(directoryParts[i], out directory))
            {
                return null;
            }
        }

        var fileName = directoryParts[directoryParts.Length - 1];

        return directory.Files.TryGetValue(fileName, out var file) ? file : null;
    }

    private FileSystemEntry CreateFileSystemEntry(PackEntry entry)
    {
        return new FileSystemEntry(
            this,
            NormalizeFilePath(entry.Path),
            entry.UncompressedSize,
            entry.Open);
    }

    private sealed class PackDirectory
    {
        public readonly Dictionary<string, PackDirectory> Directories = new(StringComparer.InvariantCultureIgnoreCase);
        public readonly Dictionary<string, FileSystemEntry> Files = new(StringComparer.InvariantCultureIgnoreCase);

        public PackDirectory GetOrCreateDirectory(string directoryName)
        {
            if (!Directories.TryGetValue(directoryName, out var directory))
            {
                directory = new PackDirectory();
                Directories.Add(directoryName, directory);
            }

            return directory;
        }
    }
}
