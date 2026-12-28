#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Data.Dds;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>Outcome of probing a resolved DDS file.</summary>
internal enum WarscapeDdsStatus
{
    /// <summary>Decodes through the existing C3 path.</summary>
    Supported,

    /// <summary>Unreadable or a format the decoder does not take (luminance, FourCC 36, 24-bit, BC7, ...).</summary>
    Unsupported,

    /// <summary>32-bit uncompressed with red in the 0x00FF0000 mask: the C3 upload swaps red and blue.</summary>
    UnsupportedBgra,
}

/// <summary>
/// Resolves a rigid-model texture name to a pack path and probes the DDS behind it. One instance per importer: the
/// base-name index is built on first use and the probe results are cached per path.
/// </summary>
/// <remarks>
/// Order for a name with a path separator: the path, then the path with <c>.dds</c> appended. For a bare name: the
/// model directory, then <c>textures</c> and <c>aaa_textures</c> under it, then the same three for each ancestor,
/// nearest first. Any name left unresolved: the base name is searched across all DDS files. Several matches go to the
/// one sharing the longest directory prefix with the model; a tie leaves the name unresolved.
/// </remarks>
internal sealed class WarscapeTextureResolver
{
    private const string DdsExtension = ".dds";
    private const uint BgraRedMask = 0x00FF0000;

    private static readonly string[] DirectorySuffixes = ["", "textures", "aaa_textures"];

    private readonly Dictionary<string, WarscapeDdsStatus> _probes = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, List<string>>? _baseNameIndex;

    /// <summary>Pack path of the texture, or null when no rule yields exactly one file.</summary>
    public string? Find(string textureName, string modelPath, FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(textureName);
        ArgumentNullException.ThrowIfNull(modelPath);
        ArgumentNullException.ThrowIfNull(fileSystem);

        string name = Normalize(textureName);
        if (name.Length == 0)
        {
            return null;
        }

        if (name.Contains('/'))
        {
            string? explicitPath = FirstExisting(fileSystem, name, name + DdsExtension);
            return explicitPath ?? FindByBaseName(name, modelPath, fileSystem);
        }

        string stem = StripDds(name);
        string? nearby = FindInDirectories(fileSystem, stem, ModelDirectoryChain(modelPath));
        return nearby ?? FindByBaseName(name, modelPath, fileSystem);
    }

    /// <summary>Probes the DDS at <paramref name="path"/> once and returns the cached status.</summary>
    public WarscapeDdsStatus Probe(string path, FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(fileSystem);

        if (_probes.TryGetValue(path, out WarscapeDdsStatus cached))
        {
            return cached;
        }

        WarscapeDdsStatus status = ProbeCore(path, fileSystem);
        _probes[path] = status;
        return status;
    }

    private static WarscapeDdsStatus ProbeCore(string path, FileSystem fileSystem)
    {
        FileSystemEntry? entry = fileSystem.GetFile(path);
        if (entry is null)
        {
            return WarscapeDdsStatus.Unsupported;
        }

        DdsFile dds;
        try
        {
            using Stream stream = entry.Open();
            dds = DdsFile.FromStream(stream);
        }
        catch (Exception exception) when (exception is InvalidDataException
            or NotSupportedException
            or IOException
            or ArgumentException
            or IndexOutOfRangeException
            or OverflowException)
        {
            return WarscapeDdsStatus.Unsupported;
        }

        return Classify(dds);
    }

    private static WarscapeDdsStatus Classify(DdsFile dds)
    {
        switch (dds.ImageFormat)
        {
            case DdsImageFormat.Bc1:
            case DdsImageFormat.Bc2:
            case DdsImageFormat.Bc3:
                return WarscapeDdsStatus.Supported;

            case DdsImageFormat.Rgba8 when dds.Header.PixelFormat.RgbBitCount == 32:
                return dds.Header.PixelFormat.RBitMask == BgraRedMask
                    ? WarscapeDdsStatus.UnsupportedBgra
                    : WarscapeDdsStatus.Supported;

            default:
                return WarscapeDdsStatus.Unsupported;
        }
    }

    private static string? FindInDirectories(FileSystem fileSystem, string stem, IReadOnlyList<string> directories)
    {
        foreach (string directory in directories)
        {
            foreach (string suffix in DirectorySuffixes)
            {
                string candidate = Join(directory, suffix, stem + DdsExtension);
                if (fileSystem.GetFile(candidate) is not null)
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private string? FindByBaseName(string name, string modelPath, FileSystem fileSystem)
    {
        string baseName = StripDds(LastSegment(name));
        if (!BaseNameIndex(fileSystem).TryGetValue(baseName, out List<string>? matches))
        {
            return null;
        }

        if (matches.Count == 1)
        {
            return matches[0];
        }

        string modelDirectory = DirectoryOf(Normalize(modelPath));
        string? best = null;
        int bestShared = -1;
        bool tied = false;
        foreach (string match in matches)
        {
            int shared = SharedDirectorySegments(DirectoryOf(match), modelDirectory);
            if (shared > bestShared)
            {
                best = match;
                bestShared = shared;
                tied = false;
            }
            else if (shared == bestShared)
            {
                tied = true;
            }
        }

        return tied ? null : best;
    }

    private Dictionary<string, List<string>> BaseNameIndex(FileSystem fileSystem)
    {
        if (_baseNameIndex is not null)
        {
            return _baseNameIndex;
        }

        var index = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (FileSystemEntry entry in fileSystem.GetFilesInDirectory(string.Empty, "*" + DdsExtension, SearchOption.AllDirectories))
        {
            string path = Normalize(entry.FilePath);
            if (!path.EndsWith(DdsExtension, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string key = StripDds(LastSegment(path));
            if (!index.TryGetValue(key, out List<string>? paths))
            {
                paths = [];
                index[key] = paths;
            }

            paths.Add(path);
        }

        _baseNameIndex = index;
        return index;
    }

    /// <summary>The model directory, then each ancestor up to and including the pack root (empty string), nearest first.</summary>
    private static List<string> ModelDirectoryChain(string modelPath)
    {
        var chain = new List<string>();
        string directory = DirectoryOf(Normalize(modelPath));
        while (true)
        {
            chain.Add(directory);
            if (directory.Length == 0)
            {
                return chain;
            }

            directory = DirectoryOf(directory);
        }
    }

    private static string? FirstExisting(FileSystem fileSystem, params string[] candidates)
    {
        foreach (string candidate in candidates)
        {
            if (fileSystem.GetFile(candidate) is not null)
            {
                return candidate;
            }
        }

        return null;
    }

    private static int SharedDirectorySegments(string first, string second)
    {
        string[] firstParts = first.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string[] secondParts = second.Split('/', StringSplitOptions.RemoveEmptyEntries);
        int shared = 0;
        while (shared < firstParts.Length
            && shared < secondParts.Length
            && string.Equals(firstParts[shared], secondParts[shared], StringComparison.OrdinalIgnoreCase))
        {
            shared++;
        }

        return shared;
    }

    private static string Join(string directory, string suffix, string file)
    {
        return string.Join("/", new[] { directory, suffix, file }.Where(part => part.Length > 0));
    }

    private static string DirectoryOf(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash < 0 ? string.Empty : path[..slash];
    }

    private static string LastSegment(string path)
    {
        int slash = path.LastIndexOf('/');
        return slash < 0 ? path : path[(slash + 1)..];
    }

    private static string StripDds(string name)
    {
        return name.EndsWith(DdsExtension, StringComparison.OrdinalIgnoreCase)
            ? name[..^DdsExtension.Length]
            : name;
    }

    private static string Normalize(string path)
    {
        return path.Replace('\\', '/').Trim();
    }
}
