using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.W3d;
using Panopticon.FileFormats.Big;
using Panopticon.FileFormats.W3d;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Data.W3d;

/// <summary>
/// Installed corpus test (OP #564): every <c>.w3d</c> in a game's install is parsed, then converted headlessly,
/// and the failure set is compared in both directions with <c>Data/W3d/SageW3dCorpus.json</c>.
/// Interactive: skipped unless the game's install environment variable is set.
/// </summary>
[Trait("Category", "Interactive")]
public sealed class SageW3dCorpusTests
{
    private const string ParseStage = "parse";
    private const string ConvertStage = "convert";
    private const string NestedGeneralsDirectory = "ZH_Generals";

    private static readonly Regex ParseCorruptAnimationRegex = new(
        @"^Unknown chunk 0x[0-9A-Fa-f]+ at offset \d+ in '[^']*Animation[^']*' declares \d+ bytes, past the end of its parent\.$",
        RegexOptions.CultureInvariant);

    // Corrupt chunk sizes in the hierarchy and mesh chunks of cuwyrm_cld_skl.w3d and cuwyrm_cld_skn.w3d (BFME2).
    private static readonly Regex ParseCorruptChunkSizeRegex = new(
        @"^Unknown chunk 0x[0-9A-Fa-f]+ at offset \d+ in '(W3dFile/W3dHierarchyDef|W3dFile/W3dMesh)' declares \d+ bytes, past the end of its parent\.$",
        RegexOptions.CultureInvariant);

    private static readonly Regex DiagnosticChunkIdRegex = new(@"^Unknown chunk (0x[0-9A-Fa-f]+) \(", RegexOptions.CultureInvariant);

    private static readonly Regex BoneIndexRegex = new(@"references bone \d+, but the skeleton has \d+ bones", RegexOptions.CultureInvariant);

    private readonly ITestOutputHelper _output;

    public SageW3dCorpusTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [GameFact(SageGame.CncGenerals)]
    public void CncGeneralsCorpusMatchesManifest()
    {
        RunCorpus(SageGame.CncGenerals);
    }

    [GameFact(SageGame.CncGeneralsZeroHour)]
    public void CncGeneralsZeroHourCorpusMatchesManifest()
    {
        RunCorpus(SageGame.CncGeneralsZeroHour);
    }

    [GameFact(SageGame.Bfme)]
    public void BfmeCorpusMatchesManifest()
    {
        RunCorpus(SageGame.Bfme);
    }

    [GameFact(SageGame.Bfme2)]
    public void Bfme2CorpusMatchesManifest()
    {
        RunCorpus(SageGame.Bfme2);
    }

    [GameFact(SageGame.Bfme2Rotwk)]
    public void Bfme2RotwkCorpusMatchesManifest()
    {
        RunCorpus(SageGame.Bfme2Rotwk);
    }

    private void RunCorpus(SageGame game)
    {
        var gameKey = game.ToString();
        var expected = SageW3dCorpusManifest.Load().GetGame(gameKey);
        var installation = InstalledFilesTestData.GetInstallation(game);
        var root = installation.Path ?? throw new InvalidOperationException($"{gameKey} installation has no path.");

        var totals = new CorpusTotals();
        var failures = new List<CorpusFailure>();

        // Enumerate the game's own root; resolve references through the layered installation.
        using var ownFiles = new CompositeFileSystem(new DiskFileSystem(root), new BigFileSystem(root));
        using var resolveFiles = installation.CreateFileSystem();
        var modelImporter = (W3dModelImporter)installation.Game.CreateAssetLoadStrategy().ModelImporter;
        var context = new AssetImportContext(resolveFiles, "english");

        foreach (var entry in EnumerateCorpusEntries(game, root, ownFiles))
        {
            totals.Files++;
            var path = SageW3dCorpusManifest.NormalizePath(entry.FilePath);
            var bytes = ReadAllBytes(entry);

            W3dFile file;
            try
            {
                using var parseStream = new MemoryStream(bytes);
                file = W3dFile.FromStream(parseStream, entry.FilePath);
            }
            catch (Exception exception)
            {
                failures.Add(CorpusFailure.Create(path, ParseStage, ClassifyParse(exception, bytes), exception, string.Empty));
                continue;
            }

            totals.Parsed++;

            var hasRenderObject = file.RenderableObjects.Count > 0 || file.HLod is not null;
            var hasAnimation = file.GetAnimations().Count + file.GetCompressedAnimations().Count > 0;

            if (hasRenderObject)
            {
                ShaderMaterialAudit audit;
                try
                {
                    modelImporter.Convert(file, context);
                    audit = AuditShaderMaterials(file);
                }
                catch (Exception exception)
                {
                    failures.Add(CorpusFailure.Create(path, ConvertStage, ClassifyConvert(exception, file), exception, string.Empty));
                    continue;
                }

                totals.Converted++;
                totals.ShaderFallbackMeshes += audit.FallbackMeshes;

                // Headless equivalent of the graphics-device family lookup. Families come from the converter's output.
                if (audit.Families.Count > 0)
                {
                    failures.Add(CorpusFailure.Create(path, ConvertStage, "unsupported-shader-family", null, string.Join(",", audit.Families)));
                }
            }
            else if (hasAnimation)
            {
                try
                {
                    var imported = W3dAnimationImporter.Convert(file)
                        ?? throw new InvalidOperationException($"'{path}' has an animation chunk but converted to null.");
                    totals.Converted++;
                    CountCompressedBitChannels(file, imported, totals);
                }
                catch (Exception exception)
                {
                    failures.Add(CorpusFailure.Create(path, ConvertStage, ClassifyConvert(exception, file), exception, string.Empty));
                }
            }
            else
            {
                totals.Neither++;
            }
        }

        var parseFailureCount = failures.Count(f => f.Stage == ParseStage);
        var conversionFailureCount = failures.Count - parseFailureCount;
        _output.WriteLine(
            $"{gameKey}: files={totals.Files} parsed={totals.Parsed} converted={totals.Converted} neither={totals.Neither} " +
            $"parseFailures={parseFailureCount} conversionFailures={conversionFailureCount} shaderFallbackMeshes={totals.ShaderFallbackMeshes} " +
            $"bitChannelAnimations={totals.BitChannelAnimations} sourceBitChannels={totals.SourceBitChannels} " +
            $"importedVisibilityChannels={totals.ImportedVisibilityChannels}");

        Assert.Equal(totals.SourceBitChannels, totals.ImportedVisibilityChannels);

        var expectsBitChannels = game switch
        {
            SageGame.Bfme or SageGame.Bfme2 or SageGame.Bfme2Rotwk => true,
            SageGame.CncGenerals or SageGame.CncGeneralsZeroHour => false,
            _ => throw new ArgumentOutOfRangeException(nameof(game), game, "No bit channel expectation for this game."),
        };

        if (expectsBitChannels)
        {
            Assert.True(totals.BitChannelAnimations > 0, $"{gameKey}: expected compressed animations with bit channels.");
        }
        else
        {
            Assert.Equal(0, totals.BitChannelAnimations);
        }

        var expectedKeys = expected.ParseFailures.Select(e => Key(ParseStage, e.Path, e.Reason))
            .Concat(expected.ConversionFailures.Select(e => Key(ConvertStage, e.Path, e.Reason)))
            .ToHashSet(StringComparer.Ordinal);

        var actualByKey = failures
            .GroupBy(f => Key(f.Stage, f.Path, f.Reason), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var unexpected = actualByKey.Keys.Except(expectedKeys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var missing = expectedKeys.Except(actualByKey.Keys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList();

        foreach (var key in unexpected)
        {
            var failure = actualByKey[key];
            _output.WriteLine($"UNEXPECTED {key.Replace('\t', ' ')} | {failure.ExceptionType}: {failure.FirstLine} | {failure.Detail}");
        }

        foreach (var key in missing)
        {
            _output.WriteLine($"MISSING {key.Replace('\t', ' ')}");
        }

        Assert.True(
            unexpected.Count == 0 && missing.Count == 0,
            $"{gameKey}: {unexpected.Count} unexpected and {missing.Count} missing corpus outcome(s) against SageW3dCorpus.json. See test output.");
    }

    private static IEnumerable<FileSystemEntry> EnumerateCorpusEntries(SageGame game, string root, FileSystem ownFiles)
    {
        if (game == SageGame.CncGeneralsZeroHour)
        {
            return EnumerateZeroHourOwnEntries(root, ownFiles);
        }

        return ownFiles.GetFilesInDirectory("", "*.w3d", SearchOption.AllDirectories);
    }

    // Zero Hour's root holds a full Generals copy under ZH_Generals/. The corpus is Zero Hour's own archives and loose
    // files, so that copy is skipped. Each path is then read through the own-root file system, where Zero Hour's
    // archives override the Generals layer.
    private static IEnumerable<FileSystemEntry> EnumerateZeroHourOwnEntries(string root, FileSystem ownFiles)
    {
        var paths = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (IsInNestedGenerals(root, file))
            {
                continue;
            }

            if (file.EndsWith(".big", StringComparison.OrdinalIgnoreCase))
            {
                using var archive = new BigArchive(file);
                foreach (var archiveEntry in archive.Entries)
                {
                    if (archiveEntry.FullName.EndsWith(".w3d", StringComparison.OrdinalIgnoreCase))
                    {
                        paths.Add(SageW3dCorpusManifest.NormalizePath(archiveEntry.FullName));
                    }
                }
            }
            else if (file.EndsWith(".w3d", StringComparison.OrdinalIgnoreCase))
            {
                paths.Add(SageW3dCorpusManifest.NormalizePath(Path.GetRelativePath(root, file)));
            }
        }

        foreach (var path in paths)
        {
            yield return ownFiles.GetFile(path) ?? throw new InvalidOperationException($"Own-root file system cannot read '{path}'.");
        }
    }

    private static bool IsInNestedGenerals(string root, string file)
    {
        var firstSegment = Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar)[0];
        return string.Equals(firstSegment, NestedGeneralsDirectory, StringComparison.OrdinalIgnoreCase);
    }

    private static void CountCompressedBitChannels(W3dFile file, ImportedAnimation imported, CorpusTotals totals)
    {
        var compressedAnimations = file.GetCompressedAnimations();
        if (compressedAnimations.Count != 1)
        {
            return;
        }

        var sourceChannels = compressedAnimations[0].TimeCodedBitChannels.Count;
        if (sourceChannels > 0)
        {
            totals.BitChannelAnimations++;
        }

        totals.SourceBitChannels += sourceChannels;
        totals.ImportedVisibilityChannels += imported.Channels.Count(c => c.ChannelType == ImportedAnimationChannelType.Visibility);
    }

    private static string Key(string stage, string path, string reason)
    {
        return $"{stage}\t{path}\t{reason}";
    }

    private static byte[] ReadAllBytes(FileSystemEntry entry)
    {
        using var source = entry.Open();
        using var buffer = new MemoryStream();
        source.CopyTo(buffer);
        return buffer.ToArray();
    }

    // Parse classification: only InvalidDataException and EndOfStreamException are considered. Every rule below
    // requires a specific message or file-content signature; anything else is unexpected and fails the test.
    private static string ClassifyParse(Exception exception, byte[] bytes)
    {
        var message = exception.Message;

        if (exception is InvalidDataException or EndOfStreamException)
        {
            if (message.Contains("W3dVertexMappingType", StringComparison.Ordinal))
            {
                return "unknown-mapping-type";
            }

            // RotWK readonly-0-rev-2-lwbanhwitchk.w3d is an IFX container: the magic is the bytes "IFX\0".
            if (bytes.Length >= 4 && bytes[0] == (byte)'I' && bytes[1] == (byte)'F' && bytes[2] == (byte)'X' && bytes[3] == 0)
            {
                return "not-w3d";
            }

            if (exception is InvalidDataException && ParseCorruptAnimationRegex.IsMatch(message))
            {
                return "corrupt-animation";
            }

            if (exception is InvalidDataException && ParseCorruptChunkSizeRegex.IsMatch(message))
            {
                return "corrupt-chunk-size";
            }

            if (message.Contains("Found invalid data while decoding", StringComparison.Ordinal))
            {
                return "decode-error";
            }
        }

        return "unexpected-" + exception.GetType().Name;
    }

    // Conversion classification: each named reason needs its exception type and a message signature, plus file
    // content where stated. Conversion tolerates nothing; anything unmatched is unexpected.
    private static string ClassifyConvert(Exception exception, W3dFile file)
    {
        var message = exception.Message;

        switch (exception)
        {
            case InvalidDataException when message.Contains("references render object", StringComparison.Ordinal):
                return HasShdmeshChunk(file) ? "shdmesh-render-object" : "missing-render-object";

            case InvalidDataException when message.Contains("references hierarchy", StringComparison.Ordinal)
                && message.Contains("could not be loaded", StringComparison.Ordinal):
                return "missing-hierarchy";

            case InvalidDataException when BoneIndexRegex.IsMatch(message):
                return "bone-index-out-of-range";

            case ArgumentException when exception.GetType() == typeof(ArgumentException)
                && message.Contains("vertex referencing a bone outside the skeleton", StringComparison.Ordinal):
                return "skin-bone-out-of-range";

            case ArgumentException when exception.GetType() == typeof(ArgumentException)
                && message.Contains("precedes keyframe", StringComparison.Ordinal):
                return "unordered-keyframes";

            case NotImplementedException when message.Contains("unsupported detail color function", StringComparison.Ordinal):
                return "unsupported-detail-blend";

            case NotImplementedException when message.Contains("multi-frame texture", StringComparison.Ordinal):
                return "unsupported-multi-frame-texture";

            // MapDetailColorFunc: Alt and DetailAlt (skybox01.w3d in BFME2 uses DetailAlt = 10) have no mapping.
            case ArgumentOutOfRangeException when HasUnmappedDetailColorFunc(file):
                return "unsupported-detail-blend";

        }

        return "unexpected-" + exception.GetType().Name;
    }

    private static bool HasUnmappedDetailColorFunc(W3dFile file)
    {
        return file.RenderableObjects.OfType<W3dMesh>().Any(mesh =>
            mesh.Shaders?.Items.Any(shader =>
                shader.DetailColorFunc is W3dShaderDetailColorFunc.Alt or W3dShaderDetailColorFunc.DetailAlt) == true);
    }

    private static bool HasShdmeshChunk(W3dFile file)
    {
        return file.Diagnostics.Any(diagnostic =>
            diagnostic.Code == "W3D001"
            && TryChunkId(diagnostic.Message, out var chunkId)
            && chunkId is >= 0x0B00 and <= 0x0B4B);
    }

    private static bool TryChunkId(string message, out uint chunkId)
    {
        var match = DiagnosticChunkIdRegex.Match(message);
        if (match.Success)
        {
            chunkId = Convert.ToUInt32(match.Groups[1].Value[2..], 16);
            return true;
        }

        chunkId = 0;
        return false;
    }

    // Families outside W3dMaterialConverter.SupportedShaderFamilies, and the number of meshes whose shader
    // material took the Simple fallback (one W3D200 diagnostic per mesh-level fallback material).
    private static ShaderMaterialAudit AuditShaderMaterials(W3dFile file)
    {
        var families = new SortedSet<string>(StringComparer.Ordinal);
        var fallbackMeshes = 0;

        foreach (var mesh in file.RenderableObjects.OfType<W3dMesh>())
        {
            if (mesh.MaterialPasses.Count != 1 || mesh.MaterialPasses[0].ShaderMaterialIds is null)
            {
                continue;
            }

            var conversion = W3dMaterialConverter.Convert(mesh);
            if (conversion.Diagnostics.Count > 0)
            {
                fallbackMeshes++;
            }

            foreach (var material in conversion.Materials)
            {
                if (!W3dMaterialConverter.SupportedShaderFamilies.Contains(material.ShaderFamily, StringComparer.Ordinal))
                {
                    families.Add(material.ShaderFamily);
                }
            }
        }

        return new ShaderMaterialAudit(families.ToList(), fallbackMeshes);
    }

    private sealed record ShaderMaterialAudit(IReadOnlyList<string> Families, int FallbackMeshes);

    private sealed class CorpusTotals
    {
        public int Files { get; set; }

        public int Parsed { get; set; }

        public int Converted { get; set; }

        public int Neither { get; set; }

        public int ShaderFallbackMeshes { get; set; }

        public int BitChannelAnimations { get; set; }

        public int SourceBitChannels { get; set; }

        public int ImportedVisibilityChannels { get; set; }
    }

    private sealed record CorpusFailure(string Path, string Stage, string Reason, string ExceptionType, string FirstLine, string Detail)
    {
        public static CorpusFailure Create(string path, string stage, string reason, Exception? exception, string detail)
        {
            var firstLine = exception is null ? string.Empty : exception.Message.Split('\n')[0].Trim();
            return new CorpusFailure(path, stage, reason, exception?.GetType().Name ?? "none", firstLine, detail);
        }
    }
}
