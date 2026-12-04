using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Panopticon.Content;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Preview;
using Panopticon.Tests.Benchmarks;
using Panopticon.Tests.Data;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Tools.GeoImport;

/// <summary>
/// Sedan package proof. The synthetic fact runs the whole flow on the Card24 fixture with no operator data and no game
/// installation. The pinned-root fact runs host-local on the operator root and skips when it is not mounted. Both facts
/// write their receipts before asserting on the result.
/// </summary>
public sealed class SedanPackageProofTests(ITestOutputHelper output)
{
    private const string SyntheticScope = "Sedan package proof: synthetic Card24 dry run (no operator data, no game install)";
    private const string OperatorScope = "Sedan package proof: completed final freeze (host-local operator root)";
    private const string ReceiptDirVariable = "PANOPTICON_SEDAN_PACKAGE_PROOF_RECEIPT_DIR";
    private const string CommitVariable = "PANOPTICON_GEO_PROOF_COMMIT";
    private const string SyntheticReceiptFileName = "sedan-package-proof-synthetic-receipt.json";
    private const string EvidenceDirectoryName = "evidence";
    private const string MaterialsPrefix = "layers/materials_";
    private const string MasksPrefix = "layers/masks_";
    private const string ImageryPrefix = "layers/imagery_";
    private const string FirstSaveStage = "first-save";
    private const int SyntheticChunkCount = 4;
    private const int SyntheticWaypointCount = 4;
    private const int ExpectedPrimaries = 5;
    private const int ExpectedImageryControls = 2;
    private const int MinDistinctSectors = 3;

    [Fact]
    public void SedanPackageProof_SyntheticCard24_RunsTheWholeFlowWithoutOperatorData()
    {
        using var project = B4bImportTestProject.Create();

        var sites = new List<SedanPackageProofSite>
        {
            SyntheticSite("synthetic-1", 505d, 505d),
            SyntheticSite("synthetic-2", 605d, 2005d),
            SyntheticSite("synthetic-3", 1505d, 1505d),
            SyntheticSite("synthetic-4", 2405d, 1805d),
            SyntheticSite("synthetic-5", 1005d, 2205d),
        };

        var inputs = new SedanPackageProofInputs
        {
            Scope = SyntheticScope,
            ManifestPath = project.ManifestPath,
            TextureMap = project.TextureMap,
            MapName = "sedanpackagesynth",
            Sites = sites,
            ImageryControls = Array.Empty<SedanPackageProofImageryControl>(),
            Edit = new SedanPackageProofEdit(1200f, 1200f, 5, 1f, 40, "AmericaInfantryRanger", 1260f, 1240f),
            SiteBudgetALimitMeters = SedanPackageProofGrid.HeightQuantumGameUnits / 2d + 1e-4d,
        };

        var scratch = Path.Combine(Path.GetTempPath(), "opencode", "sedan-package-proof-synthetic", Guid.NewGuid().ToString("N"));

        try
        {
            var result = SedanPackageProofFlow.Run(inputs, scratch);

            var receipt = SedanPackageProofFlow.BuildReceipt(result) with
            {
                Scope = SyntheticScope,
                TimestampLocal = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
                ProofRoot = "synthetic:Card24ProofFixture",
                Primaries = sites.Select(site => site.Id).ToArray(),
                Alternates = Array.Empty<string>(),
            };

            var json = SedanPackageProofReceipt.Serialize(receipt) + "\n";
            var scratchReceipt = WriteUtf8(Path.Combine(scratch, SyntheticReceiptFileName), json);
            output.WriteLine($"synthetic receipt: {scratchReceipt}");
            output.WriteLine($"evidence: {result.EvidenceDirectory}");

            var receiptDirectory = Environment.GetEnvironmentVariable(ReceiptDirVariable);

            if (!string.IsNullOrWhiteSpace(receiptDirectory))
            {
                Directory.CreateDirectory(receiptDirectory);
                var copy = WriteUtf8(Path.Combine(receiptDirectory, SyntheticReceiptFileName), json);
                CopyDirectory(result.EvidenceDirectory, Path.Combine(receiptDirectory, EvidenceDirectoryName));
                output.WriteLine($"synthetic receipt copy: {copy}");
                output.WriteLine($"evidence copy: {Path.Combine(receiptDirectory, EvidenceDirectoryName)}");
            }

            foreach (var failure in result.FailedChecks)
            {
                output.WriteLine($"failed check: {failure}");
            }

            Assert.True(result.AllPassed, "Failed checks: " + string.Join("; ", result.FailedChecks));
            Assert.True(result.ParityIdentical, "The first save differs from the converter reference.");

            Assert.Equal(SyntheticChunkCount, SedanPackageProofPackage.KeysWithPrefix(result.FirstSaveInventory, MaterialsPrefix).Count);
            Assert.Equal(SyntheticChunkCount, SedanPackageProofPackage.KeysWithPrefix(result.FirstSaveInventory, MasksPrefix).Count);
            Assert.Empty(SedanPackageProofPackage.KeysWithPrefix(result.FirstSaveInventory, ImageryPrefix));

            var fingerprint = result.Stages.Single(stage => stage.Name == FirstSaveStage).Fingerprint;
            Assert.Equal(SyntheticWaypointCount, fingerprint.WaypointCount);
            Assert.Equal(0, fingerprint.ChunksWithImagery);
            Assert.True(result.Determinism.RepeatIdentical, "The determinism repeat differs from the main pass.");
        }
        finally
        {
            CleanScratch(scratch);
        }
    }

    [SedanProofRootFact]
    [Trait("Category", "Interactive")]
    public void SedanPackageProof_PinnedSedanRoot_Import_Edit_Save_Reopen_Resave_FreshReload()
    {
        var root = Environment.GetEnvironmentVariable(SedanProofRootFactAttribute.ProofRootVariable)!;
        var before = InventoryOperatorRoot(root);

        using var loadout = SedanProofArtifacts.Load(root, SedanPackageProofPins.ExpectedFreeze);
        var pins = SedanPackageProofPins.Verify(root);

        // Input guards: a mismatched pin or a wrong primary set stops the run before any flow step.
        Assert.True(SedanPackageProofPins.AllMatched(pins), "A pinned operator source does not match: " + string.Join("; ", pins.Where(pin => pin.Status != SedanPackageProofPinStatus.Matched).Select(pin => $"{pin.RelativePath} {pin.Status}")));

        var catalog = new NamedTerrainTextureCatalog(TerrainTextureCatalog.LoadNames(InstalledFilesTestData.GetInstallation(SageGame.CncGenerals)));
        var diagnostics = new GeoDiagnosticBag();
        var textureMap = PreviewTextureMap.FromJson(File.ReadAllText(loadout.PreviewTexturesPath, Encoding.UTF8), catalog, diagnostics);
        Assert.NotNull(textureMap);

        Assert.Equal(ExpectedPrimaries, loadout.PrimarySites.Count);
        Assert.True(
            loadout.PrimarySites.Select(site => site.Sector).Distinct().Count() >= MinDistinctSectors,
            $"The primaries span fewer than {MinDistinctSectors} sectors.");

        var sites = loadout.PrimarySites
            .Select(site => new SedanPackageProofSite(site.Id, site.Sector, site.TruthZ, site.UtmX, site.UtmY, site.GameX, site.GameY))
            .ToArray();

        var controls = new List<SedanPackageProofImageryControl>();

        foreach (var point in loadout.PreparedManifest.RootElement.GetProperty("controlPoints").EnumerateArray())
        {
            if (!point.TryGetProperty("imageryRgb", out var rgb))
            {
                continue;
            }

            var channels = rgb.EnumerateArray().Select(value => value.GetInt32()).ToArray();
            controls.Add(new SedanPackageProofImageryControl(
                point.GetProperty("name").GetString()!,
                point.GetProperty("longitude").GetDouble(),
                point.GetProperty("latitude").GetDouble(),
                0d,
                0d,
                channels[0],
                channels[1],
                channels[2],
                point.GetProperty("imageryToleranceBytes").GetInt32()));
        }

        Assert.Equal(ExpectedImageryControls, controls.Count);

        var inputs = new SedanPackageProofInputs
        {
            Scope = OperatorScope,
            ManifestPath = loadout.PreparedManifestPath,
            TextureMap = textureMap!,
            MapName = "sedanpackageproof",
            Sites = sites,
            ImageryControls = controls,
            Edit = new SedanPackageProofEdit(1900f, 1900f, 5, 1f, 40, "AmericaInfantryRanger", 1960f, 1940f),
        };

        // Kept after the run as evidence.
        var scratch = Path.Combine(Path.GetTempPath(), "opencode", "sedan-package-proof", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);

        var result = SedanPackageProofFlow.Run(inputs, scratch);

        var after = InventoryOperatorRoot(root);
        var unchanged = SameInventory(before, after);

        var receipt = SedanPackageProofFlow.BuildReceipt(result) with
        {
            Scope = OperatorScope,
            TimestampLocal = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
            Commit = Environment.GetEnvironmentVariable(CommitVariable),
            ProofRoot = root,
            OperatorRootFileCount = before.Count,
            OperatorRootUnchanged = unchanged,
            Pins = pins,
            FrozenSelectionDigest = SedanPackageProofPins.FrozenSelectionDigest,
            DigestMethod = SedanPackageProofPins.DigestMethod,
            Primaries = loadout.PrimarySites.Select(site => site.Id).ToArray(),
            Alternates = loadout.AlternateSites.Select(site => site.Id).ToArray(),
        };

        var scratchReceipt = SedanPackageProofReceipt.WriteTo(receipt, scratch);
        output.WriteLine($"operator receipt: {scratchReceipt}");
        output.WriteLine($"evidence: {result.EvidenceDirectory}");

        var receiptDirectory = Environment.GetEnvironmentVariable(ReceiptDirVariable);

        if (!string.IsNullOrWhiteSpace(receiptDirectory))
        {
            var copy = SedanPackageProofReceipt.WriteTo(receipt, receiptDirectory);
            CopyDirectory(result.EvidenceDirectory, Path.Combine(receiptDirectory, EvidenceDirectoryName));
            output.WriteLine($"operator receipt copy: {copy}");
            output.WriteLine($"evidence copy: {Path.Combine(receiptDirectory, EvidenceDirectoryName)}");
        }

        foreach (var failure in result.FailedChecks)
        {
            output.WriteLine($"failed check: {failure}");
        }

        Assert.True(result.AllPassed, "Failed checks: " + string.Join("; ", result.FailedChecks));
        Assert.True(result.ParityIdentical, "The first save differs from the converter reference.");
        Assert.True(unchanged, "The operator root changed during the run.");
    }

    private static SedanPackageProofSite SyntheticSite(string id, double x, double y)
    {
        return new SedanPackageProofSite(id, null, Card24ProofFixture.SurfaceHeight(x, y), null, null, x, y);
    }

    /// <summary>Hashes the files directly under the root and under prepared and freeze; other files by length and write time.</summary>
    private static IReadOnlyDictionary<string, string> InventoryOperatorRoot(string root)
    {
        var inventory = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            var hashed = !relative.Contains('/') || relative.StartsWith("prepared/", StringComparison.Ordinal) || relative.StartsWith("freeze/", StringComparison.Ordinal);

            if (hashed)
            {
                inventory[relative] = SedanProofHashing.Sha256FileHex(file);
                continue;
            }

            var info = new FileInfo(file);
            inventory[relative] = info.Length.ToString(CultureInfo.InvariantCulture) + "|" + info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        }

        return inventory;
    }

    private static bool SameInventory(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after)
    {
        return before.Count == after.Count && before.All(pair => after.TryGetValue(pair.Key, out var value) && string.Equals(value, pair.Value, StringComparison.Ordinal));
    }

    private static string WriteUtf8(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        return path;
    }

    /// <summary>Copies every file under <paramref name="source"/> into <paramref name="target"/>, creating directories and overwriting same-named files. Deletes nothing.</summary>
    private static void CopyDirectory(string source, string target)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    /// <summary>Removes the scratch run except the evidence directory, which is never deleted.</summary>
    private static void CleanScratch(string scratch)
    {
        if (!Directory.Exists(scratch))
        {
            return;
        }

        foreach (var entry in Directory.EnumerateFileSystemEntries(scratch))
        {
            if (Path.GetFileName(entry) == EvidenceDirectoryName)
            {
                continue;
            }

            if (Directory.Exists(entry))
            {
                Directory.Delete(entry, recursive: true);
            }
            else
            {
                File.Delete(entry);
            }
        }

        if (!Directory.EnumerateFileSystemEntries(scratch).Any())
        {
            Directory.Delete(scratch);
        }
    }

    private sealed class NamedTerrainTextureCatalog(IReadOnlyCollection<string> names) : ITerrainTextureCatalog
    {
        public IReadOnlyCollection<string> TerrainTextureNames { get; } = names;
    }
}
