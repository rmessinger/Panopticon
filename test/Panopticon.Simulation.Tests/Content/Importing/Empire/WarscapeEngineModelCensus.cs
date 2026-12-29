using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Reads and imports every <c>.animatable_rigid_model</c> and <c>.rigid_model_animation</c> in an install. Each file gets
/// one reader outcome (read, or unsupported or failed with its reason) and one import outcome (imported, or unsupported or
/// failed). Naval files are read too; the import rejects them by path. Shared by EMPIRE and NAPOLEON.
/// </summary>
internal sealed class WarscapeEngineModelCensus
{
    public const string AnimatableExtension = "*.animatable_rigid_model";
    public const string RigidAnimationExtension = "*.rigid_model_animation";

    private const string ShipMarker = "ship content is out of scope";
    private const string GeometryMarker = "no mesh with geometry";
    private const string VersionMarker = "layout is not established";
    private const string SignatureMarker = "no 0x12345678 signature";

    private readonly List<string> _detail = [];
    private readonly SortedDictionary<string, int> _outcomes = new(StringComparer.Ordinal);

    private WarscapeEngineModelCensus(string title)
    {
        Title = title;
    }

    public string Title { get; }

    /// <summary>Files per family, keyed by family name.</summary>
    public SortedDictionary<string, int> Totals { get; } = new(StringComparer.Ordinal);

    /// <summary>Outcome counts, keyed by <c>family | stage | outcome</c>. Each file adds one reader and one import key.</summary>
    public IReadOnlyDictionary<string, int> Outcomes => _outcomes;

    /// <summary>Every failed file with its exception text.</summary>
    public List<string> Failures { get; } = [];

    /// <summary>Files minus recorded outcomes, counting the reader and import stage of each file. Must be zero.</summary>
    public int Unclassified => Totals.Values.Sum() * 2 - _outcomes.Values.Sum();

    public int Count(string family, string stage, string outcome)
    {
        return _outcomes.TryGetValue(Key(family, stage, outcome), out int value) ? value : 0;
    }

    public int CountStage(string family, string stage)
    {
        string prefix = Key(family, stage, string.Empty);
        return _outcomes.Where(pair => pair.Key.StartsWith(prefix, StringComparison.Ordinal)).Sum(pair => pair.Value);
    }

    public static WarscapeEngineModelCensus Run(string title, FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(fileSystem);

        var census = new WarscapeEngineModelCensus(title);
        var diagnostics = new ExternalImportDiagnostics();
        var animatable = new WarscapeAnimatableModelImporter(diagnostics);
        var rigid = new WarscapeRigidAnimationImporter(diagnostics);
        var context = new AssetImportContext(fileSystem, null);

        foreach (string path in Paths(fileSystem, AnimatableExtension))
        {
            census.Classify("animatable", path, fileSystem, bytes => _ = WarscapeAnimatableModelFile.Read(bytes, path), () => animatable.ImportModel(path, context));
        }

        foreach (string path in Paths(fileSystem, RigidAnimationExtension))
        {
            census.Classify("rigid_animation", path, fileSystem, bytes => _ = WarscapeRigidAnimationFile.Read(bytes, path), () => ImportRigid(rigid, path, context));
        }

        return census;
    }

    /// <summary>Writes the summary, the outcome table, and every non-imported file to the test output and, when
    /// <see cref="WarscapeRigidCensus.OutputEnvironmentVariable"/> is set, to <c>prefix-title.txt</c>.</summary>
    public void Report(ITestOutputHelper output)
    {
        ArgumentNullException.ThrowIfNull(output);

        List<string> lines = Lines();
        foreach (string line in lines)
        {
            output.WriteLine(line);
        }

        string? prefix = Environment.GetEnvironmentVariable(WarscapeRigidCensus.OutputEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(prefix))
        {
            return;
        }

        string file = $"{prefix}-engine-models-{Title}.txt";
        string? directory = Path.GetDirectoryName(Path.GetFullPath(file));
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(file, string.Join(Environment.NewLine, lines) + Environment.NewLine, new UTF8Encoding(false));
        output.WriteLine($"census written to {file}");
    }

    private static List<string> Paths(FileSystem fileSystem, string pattern)
    {
        return fileSystem
            .GetFilesInDirectory(string.Empty, pattern, SearchOption.AllDirectories)
            .Select(entry => entry.FilePath)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The model must import, then the embedded clip. A clip-only file fails at the model step with its reason.</summary>
    private static object? ImportRigid(WarscapeRigidAnimationImporter importer, string path, AssetImportContext context)
    {
        _ = importer.ImportModel(path, context);
        return importer.ImportAnimation(path, context);
    }

    private void Classify(string family, string path, FileSystem fileSystem, Action<byte[]> read, Func<object?> import)
    {
        CountFile(family);
        byte[] bytes = ReadBytes(fileSystem, path);
        Record(family, "reader", path, () => read(bytes));

        Record(family, "import", path, () => _ = import());
    }

    private void CountFile(string family)
    {
        Totals[family] = Totals.TryGetValue(family, out int value) ? value + 1 : 1;
    }

    private void Record(string family, string stage, string path, Action action)
    {
        string outcome;
        try
        {
            action();
            outcome = "ok";
        }
        catch (NotSupportedException exception)
        {
            outcome = "unsupported:" + Classify(exception.Message);
            _detail.Add($"{family} {stage} unsupported {path}: {exception.Message}");
        }
        catch (Exception exception)
        {
            outcome = "failed:" + exception.GetType().Name;
            Failures.Add(path);
            _detail.Add($"{family} {stage} failed {path}: {exception.GetType().Name}: {exception.Message}");
        }

        Increment(Key(family, stage, outcome));
    }

    private static string Classify(string message)
    {
        if (message.Contains(ShipMarker, StringComparison.Ordinal))
        {
            return "ship";
        }

        if (message.Contains(GeometryMarker, StringComparison.Ordinal))
        {
            return "no_geometry";
        }

        if (message.Contains(VersionMarker, StringComparison.Ordinal))
        {
            return "version";
        }

        return message.Contains(SignatureMarker, StringComparison.Ordinal) ? "signature" : "other";
    }

    private void Increment(string key)
    {
        _outcomes[key] = _outcomes.TryGetValue(key, out int value) ? value + 1 : 1;
    }

    private static string Key(string family, string stage, string outcome)
    {
        return $"{family} | {stage} | {outcome}";
    }

    private static byte[] ReadBytes(FileSystem fileSystem, string path)
    {
        FileSystemEntry entry = fileSystem.GetFile(path) ?? throw new InvalidDataException($"'{path}' is not in the packs.");
        using Stream stream = entry.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private List<string> Lines()
    {
        var lines = new List<string> { $"engine model census ({Title})" };
        foreach (var family in Totals.Keys)
        {
            lines.Add($"{family}: total {Totals[family]}, read {Count(family, "reader", "ok")}, imported {Count(family, "import", "ok")}");
        }

        lines.Add("outcomes:");
        lines.AddRange(_outcomes.Select(pair => $"  {pair.Key}: {pair.Value}"));
        lines.Add("per-file lines (non-imported and failed):");
        lines.AddRange(_detail);
        return lines;
    }
}
