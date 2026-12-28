using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Imports every <c>.anim</c> in one install and classifies each clip as imported, unsupported (by layout or
/// content), or failed. For each imported clip, frame 0 of the trailing vectors must read 0.001 on every bone.
/// </summary>
internal sealed class WarscapeAnimationCensus
{
    private static readonly string[] Markers =
    {
        "no_bones", "records_28_byte", "no_bone_names", "version_1", "unrecognised_layout",
        "invalid_quaternion", "non_finite", "zero frames", "in a parent cycle", "parent index",
    };

    private readonly Dictionary<string, int> _unsupported = new(StringComparer.Ordinal);
    private readonly List<string> _failures = new();
    private readonly List<string> _frameZeroViolations = new();
    private readonly List<string> _partialPaths = new();
    private readonly List<string> _ownFrameZeroPaths = new();

    private WarscapeAnimationCensus(string title)
    {
        Title = title;
    }

    public string Title { get; }

    public int Total { get; private set; }

    public int Imported { get; private set; }

    /// <summary>Imported clips with a full bind (exact bone table), by reference family.</summary>
    public int FullBind => Imported - _partialPaths.Count - _ownFrameZeroPaths.Count;

    /// <summary>Imported clips bound to a partial reference skeleton (every clip bone present by name).</summary>
    public IReadOnlyList<string> PartialPaths => _partialPaths;

    /// <summary>Imported clips that matched no reference and bound to their own frame 0.</summary>
    public IReadOnlyList<string> OwnFrameZeroPaths => _ownFrameZeroPaths;

    /// <summary>Count of clips per unsupported reason, keyed by the reason code in the exception message.</summary>
    public IReadOnlyDictionary<string, int> Unsupported => _unsupported;

    /// <summary>Failed clips as <c>path (reason)</c>, sorted by path.</summary>
    public IReadOnlyList<string> Failures => _failures;

    /// <summary>Imported clips whose frame 0 trailing vectors are not 0.001, with the first bad bone.</summary>
    public IReadOnlyList<string> FrameZeroViolations => _frameZeroViolations;

    public int UnsupportedCount(string reason)
    {
        return _unsupported.GetValueOrDefault(reason);
    }

    public static WarscapeAnimationCensus Run(string title, FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(fileSystem);

        var census = new WarscapeAnimationCensus(title);
        var context = new AssetImportContext(fileSystem, null);
        var paths = fileSystem
            .GetFilesInDirectory(string.Empty, "*.anim", SearchOption.AllDirectories)
            .Select(entry => entry.FilePath.Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

        foreach (var path in paths)
        {
            census.Total++;
            census.Classify(path, fileSystem, context);
        }

        census._failures.Sort(StringComparer.Ordinal);
        return census;
    }

    public void Report(Action<string> write)
    {
        write($"[{Title}] anim census: total {Total}; imported {Imported}; failed {_failures.Count}");
        write($"[{Title}] unsupported {_unsupported.Values.Sum()}: " + string.Join(", ", _unsupported.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key} {pair.Value}")));
        write($"[{Title}] bind: full {FullBind}; partial {_partialPaths.Count}; own frame 0 {_ownFrameZeroPaths.Count}");
        foreach (var path in _partialPaths)
        {
            write($"[{Title}] partial bind: {path}");
        }

        foreach (var path in _ownFrameZeroPaths)
        {
            write($"[{Title}] own frame 0: {path}");
        }

        write($"[{Title}] frame 0 trailing-vector violations: {_frameZeroViolations.Count}");
        foreach (var failure in _failures)
        {
            write($"[{Title}] failed: {failure}");
        }

        foreach (var violation in _frameZeroViolations)
        {
            write($"[{Title}] frame 0 violation: {violation}");
        }
    }

    private void Classify(string path, FileSystem fileSystem, AssetImportContext context)
    {
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new WarscapeAnimationImporter(diagnostics);
        try
        {
            if (importer.ImportAnimation(path, context) is null)
            {
                _failures.Add($"{path} (returned null)");
                return;
            }
        }
        catch (NotSupportedException exception)
        {
            var reason = Reason(exception.Message);
            _unsupported[reason] = _unsupported.GetValueOrDefault(reason) + 1;
            return;
        }
        catch (InvalidDataException exception)
        {
            _failures.Add($"{path} ({Reason(exception.Message)})");
            return;
        }

        Imported++;
        if (diagnostics.Entries.Any(entry => entry.Reason == "partial_reference_skeleton"))
        {
            _partialPaths.Add(path);
        }

        if (diagnostics.Entries.Any(entry => entry.Reason == "no_reference_skeleton"))
        {
            _ownFrameZeroPaths.Add(path);
        }

        CheckFrameZero(path, fileSystem);
    }

    private void CheckFrameZero(string path, FileSystem fileSystem)
    {
        var entry = fileSystem.GetFile(path) ?? throw new InvalidDataException($"'{path}' disappeared during the census.");
        using var stream = entry.Open();
        var clip = AnimFile.Read(stream, path);
        for (var b = 0; b < clip.Bones.Count; b++)
        {
            Vector3 trailing = clip.GetFrameRateFirstVector(0, b);
            if (MathF.Abs(trailing.X - 0.001f) > 1e-6f || MathF.Abs(trailing.Y - 0.001f) > 1e-6f || MathF.Abs(trailing.Z - 0.001f) > 1e-6f)
            {
                _frameZeroViolations.Add($"{path} bone {b}: {trailing}");
                return;
            }
        }
    }

    private static string Reason(string message)
    {
        foreach (var marker in Markers)
        {
            if (message.Contains(marker, StringComparison.Ordinal))
            {
                return marker switch
                {
                    "zero frames" => "zero_frames",
                    "in a parent cycle" => "parent_cycle",
                    "parent index" => "parent_out_of_range",
                    _ => marker,
                };
            }
        }

        return "other";
    }
}
