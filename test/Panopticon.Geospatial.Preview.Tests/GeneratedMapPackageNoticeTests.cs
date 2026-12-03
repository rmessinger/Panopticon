using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Manifest;
using Xunit;
using GeneratedFeature = Panopticon.Geospatial.Features.GeneratedFeature;

namespace Panopticon.Geospatial.Preview.Tests;

/// <summary>
/// Proves the converter's structural notices: the stable-ID-bearing diagnostics carry
/// their source stable IDs as data (never extracted from message text), Notices stays
/// index-aligned with Diagnostics on success and on failure, and the notice record copies
/// its ID list and rejects an empty code or message.
/// </summary>
public sealed class GeneratedMapPackageNoticeTests
{
    [Fact]
    public void Notice_CopiesSourceStableIds_TreatsNullAsEmpty_AndRejectsEmptyCodeOrMessage()
    {
        var ids = new List<string> { "plaza/vectors/plaza#0", "road/vectors/road#0" };
        var notice = new GeneratedMapPackageNotice(GeneratedMapPackageDiagnosticCodes.StableIdDeduplicated, "message", ids);

        ids.Clear();
        Assert.Equal(new[] { "plaza/vectors/plaza#0", "road/vectors/road#0" }, notice.SourceStableIds);

        Assert.Empty(new GeneratedMapPackageNotice(GeneratedMapPackageDiagnosticCodes.BuildingGenerated, "no ids").SourceStableIds);
        Assert.Empty(new GeneratedMapPackageNotice(GeneratedMapPackageDiagnosticCodes.BuildingGenerated, "null ids", null).SourceStableIds);

        Assert.Throws<ArgumentException>(() => new GeneratedMapPackageNotice(string.Empty, "message"));
        Assert.Throws<ArgumentException>(() => new GeneratedMapPackageNotice(GeneratedMapPackageDiagnosticCodes.StableIdDeduplicated, string.Empty));
    }

    /// <summary>
    /// The overlapping-mappings case: one passability rule staged twice (same stable ID,
    /// different rule indices) succeeds through the same-part dedupe, and the GEO-PKG-008
    /// notice carries the stable ID structurally in step with its diagnostic text.
    /// </summary>
    [Fact]
    public void OverlappingPassabilityMapping_CarriesTheStableIdOnTheDedupeNotice()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var features = new[]
        {
            PreviewPayloadFixture.MaskRegion(GeneratedFeatureKind.Passability, "plaza", "vectors/plaza#0", flag: true, ruleIndex: 0),
            PreviewPayloadFixture.MaskRegion(GeneratedFeatureKind.Passability, "plaza", "vectors/plaza#0", flag: true, ruleIndex: 1),
        }.ToList();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: features);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, "notice-overlap", target, PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var deduplicated = Assert.Single(
            result.Notices,
            notice => notice.Code == GeneratedMapPackageDiagnosticCodes.StableIdDeduplicated);
        Assert.Equal(new[] { "plaza/vectors/plaza#0" }, deduplicated.SourceStableIds);
        Assert.Equal(
            "StableId 'plaza/vectors/plaza#0' was emitted by 2 further features of the same source part; only the first provenance entry was kept.",
            deduplicated.Message);
        AssertDiagnosticsAligned(result);
    }

    /// <summary>
    /// Bridge rules exercise the two list-shaped notice producers: the skipped matched
    /// features carry their stable IDs in message order, and the ignored duplicate
    /// emission carries the bridged identity, deduplicated.
    /// </summary>
    [Fact]
    public void BridgeRules_CarrySkippedAndDuplicateStableIdsInMessageOrder()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var polygon = new GeoPolygon(new GeoRing(
        [
            new GeoPosition(new Vector2d(300d, 300d)),
            new GeoPosition(new Vector2d(400d, 300d)),
            new GeoPosition(new Vector2d(400d, 400d)),
            new GeoPosition(new Vector2d(300d, 400d)),
            new GeoPosition(new Vector2d(300d, 300d)),
        ]));
        var features = new[]
        {
            PreviewPayloadFixture.Annotation("bridge-a", BridgeLine(200d, 640d, 900d, 640d)),
            PreviewPayloadFixture.Annotation("bridge-a", BridgeLine(200d, 640d, 900d, 640d)),
            PreviewPayloadFixture.Annotation("bridge-pad", polygon),
            PreviewPayloadFixture.Annotation("bridge-tail", BridgeLine(300d, 640d, 400d, 640d, 500d, 640d)),
        }.ToList();
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: features);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(
            reader, "notice-bridge", target, PreviewPayloadFixture.DefaultTextureMap(), bridgeRules: [new BridgeRule("vectors")]);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Contains("bridge-pad/vectors/bridge-pad#0 (GeoPolygon geometry)", StringComparison.Ordinal));
        Assert.Contains(
            result.Diagnostics,
            diagnostic => diagnostic.Contains("bridge-tail/vectors/bridge-tail#0 (3-point line)", StringComparison.Ordinal));

        var skipped = Assert.Single(
            result.Notices,
            notice => notice.Code == GeneratedMapPackageDiagnosticCodes.BridgeFeaturesSkipped);
        Assert.Equal(
            new[] { "bridge-pad/vectors/bridge-pad#0", "bridge-tail/vectors/bridge-tail#0" },
            skipped.SourceStableIds);

        var duplicates = Assert.Single(
            result.Notices,
            notice => notice.Code == GeneratedMapPackageDiagnosticCodes.BridgeDuplicatesIgnored);
        Assert.Equal(new[] { "bridge-a/vectors/bridge-a#0" }, duplicates.SourceStableIds);
        AssertDiagnosticsAligned(result);
    }

    /// <summary>
    /// A plain conversion keeps Notices index-aligned with Diagnostics, and a conversion
    /// with nothing to report (on-grid heights, no feature findings) carries both empty.
    /// </summary>
    [Fact]
    public void PlainConversion_NoticesStayAlignedWithDiagnostics_AndBothAreEmptyWithoutFindings()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);

        var result = GeneratedMapPackageConverter.Convert(reader, "notice-plain", Path.Combine(scratch.Root, "package"), PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.NotEmpty(result.Diagnostics);
        AssertDiagnosticsAligned(result);

        using var onGridScratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(onGridScratch.Root, heightOverride: (_, _) => 1000f);
        using var onGridReader = PreviewPayloadFixture.OpenPayload(onGridScratch.Root);

        var onGridResult = GeneratedMapPackageConverter.Convert(onGridReader, "notice-empty", Path.Combine(onGridScratch.Root, "package"), PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(onGridResult.Success, string.Join("; ", onGridResult.Diagnostics));
        Assert.Empty(onGridResult.Diagnostics);
        Assert.Empty(onGridResult.Notices);
    }

    /// <summary>A failed conversion still reports Notices aligned with Diagnostics.</summary>
    [Fact]
    public void FailedConversion_NoticesStayAlignedWithDiagnostics()
    {
        // Plain-string producer: the height-quantization failure is wrapped with empty IDs.
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        PreviewPayloadFixture.CreatePayload(scratch.Root, heightOverride: (_, _) => 99999f);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);

        var failed = GeneratedMapPackageConverter.Convert(reader, "notice-failed", Path.Combine(scratch.Root, "package"), PreviewPayloadFixture.DefaultTextureMap());

        Assert.False(failed.Success);
        var heightNotice = Assert.Single(failed.Notices);
        Assert.Equal(GeneratedMapPackageDiagnosticCodes.HeightQuantization, heightNotice.Code);
        Assert.Empty(heightNotice.SourceStableIds);
        AssertDiagnosticsAligned(failed);

        // Notice producer: the vector conflict carries the conflicting stable ID.
        using var conflictScratch = new PreviewPayloadFixture.ScratchRoot();
        var features = new[]
        {
            PreviewPayloadFixture.AnnotationLine(),
            PreviewPayloadFixture.Annotation(
                "note-0",
                new GeoLineString(
                [
                    new GeoPosition(new Vector2d(500000d, 6000000d)),
                    new GeoPosition(new Vector2d(500020d, 6000020d)),
                ])),
        }.ToList();
        PreviewPayloadFixture.CreatePayload(conflictScratch.Root, features: features);
        using var conflictReader = PreviewPayloadFixture.OpenPayload(conflictScratch.Root);

        var conflicted = GeneratedMapPackageConverter.Convert(conflictReader, "notice-conflict", Path.Combine(conflictScratch.Root, "package"), PreviewPayloadFixture.DefaultTextureMap());

        Assert.False(conflicted.Success);
        var conflictNotice = Assert.Single(conflicted.Notices);
        Assert.Equal(GeneratedMapPackageDiagnosticCodes.VectorFeatureConflict, conflictNotice.Code);
        Assert.Equal(new[] { "note-0/vectors/note-0#0" }, conflictNotice.SourceStableIds);
        AssertDiagnosticsAligned(conflicted);
    }

    private static void AssertDiagnosticsAligned(GeneratedMapPackageResult result)
    {
        Assert.Equal(result.Diagnostics.Count, result.Notices.Count);

        for (var index = 0; index < result.Notices.Count; index++)
        {
            Assert.Equal($"{result.Notices[index].Code}: {result.Notices[index].Message}", result.Diagnostics[index]);
        }
    }

    private static GeoLineString BridgeLine(params double[] coordinates)
    {
        var positions = new List<GeoPosition>();

        for (var index = 0; index + 1 < coordinates.Length; index += 2)
        {
            positions.Add(new GeoPosition(new Vector2d(coordinates[index], coordinates[index + 1])));
        }

        return new GeoLineString(positions);
    }
}
