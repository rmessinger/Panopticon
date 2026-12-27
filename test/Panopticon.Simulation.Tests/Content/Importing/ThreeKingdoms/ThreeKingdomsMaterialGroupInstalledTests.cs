#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.ThreeKingdoms;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Xunit;
using Xunit.Abstractions;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

/// <summary>Installed proof of the matgroup wrapper path for horse hair. Counts are logged; no count is assumed.</summary>
public sealed class ThreeKingdomsMaterialGroupInstalledTests
{
    private const string HorseDirectory = "variantmeshes/_variantmodels/mount/horse";
    private const string ProofHairModel = "variantmeshes/_variantmodels/mount/horse/horse_hair_alpha_black_01.wsmodel";
    private const string ProofHairTarget = "VariantMeshes/_VariantModels/mount/horse/materials/horse_hair_alpha_black_01_weighted4_alpha_on.xml.material";

    private readonly ITestOutputHelper _output;

    public ThreeKingdomsMaterialGroupInstalledTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [ThreeKingdomsFact]
    public void SixHorseHairWsModelsImportWithoutThrowingAndEveryHairMeshIsAccountedFor()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var context = new AssetImportContext(fileSystem, null);
        var hairModels = fileSystem.GetFilesInDirectory(HorseDirectory, "horse_hair_alpha_*.wsmodel", SearchOption.TopDirectoryOnly)
            .Select(entry => entry.FilePath)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(6, hairModels.Length);

        foreach (var model in hairModels)
        {
            var diagnostics = new ExternalImportDiagnostics();
            var perModelImporter = new ThreeKingdomsModelImporter(diagnostics);
            var imported = perModelImporter.ImportModel(model, context);
            Assert.NotNull(imported);
            var matgroupReasons = diagnostics.Entries
                .Select(entry => entry.Reason)
                .Where(reason => reason.StartsWith("matgroup_", StringComparison.Ordinal))
                .ToArray();
            _output.WriteLine($"{Path.GetFileName(model)}: sub-objects {imported!.SubObjects.Count}; matgroup diagnostics [{string.Join(" | ", matgroupReasons)}].");
        }
    }

    [ThreeKingdomsFact]
    public void ProofHorseManeResolvesToLiveFourBoneTargetWithoutMatgroupDiagnostic()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var context = new AssetImportContext(fileSystem, null);
        var diagnostics = new ExternalImportDiagnostics();
        var importer = new ThreeKingdomsModelImporter(diagnostics);

        var imported = importer.ImportModel(ProofHairModel, context);

        Assert.NotNull(imported);
        Assert.NotEmpty(imported!.SubObjects);
        Assert.DoesNotContain(
            diagnostics.Entries,
            entry => entry.Reason.StartsWith("matgroup_", StringComparison.Ordinal));
        Assert.NotNull(fileSystem.GetFile(ProofHairTarget));
        _output.WriteLine($"proof mane sub-objects: {string.Join(", ", imported.SubObjects.Select(sub => sub.FullName))}.");
    }

    /// <summary>
    /// Hair subset: matgroups referenced by the six horse_hair_alpha_*.wsmodel files (every part and LOD), with their
    /// groups counted as the importer reads them. Counts are logged and the internal identity is asserted.
    /// </summary>
    [ThreeKingdomsFact]
    public void HorseHairMatgroupSubsetCountsAreMeasured()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var hairModels = fileSystem.GetFilesInDirectory(HorseDirectory, "horse_hair_alpha_*.wsmodel", SearchOption.TopDirectoryOnly)
            .Select(entry => entry.FilePath)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        var hairMatgroups = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var model in hairModels)
        {
            using var stream = fileSystem.GetFile(model)!.Open();
            ThreeKingdomsWsModelFile wrapper = ThreeKingdomsWsModelFile.Read(stream, model);
            foreach (ThreeKingdomsWsModelMaterial material in wrapper.Materials)
            {
                if (material.Path.EndsWith(".xml.matgroup", StringComparison.OrdinalIgnoreCase))
                {
                    hairMatgroups.Add(material.Path);
                }
            }
        }

        var groupCount = 0;
        var resolved = 0;
        var missing = 0;
        foreach (var path in hairMatgroups)
        {
            var entry = fileSystem.GetFile(path);
            Assert.NotNull(entry);
            using var stream = entry!.Open();
            ThreeKingdomsMaterialGroupFile file = ThreeKingdomsMaterialGroupFile.Read(stream, path);
            foreach (var group in file.Groups)
            {
                groupCount++;
                if (fileSystem.GetFile(group.Path) is null)
                {
                    missing++;
                }
                else
                {
                    resolved++;
                }
            }
        }

        _output.WriteLine(
            $"hair subset: wsmodels {hairModels.Length}; matgroups {hairMatgroups.Count}; groups {groupCount}; " +
            $"resolved {resolved}; missing {missing}.");

        // Second definition for reconciliation: every matgroup file under the horse tree whose file name contains "hair".
        var nameHairFiles = fileSystem.GetFilesInDirectory(HorseDirectory, "*hair*.xml.matgroup", SearchOption.AllDirectories)
            .Select(entry => entry.FilePath)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        var nameGroups = 0;
        var nameResolved = 0;
        var nameMissing = 0;
        foreach (var path in nameHairFiles)
        {
            using var stream = fileSystem.GetFile(path)!.Open();
            foreach (var group in ThreeKingdomsMaterialGroupFile.Read(stream, path).Groups)
            {
                nameGroups++;
                if (fileSystem.GetFile(group.Path) is null)
                {
                    nameMissing++;
                }
                else
                {
                    nameResolved++;
                }
            }
        }

        _output.WriteLine(
            $"hair-named matgroup files under horse tree: files {nameHairFiles.Length}; groups {nameGroups}; " +
            $"resolved {nameResolved}; missing {nameMissing}.");
        Assert.Equal(nameGroups, nameResolved + nameMissing);
        Assert.Equal(6, hairModels.Length);
        Assert.Equal(groupCount, resolved + missing);
        Assert.True(hairMatgroups.Count > 0);
    }

    [ThreeKingdomsFact]
    public void HorseMatgroupTargetCountsAreMeasured()
    {
        using var fileSystem = new PackFileSystem(ThreeKingdomsInstall.GetDataDirectory());
        var groupPaths = fileSystem.GetFilesInDirectory(HorseDirectory, "*.xml.matgroup", SearchOption.AllDirectories)
            .Select(entry => entry.FilePath)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        var groupCount = 0;
        var resolved = 0;
        var missing = 0;
        foreach (var path in groupPaths)
        {
            var entry = fileSystem.GetFile(path)!;
            using var stream = entry.Open();
            ThreeKingdomsMaterialGroupFile file = ThreeKingdomsMaterialGroupFile.Read(stream, path);
            foreach (var group in file.Groups)
            {
                groupCount++;
                if (fileSystem.GetFile(group.Path) is null)
                {
                    missing++;
                    _output.WriteLine($"missing target in {Path.GetFileName(path)} group {group.Index}: {group.Path} (flags {string.Join(",", group.Flags)})");
                }
                else
                {
                    resolved++;
                }
            }
        }

        _output.WriteLine($"matgroup files {groupPaths.Length}; groups {groupCount}; resolved {resolved}; missing {missing}.");
        Assert.Equal(groupCount, resolved + missing);
        Assert.True(groupCount > 0);
    }
}
