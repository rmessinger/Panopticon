using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Pipeline;
using Panopticon.Geospatial.Preview;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Proves the WorldBuilder geospatial import bridge: staged typed diagnostics, temporary
/// directory cleanup on every path, determinism, and that a run never touches the caller's
/// current document.
/// </summary>
[Collection(WorldBuilderGeospatialImportSerialCollection.Name)]
public sealed class WorldBuilderGeospatialImportTests : IDisposable
{
    private readonly GeneratedImportProjectFixture _fixture = GeneratedImportProjectFixture.Create();

    private readonly string _scratchRoot = Path.Combine(
        Path.GetTempPath(),
        "wb-geospatial-import-tests",
        "WorldBuilderGeospatialImportTests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        RestoreDirectoryPermissions(_scratchRoot);

        try
        {
            Directory.Delete(_scratchRoot, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        _fixture.Dispose();
    }

    [Fact]
    public void Import_ReturnsDirtyUnsavedPackageDocument_MatchingOpenPackageOfSamePackage()
    {
        var before = TempImportRoots();

        var result = WorldBuilderGeospatialImporter.Run(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default));

        // The serial collection guarantees no other test in this project creates a default temp root concurrently.
        Assert.Equal(before, TempImportRoots());
        Assert.True(result.Success, Format(result.Diagnostics));
        Assert.NotNull(result.Document);
        Assert.True(result.Document.IsDirty);
        Assert.Null(result.Document.FilePath);
        Assert.True(result.Document.IsPackage);
        Assert.False(result.Document.UndoStack.CanUndo);
        Assert.False(result.Document.UndoStack.CanRedo);
        Assert.True(result.TempDirectoriesRemoved);
        Assert.NotNull(result.Report);
        Assert.Contains(WorldBuilderGeospatialImporter.RetentionNotice, result.Limitations);
        Assert.NotNull(result.Document.PackageContext?.Generated);

        var reference = BuildReferencePackage();
        var opened = EditorMap.OpenPackage(reference);
        Assert.NotNull(opened.PackageContext?.Generated);
        MapEquality.AssertSameMap(result.Document, opened);
        Assert.Equal(result.Document.MapIniContent, opened.MapIniContent);
        Assert.Equal(result.Document.MapStrContent, opened.MapStrContent);
    }

    [Fact]
    public void Import_WithoutTextureMap_FailsAtConversionWithTypedDiagnostic()
    {
        var tempRoot = Path.Combine(_scratchRoot, "temp-no-texture-map");

        var result = WorldBuilderGeospatialImporter.Run(
            new(_fixture.ManifestPath, "WbImport"),
            tempRoot,
            EditorMap.OpenPackageAsUnsaved);

        Assert.False(result.Success);
        Assert.Null(result.Document);
        Assert.NotEmpty(result.Diagnostics);
        Assert.All(result.Diagnostics, diagnostic => Assert.Equal(GeospatialImportStage.Conversion, diagnostic.Stage));
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == GeneratedMapPackageDiagnosticCodes.BlendTextureUnresolved);
        Assert.False(Directory.Exists(tempRoot));
    }

    [Fact]
    public void Import_RepeatedRunsOfSameManifest_ProduceIdenticalDocuments()
    {
        var first = RunSuccessful(Path.Combine(_scratchRoot, "temp-first"));
        var second = RunSuccessful(Path.Combine(_scratchRoot, "temp-second"));
        Assert.NotNull(first.Document);
        Assert.NotNull(second.Document);

        MapEquality.AssertSameMap(first.Document, second.Document);
        Assert.Equal(first.Document.MapIniContent, second.Document.MapIniContent);
        Assert.Equal(first.Document.MapStrContent, second.Document.MapStrContent);

        var firstContext = first.Document.PackageContext!;
        var secondContext = second.Document.PackageContext!;
        Assert.Equal(firstContext.Identity, secondContext.Identity);
        AssertSameProvenance(firstContext.Provenance!, secondContext.Provenance!);

        var firstGenerated = firstContext.Generated!;
        var secondGenerated = secondContext.Generated!;
        Assert.Equal(firstGenerated.Chunks.Count, secondGenerated.Chunks.Count);

        foreach (var (chunkKey, firstChunk) in firstGenerated.Chunks)
        {
            var secondChunk = secondGenerated.Chunks[chunkKey];
            Assert.NotNull(firstChunk.Materials);
            Assert.NotNull(firstChunk.Masks);
            Assert.NotNull(firstChunk.Imagery);
            Assert.NotNull(secondChunk.Materials);
            Assert.NotNull(secondChunk.Masks);
            Assert.NotNull(secondChunk.Imagery);
            Assert.Equal(firstChunk.Materials.Indices, secondChunk.Materials.Indices);
            Assert.Equal(firstChunk.Masks.Flags, secondChunk.Masks.Flags);
            Assert.Equal(firstChunk.Imagery.Rgba, secondChunk.Imagery.Rgba);
        }
    }

    [Fact]
    public void Import_LeavesCurrentDocumentUntouched_OnSuccessAndOnFailure()
    {
        var reference = BuildReferencePackage();
        var current = EditorMap.OpenPackage(reference);
        var border = (int)current.MapFile.HeightMapData.BorderWidth;
        var cellI = 30 + border;
        var cellJ = 30 + border;
        var oldValue = current.MapFile.HeightMapData.Elevations[cellI, cellJ];
        current.MarkDirty();
        current.UndoStack.Push(new HeightEdit(current, cellI, cellJ, oldValue, (ushort)(oldValue + 7)));
        Assert.True(current.UndoStack.CanUndo);

        var dirty = current.IsDirty;
        var canUndo = current.UndoStack.CanUndo;
        var canRedo = current.UndoStack.CanRedo;
        var mapFile = current.MapFile;
        var elevation = current.MapFile.HeightMapData.Elevations[cellI, cellJ];

        var success = WorldBuilderGeospatialImporter.Run(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default));
        Assert.True(success.Success, Format(success.Diagnostics));

        var failure = WorldBuilderGeospatialImporter.Run(
            new(Path.Combine(_scratchRoot, "missing.json"), "WbImport", TestTextureMap.Default));
        Assert.False(failure.Success);

        Assert.Equal(dirty, current.IsDirty);
        Assert.Equal(canUndo, current.UndoStack.CanUndo);
        Assert.Equal(canRedo, current.UndoStack.CanRedo);
        Assert.True(ReferenceEquals(current.MapFile, mapFile));
        Assert.Equal(elevation, current.MapFile.HeightMapData.Elevations[cellI, cellJ]);
    }

    [Fact]
    public void Import_MissingManifest_ReturnsManifestStageDiagnostics_AndRemovesTempRoot()
    {
        var tempRoot = Path.Combine(_scratchRoot, "temp-missing-manifest");

        var result = WorldBuilderGeospatialImporter.Run(
            new(Path.Combine(_scratchRoot, "missing.json"), "WbImport", TestTextureMap.Default),
            tempRoot,
            EditorMap.OpenPackageAsUnsaved);

        Assert.False(result.Success);
        Assert.Null(result.Document);
        Assert.NotEmpty(result.Diagnostics);
        Assert.All(result.Diagnostics, diagnostic => Assert.Equal(GeospatialImportStage.Manifest, diagnostic.Stage));
        Assert.True(result.TempDirectoriesRemoved);
        Assert.False(Directory.Exists(tempRoot));
    }

    [Fact]
    public void Import_CorruptDem_ReturnsImportStageDiagnostics_AndRemovesTempRoot()
    {
        File.WriteAllBytes(Path.Combine(_fixture.Root, "dem", "dem.tif"), CreateCorruptDemBytes());
        var tempRoot = Path.Combine(_scratchRoot, "temp-corrupt-dem");

        var result = WorldBuilderGeospatialImporter.Run(
            new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default),
            tempRoot,
            EditorMap.OpenPackageAsUnsaved);

        Assert.False(result.Success);
        Assert.Null(result.Document);
        Assert.NotEmpty(result.Diagnostics);
        Assert.All(result.Diagnostics, diagnostic => Assert.Equal(GeospatialImportStage.Import, diagnostic.Stage));
        Assert.False(Directory.Exists(tempRoot));
    }

    [Fact]
    public void Import_UnknownSkirmishFaction_ReturnsConversionStageDiagnostics_AndRemovesTempRoot()
    {
        var tempRoot = Path.Combine(_scratchRoot, "temp-skirmish");

        var result = WorldBuilderGeospatialImporter.Run(
            new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default)
            {
                SkirmishSlots = [new GeneratedMapSkirmishSlot("FactionNobody", 100, 100)],
            },
            tempRoot,
            EditorMap.OpenPackageAsUnsaved);

        Assert.False(result.Success);
        Assert.Null(result.Document);
        Assert.NotEmpty(result.Diagnostics);
        Assert.All(result.Diagnostics, diagnostic => Assert.Equal(GeospatialImportStage.Conversion, diagnostic.Stage));
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == GeneratedMapPackageDiagnosticCodes.SkirmishConfiguration);
        Assert.False(Directory.Exists(tempRoot));
    }

    [Fact]
    public void Import_PackageOpenFailure_ReturnsPackageOpenStageDiagnostics_AndRemovesTempRoot()
    {
        var tempRoot = Path.Combine(_scratchRoot, "temp-package-open");

        var result = WorldBuilderGeospatialImporter.Run(
            new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default),
            tempRoot,
            _ => throw new MapImportException(
                [new MapInterchangeDiagnostic("height-representable", "synthetic open failure")]));

        Assert.False(result.Success);
        Assert.Null(result.Document);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(GeospatialImportStage.PackageOpen, diagnostic.Stage);
        Assert.Equal("height-representable", diagnostic.Code);
        Assert.Single(result.PackageOpenDiagnostics);
        Assert.Equal("height-representable", result.PackageOpenDiagnostics[0].Code);
        Assert.False(Directory.Exists(tempRoot));
    }

    [Fact]
    public void Import_CleanupFailure_ReportsCleanupDiagnostic_KeepsDocument()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var tempRoot = Path.Combine(_scratchRoot, "temp-cleanup");

        try
        {
            var result = WorldBuilderGeospatialImporter.Run(
                new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default),
                tempRoot,
                packageDirectory =>
                {
                    var document = EditorMap.OpenPackageAsUnsaved(packageDirectory);
                    var locked = Path.Combine(packageDirectory, "locked");
                    Directory.CreateDirectory(locked);
                    File.WriteAllText(Path.Combine(locked, "keep.txt"), "x");

                    if (OperatingSystem.IsLinux())
                    {
                        File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                    }

                    return document;
                });

            Assert.True(result.Success, Format(result.Diagnostics));
            Assert.NotNull(result.Document);
            Assert.False(result.TempDirectoriesRemoved);

            // Every surviving path is reported: the entry that could not be removed and the
            // temp root that remains because of it.
            Assert.All(result.Diagnostics, diagnostic =>
            {
                Assert.Equal(GeospatialImportStage.Cleanup, diagnostic.Stage);
                Assert.Equal(GeospatialImportDiagnosticCodes.CleanupFailed, diagnostic.Code);
            });
            Assert.Equal(
                new[] { Path.Combine(tempRoot, "package"), tempRoot }.OrderBy(path => path, StringComparer.Ordinal),
                result.Diagnostics.Select(diagnostic => diagnostic.SourcePath).OrderBy(path => path, StringComparer.Ordinal));
            Assert.Equal(2, result.Diagnostics.Count);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                RestoreDirectoryPermissions(tempRoot);
            }
        }
    }

    [Fact]
    public void OpenPackageAsUnsaved_IsDirtyUnsavedAndRetainsGeneratedContent()
    {
        var reference = BuildReferencePackage();

        var document = EditorMap.OpenPackageAsUnsaved(reference);

        Assert.True(document.IsDirty);
        Assert.Null(document.FilePath);
        Assert.True(document.IsPackage);
        Assert.NotNull(document.PackageContext?.Generated);
        Assert.Throws<InvalidOperationException>(() => document.Save());
        Assert.NotNull(EditorMap.OpenPackage(reference).PackageContext?.Generated);
    }

    private WorldBuilderGeospatialImportResult RunSuccessful(string tempRoot)
    {
        var result = WorldBuilderGeospatialImporter.Run(
            new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default),
            tempRoot,
            EditorMap.OpenPackageAsUnsaved);

        Assert.True(result.Success, Format(result.Diagnostics));
        Assert.NotNull(result.Document);
        return result;
    }

    private string BuildReferencePackage()
    {
        var payloadDirectory = Path.Combine(_scratchRoot, "payload");
        var import = GeospatialImporter.Run(_fixture.ManifestPath, payloadDirectory);
        Assert.True(import.Success, Format(import.Diagnostics));

        var openBag = new GeoDiagnosticBag();
        using var reader = GeneratedMapPayloadReader.Open(payloadDirectory, openBag);
        Assert.NotNull(reader);

        var conversion = GeneratedMapPackageConverter.Convert(
            reader,
            "WbImport",
            Path.Combine(_scratchRoot, "reference-package"),
            TestTextureMap.Default,
            null);
        Assert.True(conversion.Success, string.Join(Environment.NewLine, conversion.Diagnostics));

        return conversion.PackageRoot!;
    }

    private static void AssertSameProvenance(Provenance expected, Provenance actual)
    {
        Assert.Equal(expected.SourceSchemaVersion, actual.SourceSchemaVersion);
        Assert.Equal(expected.Sources.Count, actual.Sources.Count);

        for (var index = 0; index < expected.Sources.Count; index++)
        {
            var expectedSource = expected.Sources[index];
            var actualSource = actual.Sources[index];
            Assert.Equal(expectedSource.Kind, actualSource.Kind);
            Assert.Equal(expectedSource.OriginX, actualSource.OriginX);
            Assert.Equal(expectedSource.OriginY, actualSource.OriginY);
            Assert.Equal(expectedSource.Sha256Digests, actualSource.Sha256Digests);
        }

        Assert.Equal(expected.GeneratedFeatures.Count, actual.GeneratedFeatures.Count);

        for (var index = 0; index < expected.GeneratedFeatures.Count; index++)
        {
            var expectedFeature = expected.GeneratedFeatures[index];
            var actualFeature = actual.GeneratedFeatures[index];
            Assert.Equal(expectedFeature.StableId, actualFeature.StableId);
            Assert.Equal(expectedFeature.Kind, actualFeature.Kind);
            Assert.Equal(expectedFeature.Attributes.Count, actualFeature.Attributes.Count);

            foreach (var (attributeKey, expectedValue) in expectedFeature.Attributes)
            {
                Assert.Equal(expectedValue, actualFeature.Attributes[attributeKey]);
            }
        }
    }

    private static string Format(IReadOnlyList<GeospatialImportDiagnostic> diagnostics) =>
        string.Join(Environment.NewLine, diagnostics.Select(diagnostic => diagnostic.ToString()));

    private static string Format(IReadOnlyList<GeoDiagnostic> diagnostics) =>
        string.Join(Environment.NewLine, diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}"));

    private static string[] TempImportRoots() =>
        Directory.GetDirectories(Path.GetTempPath(), "panopticon-worldbuilder-import-*")
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

    private static byte[] CreateCorruptDemBytes()
    {
        var bytes = new byte[512];
        Array.Fill(bytes, (byte)0xFF);
        return bytes;
    }

    private static void RestoreDirectoryPermissions(string root)
    {
        if (!OperatingSystem.IsLinux() || !Directory.Exists(root))
        {
            return;
        }

        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

        foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
        {
            TrySetMode(directory, mode);
        }

        TrySetMode(root, mode);
    }

    private static void TrySetMode(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        try
        {
            File.SetUnixFileMode(path, mode);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class HeightEdit(EditorMap map, int i, int j, ushort oldValue, ushort newValue) : IMapEdit
    {
        public void Apply()
        {
            map.MapFile.HeightMapData.Elevations[i, j] = newValue;
            map.MarkDirty();
        }

        public void Revert()
        {
            map.MapFile.HeightMapData.Elevations[i, j] = oldValue;
        }
    }
}
