using System;
using System.Collections.Generic;
using System.IO;
using Panopticon.Benchmarks.Simulation;
using Panopticon.Geospatial;
using Panopticon.Geospatial.Preview;
using Panopticon.Tests.Tools.GeoImport;
using Panopticon.Tools.WorldBuilder.GeospatialImport;

namespace Panopticon.Tests.Benchmarks;

/// <summary>
/// Install-free B4b test project: one synthetic <see cref="Card24ProofFixture"/> project plus the
/// texture map and the plans and options the consumer benchmark tests run against. Dispose removes
/// the fixture root.
/// </summary>
internal sealed class B4bImportTestProject : IDisposable
{
    private readonly Card24ProofFixture _fixture;

    private B4bImportTestProject(Card24ProofFixture fixture, PreviewTextureMap textureMap)
    {
        _fixture = fixture;
        TextureMap = textureMap;
    }

    public PreviewTextureMap TextureMap { get; }

    public string ManifestPath => _fixture.ManifestPath;

    public string MissingManifestPath => Path.Combine(_fixture.Root, "missing", "manifest.json");

    public WorldBuilderGeospatialImportOptions Options => new(ManifestPath, "b4b-smoke", TextureMap, null);

    public static B4bImportTestProject Create()
    {
        var fixture = Card24ProofFixture.Create();

        try
        {
            var textureMap = PreviewTextureMap.FromJson(
                File.ReadAllText(fixture.TexturesJsonPath),
                new FixedTerrainTextureCatalog(["GrassType1", "AsphaltType1"]),
                new GeoDiagnosticBag())
                ?? throw new InvalidOperationException("The synthetic textures.json did not parse into a texture map.");

            return new B4bImportTestProject(fixture, textureMap);
        }
        catch
        {
            fixture.Dispose();
            throw;
        }
    }

    public B4bConsumerPlan Plan(int repeats = 3)
    {
        return new B4bConsumerPlan(ManifestPath, MapName: "b4b-smoke", TextureMap: TextureMap, Repeats: repeats);
    }

    public B4bConsumerPlan FailedPlan(int repeats = 3)
    {
        return new B4bConsumerPlan(MissingManifestPath, Repeats: repeats);
    }

    public void Dispose()
    {
        _fixture.Dispose();
    }

    private sealed class FixedTerrainTextureCatalog(IReadOnlyCollection<string> names) : ITerrainTextureCatalog
    {
        public IReadOnlyCollection<string> TerrainTextureNames { get; } = names;
    }
}
