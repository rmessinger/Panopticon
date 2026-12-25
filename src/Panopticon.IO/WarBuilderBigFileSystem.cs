namespace Panopticon.IO;

public sealed class WarBuilderBigFileSystem : FileSystem
{
    private readonly Dictionary<string, FileSystemEntry> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<WarBuilderArchiveResult> _archiveResults = [];

    public IReadOnlyList<WarBuilderArchiveResult> ArchiveResults => _archiveResults;

    public WarBuilderBigFileSystem(string installRoot)
    {
        var bigsDirectories = Directory.EnumerateDirectories(installRoot, "*", SearchOption.TopDirectoryOnly)
            .Where(path => Path.GetFileName(path).Equals("BIGS", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => path, StringComparer.Ordinal)
            .ToArray();
        if (bigsDirectories.Length > 1)
        {
            throw new InvalidDataException(
                $"Install root '{installRoot}' contains duplicate case-insensitive top-level BIGS directories.");
        }

        if (bigsDirectories.Length == 0)
        {
            return;
        }

        var archivePaths = Directory.EnumerateFiles(bigsDirectories[0], "*", SearchOption.AllDirectories)
            .Where(path => Path.GetExtension(path).Equals(".big", StringComparison.OrdinalIgnoreCase))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ThenBy(path => path, StringComparer.Ordinal)
            .ToArray();
        foreach (var archivePath in archivePaths)
        {
            AddArchive(archivePath);
        }
    }

    private void AddArchive(string archivePath)
    {
        var archive = new WarBuilderArchive(archivePath);
        if (archive.Result.Status != WarBuilderArchiveStatus.Readable)
        {
            _archiveResults.Add(archive.Result);
            return;
        }

        var collisions = new List<string>();
        foreach (var entry in archive.Entries)
        {
            var key = entry.FullName.Replace('\\', '/');
            if (_files.ContainsKey(key))
            {
                collisions.Add(key);
                continue;
            }

            _files.Add(key, new FileSystemEntry(this, key, entry.Length, () => archive.Open(entry)));
        }

        var reason = collisions.Count == 0
            ? archive.Result.Reason
            : $"Cross-archive path collision(s), earlier sorted archive wins: {string.Join(", ", collisions)}";
        _archiveResults.Add(archive.Result with { Reason = reason });
    }

    public override FileSystemEntry? GetFile(string filePath)
    {
        var normalizedPath = NormalizeFilePath(filePath)
            .Replace(Path.DirectorySeparatorChar, '/')
            .Trim('/');
        return _files.GetValueOrDefault(normalizedPath);
    }

    public override IEnumerable<FileSystemEntry> GetFilesInDirectory(
        string directoryPath,
        string searchPattern = "*",
        SearchOption searchOption = SearchOption.TopDirectoryOnly)
    {
        var directory = NormalizeFilePath(directoryPath)
            .Replace(Path.DirectorySeparatorChar, '/')
            .Trim('/');
        var search = new SearchPattern(searchPattern);
        return _files.Values
            .Where(entry => IsInRequestedDirectory(entry.FilePath, directory, searchOption))
            .Where(entry => search.Match(Path.GetFileName(entry.FilePath)))
            .OrderBy(entry => entry.FilePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.FilePath, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsInRequestedDirectory(string path, string directory, SearchOption searchOption)
    {
        var parent = Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";
        if (directory.Length == 0)
        {
            return searchOption == SearchOption.AllDirectories || parent.Length == 0;
        }

        if (parent.Equals(directory, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return searchOption == SearchOption.AllDirectories &&
               parent.StartsWith(directory + "/", StringComparison.OrdinalIgnoreCase);
    }
}
