#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Pipeline;
using Xunit;

namespace Panopticon.Geospatial.Tests.Pipeline;

/// <summary>
/// Proves the importer's progress overload: stage-start notifications are posted
/// synchronously in order before each stage's work, a cancellation entered at a
/// notification propagates without publishing the payload, a throwing progress
/// implementation propagates, and the two-argument overload is unchanged.
/// </summary>
public sealed class GeospatialImporterProgressTests : IDisposable
{
    private readonly ImportProjectFixture _project = ImportProjectFixture.Create();

    public void Dispose()
    {
        _project.Dispose();
    }

    [Fact]
    public void Run_WithProgress_ReportsThreeStageStartsInOrder_AndPublishes()
    {
        var output = _project.OutputPath();
        var progress = new RecordingProgress<GeoImportProgress>();

        var result = GeospatialImporter.Run(_project.ManifestPath, output, new GeoImportOptions(), CancellationToken.None, progress);

        Assert.True(result.Success, Format(result.Diagnostics));
        Assert.Equal(output, result.PayloadPath);
        Assert.True(Directory.Exists(output));
        Assert.Equal(
            new[] { GeoImportProgress.ReadSources, GeoImportProgress.GenerateChunks, GeoImportProgress.WritePayload },
            progress.Notifications);
    }

    [Fact]
    public void Cancel_At_ReadSources_ThrowsOperationCanceled_PublishesNothing()
    {
        var output = _project.OutputPath();
        using var source = new CancellationTokenSource();
        var progress = new RecordingProgress<GeoImportProgress>(value =>
        {
            if (value == GeoImportProgress.ReadSources)
            {
                source.Cancel();
            }
        });

        Assert.ThrowsAny<OperationCanceledException>(
            () => GeospatialImporter.Run(_project.ManifestPath, output, new GeoImportOptions(), source.Token, progress));

        Assert.False(Directory.Exists(output));
        Assert.Equal(new[] { GeoImportProgress.ReadSources }, progress.Notifications);
    }

    [Fact]
    public void Cancel_At_GenerateChunks_ThrowsOperationCanceled_PublishesNothing()
    {
        var output = _project.OutputPath();
        using var source = new CancellationTokenSource();
        var progress = new RecordingProgress<GeoImportProgress>(value =>
        {
            if (value == GeoImportProgress.GenerateChunks)
            {
                source.Cancel();
            }
        });

        Assert.ThrowsAny<OperationCanceledException>(
            () => GeospatialImporter.Run(_project.ManifestPath, output, new GeoImportOptions(), source.Token, progress));

        Assert.False(Directory.Exists(output));
        Assert.Equal(
            new[] { GeoImportProgress.ReadSources, GeoImportProgress.GenerateChunks },
            progress.Notifications);
    }

    [Fact]
    public void Cancel_At_WritePayload_ThrowsOperationCanceled_PublishesNothing()
    {
        var output = _project.OutputPath();
        using var source = new CancellationTokenSource();
        var progress = new RecordingProgress<GeoImportProgress>(value =>
        {
            if (value == GeoImportProgress.WritePayload)
            {
                source.Cancel();
            }
        });

        Assert.ThrowsAny<OperationCanceledException>(
            () => GeospatialImporter.Run(_project.ManifestPath, output, new GeoImportOptions(), source.Token, progress));

        Assert.False(Directory.Exists(output));
        Assert.Equal(
            new[] { GeoImportProgress.ReadSources, GeoImportProgress.GenerateChunks, GeoImportProgress.WritePayload },
            progress.Notifications);
    }

    [Fact]
    public void PreCancelledToken_ReportsReadSources_ThenThrows()
    {
        var output = _project.OutputPath();
        using var source = new CancellationTokenSource();
        source.Cancel();
        var progress = new RecordingProgress<GeoImportProgress>();

        Assert.ThrowsAny<OperationCanceledException>(
            () => GeospatialImporter.Run(_project.ManifestPath, output, new GeoImportOptions(), source.Token, progress));

        Assert.Equal(new[] { GeoImportProgress.ReadSources }, progress.Notifications);
    }

    [Fact]
    public void ThrowingProgress_Propagates_AndPublishesNothing()
    {
        var output = _project.OutputPath();

        Assert.Throws<InvalidOperationException>(
            () => GeospatialImporter.Run(_project.ManifestPath, output, new GeoImportOptions(), CancellationToken.None, new ThrowingProgress()));

        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void TwoArgumentOverload_StillPublishes()
    {
        var output = _project.OutputPath();

        var result = GeospatialImporter.Run(_project.ManifestPath, output);

        Assert.True(result.Success, Format(result.Diagnostics));
        Assert.Equal(output, result.PayloadPath);
        Assert.True(Directory.Exists(output));
    }

    private static string Format(IReadOnlyList<GeoDiagnostic> diagnostics) =>
        string.Join(Environment.NewLine, diagnostics.Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}"));

    /// <summary>Records every notification in order; the optional hook runs synchronously inside Report.</summary>
    private sealed class RecordingProgress<T>(Action<T>? onReport = null) : IProgress<T>
    {
        public List<T> Notifications { get; } = [];

        public void Report(T value)
        {
            Notifications.Add(value);
            onReport?.Invoke(value);
        }
    }

    private sealed class ThrowingProgress : IProgress<GeoImportProgress>
    {
        public void Report(GeoImportProgress value)
        {
            throw new InvalidOperationException("The progress consumer failed.");
        }
    }
}
