using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Data.Map;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Features;
using Panopticon.Geospatial.Interchange;
using Panopticon.Geospatial.Manifest;
using Xunit;
using GeneratedFeature = Panopticon.Geospatial.Features.GeneratedFeature;

namespace Panopticon.Geospatial.Preview.Tests;

/// <summary>
/// Road line-end flags: each line's free ends carry <see cref="RoadType.EndCap"/> so the runtime
/// can cap them. Flags are per line; junction joins are left to the runtime.
/// </summary>
public sealed class GeneratedMapPackageRoadEndCapTests
{
    private const string MapName = "road-endcap-map";
    private const string Template = "TwoLaneDarkDotted";
    private const string SourceId = "roads";

    private const uint StartCap = (uint)(RoadType.Start | RoadType.EndCap);
    private const uint EndCap = (uint)(RoadType.End | RoadType.EndCap);
    private const uint Plain = (uint)RoadType.Start;
    private const uint PlainEnd = (uint)RoadType.End;

    // Pinned from the pre-change converter (road-free payload, no road rules).
    private static readonly string[] PinnedPackageFiles =
    [
        "layers/baseline-masks_0_0.bin 4cca5cd8fbb1f32707c9c4e1c79bdc45f6d06003831e888b5b3fb15c9e88ca4e",
        "layers/baseline-masks_0_1.bin 4cca5cd8fbb1f32707c9c4e1c79bdc45f6d06003831e888b5b3fb15c9e88ca4e",
        "layers/baseline-masks_1_0.bin 4cca5cd8fbb1f32707c9c4e1c79bdc45f6d06003831e888b5b3fb15c9e88ca4e",
        "layers/baseline-masks_1_1.bin 4cca5cd8fbb1f32707c9c4e1c79bdc45f6d06003831e888b5b3fb15c9e88ca4e",
        "layers/heights_0_0.bin 3329a7ffa57c8a14d8af6d37e7cf62889cc4d8ceb4fb3be13b61a4b0836189bc",
        "layers/heights_0_1.bin 89f687c23f3d5a00e81bd103c30c26ecd495e54a92ff1eae46c2a174587c9713",
        "layers/heights_1_0.bin b488e99962166bf6b559c9d4c045d8efa3dd76edd4721ad74d4474c8421be8ec",
        "layers/heights_1_1.bin 9bbc66ffbbc71e6e2d2597d464bfcba827914dcf68dd730d5217765dd19c23fd",
        "layers/masks_0_0.bin 1a51d524260e5635430fd1bbf4e915717907ab378542751f6139354ea1d3308f",
        "layers/masks_0_1.bin 1a51d524260e5635430fd1bbf4e915717907ab378542751f6139354ea1d3308f",
        "layers/masks_1_0.bin ae470a8f9689b713b50b89a6d0cce73f48e346e250d51f1aa2eb960ecae749fe",
        "layers/masks_1_1.bin ae470a8f9689b713b50b89a6d0cce73f48e346e250d51f1aa2eb960ecae749fe",
        "layers/materials_0_0.bin 2186649ebec476503409b61db76ccf940745af82ee0682f1a39f6b54e6e7421b",
        "layers/materials_0_1.bin 2186649ebec476503409b61db76ccf940745af82ee0682f1a39f6b54e6e7421b",
        "layers/materials_1_0.bin a8f5751a071b6c55fc237456dbf244273b41017147da7ad438a272271e028169",
        "layers/materials_1_1.bin a8f5751a071b6c55fc237456dbf244273b41017147da7ad438a272271e028169",
        "manifest.json af2c95875f602f1bad282d613a5b9fead7a749c73096f2aac53985d8b27c36cf",
        "retained/BlendTileData.bin a4cbf03b315c12681ae122a92aca84c55cfdd4ec55dc860569c6c3c992cba3df",
        "retained/GlobalLighting.bin 6b9029419d9f029ddaa86f9381c33551e781b8862cb352eae1d8603d18f50b96",
        "retained/WaypointsList.bin bd758ffecc24f7f14c730ce84954e1f78ccdaec07ba7758ff7309df92377b302",
        "vectors/vector-features.json f452089f5ae87ee56e462bc005f578f9659784c19673beca36f1350d0a709b51",
    ];

    [Fact]
    public void SingleSegmentLine_FlagsBothEnds()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var features = new List<GeneratedFeature> { RoadLine("road-solo", 0d, 0d, 100d, 0d) };

        var objects = ConvertRoads(scratch, features, new[] { new RoadRule(SourceId, Template) });

        Assert.Equal(2, objects.Count);
        Assert.Equal(StartCap, objects[0].RoadType);
        Assert.Equal(EndCap, objects[1].RoadType);
    }

    [Fact]
    public void ThreeSegmentLine_FlagsOnlyFirstStartAndLastEnd()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var features = new List<GeneratedFeature> { RoadLine("road-chain", 0d, 0d, 100d, 0d, 200d, 0d, 300d, 0d) };

        var objects = ConvertRoads(scratch, features, new[] { new RoadRule(SourceId, Template) });

        Assert.Equal(6, objects.Count);
        Assert.Equal(
            new[] { StartCap, PlainEnd, Plain, PlainEnd, Plain, EndCap },
            objects.Select(placed => placed.RoadType).ToArray());
    }

    [Fact]
    public void LinesSharingAVertex_FlagOnlyTheirOwnEnds()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var features = new List<GeneratedFeature>
        {
            RoadLine("road-a", 0d, 0d, 100d, 0d),
            RoadLine("road-b", 100d, 0d, 200d, 0d, 300d, 0d),
        };

        var objects = ConvertRoads(scratch, features, new[] { new RoadRule(SourceId, Template) });

        Assert.Equal(
            new[] { StartCap, EndCap, StartCap, PlainEnd, Plain, EndCap },
            objects.Select(placed => placed.RoadType).ToArray());
    }

    [Fact]
    public void WidthScaleLine_KeepsPropertySetApartFromRoadType()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var features = new List<GeneratedFeature> { ScaledRoadLine("road-scaled", "0.5", 0d, 0d, 100d, 0d) };
        var rules = new[] { new RoadRule(SourceId, Template, WidthScaleAttribute: "scale") };

        var objects = ConvertRoads(scratch, features, rules);

        Assert.Equal(2, objects.Count);
        Assert.Equal(StartCap, objects[0].RoadType);
        Assert.Equal(EndCap, objects[1].RoadType);
        foreach (var placed in objects)
        {
            var property = Assert.Single(placed.LegacyProperties);
            Assert.Equal(Panopticon.Terrain.Roads.RoadTemplate.GeneratedWidthScaleKey, property.Key);
            Assert.Equal(new MapPropertyValue.RealValue(0.5f), property.Value);
        }
    }

    [Fact]
    public void PackageWithoutRoadRules_IsByteIdenticalToThePreChangeBaseline()
    {
        using var scratch = new PreviewPayloadFixture.ScratchRoot();
        var features = new List<GeneratedFeature> { RoadLine("unruled-line", 0d, 0d, 100d, 0d, 200d, 0d) };
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: features);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap());

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        Assert.Empty(new PackageReader(target).Read().Objects?.Objects ?? []);
        Assert.Equal(PinnedPackageFiles, PackageListing(target));
    }

    private static IReadOnlyList<PlacedObject> ConvertRoads(
        PreviewPayloadFixture.ScratchRoot scratch,
        List<GeneratedFeature> features,
        IReadOnlyList<RoadRule> rules)
    {
        PreviewPayloadFixture.CreatePayload(scratch.Root, features: features);
        using var reader = PreviewPayloadFixture.OpenPayload(scratch.Root);
        var target = Path.Combine(scratch.Root, "package");

        var result = GeneratedMapPackageConverter.Convert(reader, MapName, target, PreviewPayloadFixture.DefaultTextureMap(), roadRules: rules);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        return new PackageReader(target).Read().Objects!.Objects;
    }

    private static GeneratedFeature RoadLine(string featureId, params double[] coordinates) =>
        RoadLineWithAttributes(featureId, null, coordinates);

    private static GeneratedFeature ScaledRoadLine(string featureId, string scale, params double[] coordinates) =>
        RoadLineWithAttributes(featureId, new Dictionary<string, string>(StringComparer.Ordinal) { ["scale"] = scale }, coordinates);

    private static GeneratedFeature RoadLineWithAttributes(string featureId, IReadOnlyDictionary<string, string>? attributes, double[] coordinates) =>
        new(
            GeneratedFeatureKind.Annotation,
            Line(coordinates),
            SourceId,
            featureId,
            featureId + "#0",
            0,
            attributes);

    private static GeoLineString Line(params double[] coordinates)
    {
        var positions = new List<GeoPosition>();

        for (var index = 0; index + 1 < coordinates.Length; index += 2)
        {
            positions.Add(new GeoPosition(new Vector2d(coordinates[index], coordinates[index + 1])));
        }

        return new GeoLineString(positions);
    }

    private static string[] PackageListing(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .OrderBy(relative => relative, StringComparer.Ordinal)
            .Select(relative => relative + " " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(root, relative)))).ToLowerInvariant())
            .ToArray();
}
