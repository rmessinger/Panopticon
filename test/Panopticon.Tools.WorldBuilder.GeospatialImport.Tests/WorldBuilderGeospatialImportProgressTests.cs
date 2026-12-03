using Panopticon.Content.Importing.Maps;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Pipeline;
using Panopticon.Geospatial.Preview;
using Panopticon.Tools.WorldBuilder.Core;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Proves the import bridge's progress contract: five synchronous stage starts in order,
/// a single terminal notification posted only after the temporary root was removed and
/// only when cleanup succeeded, and unchanged behavior for the default token and a null
/// consumer.
/// </summary>
[Collection(WorldBuilderGeospatialImportSerialCollection.Name)]
public sealed class WorldBuilderGeospatialImportProgressTests : IDisposable
{
    private readonly GeneratedImportProjectFixture _fixture = GeneratedImportProjectFixture.Create();

    private readonly string _scratchRoot = Path.Combine(
        Path.GetTempPath(),
        "wb-geospatial-import-tests",
        "WorldBuilderGeospatialImportProgressTests-" + Guid.NewGuid().ToString("N"));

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
    public void Success_ReportsFiveStageStartsInOrder_ThenCompletedAfterTempRootRemoval()
    {
        var tempRoot = Path.Combine(_scratchRoot, "temp-progress");
        var rootExistedAtNotification = new List<bool>();
        var progress = new RecordingProgress(_ => rootExistedAtNotification.Add(Directory.Exists(tempRoot)));

        var result = WorldBuilderGeospatialImporter.Run(
            new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default),
            tempRoot,
            EditorMap.OpenPackageAsUnsaved,
            (path, bag, token) => GeneratedMapPayloadReader.Open(path, bag, null, token),
            CancellationToken.None,
            progress);

        Assert.True(result.Success, Format(result.Diagnostics));
        Assert.Equal(
            new[]
            {
                GeospatialImportProgressStage.ReadSources,
                GeospatialImportProgressStage.GenerateChunks,
                GeospatialImportProgressStage.WritePayload,
                GeospatialImportProgressStage.Convert,
                GeospatialImportProgressStage.OpenPackage,
            }.Select(stage => new GeospatialImportProgress(stage, GeospatialImportProgressKind.StageStarted)),
            progress.Notifications.Take(5));

        var completed = Assert.Single(progress.Notifications.Skip(5));
        Assert.Equal(new GeospatialImportProgress(null, GeospatialImportProgressKind.Completed), completed);

        Assert.Equal(6, rootExistedAtNotification.Count);
        Assert.All(rootExistedAtNotification.Take(5), existed => Assert.True(existed));
        Assert.False(rootExistedAtNotification[5]);
    }

    [Fact]
    public void NullProgress_AndDefaultToken_BehaveAsBefore()
    {
        var defaultOverload = WorldBuilderGeospatialImporter.Run(new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default));
        var explicitOverload = WorldBuilderGeospatialImporter.Run(
            new(_fixture.ManifestPath, "WbImport", TestTextureMap.Default), CancellationToken.None, null);

        Assert.True(defaultOverload.Success, Format(defaultOverload.Diagnostics));
        Assert.True(explicitOverload.Success, Format(explicitOverload.Diagnostics));
        Assert.NotNull(defaultOverload.Document);
        Assert.NotNull(explicitOverload.Document);
        MapEquality.AssertSameMap(defaultOverload.Document, explicitOverload.Document);
        Assert.Equal(defaultOverload.Limitations, explicitOverload.Limitations);
        Assert.Equal(
            defaultOverload.Document.PackageContext!.Identity,
            explicitOverload.Document.PackageContext!.Identity);
    }

    [Fact]
    public void Success_WithCleanupFailure_PostsNoTerminalNotification_KeepsDocument()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var tempRoot = Path.Combine(_scratchRoot, "temp-cleanup");
        var progress = new RecordingProgress();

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
                },
                (path, bag, token) => GeneratedMapPayloadReader.Open(path, bag, null, token),
                CancellationToken.None,
                progress);

            Assert.True(result.Success, Format(result.Diagnostics));
            Assert.NotNull(result.Document);
            Assert.False(result.TempDirectoriesRemoved);
            Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Stage == GeospatialImportStage.Cleanup);
            Assert.Equal(5, progress.Notifications.Count);
            Assert.All(
                progress.Notifications,
                value => Assert.Equal(GeospatialImportProgressKind.StageStarted, value.Kind));
        }
        finally
        {
            RestoreDirectoryPermissions(tempRoot);
        }
    }

    private static string Format(IReadOnlyList<GeospatialImportDiagnostic> diagnostics) =>
        string.Join(Environment.NewLine, diagnostics.Select(diagnostic => diagnostic.ToString()));

    private static string Format(IReadOnlyList<GeoDiagnostic> diagnostics) =>
        string.Join(Environment.NewLine, diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}"));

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
}
