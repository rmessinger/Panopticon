using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Generation;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Payload.Models;
using Xunit;

namespace Panopticon.Geospatial.Preview.Tests;

/// <summary>
/// Proves the converter's token contract: a live token produces byte-identical output, a
/// pre-cancelled token is observed before metadata is read, and a cancellation entered
/// inside the chunk loop through a reader decorator propagates without writing a package.
/// </summary>
public sealed class GeneratedMapPackageConverterCancellationTests : IDisposable
{
    private const string MapName = "cancel-parity";

    private readonly PreviewPayloadFixture.ScratchRoot _scratch = new();

    public void Dispose()
    {
        _scratch.Dispose();
    }

    [Fact]
    public void Uncancelled_TokenOverload_IsByteIdenticalToDefaultTokenConversion()
    {
        var payloadA = Path.Combine(_scratch.Root, "payload-a");
        var payloadB = Path.Combine(_scratch.Root, "payload-b");
        PreviewPayloadFixture.CreatePayload(payloadA);
        PreviewPayloadFixture.CreatePayload(payloadB);
        var targetA = Path.Combine(_scratch.Root, "package-a");
        var targetB = Path.Combine(_scratch.Root, "package-b");
        var textureMap = PreviewPayloadFixture.DefaultTextureMap();

        using var readerA = PreviewPayloadFixture.OpenPayload(payloadA);
        using var readerB = PreviewPayloadFixture.OpenPayload(payloadB);

        var defaultToken = GeneratedMapPackageConverter.Convert(readerA, MapName, targetA, textureMap);
        var liveToken = GeneratedMapPackageConverter.Convert(
            readerB, MapName, targetB, textureMap, null, null, new CancellationTokenSource().Token);

        Assert.True(defaultToken.Success, string.Join("; ", defaultToken.Diagnostics));
        Assert.True(liveToken.Success, string.Join("; ", liveToken.Diagnostics));

        var hashesA = PackageHashes(targetA);
        var hashesB = PackageHashes(targetB);
        Assert.NotEmpty(hashesA);
        Assert.Equal(
            hashesA.Keys.OrderBy(key => key, StringComparer.Ordinal),
            hashesB.Keys.OrderBy(key => key, StringComparer.Ordinal));

        foreach (var (relativePath, hash) in hashesA)
        {
            Assert.Equal(hash, hashesB[relativePath]);
        }
    }

    [Fact]
    public void PreCancelledToken_ThrowsBeforeReadingMetadata()
    {
        var payload = Path.Combine(_scratch.Root, "payload-metadata");
        PreviewPayloadFixture.CreatePayload(payload);
        using var inner = PreviewPayloadFixture.OpenPayload(payload);
        using var reader = new CancellingReader(inner, throwOnMetadata: true);
        using var source = new CancellationTokenSource();
        source.Cancel();
        var target = Path.Combine(_scratch.Root, "package-metadata");

        Assert.ThrowsAny<OperationCanceledException>(
            () => GeneratedMapPackageConverter.Convert(
                reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap(), null, null, source.Token));

        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public void Cancel_InsideChunkLoop_ThrowsOperationCanceled_WritesNoPackage()
    {
        var payload = Path.Combine(_scratch.Root, "payload-chunks");
        PreviewPayloadFixture.CreatePayload(payload);
        using var inner = PreviewPayloadFixture.OpenPayload(payload);
        using var source = new CancellationTokenSource();
        using var reader = new CancellingReader(inner, source, cancelOnReadTerrainCall: 2);
        var target = Path.Combine(_scratch.Root, "package-chunks");

        Assert.ThrowsAny<OperationCanceledException>(
            () => GeneratedMapPackageConverter.Convert(
                reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap(), null, null, source.Token));

        Assert.False(Directory.Exists(target));
    }

    /// <summary>SHA-256 of every file in the package keyed by its forward-slash relative path.</summary>
    private static Dictionary<string, string> PackageHashes(string packageRoot)
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var file in Directory.EnumerateFiles(packageRoot, "*", SearchOption.AllDirectories))
        {
            hashes.Add(
                Path.GetRelativePath(packageRoot, file).Replace('\\', '/'),
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant());
        }

        return hashes;
    }

    /// <summary>
    /// Reader decorator: cancels the source before forwarding the Nth ReadTerrain call, or
    /// fails the Metadata access so the test can prove the token check precedes it.
    /// </summary>
    private sealed class CancellingReader(
        IGeneratedMapPayloadReader inner,
        CancellationTokenSource? cancellationSource = null,
        int cancelOnReadTerrainCall = 0,
        bool throwOnMetadata = false) : IGeneratedMapPayloadReader
    {
        private int _readTerrainCalls;

        public GeneratedMapPayloadMetadata Metadata
        {
            get
            {
                if (throwOnMetadata)
                {
                    throw new InvalidOperationException("Metadata was read before the cancellation check.");
                }

                return inner.Metadata;
            }
        }

        public GeneratedMapPayloadReport Report => inner.Report;

        public TerrainChunk? ReadTerrain(int chunkX, int chunkY, GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default)
        {
            CountAndCancel();
            return inner.ReadTerrain(chunkX, chunkY, diagnostics, cancellationToken);
        }

        public MaterialChunk? ReadMaterial(int chunkX, int chunkY, GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
            inner.ReadMaterial(chunkX, chunkY, diagnostics, cancellationToken);

        public TerrainMaskChunk? ReadMask(int chunkX, int chunkY, GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
            inner.ReadMask(chunkX, chunkY, diagnostics, cancellationToken);

        public ImageryChunk? ReadImagery(int chunkX, int chunkY, GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
            inner.ReadImagery(chunkX, chunkY, diagnostics, cancellationToken);

        public bool TrySampleHeight(double gameX, double gameY, out double gameZ, GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
            inner.TrySampleHeight(gameX, gameY, out gameZ, diagnostics, cancellationToken);

        public bool TrySampleImagery(double gameX, double gameY, out RgbaValue value, GeoDiagnosticBag diagnostics, CancellationToken cancellationToken = default) =>
            inner.TrySampleImagery(gameX, gameY, out value, diagnostics, cancellationToken);

        public void Dispose()
        {
            inner.Dispose();
        }

        private void CountAndCancel()
        {
            _readTerrainCalls++;

            if (_readTerrainCalls == cancelOnReadTerrainCall)
            {
                cancellationSource!.Cancel();
            }
        }
    }
}
