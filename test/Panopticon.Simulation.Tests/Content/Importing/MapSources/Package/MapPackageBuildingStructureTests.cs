#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources.Package;
using Xunit;

namespace Panopticon.Tests.Content.Importing.MapSources.Package;

/// <summary>WP1165: building structure codec. Document version 3 carries structure; versions 1 and 2 stay byte-identical.</summary>
public sealed class MapPackageBuildingStructureTests
{
    [Fact]
    public void StructureRoundTrips_ByStableId_ThroughSidecar()
    {
        var layer = new List<GeneratedBuilding> { BuildStructuredBuilding() };

        var sidecar = MapPackageBuildingCodec.SerializeStructureSidecar(layer)!;
        var bytes = MapPackageBuildingCodec.SerializeMetadata(layer, sidecar);
        var reloaded = MapPackageBuildingCodec.DeserializeMetadata(bytes, sidecar);

        var json = Encoding.UTF8.GetString(bytes);
        Assert.Contains("\"version\": 3", json, StringComparison.Ordinal);
        Assert.Contains("\"path\": \"buildings/structure.pbs\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"sections\"", json, StringComparison.Ordinal);
        var structure = Assert.Single(reloaded).Structure!;
        Assert.Equal(ExpectedStructure().StoreyCount, structure.StoreyCount);
        Assert.Equal(ExpectedStructure().MaterialRule, structure.MaterialRule);
        Assert.Equal(BuildingMaterialClass.ReinforcedConcrete, structure.MaterialClass);
        Assert.Equal(["part-1/0,0/0", "part-1/0,0/1", "part-1/1,0/0"], structure.Sections.Select(section => section.Id));
        Assert.Equal([BuildingSectionKind.Storey, BuildingSectionKind.Roof, BuildingSectionKind.Storey], structure.Sections.Select(section => section.Kind));
        Assert.Equal([[0, 0], [1, 0]], structure.Sections[0].MaskCells.Select(cell => new[] { cell.X, cell.Y }));
        Assert.Equal(new BuildingMeshRange(0, 0, 3), structure.Sections[0].MeshRanges.Single());
        Assert.Equal([BuildingElementKind.Foundation, BuildingElementKind.Wall, BuildingElementKind.Slab, BuildingElementKind.Roof, BuildingElementKind.Column], structure.Elements.Select(element => element.Kind));
        Assert.Null(structure.Elements[0].SectionId);
        Assert.Equal([1], structure.Elements[3].SupportedBy);
        Assert.Equal(sidecar, MapPackageBuildingCodec.SerializeStructureSidecar(reloaded));
        Assert.Equal(bytes, MapPackageBuildingCodec.SerializeMetadata(reloaded, sidecar));
    }

    [Fact]
    public void SidecarEncodesDeterministically()
    {
        var layer = new List<GeneratedBuilding> { BuildStructuredBuilding() };

        Assert.Equal(MapPackageBuildingCodec.SerializeStructureSidecar(layer), MapPackageBuildingCodec.SerializeStructureSidecar(layer));
        Assert.Equal(MapPackageBuildingStructureSidecar.Encode(layer), MapPackageBuildingCodec.SerializeStructureSidecar(layer));
    }

    [Fact]
    public void StructuredDocument_WithoutSidecar_IsRejected()
    {
        var layer = new List<GeneratedBuilding> { BuildStructuredBuilding() };
        var sidecar = MapPackageBuildingCodec.SerializeStructureSidecar(layer)!;
        var bytes = MapPackageBuildingCodec.SerializeMetadata(layer, sidecar);

        var error = Assert.Throws<FormatException>(() => MapPackageBuildingCodec.DeserializeMetadata(bytes));
        Assert.Contains("sidecar", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SidecarWithWrongDigest_IsRejected()
    {
        var layer = new List<GeneratedBuilding> { BuildStructuredBuilding() };
        var sidecar = MapPackageBuildingCodec.SerializeStructureSidecar(layer)!;
        var bytes = MapPackageBuildingCodec.SerializeMetadata(layer, sidecar);
        var tampered = (byte[])sidecar.Clone();
        tampered[^1] ^= 0xFF;

        var error = Assert.Throws<FormatException>(() => MapPackageBuildingCodec.DeserializeMetadata(bytes, tampered));
        Assert.Contains("SHA-256", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SidecarWithBadMagic_IsRejectedAfterDigestMatches()
    {
        var layer = new List<GeneratedBuilding> { BuildStructuredBuilding() };
        var corrupted = (byte[])MapPackageBuildingCodec.SerializeStructureSidecar(layer)!.Clone();
        corrupted[0] = (byte)'X';
        var bytes = MapPackageBuildingCodec.SerializeMetadata(layer, corrupted);

        var error = Assert.Throws<FormatException>(() => MapPackageBuildingCodec.DeserializeMetadata(bytes, corrupted));
        Assert.Contains("PBS1", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TruncatedSidecar_IsRejectedAfterDigestMatches()
    {
        var layer = new List<GeneratedBuilding> { BuildStructuredBuilding() };
        var sidecar = MapPackageBuildingCodec.SerializeStructureSidecar(layer)!;
        var truncated = sidecar[..(sidecar.Length - 6)];
        var bytes = MapPackageBuildingCodec.SerializeMetadata(layer, truncated);

        Assert.Throws<FormatException>(() => MapPackageBuildingCodec.DeserializeMetadata(bytes, truncated));
    }

    [Fact]
    public void SectionNamingAForeignPart_IsRefusedByTheEncoder()
    {
        var foreign = new List<GeneratedBuilding> { BuildBuilding(meshRanges: [new BuildingMeshRange(0, 0, 3), new BuildingMeshRange(0, 3, 3)], structure: ExpectedStructure(), partId: "other-part") };

        var error = Assert.Throws<FormatException>(() => MapPackageBuildingCodec.SerializeStructureSidecar(foreign));
        Assert.Contains("is not composed from a part", error.Message, StringComparison.Ordinal);
    }

    private static BuildingStructure ExpectedStructure() => new(
        1,
        12.5,
        20d,
        BuildingMaterialClass.ReinforcedConcrete,
        "HeightReinforcedConcrete",
        [
            new BuildingSection("part-1/0,0/0", BuildingSectionKind.Storey, 0, 0, 0, [new BuildingMeshRange(0, 0, 3)], [new BuildingLatticeCell(0, 0), new BuildingLatticeCell(1, 0)]),
            new BuildingSection("part-1/0,0/1", BuildingSectionKind.Roof, 0, 0, 1, [new BuildingMeshRange(0, 3, 3)], [new BuildingLatticeCell(0, 0)]),
            new BuildingSection("part-1/1,0/0", BuildingSectionKind.Storey, 1, 0, 0, [], [new BuildingLatticeCell(2, 0)]),
        ],
        [
            new BuildingStructureElement(0, BuildingElementKind.Foundation, null, 0, []),
            new BuildingStructureElement(1, BuildingElementKind.Wall, "part-1/0,0/0", 350, [0]),
            new BuildingStructureElement(2, BuildingElementKind.Slab, "part-1/0,0/0", 300, [0]),
            new BuildingStructureElement(3, BuildingElementKind.Roof, "part-1/0,0/1", 200, [1]),
            new BuildingStructureElement(4, BuildingElementKind.Column, "part-1/1,0/0", 400, [0]),
        ]);

    private static GeneratedBuilding BuildStructuredBuilding() => BuildBuilding(
        meshRanges: [new BuildingMeshRange(0, 0, 3), new BuildingMeshRange(0, 3, 3)],
        structure: ExpectedStructure());

    private static GeneratedBuilding BuildBuildingWithoutStructure() => BuildBuilding(
        meshRanges: [new BuildingMeshRange(0, 0, 3), new BuildingMeshRange(0, 3, 3)],
        structure: null);

    private static GeneratedBuilding BuildBuilding(IReadOnlyList<BuildingMeshRange>? meshRanges, BuildingStructure? structure, string partId = "part-1") => new(
        "osm-way-1",
        "feature-1",
        new Dictionary<string, string> { ["usage_1"] = "Résidentiel" },
        12.5,
        "SourceAttribute",
        41.7,
        "Flat",
        null,
        0,
        "FootprintMedian",
        0d,
        5d,
        0.5,
        0d,
        12.5,
        [new BuildingPart(partId, BuildFootprint(), 0, 0, meshRanges)],
        structure);

    private static VectorPolygonGeometry BuildFootprint() => new(
        new VectorRing(
        [
            new VectorPosition(0, 0, 0),
            new VectorPosition(10, 0, 0),
            new VectorPosition(10, 8, 0),
            new VectorPosition(0, 8, 0),
            new VectorPosition(0, 0, 0),
        ]),
        []);
}
