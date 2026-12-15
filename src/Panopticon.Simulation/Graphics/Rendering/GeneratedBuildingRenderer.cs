using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content;
using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Graphics.Shaders;
using Panopticon.Mathematics;
using Panopticon.Rendering;
using Panopticon.Simulation.GeneratedBuildings;
using Panopticon.Utilities.Extensions;
using Veldrid;
using Veldrid.ImageSharp;

namespace Panopticon.Graphics.Rendering;

/// <summary>
/// Draws the generated-building mesh chunks of the loaded map. Chunks arrive in runtime meters
/// (RuntimeBridge.MaterializeBuildingMeshes); nothing here converts units.
/// </summary>
public sealed class GeneratedBuildingRenderer : DisposableBase
{
    private const int MaxVerticesPerSegment = ushort.MaxValue;

    private readonly List<Segment> _segments = new();

    // Index lookup by building identity ("SourceId/FeatureId"). Buildings are indexed at construction, so
    // visibility changes address triangle ranges directly.
    private readonly Dictionary<string, BuildingTriangles> _buildings = new(StringComparer.Ordinal);

    // Ranges currently zeroed in their segment's index buffer; restored by ShowAll.
    private readonly List<TriangleRange> _hiddenRanges = new();

    private GraphicsDevice _graphicsDevice;
    private GeneratedBuildingTextureLibrary _textures;
    private RenderPipeline _pipeline;

    // Test-only observation point: fires once per created segment with every owned handle so
    // lifecycle tests can verify disposal and inject failures without reflection; null by default.
    internal static Action<IReadOnlyList<IDisposable>> TestSegmentHandlesCreated;
    // Test-only observation point: fires once per created GPU texture so lifecycle tests can
    // verify disposal; null by default.
    internal static Action<Texture> TestTextureCreated;
    internal int BoundTextureCount => _textures.Count;

    /// <summary>Identities of every building indexed by this renderer.</summary>
    internal IEnumerable<string> BuildingIdentities => _buildings.Keys;

    internal GeneratedBuildingRenderer(GraphicsLoadContext loadContext, BuildingLayerSet buildings)
        : this(loadContext, RuntimeBridge.MaterializeBuildingMeshes(buildings), buildings.Buildings, buildings.Textures)
    {
    }

    internal GeneratedBuildingRenderer(
        GraphicsLoadContext loadContext,
        IReadOnlyList<BuildingMeshChunk> meshChunks,
        BuildingTextureSet textures = null)
        : this(loadContext, meshChunks, Array.Empty<GeneratedBuilding>(), textures)
    {
    }

    private GeneratedBuildingRenderer(
        GraphicsLoadContext loadContext,
        IReadOnlyList<BuildingMeshChunk> meshChunks,
        IReadOnlyList<GeneratedBuilding> buildings,
        BuildingTextureSet textures)
    {
        try
        {
            _graphicsDevice = loadContext.GraphicsDevice;
            _textures = AddDisposable(new GeneratedBuildingTextureLibrary(loadContext, textures));
            var segmentBases = new Dictionary<(int ChunkX, int ChunkY), int>();
            foreach (var chunk in meshChunks)
            {
                segmentBases.Add((chunk.ChunkX, chunk.ChunkY), _segments.Count);
                foreach (var segment in chunk.Segments)
                {
                    _segments.Add(CreateSegment(loadContext, chunk, segment));
                }
            }

            foreach (var building in buildings)
            {
                _buildings.Add(GeneratedBuildingObjects.IdentityOf(building), IndexBuilding(building, meshChunks, segmentBases));
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void Attach(RenderPipeline pipeline)
    {
        _pipeline = pipeline;
        pipeline.BuildingRenderList += OnBuildingRenderList;
    }

    /// <summary>
    /// Zeroes a section's triangles in the index buffers of its segments. Zero-index triangles are degenerate, so
    /// they rasterize nothing in the opaque and shadow passes while the segment keeps its draw call and index count.
    /// Unknown identities are ignored: buildings without a structure never report sections.
    /// </summary>
    internal void HideSection(string identity, int sectionIndex)
    {
        if (IsDisposed || !_buildings.TryGetValue(identity, out var building))
        {
            return;
        }

        ArgumentOutOfRangeException.ThrowIfNegative(sectionIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(sectionIndex, building.Sections.Length);
        foreach (var range in building.Sections[sectionIndex])
        {
            Hide(range);
        }
    }

    /// <summary>Zeroes every triangle of a building's parts. Unknown identities are ignored.</summary>
    internal void HideBuilding(string identity)
    {
        if (IsDisposed || !_buildings.TryGetValue(identity, out var building))
        {
            return;
        }

        foreach (var range in building.Parts)
        {
            Hide(range);
        }
    }

    /// <summary>Restores every zeroed range from the segment's source indices, so all buildings render again.</summary>
    internal void ShowAll()
    {
        if (IsDisposed)
        {
            return;
        }

        foreach (var range in _hiddenRanges)
        {
            range.Hidden = false;
            var segment = _segments[range.Segment];
            _graphicsDevice.UpdateBuffer(
                segment.IndexBuffer,
                (uint)(range.FirstIndex * sizeof(ushort)),
                segment.Indices.AsSpan(range.FirstIndex, range.IndexCount));
        }

        _hiddenRanges.Clear();
    }

    protected override void Dispose(bool disposeManagedResources)
    {
        if (_pipeline != null)
        {
            _pipeline.BuildingRenderList -= OnBuildingRenderList;
            _pipeline = null;
        }

        _hiddenRanges.Clear();
        _buildings.Clear();
        base.Dispose(disposeManagedResources);
    }

    private void Hide(TriangleRange range)
    {
        if (range.Hidden)
        {
            return;
        }

        range.Hidden = true;
        _hiddenRanges.Add(range);
        _graphicsDevice.UpdateBuffer(
            _segments[range.Segment].IndexBuffer,
            (uint)(range.FirstIndex * sizeof(ushort)),
            new ushort[range.IndexCount]);
    }

    // Sections name their part by id ("<partStableId>/<cellX>,<cellY>/<storey>"), so the part and chunk that hold a
    // section's triangles follow from its id. A section whose id names no part is rejected rather than left visible.
    private static BuildingTriangles IndexBuilding(
        GeneratedBuilding building,
        IReadOnlyList<BuildingMeshChunk> meshChunks,
        Dictionary<(int ChunkX, int ChunkY), int> segmentBases)
    {
        var partsByStableId = new Dictionary<string, BuildingPart>(StringComparer.Ordinal);
        var parts = new List<TriangleRange>();
        foreach (var part in building.Parts)
        {
            partsByStableId.Add(part.PartStableId, part);
            if (part.MeshRanges is null)
            {
                continue;
            }

            var segmentBase = SegmentBase(part, segmentBases);
            parts.AddRange(part.MeshRanges.Select(range => ToRange(range, segmentBase, meshChunks, part)));
        }

        var structure = building.Structure;
        var sections = new TriangleRange[structure?.Sections.Count ?? 0][];
        for (var s = 0; s < sections.Length; s++)
        {
            var section = structure.Sections[s];
            var suffix = $"/{section.CellX},{section.CellY}/{section.Storey}";
            if (!section.Id.EndsWith(suffix, StringComparison.Ordinal)
                || !partsByStableId.TryGetValue(section.Id[..^suffix.Length], out var part)
                || part.MeshRanges is null)
            {
                throw new InvalidDataException($"Generated building '{GeneratedBuildingObjects.IdentityOf(building)}' section '{section.Id}' names no part with mesh ranges.");
            }

            var segmentBase = SegmentBase(part, segmentBases);
            sections[s] = section.MeshRanges.Select(range => ToRange(range, segmentBase, meshChunks, part)).ToArray();
        }

        return new BuildingTriangles(parts.ToArray(), sections);
    }

    private static int SegmentBase(BuildingPart part, Dictionary<(int ChunkX, int ChunkY), int> segmentBases) =>
        segmentBases.TryGetValue((part.ChunkX, part.ChunkY), out var segmentBase)
            ? segmentBase
            : throw new InvalidDataException($"Generated building part '{part.PartStableId}' names chunk {part.ChunkX},{part.ChunkY} that the layer does not carry.");

    private static TriangleRange ToRange(BuildingMeshRange range, int segmentBase, IReadOnlyList<BuildingMeshChunk> meshChunks, BuildingPart part)
    {
        var chunk = meshChunks.Single(c => c.ChunkX == part.ChunkX && c.ChunkY == part.ChunkY);
        if ((uint)range.SegmentIndex >= (uint)chunk.Segments.Count)
        {
            throw new InvalidDataException($"Generated building part '{part.PartStableId}' range names segment {range.SegmentIndex} outside its {chunk.Segments.Count} segments.");
        }

        return new TriangleRange(segmentBase + range.SegmentIndex, range.FirstIndex, range.IndexCount);
    }

    private void OnBuildingRenderList(object sender, BuildingRenderListEventArgs args)
    {
        foreach (var segment in _segments)
        {
            args.RenderList.Opaque.RenderItems.Add(new RenderItem(
                segment.DebugName,
                segment.Material,
                segment.BoundingBox,
                Matrix4x4.Identity,
                0,
                segment.IndexCount,
                segment.IndexBuffer,
                segment.BeforeRender));

            args.RenderList.Shadow.RenderItems.Add(new RenderItem(
                segment.DebugName,
                segment.ShadowMaterial,
                segment.BoundingBox,
                Matrix4x4.Identity,
                0,
                segment.IndexCount,
                segment.IndexBuffer,
                segment.BeforeRender));
        }
    }

    private Segment CreateSegment(
        GraphicsLoadContext loadContext,
        BuildingMeshChunk chunk,
        BuildingMeshSegment segment)
    {
        if (segment.Vertices.Count > MaxVerticesPerSegment)
        {
            throw new InvalidDataException(
                $"Generated building segment in chunk {chunk.ChunkX},{chunk.ChunkY} carries {segment.Vertices.Count} vertices; the limit is {MaxVerticesPerSegment}.");
        }

        var graphicsDevice = loadContext.GraphicsDevice;

        var vertices = new MeshShaderResources.MeshVertex.Basic[segment.Vertices.Count];
        var texCoords = new MeshShaderResources.MeshVertex.TexCoords[vertices.Length];
        for (var i = 0; i < vertices.Length; i++)
        {
            var vertex = segment.Vertices[i];
            var position = new Vector3((float)vertex.X, (float)vertex.Y, (float)vertex.Z);
            var normal = new Vector3((float)vertex.NormalX, (float)vertex.NormalY, (float)vertex.NormalZ);

            vertices[i] = new MeshShaderResources.MeshVertex.Basic
            {
                Position0 = position,
                Position1 = position,
                Normal0 = normal,
                Normal1 = normal,
                BoneWeight0 = 1f,
            };
            texCoords[i] = new MeshShaderResources.MeshVertex.TexCoords
            {
                UV0 = new Vector2((float)vertex.U, (float)vertex.V),
                UV1 = Vector2.Zero,
            };
        }

        var indices = new ushort[segment.Indices.Count];
        for (var i = 0; i < indices.Length; i++)
        {
            var index = segment.Indices[i];
            if (index >= vertices.Length)
            {
                throw new InvalidDataException(
                    $"Generated building segment in chunk {chunk.ChunkX},{chunk.ChunkY} index {i} references vertex {index} outside its {vertices.Length} vertices.");
            }

            indices[i] = (ushort)index;
        }

        var vertexBuffer = AddDisposable(graphicsDevice.CreateStaticBuffer(vertices, BufferUsage.VertexBuffer));
        var texCoordBuffer = AddDisposable(graphicsDevice.CreateStaticBuffer(texCoords, BufferUsage.VertexBuffer));
        var indexBuffer = AddDisposable(graphicsDevice.CreateStaticBuffer(indices, BufferUsage.IndexBuffer));

        var renderItemConstantsVS = AddDisposable(new ConstantBuffer<MeshShaderResources.RenderItemConstantsVS>(
            graphicsDevice,
            "GeneratedBuilding.RenderItemConstantsVS"));
        renderItemConstantsVS.Value = new MeshShaderResources.RenderItemConstantsVS
        {
            World = Matrix4x4.Identity,
        };
        renderItemConstantsVS.Update(graphicsDevice);

        var renderItemConstantsPS = AddDisposable(new ConstantBuffer<MeshShaderResources.RenderItemConstantsPS>(
            graphicsDevice,
            "GeneratedBuilding.RenderItemConstantsPS"));
        var hasTexture = _textures.TryGet(segment.MaterialVariant, out var boundMaterial);
        renderItemConstantsPS.Value = new MeshShaderResources.RenderItemConstantsPS
        {
            HouseColor = Vector3.One,
            Opacity = 1f,
            TintColor = Vector3.One,
        };
        renderItemConstantsPS.Update(graphicsDevice);

        var meshShaderResources = loadContext.ShaderResources.Mesh;
        var resourceSet = AddDisposable(meshShaderResources.CreateRenderItemConstantsResourceSet(
            meshShaderResources.GetCachedMeshConstantsBuffer(isSkinned: false, hasHouseColor: false),
            renderItemConstantsVS,
            loadContext.StandardGraphicsResources.GetNullStructuredBuffer(64),
            renderItemConstantsPS));

        var material = hasTexture ? boundMaterial : CreateForwardMaterial(loadContext, segment.MaterialVariant);

        TestSegmentHandlesCreated?.Invoke([vertexBuffer, texCoordBuffer, indexBuffer, renderItemConstantsVS, renderItemConstantsPS, resourceSet]);

        return new Segment(
            $"GeneratedBuilding chunk {chunk.ChunkX},{chunk.ChunkY} variant {segment.MaterialVariant}",
            material,
            loadContext.ShaderResources.MeshDepth.Material,
            new AxisAlignedBoundingBox(
                new Vector3((float)segment.MinX, (float)segment.MinY, (float)segment.MinZ),
                new Vector3((float)segment.MaxX, (float)segment.MaxY, (float)segment.MaxZ)),
            indexBuffer,
            (uint)indices.Length,
            indices,
            (CommandList commandList, in RenderItem renderItem) =>
            {
                commandList.SetGraphicsResourceSet(3, resourceSet);
                commandList.SetVertexBuffer(0, vertexBuffer);
                commandList.SetVertexBuffer(1, texCoordBuffer);
            });
    }

    internal static Material CreateForwardMaterial(GraphicsLoadContext loadContext, int materialVariant)
    {
        var diffuse = GeneratedBuildingPalette.ColorFor(materialVariant);
        var nullTexture = loadContext.StandardGraphicsResources.NullTexture;

        var constants = new FixedFunctionShaderResources.MaterialConstantsType
        {
            NumTextureStages = 0,
            Material = new FixedFunctionShaderResources.VertexMaterial
            {
                Ambient = diffuse * 0.4f,
                Diffuse = diffuse,
                Specular = Vector3.Zero,
                Emissive = Vector3.Zero,
                Shininess = 0f,
                Opacity = 1f,
            },
            Shading = new FixedFunctionShaderResources.ShadingConfiguration
            {
                DiffuseLightingType = FixedFunctionShaderResources.DiffuseLightingType.Modulate,
                SpecularEnabled = false,
                TexturingEnabled = false,
                SecondaryTextureColorBlend = FixedFunctionShaderResources.SecondaryTextureBlend.Disable,
                SecondaryTextureAlphaBlend = FixedFunctionShaderResources.SecondaryTextureBlend.Disable,
                AlphaTest = false,
            },
        };

        return loadContext.ShaderResources.FixedFunction.GetCachedMaterial(
            FaceCullMode.Back,
            depthWriteEnabled: true,
            ComparisonKind.LessEqual,
            blendEnabled: false,
            BlendFactor.One,
            BlendFactor.Zero,
            BlendFactor.Zero,
            constants,
            nullTexture,
            nullTexture);
    }

    // Textured surfaces use the engine's object lighting, with ambient equal to diffuse, like imported models.
    internal static FixedFunctionShaderResources.MaterialConstantsType TexturedMaterialConstants()
    {
        return new FixedFunctionShaderResources.MaterialConstantsType
        {
            NumTextureStages = 1,
            Material = new FixedFunctionShaderResources.VertexMaterial
            {
                Ambient = Vector3.One,
                Diffuse = Vector3.One,
                Specular = Vector3.Zero,
                Emissive = Vector3.Zero,
                Shininess = 0f,
                Opacity = 1f,
            },
            Shading = new FixedFunctionShaderResources.ShadingConfiguration
            {
                DiffuseLightingType = FixedFunctionShaderResources.DiffuseLightingType.Modulate,
                SpecularEnabled = false,
                TexturingEnabled = true,
                SecondaryTextureColorBlend = FixedFunctionShaderResources.SecondaryTextureBlend.Disable,
                SecondaryTextureAlphaBlend = FixedFunctionShaderResources.SecondaryTextureBlend.Disable,
                AlphaTest = false,
            },
        };
    }

    private readonly record struct Segment(
        string DebugName,
        Material Material,
        Material ShadowMaterial,
        AxisAlignedBoundingBox BoundingBox,
        DeviceBuffer IndexBuffer,
        uint IndexCount,
        ushort[] Indices,
        BeforeRenderDelegate BeforeRender);

    // Triangle run of one segment: index positions [FirstIndex, FirstIndex + IndexCount) of segment Segment.
    private sealed class TriangleRange(int segment, int firstIndex, int indexCount)
    {
        public int Segment { get; } = segment;

        public int FirstIndex { get; } = firstIndex;

        public int IndexCount { get; } = indexCount;

        public bool Hidden { get; set; }
    }

    // Ranges of one building: every part range (whole-building hide) and the ranges of each structural section.
    private sealed class BuildingTriangles(TriangleRange[] parts, TriangleRange[][] sections)
    {
        public TriangleRange[] Parts { get; } = parts;

        public TriangleRange[][] Sections { get; } = sections;
    }
}
