using System;
using System.IO;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

public sealed class GeoImportCaptureEvidenceTests
{
    [Fact]
    public void RequireTexturedFrame_RejectsUniformAndLowColourFrames()
    {
        Assert.Throws<InvalidDataException>(() => GeoImportCaptureEvidence.RequireTexturedFrame(Pixels(16, _ => (40, 40, 40)), "uniform"));
        Assert.Throws<InvalidDataException>(() => GeoImportCaptureEvidence.RequireTexturedFrame(Pixels(18, i => ((byte)(i % 9), (byte)(i % 9), (byte)(i % 9))), "low-colour"));
        Assert.Throws<InvalidDataException>(() => GeoImportCaptureEvidence.RequireTexturedFrame(Pixels(20, i => ((byte)(i % 10), (byte)(i % 10), (byte)(i % 10))), "ten-colour"));
        Assert.Throws<InvalidDataException>(() => GeoImportCaptureEvidence.RequireTexturedFrame(Pixels(64, i => ((byte)(i % 32), (byte)(i % 32), (byte)(i % 32))), "32-colour"));
    }

    [Fact]
    public void RequireTexturedFrame_AcceptsTexturedRgbData()
    {
        GeoImportCaptureEvidence.RequireTexturedFrame(
            Pixels(64, i => ((byte)(i * 3), (byte)(i * 7), (byte)(i * 11))),
            "textured");
    }

    [Fact]
    public void RequireTexturedFrame_AcceptsTexturedGrayscaleData()
    {
        GeoImportCaptureEvidence.RequireTexturedFrame(
            Pixels(64, i => ((byte)(i * 4), (byte)(i * 4), (byte)(i * 4))),
            "textured grayscale");
    }

    [Fact]
    public void PublicationIsDisabledByDefaultAndUniqueRunsPreserveHistoricalFiles()
    {
        var root = GeoImportCaptureEvidence.CreateRunRoot("geoimport-capture-tests");
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, "source.png");
        File.WriteAllBytes(source, [1, 2, 3]);
        var destination = Path.Combine(root, "viewer");
        Assert.False(GeoImportCaptureEvidence.PublishIfEnabled(false, source, destination, "capture-v1-run-a.png"));
        Assert.False(Directory.Exists(destination));

        Assert.True(GeoImportCaptureEvidence.PublishIfEnabled(true, source, destination, "capture-v1-run-a.png"));
        File.WriteAllBytes(source, [9, 9]);
        Assert.False(GeoImportCaptureEvidence.PublishIfEnabled(true, source, destination, "capture-v1-run-a.png"));
        Assert.True(GeoImportCaptureEvidence.PublishIfEnabled(true, source, destination, "capture-v1-run-b.png"));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(destination, "capture-v1-run-a.png")));
        Assert.Equal(new byte[] { 9, 9 }, File.ReadAllBytes(Path.Combine(destination, "capture-v1-run-b.png")));

        var missingSource = Path.Combine(root, "missing.png");
        Assert.Throws<FileNotFoundException>(
            () => GeoImportCaptureEvidence.PublishFile(missingSource, destination, "capture-v1-run-a.png"));
    }

    [Fact]
    public void CleanupDeletesWorkRootAndDoesNotMaskAnEarlierFailure()
    {
        var root = GeoImportCaptureEvidence.CreateRunRoot("geoimport-cleanup-tests");
        Directory.CreateDirectory(root);
        GeoImportCaptureEvidence.DeleteDirectoryPreservingFailure(root, null);
        Assert.False(Directory.Exists(root));

        var originalFailure = new InvalidOperationException("test failure");
        GeoImportCaptureEvidence.CleanupPreservingFailure(
            () => throw new IOException("cleanup failure"),
            originalFailure);
        Assert.Equal("test failure", originalFailure.Message);
        Assert.Throws<IOException>(
            () => GeoImportCaptureEvidence.CleanupPreservingFailure(
                () => throw new IOException("cleanup failure"),
                null));
    }

    private static byte[] Pixels(int count, Func<int, (byte Red, byte Green, byte Blue)> colorAt)
    {
        var pixels = new byte[count * 4];
        for (var index = 0; index < count; index++)
        {
            var (red, green, blue) = colorAt(index);
            pixels[index * 4] = blue;
            pixels[index * 4 + 1] = green;
            pixels[index * 4 + 2] = red;
            pixels[index * 4 + 3] = 255;
        }

        return pixels;
    }
}
