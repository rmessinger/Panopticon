using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.IO;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Imports every <c>.rigid_model</c> in an install and classifies each file as imported, unsupported (with the
/// reason), or failed (with the exception). One importer and one diagnostics sink serve the whole run.
/// </summary>
internal sealed class WarscapeRigidCensus
{
    /// <summary>Environment variable naming an output prefix; the report goes to <c>prefix-title.txt</c>.</summary>
    public const string OutputEnvironmentVariable = "PANOPTICON_CENSUS_OUT";

    private const string ShipMessage = "ship content is out of scope";
    private const string VersionMarker = "layout is not established";
    private const string SignatureMarker = "no 0x12345678 signature";

    private readonly List<string> _unsupported = [];
    private readonly List<string> _failed = [];
    private readonly List<string> _detailLines = [];

    private WarscapeRigidCensus(string title)
    {
        Title = title;
    }

    public string Title { get; }

    public int Total { get; private set; }

    public int Imported { get; private set; }

    public int Ships { get; private set; }

    public int UnsupportedVersion { get; private set; }

    public int NoSignature { get; private set; }

    public int UnsupportedOther { get; private set; }

    public int Failed => _failed.Count;

    public IReadOnlyList<string> Failures => _failed;

    public IReadOnlyList<string> Unsupported => _unsupported;

    public IReadOnlyDictionary<string, int> DiagnosticTotals { get; private set; } = new Dictionary<string, int>();

    public static WarscapeRigidCensus Run(string title, FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(fileSystem);

        var census = new WarscapeRigidCensus(title);
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new WarscapeRigidModelImporter(diagnostics);
        var context = new AssetImportContext(fileSystem, null);
        List<string> paths = fileSystem
            .GetFilesInDirectory(string.Empty, "*.rigid_model", SearchOption.AllDirectories)
            .Select(entry => entry.FilePath)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (string path in paths)
        {
            census.Total++;
            census.Classify(path, importer, context);
        }

        census.DiagnosticTotals = diagnostics.Entries
            .GroupBy(entry => entry.Reason, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        return census;
    }

    /// <summary>Writes the summary, one line per non-imported file, and the diagnostic totals to the test output and, when <see cref="OutputEnvironmentVariable"/> is set, to a file.</summary>
    public void Report(ITestOutputHelper output)
    {
        ArgumentNullException.ThrowIfNull(output);

        List<string> lines = Lines();
        foreach (string line in lines)
        {
            output.WriteLine(line);
        }

        string? prefix = Environment.GetEnvironmentVariable(OutputEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(prefix))
        {
            return;
        }

        string file = $"{prefix}-{Title}.txt";
        string? directory = Path.GetDirectoryName(Path.GetFullPath(file));
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(file, string.Join(Environment.NewLine, lines) + Environment.NewLine, new UTF8Encoding(false));
        output.WriteLine($"census written to {file}");
    }

    private List<string> Lines()
    {
        var lines = new List<string>
        {
            $"rigid_model census ({Title}): total {Total}, imported {Imported}, unsupported {_unsupported.Count} " +
            $"(ship {Ships}, version 1-3 {UnsupportedVersion}, no signature {NoSignature}, other {UnsupportedOther}), failed {Failed}",
            "diagnostic reason totals:",
        };
        lines.AddRange(DiagnosticTotals.Select(pair => $"  {pair.Key}: {pair.Value}"));
        lines.Add("per-file lines (non-imported):");
        lines.AddRange(_detailLines);
        return lines;
    }

    private void Classify(string path, WarscapeRigidModelImporter importer, AssetImportContext context)
    {
        try
        {
            ImportedModel? model = importer.ImportModel(path, context);
            if (model is null)
            {
                Fail(path, "import returned null for an existing entry");
                return;
            }

            Imported++;
        }
        catch (NotSupportedException exception)
        {
            CountUnsupported(exception.Message);
            _unsupported.Add(path);
            _detailLines.Add($"unsupported {path}: {exception.Message}");
        }
        catch (Exception exception)
        {
            Fail(path, $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    private void CountUnsupported(string message)
    {
        if (message.Contains(ShipMessage, StringComparison.Ordinal))
        {
            Ships++;
        }
        else if (message.Contains(VersionMarker, StringComparison.Ordinal))
        {
            UnsupportedVersion++;
        }
        else if (message.Contains(SignatureMarker, StringComparison.Ordinal))
        {
            NoSignature++;
        }
        else
        {
            UnsupportedOther++;
        }
    }

    private void Fail(string path, string message)
    {
        _failed.Add(path);
        _detailLines.Add($"failed {path}: {message}");
    }
}
