using System;
using System.IO;
using System.Linq;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Payload;
using Panopticon.Geospatial.Pipeline;
using Panopticon.Geospatial.Preview;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Reference proof for the synthetic import project fixture: the staged import succeeds, the
/// payload-to-package conversion succeeds, and the reloaded package carries every
/// generated-only member on disk and in the model: chunk materials, masks, and imagery, the
/// geospatial transform, the nodata policy, the blend palette, the vector layer, and the
/// building layer. Runs without a Generals installation.
/// </summary>
public sealed class GeneratedImportProjectFixtureTests
{
    [Fact]
    public void ReferencePackage_CarriesEveryGeneratedMember()
    {
        using var fixture = GeneratedImportProjectFixture.Create();
        var scratchRoot = Path.Combine(
            Path.GetTempPath(),
            "wb-geospatial-import-tests",
            "scratch-" + Guid.NewGuid().ToString("N"));

        try
        {
            var payloadDir = Path.Combine(scratchRoot, "payload");
            var import = GeospatialImporter.Run(fixture.ManifestPath, payloadDir);

            Assert.True(
                import.Success,
                string.Join(Environment.NewLine, import.Diagnostics.Select(d => $"{d.Code}: {d.Message}")));

            GeneratedMapPackageResult conversion;
            var openBag = new GeoDiagnosticBag();

            // Every palette entry needs a resolvable texture binding (GEO-PKG-016), so the
            // reference conversion carries the same texture map the bridge requires.
            var textureMap = PreviewTextureMap.FromJson(
                """{"grass":"GrassType1","paved":"AsphaltType1"}""",
                new FixedTerrainTextureCatalog(["GrassType1", "AsphaltType1"]),
                new GeoDiagnosticBag());
            Assert.NotNull(textureMap);

            using (var reader = GeneratedMapPayloadReader.Open(payloadDir, openBag))
            {
                Assert.NotNull(reader);
                conversion = GeneratedMapPackageConverter.Convert(
                    reader,
                    "WbImport",
                    Path.Combine(scratchRoot, "reference-package"),
                    textureMap,
                    null);
            }

            Assert.True(conversion.Success, string.Join(Environment.NewLine, conversion.Diagnostics));

            var referencePackage = conversion.PackageRoot;
            Assert.NotNull(referencePackage);

            var package = new PackageReader(referencePackage).Read();

            Assert.Equal(4, package.Layout.Chunks.Count);

            foreach (var chunk in package.Layout.Chunks)
            {
                var materials = chunk.Materials;
                var masks = chunk.Masks;
                var imagery = chunk.Imagery;
                Assert.NotNull(materials);
                Assert.NotNull(masks);
                Assert.NotNull(imagery);
                Assert.Equal(imagery.Width * imagery.Height * 4, imagery.Rgba.Count);
            }

            Assert.NotNull(package.Layout.GeospatialTransform);

            // Pins the policy GeneratedMapPackageConverter.BuildLayout writes, not an unset default.
            Assert.Equal(MapNodataPolicy.Fail, package.Layout.NodataPolicy);

            var blend = package.Blend;
            Assert.NotNull(blend);
            Assert.NotEmpty(blend.Palette);

            var vectorLayers = package.VectorLayers;
            Assert.NotNull(vectorLayers);
            Assert.NotEmpty(vectorLayers.Features);

            var buildings = package.Buildings;
            Assert.NotNull(buildings);
            Assert.Equal(2, buildings.Buildings.Count);
            Assert.NotEmpty(buildings.MeshChunks);

            Assert.True(File.Exists(Path.Combine(referencePackage, "manifest.json")));

            foreach (var chunk in package.Layout.Chunks)
            {
                Assert.True(File.Exists(Path.Combine(referencePackage, "layers", $"heights_{chunk.Key.Cx}_{chunk.Key.Cy}.bin")));
                Assert.True(File.Exists(Path.Combine(referencePackage, "layers", $"materials_{chunk.Key.Cx}_{chunk.Key.Cy}.bin")));
                Assert.True(File.Exists(Path.Combine(referencePackage, "layers", $"masks_{chunk.Key.Cx}_{chunk.Key.Cy}.bin")));
                Assert.True(File.Exists(Path.Combine(referencePackage, "layers", $"imagery_{chunk.Key.Cx}_{chunk.Key.Cy}.raw")));
            }

            Assert.True(File.Exists(Path.Combine(referencePackage, "vectors", "vector-features.json")));
            Assert.True(File.Exists(Path.Combine(referencePackage, "buildings", "buildings.json")));
            Assert.NotEmpty(Directory.GetFiles(Path.Combine(referencePackage, "buildings"), "chunk-*.bin"));
        }
        finally
        {
            Directory.Delete(scratchRoot, recursive: true);
        }
    }

    private sealed class FixedTerrainTextureCatalog(string[] names) : ITerrainTextureCatalog
    {
        public IReadOnlyCollection<string> TerrainTextureNames => names;
    }
}
