using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Panopticon.Content;
using Panopticon.Graphics;
using Panopticon.IO;

namespace Panopticon.Input.Cursors;

public sealed class CursorManager : DisposableBase
{
    private const string EnhancedScrollName = "scroll";
    private const int ScrollDirectionCount = 8;

    private readonly Dictionary<string, Cursor> _cachedCursors = new();
    private Cursor _currentCursor;

    public string CurrentCursorName => _currentCursor?.Name;

    private readonly AssetStore _assetStore;
    private readonly GameWindow _window;
    private readonly FileSystem _fileSystem;
    private readonly FileSystem _enhancedDefaultFileSystem;
    private readonly Func<string, FileSystem> _packFileSystemFactory;

    private GraphicsSettings _graphicsSettings;
    private FileSystem _packFileSystem;
    private bool _packFileSystemResolved;

    public bool IsCursorVisible
    {
        set
        {
            if (_window != null)
            {
                _window.IsCursorVisible = value;
            }
        }
    }

    public bool IsCursorLocked = false;

    public CursorMappingPolicy CursorPolicy => _graphicsSettings.CursorPolicy;

    public string CursorPackPath => _graphicsSettings.CursorPackPath;

    public CursorManager(AssetStore assetStore, ContentManager contentManager, GameWindow window)
        : this(assetStore, contentManager, window, null)
    {
    }

    public CursorManager(AssetStore assetStore, ContentManager contentManager, GameWindow window, GraphicsSettings graphicsSettings)
        : this(assetStore, contentManager.FileSystem, window, graphicsSettings, enhancedDefaultFileSystem: EnhancedCursorFileSystem.Instance)
    {
    }

    /// <param name="packFileSystemFactory">Opens a cursor pack directory; returns null when it is unavailable. Defaults to a disk directory.</param>
    /// <param name="enhancedDefaultFileSystem">Built-in enhanced cursor source consulted under <see cref="CursorMappingPolicy.Enhanced"/>. Not owned by this manager.</param>
    internal CursorManager(
        AssetStore assetStore,
        FileSystem fileSystem,
        GameWindow window,
        GraphicsSettings graphicsSettings = null,
        Func<string, FileSystem> packFileSystemFactory = null,
        FileSystem enhancedDefaultFileSystem = null)
    {
        _assetStore = assetStore;
        _fileSystem = fileSystem;
        _window = window;
        _graphicsSettings = graphicsSettings ?? GraphicsSettings.Legacy();
        _packFileSystemFactory = packFileSystemFactory ?? OpenPackDirectory;
        _enhancedDefaultFileSystem = enhancedDefaultFileSystem;
    }

    public void ApplyGraphicsSettings(GraphicsSettings graphicsSettings)
    {
        ArgumentNullException.ThrowIfNull(graphicsSettings);

        ReplaceGraphicsSettings(graphicsSettings);
    }

    /// <summary>
    /// Applies settings and, when the cursor source changed, re-applies the cursor that was active.
    /// </summary>
    public void ApplyGraphicsSettings(GraphicsSettings graphicsSettings, in TimeInterval time)
    {
        ArgumentNullException.ThrowIfNull(graphicsSettings);

        var activeName = CurrentCursorName;
        if (!ReplaceGraphicsSettings(graphicsSettings) || activeName == null)
        {
            return;
        }

        SetCursor(activeName, time);
    }

    public void SetCursor(string cursorName, in TimeInterval time)
    {
        SetCursorCore(cursorName, null, time);
    }

    /// <summary>Sets a directional cursor such as <c>Scroll</c>; <paramref name="directionIndex"/> is in <c>0..Directions-1</c>.</summary>
    public void SetCursor(string cursorName, int directionIndex, in TimeInterval time)
    {
        SetCursorCore(cursorName, directionIndex, time);
    }

    public void Update(in TimeInterval time)
    {
        _currentCursor?.Update(time);
    }

    protected override void Dispose(bool disposeManagedResources)
    {
        if (disposeManagedResources)
        {
            ClearCursorCache();
            DisposePackFileSystem();
        }

        base.Dispose(disposeManagedResources);
    }

    /// <summary>
    /// Resolves the <c>.ani</c> or <c>.cur</c> file for a cursor name. Returns null when the cursor
    /// or its file is missing.
    /// </summary>
    internal FileSystemEntry ResolveCursorEntry(string cursorName, int? directionIndex = null)
    {
        if (TryFindCanonicalEnhancedEntry(cursorName, directionIndex, out _, out var canonicalEntry))
        {
            return canonicalEntry;
        }

        var mouseCursor = FindMouseCursor(cursorName, ref directionIndex);
        if (mouseCursor == null)
        {
            return null;
        }

        return ResolveEntry(mouseCursor, ResolveDirection(mouseCursor, directionIndex));
    }

    private void SetCursorCore(string cursorName, int? directionIndex, in TimeInterval time)
    {
        if (IsCursorLocked) return;

        if (TryFindCanonicalEnhancedEntry(cursorName, directionIndex, out var canonicalKey, out var canonicalEntry))
        {
            if (!_cachedCursors.TryGetValue(canonicalKey, out var canonicalCursor))
            {
                _cachedCursors[canonicalKey] = canonicalCursor = new Cursor(canonicalKey, canonicalEntry, _window?.CursorScale ?? 1.0f);
            }

            ActivateCursor(canonicalCursor, time);
            return;
        }

        var mouseCursor = FindMouseCursor(cursorName, ref directionIndex);
        if (mouseCursor == null)
        {
            return;
        }

        var direction = ResolveDirection(mouseCursor, directionIndex);
        var cacheKey = direction.HasValue ? $"{mouseCursor.Name}{direction.Value}" : cursorName;

        if (!_cachedCursors.TryGetValue(cacheKey, out var cursor))
        {
            var cursorEntry = ResolveEntry(mouseCursor, direction);
            if (cursorEntry is null)
            {
                return;
            }

            _cachedCursors[cacheKey] = cursor = new Cursor(cacheKey, cursorEntry, _window?.CursorScale ?? 1.0f);
        }

        ActivateCursor(cursor, time);
    }

    private void ActivateCursor(Cursor cursor, in TimeInterval time)
    {
        if (_currentCursor == cursor)
        {
            return;
        }

        _currentCursor = cursor;
        _currentCursor.Apply(time);
    }

    /// <summary>
    /// Under <see cref="CursorMappingPolicy.Enhanced"/>, probes the built-in canonical name (<c>pointer</c>,
    /// <c>select</c>, <c>scroll3</c>) before the MouseCursor INI. A directional <c>scroll</c> request maps to
    /// <c>scroll{direction}</c>. Returns false when no canonical entry exists, so the INI path runs unchanged.
    /// </summary>
    private bool TryFindCanonicalEnhancedEntry(
        string cursorName,
        int? directionIndex,
        out string canonicalName,
        out FileSystemEntry entry)
    {
        canonicalName = null;
        entry = null;

        if (_graphicsSettings.CursorPolicy != CursorMappingPolicy.Enhanced || string.IsNullOrWhiteSpace(cursorName))
        {
            return false;
        }

        if (directionIndex.HasValue)
        {
            if (!string.Equals(cursorName, EnhancedScrollName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            ArgumentOutOfRangeException.ThrowIfNegative(directionIndex.Value);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(directionIndex.Value, ScrollDirectionCount);
            canonicalName = EnhancedScrollName + directionIndex.Value.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            canonicalName = cursorName;
        }

        // Only names with a built-in .ani are canonical. Legacy INI names (Arrow, Target) take the MouseCursor path.
        if (EnhancedCursorFileSystem.Instance.GetFile(canonicalName + ".ani") == null)
        {
            canonicalName = null;
            return false;
        }

        entry = FindEnhancedEntry(canonicalName);
        return entry != null;
    }

    /// <summary>
    /// Finds the mouse cursor for a name. A trailing decimal suffix (<c>Scroll3</c>) on a directional
    /// cursor selects that direction when no explicit index is given.
    /// </summary>
    private MouseCursor FindMouseCursor(string cursorName, ref int? directionIndex)
    {
        if (string.IsNullOrEmpty(cursorName))
        {
            return null;
        }

        var mouseCursor = _assetStore.MouseCursors.GetByName(cursorName);
        if (mouseCursor != null || directionIndex.HasValue)
        {
            return mouseCursor;
        }

        var suffixStart = cursorName.Length;
        while (suffixStart > 0 && char.IsAsciiDigit(cursorName[suffixStart - 1]))
        {
            suffixStart--;
        }

        if (suffixStart == 0 || suffixStart == cursorName.Length)
        {
            return null;
        }

        if (!int.TryParse(cursorName.Substring(suffixStart), NumberStyles.None, CultureInfo.InvariantCulture, out var suffixIndex))
        {
            return null;
        }

        var baseCursor = _assetStore.MouseCursors.GetByName(cursorName.Substring(0, suffixStart));
        if (baseCursor == null || baseCursor.Directions <= 1)
        {
            return null;
        }

        ValidateDirection(baseCursor, suffixIndex);
        directionIndex = suffixIndex;
        return baseCursor;
    }

    /// <returns>The effective direction, or null for a non-directional cursor.</returns>
    private static int? ResolveDirection(MouseCursor mouseCursor, int? directionIndex)
    {
        if (mouseCursor.Directions <= 1)
        {
            return null;
        }

        var direction = directionIndex ?? 0;
        ValidateDirection(mouseCursor, direction);
        return direction;
    }

    private static void ValidateDirection(MouseCursor mouseCursor, int direction)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(direction);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(direction, mouseCursor.Directions);
    }

    private FileSystemEntry ResolveEntry(MouseCursor mouseCursor, int? direction)
    {
        var image = mouseCursor.Image;
        if (string.IsNullOrWhiteSpace(image))
        {
            return null;
        }

        if (direction.HasValue)
        {
            image = InsertDirectionIndex(image, direction.Value);
        }

        // Legacy never touches the pack or the built-in enhanced source.
        if (_graphicsSettings.CursorPolicy == CursorMappingPolicy.Enhanced)
        {
            var enhancedEntry = FindEnhancedEntry(image);
            if (enhancedEntry != null)
            {
                return enhancedEntry;
            }
        }

        return FindDefaultEntry(image);
    }

    private FileSystemEntry FindEnhancedEntry(string image)
    {
        var packPath = _graphicsSettings.CursorPackPath;
        if (!string.IsNullOrWhiteSpace(packPath))
        {
            var packFileSystem = GetPackFileSystem(packPath);
            var packEntry = packFileSystem == null ? null : FindRootEntry(packFileSystem, image);
            if (packEntry != null)
            {
                return packEntry;
            }
        }

        return _enhancedDefaultFileSystem == null ? null : FindRootEntry(_enhancedDefaultFileSystem, image);
    }

    /// <summary>Original art: <c>Data/Cursors/&lt;image&gt;.ani</c>, with a lowercase retry.</summary>
    private FileSystemEntry FindDefaultEntry(string image)
    {
        var fileName = string.IsNullOrEmpty(Path.GetExtension(image)) ? image + ".ani" : image;
        var cursorDirectory = Path.Combine("Data", "Cursors");

        // a few cursors are in all lowercase instead of their normal PascalCase naming
        return _fileSystem.GetFile(Path.Combine(cursorDirectory, fileName))
            ?? _fileSystem.GetFile(Path.Combine(cursorDirectory, fileName.ToLowerInvariant()));
    }

    /// <summary>
    /// Probes the root of a cursor source for the image as <c>.ani</c> then <c>.cur</c>. An explicit
    /// <c>.cur</c> extension is tried first. Each name is tried exact, then lowercase.
    /// </summary>
    private static FileSystemEntry FindRootEntry(FileSystem fileSystem, string image)
    {
        var extension = Path.GetExtension(image);
        var stem = image.Substring(0, image.Length - extension.Length);
        var extensions = string.Equals(extension, ".cur", StringComparison.OrdinalIgnoreCase)
            ? new[] { ".cur", ".ani" }
            : new[] { ".ani", ".cur" };

        foreach (var candidateExtension in extensions)
        {
            var fileName = stem + candidateExtension;
            var entry = fileSystem.GetFile(fileName) ?? fileSystem.GetFile(fileName.ToLowerInvariant());
            if (entry != null)
            {
                return entry;
            }
        }

        return null;
    }

    private FileSystem GetPackFileSystem(string packPath)
    {
        if (!_packFileSystemResolved)
        {
            _packFileSystem = _packFileSystemFactory(packPath);
            _packFileSystemResolved = true;
        }

        return _packFileSystem;
    }

    private bool ReplaceGraphicsSettings(GraphicsSettings graphicsSettings)
    {
        var changed = _graphicsSettings.CursorPolicy != graphicsSettings.CursorPolicy
            || _graphicsSettings.CursorPackPath != graphicsSettings.CursorPackPath;

        _graphicsSettings = graphicsSettings;

        if (!changed)
        {
            return false;
        }

        ClearCursorCache();
        DisposePackFileSystem();
        return true;
    }

    private void ClearCursorCache()
    {
        foreach (var cursor in _cachedCursors.Values)
        {
            cursor.Dispose();
        }

        _cachedCursors.Clear();
        _currentCursor = null;
    }

    private void DisposePackFileSystem()
    {
        _packFileSystem?.Dispose();
        _packFileSystem = null;
        _packFileSystemResolved = false;
    }

    private static FileSystem OpenPackDirectory(string packPath)
    {
        return Directory.Exists(packPath) ? new DiskFileSystem(packPath) : null;
    }

    private static string InsertDirectionIndex(string image, int direction)
    {
        var extension = Path.GetExtension(image);
        var stem = image.Substring(0, image.Length - extension.Length);
        return stem + direction.ToString(CultureInfo.InvariantCulture) + extension;
    }
}
