using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using Panopticon.Content.Importing.Maps;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Maps;

/// <summary>
/// WP1021 group 4: model-level validation of the generated building layer (BuildingLayerSet) on
/// MapInterchange. The synthetic single-chunk model is pure-unit and boots no game files.
/// </summary>
public sealed class MapInterchangeBuildingValidationTests
{
    private const int MaxMeshVerticesPerSegment = 65535;

    [Fact]
    public void ValidBuildingLayerPasses()
    {
        var model = WithLayer(BuildValidModel(), BuildLayer());

        Assert.Empty(MapInterchangeValidator.Validate(model));
    }

    [Fact]
    public void BuildingTextures_AreValidated()
    {
        var file = new BuildingTextureFile("surface", "buildings/textures/surface", "rgba8", 1, 1, [1, 2, 3, 4]);
        var binding = new BuildingTextureBinding(0, "surface", 2.5);
        var basic = BuildLayer();
        var valid = new BuildingLayerSet(basic.Buildings, basic.MeshChunks, new BuildingTextureSet([file], [binding]));
        Assert.Empty(MapInterchangeValidator.Validate(WithLayer(BuildValidModel(), valid)));

        Assert.Contains(MapInterchangeValidator.Validate(WithLayer(BuildValidModel(), WithTextures(valid, [binding with { Texture = "missing" }], [file]))), diagnostic => diagnostic.Code == MapInterchangeDiagnostic.BuildingLayer);
        Assert.Contains(MapInterchangeValidator.Validate(WithLayer(BuildValidModel(), WithTextures(valid, [binding, binding], [file]))), diagnostic => diagnostic.Code == MapInterchangeDiagnostic.BuildingLayer);
        Assert.Contains(MapInterchangeValidator.Validate(WithLayer(BuildValidModel(), WithTextures(valid, [binding], [file with { Bytes = [1] }]))), diagnostic => diagnostic.Code == MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void MeshRanges_CoveringEveryTriangleOnce_Pass()
    {
        var layer = BuildRangedLayer([new BuildingMeshRange(0, 0, 3)], [new BuildingMeshRange(0, 3, 3)]);

        Assert.Empty(MapInterchangeValidator.Validate(WithLayer(BuildValidModel(), layer)));
    }

    [Fact]
    public void MeshRanges_OverlappingTwoParts_Fail()
    {
        var layer = BuildRangedLayer([new BuildingMeshRange(0, 0, 3), new BuildingMeshRange(0, 3, 3)], [new BuildingMeshRange(0, 3, 3)]);

        AssertOnlyCode(WithLayer(BuildValidModel(), layer), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void MeshRanges_OverlapWithinOnePart_Fail()
    {
        var layer = BuildRangedLayer([new BuildingMeshRange(0, 0, 3), new BuildingMeshRange(0, 0, 3)], [new BuildingMeshRange(0, 3, 3)]);

        AssertOnlyCode(WithLayer(BuildValidModel(), layer), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void MeshRanges_LeavingTriangleUncovered_Fails()
    {
        var layer = BuildRangedLayer([new BuildingMeshRange(0, 0, 3)], []);

        AssertOnlyCode(WithLayer(BuildValidModel(), layer), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void MeshRanges_OutsideSegmentBounds_Fail()
    {
        AssertOnlyCode(WithLayer(BuildValidModel(), BuildRangedLayer([new BuildingMeshRange(0, 0, 3)], [new BuildingMeshRange(1, 0, 3)])), MapInterchangeDiagnostic.BuildingLayer);
        AssertOnlyCode(WithLayer(BuildValidModel(), BuildRangedLayer([new BuildingMeshRange(0, 0, 3)], [new BuildingMeshRange(0, 3, 6)])), MapInterchangeDiagnostic.BuildingLayer);
        AssertOnlyCode(WithLayer(BuildValidModel(), BuildRangedLayer([new BuildingMeshRange(0, -3, 3)], [new BuildingMeshRange(0, 3, 3)])), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void MeshRanges_NotTriangleAligned_Fail()
    {
        AssertOnlyCode(WithLayer(BuildValidModel(), BuildRangedLayer([new BuildingMeshRange(0, 1, 3)], [new BuildingMeshRange(0, 3, 3)])), MapInterchangeDiagnostic.BuildingLayer);
        AssertOnlyCode(WithLayer(BuildValidModel(), BuildRangedLayer([new BuildingMeshRange(0, 0, 2)], [new BuildingMeshRange(0, 3, 3)])), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void MeshRanges_PartWithoutRangesBesideRangedPart_Fails()
    {
        var layer = BuildRangedLayer([new BuildingMeshRange(0, 0, 3)], null);

        AssertOnlyCode(WithLayer(BuildValidModel(), layer), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void MeshRanges_AbsentOnEveryPart_SkipCoverage()
    {
        Assert.Empty(MapInterchangeValidator.Validate(WithLayer(BuildValidModel(), BuildRangedLayer(null, null))));
    }

    // Segment 0 holds two triangles (indices 0-2 and 3-5). Both parts sit in one building on chunk (0, 0).
    private static BuildingLayerSet BuildRangedLayer(IReadOnlyList<BuildingMeshRange>? rangesA, IReadOnlyList<BuildingMeshRange>? rangesB)
    {
        var segment = BuildSegment(
            vertices: [Vertex(0, 0, 0), Vertex(10, 0, 0), Vertex(10, 8, 0), Vertex(0, 8, 0)],
            indices: [0u, 1, 2, 0, 2, 3],
            maxY: 8,
            maxZ: 0);
        var parts = new List<BuildingPart>
        {
            new("part-a", BuildFootprint(), 0, 0, rangesA),
            new("part-b", BuildFootprint(), 0, 0, rangesB),
        };

        return new BuildingLayerSet([BuildBuilding(parts: parts)], [BuildMeshChunk(segments: [segment])]);
    }

    private static BuildingLayerSet WithTextures(BuildingLayerSet layer, IReadOnlyList<BuildingTextureBinding> bindings, IReadOnlyList<BuildingTextureFile> files) =>
        new(layer.Buildings, layer.MeshChunks, new BuildingTextureSet(files, bindings));

    [Fact]
    public void MeshSegment_NonFiniteTextureCoordinate_IsRejected()
    {
        var valid = WithLayer(BuildValidModel(), BuildLayer());
        Assert.Empty(MapInterchangeValidator.Validate(valid));

        var segment = BuildSegment(vertices:
        [
            new BuildingVertex(0, 0, 0, 0, 0, 1, double.NaN, 0),
            Vertex(10, 0, 0),
            Vertex(10, 8, 5),
        ]);
        var diagnostics = MapInterchangeValidator.Validate(WithSegment(segment));

        Assert.Contains(diagnostics, diagnostic => diagnostic.Message.Contains("texture coordinate", StringComparison.Ordinal));
    }

    [Fact]
    public void NullBuildingLayerIsSkipped()
    {
        Assert.Null(BuildValidModel().Buildings);
        Assert.Empty(MapInterchangeValidator.Validate(BuildValidModel()));
    }

    [Fact]
    public void NullBuildingEntryFails()
    {
        var layer = BuildLayer([null!]);

        AssertOnlyCode(WithLayer(BuildValidModel(), layer), MapInterchangeDiagnostic.NullComponent);
    }

    [Fact]
    public void NullPartEntryFails()
    {
        var building = BuildBuilding(parts: [null!]);

        AssertOnlyCode(WithBuilding(building), MapInterchangeDiagnostic.NullComponent);
    }

    [Fact]
    public void NullMeshChunkEntryFails()
    {
        var layer = BuildLayer(meshChunks: [null!]);

        AssertOnlyCode(WithLayer(BuildValidModel(), layer), MapInterchangeDiagnostic.NullComponent);
    }

    [Fact]
    public void NullSegmentEntryFails()
    {
        var chunk = BuildMeshChunk(segments: [null!]);

        AssertOnlyCode(WithMeshChunks(chunk), MapInterchangeDiagnostic.NullComponent);
    }

    [Fact]
    public void DuplicateBuildingFails()
    {
        var first = BuildBuilding("osm-way-1", "feature-1");
        var second = BuildBuilding("osm-way-1", "feature-1");

        AssertOnlyCode(WithBuildings(first, second), MapInterchangeDiagnostic.BuildingDuplicate);
    }

    [Fact]
    public void DuplicatePartStableIdFails()
    {
        var first = BuildBuilding("osm-way-1", "feature-1");
        var second = BuildBuilding("osm-way-2", "feature-2");

        AssertOnlyCode(WithBuildings(first, second), MapInterchangeDiagnostic.BuildingDuplicate);
    }

    [Fact]
    public void DuplicateMeshChunkFails()
    {
        AssertOnlyCode(WithMeshChunks(BuildMeshChunk(0, 0), BuildMeshChunk(0, 0)), MapInterchangeDiagnostic.BuildingDuplicate);
    }

    [Fact]
    public void NonPositiveHeightMetersFails()
    {
        AssertOnlyCode(WithBuilding(BuildBuilding(heightMeters: 0)), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void NonFiniteHeightMetersFails()
    {
        AssertOnlyCode(WithBuilding(BuildBuilding(heightMeters: double.NaN)), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void NonPositiveHeightGameUnitsFails()
    {
        AssertOnlyCode(WithBuilding(BuildBuilding(heightGameUnits: 0)), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void UnknownHeightSourceFails()
    {
        AssertOnlyCode(WithBuilding(BuildBuilding(heightSource: "Guessed")), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void UnknownRoofRuleFails()
    {
        AssertOnlyCode(WithBuilding(BuildBuilding(roofRule: "Domed")), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void NegativeBuildingMaterialVariantFails()
    {
        AssertOnlyCode(WithBuilding(BuildBuilding(materialVariant: -1)), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void InvertedSupportRangeFails()
    {
        AssertOnlyCode(WithBuilding(BuildBuilding(supportMinZ: 5.0, supportMaxZ: 1.0)), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void NegativeSinkGameUnitsFails()
    {
        AssertOnlyCode(WithBuilding(BuildBuilding(sinkGameUnits: -0.5)), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void EaveNotAboveBaseFails()
    {
        AssertOnlyCode(WithBuilding(BuildBuilding(baseZ: 3.0, eaveZ: 3.0)), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void BuildingWithoutPartsFails()
    {
        AssertOnlyCode(WithBuilding(BuildBuilding(parts: [])), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void PointFootprintFails()
    {
        var part = new BuildingPart("part-1", new VectorPointGeometry(new VectorPosition(5, 5, 0)), 0, 0);

        AssertOnlyCode(WithPart(part), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void BrokenFootprintRingClosureFails()
    {
        var ring = new VectorRing(
        [
            new VectorPosition(0, 0, 0),
            new VectorPosition(10, 0, 0),
            new VectorPosition(10, 8, 0),
            new VectorPosition(0, 8, 1),
        ]);
        var part = new BuildingPart("part-1", new VectorPolygonGeometry(ring, []), 0, 0);

        AssertOnlyCode(WithPart(part), MapInterchangeDiagnostic.VectorLayer);
    }

    [Fact]
    public void NegativePartChunkFails()
    {
        AssertOnlyCode(WithPart(BuildPart(chunkX: -1)), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void PartWithoutMeshChunkFails()
    {
        AssertOnlyCode(WithPart(BuildPart(chunkX: 3, chunkY: 2)), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void NegativeMeshChunkCoordinateFails()
    {
        AssertOnlyCode(WithMeshChunks(BuildMeshChunk(-1, 0)), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void NegativeSegmentMaterialVariantFails()
    {
        AssertOnlyCode(WithSegment(BuildSegment(materialVariant: -1)), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void EmptySegmentVerticesFails()
    {
        AssertOnlyCode(WithSegment(BuildSegment(vertices: [])), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void OversizedSegmentVertexCountFails()
    {
        var vertices = new BuildingVertex[MaxMeshVerticesPerSegment + 1];
        double maxX = 0;
        double maxY = 0;

        for (var index = 0; index < vertices.Length; index++)
        {
            var x = index % 257;
            var y = index / 257;
            vertices[index] = Vertex(x, y, 0);
            maxX = Math.Max(maxX, x);
            maxY = Math.Max(maxY, y);
        }

        var segment = BuildSegment(vertices: vertices, maxX: maxX, maxY: maxY);

        AssertOnlyCode(WithSegment(segment), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void NonTriangleIndexCountFails()
    {
        AssertOnlyCode(WithSegment(BuildSegment(indices: [0u, 1])), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void SegmentIndexOutOfRangeFails()
    {
        AssertOnlyCode(WithSegment(BuildSegment(indices: [0u, 1, 7])), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void NonFiniteVertexPositionFails()
    {
        var vertices = new List<BuildingVertex>
        {
            Vertex(0, 0, 0),
            Vertex(10, 0, double.NaN),
            Vertex(10, 8, 5),
        };

        AssertOnlyCode(WithSegment(BuildSegment(vertices: vertices)), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void NonFiniteVertexNormalFails()
    {
        var vertices = new List<BuildingVertex>
        {
            Vertex(0, 0, 0),
            new(10, 0, 0, double.NaN, 0, 1),
            Vertex(10, 8, 5),
        };

        AssertOnlyCode(WithSegment(BuildSegment(vertices: vertices)), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void ZeroLengthNormalFails()
    {
        var vertices = new List<BuildingVertex>
        {
            Vertex(0, 0, 0),
            new(10, 0, 0, 0, 0, 0),
            Vertex(10, 8, 5),
        };

        AssertOnlyCode(WithSegment(BuildSegment(vertices: vertices)), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void SegmentBoundsMismatchFails()
    {
        AssertOnlyCode(WithSegment(BuildSegment(maxX: 11)), MapInterchangeDiagnostic.BuildingLayer);
    }

    [Fact]
    public void BuildingLayerConstructionDefensivelyCopiesCallerOwnedState()
    {
        var attributes = new Dictionary<string, string> { ["building"] = "yes" };
        var buildings = new List<GeneratedBuilding>
        {
            new(
                "osm-way-1",
                "feature-1",
                attributes,
                12.5,
                "SourceAttribute",
                41.7,
                "Flat",
                null,
                0,
                "FootprintMedian",
                0.0,
                5.0,
                0.5,
                0.0,
                12.5,
                [BuildPart()]),
        };
        var meshChunks = new List<BuildingMeshChunk> { BuildMeshChunk() };
        var layer = new BuildingLayerSet(buildings, meshChunks);
        var model = WithLayer(BuildValidModel(), layer);

        Assert.Empty(MapInterchangeValidator.Validate(model));

        buildings.Clear();
        meshChunks.Clear();
        attributes["building"] = "mutated";

        Assert.Empty(MapInterchangeValidator.Validate(model));
        Assert.Single(model.Buildings!.Buildings);
        Assert.Single(model.Buildings.MeshChunks);
        Assert.Equal("yes", model.Buildings.Buildings[0].Attributes["building"]);
    }

    private static MapInterchange WithLayer(MapInterchange model, BuildingLayerSet layer) => model with { Buildings = layer };

    private static MapInterchange WithBuildings(params GeneratedBuilding[] buildings) => WithLayer(BuildValidModel(), BuildLayer(buildings));

    private static MapInterchange WithBuilding(GeneratedBuilding building) => WithBuildings(building);

    private static MapInterchange WithPart(BuildingPart part) => WithBuilding(BuildBuilding(parts: [part]));

    private static MapInterchange WithMeshChunks(params BuildingMeshChunk[] chunks) => WithLayer(BuildValidModel(), BuildLayer(meshChunks: chunks));

    private static MapInterchange WithSegment(BuildingMeshSegment segment) => WithMeshChunks(BuildMeshChunk(segments: [segment]));

    [Fact]
    public void Structure_ValidStructure_Passes()
    {
        Assert.Empty(MapInterchangeValidator.Validate(WithLayer(BuildValidModel(), StructuredLayer(ValidStructure()))));
    }

    [Fact]
    public void Structure_WithoutMeshRangesOnEveryPart_Fails()
    {
        var parts = new List<BuildingPart> { new("part-1", BuildFootprint(), 0, 0, null) };

        AssertStructureFails(StructuredLayer(ValidStructure(), parts: parts), "requires mesh ranges");
    }

    [Fact]
    public void Structure_SectionWithoutElement_Fails()
    {
        var valid = ValidSections();
        var sections = new[] { valid[0], new BuildingSection("part-1/1,0/0", BuildingSectionKind.Storey, 1, 0, 0, [], [new BuildingLatticeCell(2, 0)]), valid[1] };

        AssertStructureFails(StructuredLayer(ValidStructure(sections: sections)), "carries no element");
    }

    [Fact]
    public void Structure_ElementNamingMissingSection_Fails()
    {
        var elements = ValidElements().Select(element => element.Id == 1 ? new BuildingStructureElement(1, BuildingElementKind.Wall, "part-1/9,9/0", 400, [0]) : element).ToArray();

        AssertStructureFails(StructuredLayer(ValidStructure(elements: elements)), "missing section");
    }

    [Fact]
    public void Structure_RepeatedElementId_Fails()
    {
        var elements = ValidElements().Append(new BuildingStructureElement(1, BuildingElementKind.Column, "part-1/0,0/0", 150, [0])).ToArray();

        AssertStructureFails(StructuredLayer(ValidStructure(elements: elements)), "repeats element id 1");
    }

    [Fact]
    public void Structure_TwoFoundations_Fails()
    {
        var elements = ValidElements().Append(new BuildingStructureElement(4, BuildingElementKind.Foundation, null, 0, [])).ToArray();

        AssertStructureFails(StructuredLayer(ValidStructure(elements: elements)), "exactly one is required");
    }

    [Fact]
    public void Structure_MissingFoundation_Fails()
    {
        var elements = ValidElements().Where(element => element.Kind != BuildingElementKind.Foundation).ToArray();

        AssertStructureFails(StructuredLayer(ValidStructure(elements: elements)), "exactly one is required");
    }

    [Fact]
    public void Structure_SupporterMissing_Fails()
    {
        var elements = ValidElements().Select(element => element.Id == 1 ? new BuildingStructureElement(1, BuildingElementKind.Wall, "part-1/0,0/0", 400, [99]) : element).ToArray();

        AssertStructureFails(StructuredLayer(ValidStructure(elements: elements)), "missing element 99");
    }

    [Fact]
    public void Structure_SelfSupport_Fails()
    {
        var elements = ValidElements().Select(element => element.Id == 1 ? new BuildingStructureElement(1, BuildingElementKind.Wall, "part-1/0,0/0", 400, [1]) : element).ToArray();

        AssertStructureFails(StructuredLayer(ValidStructure(elements: elements)), "supports itself");
    }

    [Fact]
    public void Structure_SupportCycle_Fails()
    {
        // Wall 1 rests on roof 3 and roof 3 rests on wall 1: a cycle with no path from the foundation.
        var elements = ValidElements().Select(element => element.Id == 1 ? new BuildingStructureElement(1, BuildingElementKind.Wall, "part-1/0,0/0", 400, [3]) : element).ToArray();

        AssertStructureFails(StructuredLayer(ValidStructure(elements: elements)), "contains a cycle");
    }

    [Fact]
    public void Structure_OrphanElement_Fails()
    {
        var elements = ValidElements().Select(element => element.Id == 2 ? new BuildingStructureElement(2, BuildingElementKind.Slab, "part-1/0,0/0", 250, []) : element).ToArray();

        AssertStructureFails(StructuredLayer(ValidStructure(elements: elements)), "is not reachable from the Foundation");
    }

    [Fact]
    public void Structure_SectionRangesOverlap_Fails()
    {
        var sections = ValidSections().Select(section => section.Id == "part-1/0,0/1" ? new BuildingSection(section.Id, section.Kind, 0, 0, 1, [new BuildingMeshRange(0, 0, 3)], section.MaskCells) : section).ToArray();

        AssertStructureFails(StructuredLayer(ValidStructure(sections: sections)), "overlaps another section");
    }

    [Fact]
    public void Structure_SectionRangesLeaveTriangleUncovered_Fails()
    {
        var sections = ValidSections().Select(section => section.Id == "part-1/0,0/1" ? new BuildingSection(section.Id, section.Kind, 0, 0, 1, [], section.MaskCells) : section).ToArray();

        AssertStructureFails(StructuredLayer(ValidStructure(sections: sections)), "exactly once");
    }

    [Fact]
    public void Structure_SectionRangesOutsideSegment_Fails()
    {
        var sections = ValidSections().Select(section => section.Id == "part-1/0,0/1" ? new BuildingSection(section.Id, section.Kind, 0, 0, 1, [new BuildingMeshRange(0, 3, 6)], section.MaskCells) : section).ToArray();

        AssertStructureFails(StructuredLayer(ValidStructure(sections: sections)), "outside its chunk");
    }

    [Fact]
    public void Structure_MaskCellOutsideSectionCell_Fails()
    {
        var sections = ValidSections().Select(section => section.Id == "part-1/0,0/0" ? new BuildingSection(section.Id, section.Kind, 0, 0, 0, section.MeshRanges, [new BuildingLatticeCell(2, 0)]) : section).ToArray();

        AssertStructureFails(StructuredLayer(ValidStructure(sections: sections)), "mask cell is outside");
    }

    [Fact]
    public void Structure_SectionsOutOfOrder_Fails()
    {
        var sections = ValidSections().Reverse().ToArray();

        AssertStructureFails(StructuredLayer(ValidStructure(sections: sections)), "out of order");
    }

    [Fact]
    public void Structure_RepeatedSectionId_Fails()
    {
        var sections = ValidSections().Append(ValidSections()[0]).ToArray();

        AssertStructureFails(StructuredLayer(ValidStructure(sections: sections)), "repeats section id");
    }

    [Fact]
    public void Structure_StoreysNotSpanningEave_Fails()
    {
        AssertStructureFails(StructuredLayer(ValidStructure(storeyHeight: 10d)), "does not span the eave height");
    }

    [Fact]
    public void Structure_ElementKindInWrongSectionKind_Fails()
    {
        var elements = ValidElements().Select(element => element.Id == 3 ? new BuildingStructureElement(3, BuildingElementKind.Roof, "part-1/0,0/0", 150, [1]) : element).ToArray();

        AssertStructureFails(StructuredLayer(ValidStructure(elements: elements)), "belongs to a Storey section");
    }

    [Fact]
    public void Structure_FoundationNamingSection_Fails()
    {
        var elements = ValidElements().Select(element => element.Kind == BuildingElementKind.Foundation ? new BuildingStructureElement(0, BuildingElementKind.Foundation, "part-1/0,0/0", 0, []) : element).ToArray();

        AssertStructureFails(StructuredLayer(ValidStructure(elements: elements)), "Foundation has no section");
    }

    [Fact]
    public void Structure_NegativeStrength_Fails()
    {
        var elements = ValidElements().Select(element => element.Id == 1 ? new BuildingStructureElement(1, BuildingElementKind.Wall, "part-1/0,0/0", -1, [0]) : element).ToArray();

        AssertStructureFails(StructuredLayer(ValidStructure(elements: elements)), "negative strength");
    }

    [Fact]
    public void Structure_SectionIdNotNamingItsCell_Fails()
    {
        var sections = ValidSections().Select(section => section.Id == "part-1/0,0/0" ? new BuildingSection("part-1/0,0/7", section.Kind, 0, 0, 0, section.MeshRanges, section.MaskCells) : section).ToArray();

        AssertStructureFails(StructuredLayer(ValidStructure(sections: sections)), "does not name a part");
    }

    // Two storey-0 sections and one roof: section 0 owns triangle 0 and the roof owns triangle 1 of segment 0.
    private static BuildingSection[] ValidSections() =>
    [
        new BuildingSection("part-1/0,0/0", BuildingSectionKind.Storey, 0, 0, 0, [new BuildingMeshRange(0, 0, 3)], [new BuildingLatticeCell(0, 0)]),
        new BuildingSection("part-1/0,0/1", BuildingSectionKind.Roof, 0, 0, 1, [new BuildingMeshRange(0, 3, 3)], [new BuildingLatticeCell(0, 0)]),
    ];

    private static BuildingStructureElement[] ValidElements() =>
    [
        new BuildingStructureElement(0, BuildingElementKind.Foundation, null, 0, []),
        new BuildingStructureElement(1, BuildingElementKind.Wall, "part-1/0,0/0", 400, [0]),
        new BuildingStructureElement(2, BuildingElementKind.Slab, "part-1/0,0/0", 250, [0]),
        new BuildingStructureElement(3, BuildingElementKind.Roof, "part-1/0,0/1", 150, [1]),
    ];

    private static BuildingStructure ValidStructure(
        IReadOnlyList<BuildingSection>? sections = null,
        IReadOnlyList<BuildingStructureElement>? elements = null,
        double storeyHeight = 12.5) => new(
        1,
        storeyHeight,
        20d,
        BuildingMaterialClass.HeavyMasonry,
        "NatureHeavyMasonry",
        sections ?? ValidSections(),
        elements ?? ValidElements());

    // Part ranges match the valid sections: triangle 0 is storey 0 and triangle 1 is the roof of segment 0.
    private static BuildingLayerSet StructuredLayer(BuildingStructure? structure, IReadOnlyList<BuildingPart>? parts = null)
    {
        var segment = BuildSegment(
            vertices: [Vertex(0, 0, 0), Vertex(10, 0, 0), Vertex(10, 8, 0), Vertex(0, 8, 0)],
            indices: [0u, 1, 2, 0, 2, 3],
            maxY: 8,
            maxZ: 0);
        var partList = parts ?? [new BuildingPart("part-1", BuildFootprint(), 0, 0, [new BuildingMeshRange(0, 0, 3), new BuildingMeshRange(0, 3, 3)])];

        return new BuildingLayerSet([BuildBuilding(parts: partList, structure: structure)], [BuildMeshChunk(segments: [segment])]);
    }

    private static void AssertStructureFails(BuildingLayerSet layer, string messageFragment)
    {
        var diagnostics = MapInterchangeValidator.Validate(WithLayer(BuildValidModel(), layer));

        Assert.Contains(diagnostics, diagnostic => diagnostic.Code == MapInterchangeDiagnostic.BuildingLayer && diagnostic.Message.Contains(messageFragment, StringComparison.Ordinal));
    }

    private static void AssertOnlyCode(MapInterchange model, string expected)
    {
        Assert.Equal([expected], Codes(model));
    }

    private static string[] Codes(MapInterchange model)
    {
        return MapInterchangeValidator.Validate(model).Select(d => d.Code).Distinct().ToArray();
    }

    private static BuildingLayerSet BuildLayer(IReadOnlyList<GeneratedBuilding>? buildings = null, IReadOnlyList<BuildingMeshChunk>? meshChunks = null) =>
        new(buildings ?? [BuildBuilding()], meshChunks ?? [BuildMeshChunk()]);

    private static GeneratedBuilding BuildBuilding(
        string sourceId = "osm-way-1",
        string featureId = "feature-1",
        double heightMeters = 12.5,
        string heightSource = "SourceAttribute",
        double heightGameUnits = 41.7,
        string roofRule = "Flat",
        int materialVariant = 0,
        double supportMinZ = 0.0,
        double supportMaxZ = 5.0,
        double sinkGameUnits = 0.5,
        double baseZ = 0.0,
        double eaveZ = 12.5,
        IReadOnlyList<BuildingPart>? parts = null,
        BuildingStructure? structure = null) => new(
        sourceId,
        featureId,
        new Dictionary<string, string> { ["building"] = "yes" },
        heightMeters,
        heightSource,
        heightGameUnits,
        roofRule,
        null,
        materialVariant,
        "FootprintMedian",
        supportMinZ,
        supportMaxZ,
        sinkGameUnits,
        baseZ,
        eaveZ,
        parts ?? [BuildPart()],
        structure);

    private static BuildingPart BuildPart(string partStableId = "part-1", int chunkX = 0, int chunkY = 0) =>
        new(partStableId, BuildFootprint(), chunkX, chunkY);

    private static VectorPolygonGeometry BuildFootprint()
    {
        var ring = new VectorRing(
        [
            new VectorPosition(0, 0, 0),
            new VectorPosition(10, 0, 0),
            new VectorPosition(10, 8, 0),
            new VectorPosition(0, 8, 0),
            new VectorPosition(0, 0, 0),
        ]);

        return new VectorPolygonGeometry(ring, []);
    }

    private static BuildingVertex Vertex(double x, double y, double z) => new(x, y, z, 0, 0, 1);

    private static BuildingMeshSegment BuildSegment(
        int materialVariant = 0,
        IReadOnlyList<BuildingVertex>? vertices = null,
        IReadOnlyList<uint>? indices = null,
        double minX = 0,
        double minY = 0,
        double minZ = 0,
        double maxX = 10,
        double maxY = 8,
        double maxZ = 5) => new(
        materialVariant,
        vertices ?? [Vertex(0, 0, 0), Vertex(10, 0, 0), Vertex(10, 8, 5)],
        indices ?? [0u, 1, 2],
        minX,
        minY,
        minZ,
        maxX,
        maxY,
        maxZ);

    private static BuildingMeshChunk BuildMeshChunk(int chunkX = 0, int chunkY = 0, IReadOnlyList<BuildingMeshSegment>? segments = null) =>
        new(chunkX, chunkY, segments ?? [BuildSegment()]);

    private const int LatticePoints = 2;

    private static MapInterchange BuildValidModel()
    {
        var layout = new TerrainLayout(
            new MapQuantity(10, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalXy),
            LatticePoints,
            LatticePoints,
            1,
            1,
            0,
            new GeospatialTransform(null, null, null, 1.0, null, null, null),
            MapNodataPolicy.Fail,
            3,
            (uint)(LatticePoints * LatticePoints),
            [new MapTerrainBorder(0, 0, (uint)(LatticePoints - 1), (uint)(LatticePoints - 1))],
            [BuildChunk()]);

        var blend = new BlendModel(
        [
            new MaterialPaletteEntry(0, "grass", new AssetReference("terrain", "grass")),
            new MaterialPaletteEntry(1, "rock", new AssetReference("terrain", "rock")),
        ]);

        var objects = new PlacedObjectSet(
        [
            new PlacedObject(
                "object-1",
                new MapQuantity(0, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalXy),
                new MapQuantity(0, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalXy),
                new MapQuantity(0, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalZ),
                0.0,
                new AssetReference("units", "infantry"),
                0u,
                new Dictionary<string, MapPropertyValue>()),
        ]);

        var waypoints = new WaypointSet(
        [
            new Waypoint(
                "waypoint-1",
                "start",
                new MapQuantity(0, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalXy),
                new MapQuantity(1, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalXy),
                new MapQuantity(0, MapQuantityUnit.GameUnit, MapQuantityFrame.MapLocalZ)),
        ]);

        var provenance = new Provenance(
            null,
            [],
            [new GeneratedFeature("feature-1", "lake", new Dictionary<string, string>())]);

        var report = new ImportReport([], [], 0, 0, []);

        var bytes = new byte[] { 1, 2, 3, 4 };

        return new MapInterchange(
            MapInterchange.CurrentSchemaVersion,
            new MapIdentity("synthetic", MapSourceKind.Generated, null),
            layout,
            blend,
            objects,
            waypoints,
            provenance,
            report,
            [new RetainedSection("GlobalVersion", 8, bytes, Sha256Hex(bytes))]);
    }

    private static Chunk BuildChunk()
    {
        // 2 x 2 lattice: one chunk with a 2 x 2 core and 4 x 4 stored samples.
        return new Chunk(
            new ChunkKey(0, 0),
            new HeightLayer(new float[16]),
            new MaterialLayer(new byte[4]),
            new MaskLayer(new byte[4]),
            null);
    }

    private static string Sha256Hex(byte[] bytes)
    {
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
