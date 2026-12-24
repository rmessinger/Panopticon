namespace Panopticon.IO;

public sealed class WarBuilderBigFileSystem : FileSystem
{
    private readonly Dictionary<string, FileSystemEntry> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<WarBuilderArchiveResult> _archiveResults = [];
    public IReadOnlyList<WarBuilderArchiveResult> ArchiveResults => _archiveResults;

    public WarBuilderBigFileSystem(string installRoot)
    {
        var bigs = Directory.EnumerateDirectories(installRoot, "*", SearchOption.TopDirectoryOnly)
            .Where(p => Path.GetFileName(p).Equals("BIGS", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        if (bigs == null) return;
        foreach (var path in Directory.EnumerateFiles(bigs, "*", SearchOption.AllDirectories)
                     .Where(p => Path.GetExtension(p).Equals(".big", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var archive = new WarBuilderArchive(path);
                if (!archive.IsSupported)
                {
                    _archiveResults.Add(new(path, false, archive.Error));
                    continue;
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

                    AddDirectories(key);
                    _files.Add(key, new FileSystemEntry(this, key, entry.Length, () => archive.Open(entry)));
                }

                _archiveResults.Add(new(path, true, collisions.Count == 0 ? null :
                    $"Cross-archive path collision(s), earlier sorted archive wins: {string.Join(", ", collisions)}"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _archiveResults.Add(new(path, false, ex.Message));
            }

        }
    }

    private void AddDirectories(string path)
    {
        var parts = path.Split('/');
        for (var i = 0; i < parts.Length - 1; i++)
        {
            var dir = string.Join('/', parts.Take(i + 1));
            var parent = i == 0 ? "" : string.Join('/', parts.Take(i));
            if (!_directories.TryGetValue(parent, out var children)) _directories[parent] = children = new(StringComparer.OrdinalIgnoreCase);
            children.Add(parts[i]);
            _directories.TryAdd(dir, new(StringComparer.OrdinalIgnoreCase));
        }

        var parentPath = parts.Length == 1 ? "" : string.Join('/', parts[..^1]);
        if (!_directories.TryGetValue(parentPath, out var files)) _directories[parentPath] = files = new(StringComparer.OrdinalIgnoreCase);
        files.Add(parts[^1]);
    }

    public override FileSystemEntry? GetFile(string filePath) =>
        _files.GetValueOrDefault(NormalizeFilePath(filePath).Replace(Path.DirectorySeparatorChar, '/').Trim('/'));

    public override IEnumerable<FileSystemEntry> GetFilesInDirectory(string directoryPath, string searchPattern = "*", SearchOption searchOption = SearchOption.TopDirectoryOnly)
    {
        var directory = NormalizeFilePath(directoryPath).Replace(Path.DirectorySeparatorChar, '/').Trim('/');
        var search = new SearchPattern(searchPattern);
        return _files.Values.Where(e =>
        {
            var path = e.FilePath;
            var parent = Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";
            var under = directory.Length == 0 || parent.Equals(directory, StringComparison.OrdinalIgnoreCase) ||
                        (searchOption == SearchOption.AllDirectories && parent.StartsWith(directory + "/", StringComparison.OrdinalIgnoreCase));
            return under && search.Match(Path.GetFileName(path));
        }).OrderBy(e => e.FilePath, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
