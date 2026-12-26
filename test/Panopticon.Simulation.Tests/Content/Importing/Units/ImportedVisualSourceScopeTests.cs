using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Gltf;
using Panopticon.Content.Importing.Units;
using Panopticon.Content.Importing.Units.Materialization;
using Panopticon.Content.Loaders;
using Panopticon.Graphics;
using Panopticon.Graphics.Animation;
using Panopticon.IO;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Rendering;
using SharpGLTF.Memory;
using SharpGLTF.Schema2;
using Veldrid;
using Xunit;
using Texture = Veldrid.Texture;

namespace Panopticon.Tests.Content.Importing.Units;

/// <summary>
/// Source scoping for imported unit visuals (A6 group 3). Models, clips and textures named by one
/// source resolve only inside that source. Missing companion data is reported with the source, unit
/// and key, and per-source name case rules hold.
/// </summary>
public sealed class ImportedVisualSourceScopeTests
{
    private static readonly ContentSource Ee2Source = ContentSource.Ee2;
    private static readonly ContentSource OtherSource = new("otherstudio", caseSensitiveNames: true);
    private static readonly string FixtureRoot = Path.Combine(AppContext.BaseDirectory, "Content", "Importing", "Gltf", "Fixtures");

    private const string ModelKey = "unit.glb";
    private const string ClipKey = "unit.glb#animation=0";
    private const string FixedFunctionKey = "model.ff";
    private const string PbrKey = "model.pbr";
    private const string PbrTexturePath = "textures/base.png";

    // ---- Brief item 1 ----------------------------------------------------------------------------

    [GraphicsFact]
    public void SameNamedSourcesResolveTheirOwnModelAndClipWhenEeIsPublishedFirst()
    {
        using var graphics = new TestGraphicsContext();
        AssertSourcesResolveTheirOwnContent(graphics, eeFirst: true);
    }

    [GraphicsFact]
    public void SameNamedSourcesResolveTheirOwnModelAndClipWhenOtherIsPublishedFirst()
    {
        using var graphics = new TestGraphicsContext();
        AssertSourcesResolveTheirOwnContent(graphics, eeFirst: false);
    }

    private static void AssertSourcesResolveTheirOwnContent(TestGraphicsContext graphics, bool eeFirst)
    {
        var store = graphics.Context.AssetStore;
        var publisher = new UnitContentPublisher(store);
        var ee = Installer(graphics, Ee2Source, AnimatedGlb(quad: false, seconds: 1f));
        var other = Installer(graphics, OtherSource, AnimatedGlb(quad: true, seconds: 2f));

        if (eeFirst)
        {
            Publish(store, publisher, Ee2Source, ee);
            Publish(store, publisher, OtherSource, other);
        }
        else
        {
            Publish(store, publisher, OtherSource, other);
            Publish(store, publisher, Ee2Source, ee);
        }

        AssertResolvesTo(store, Ee2Source, indexCount: 3u, duration: TimeSpan.FromSeconds(1));
        AssertResolvesTo(store, OtherSource, indexCount: 6u, duration: TimeSpan.FromSeconds(2));
    }

    private static void AssertResolvesTo(AssetStore store, ContentSource source, uint indexCount, TimeSpan duration)
    {
        var model = store.Models.GetByName(UnitVisualMaterializer.RuntimeName(source, ModelKey));
        Assert.NotNull(model);
        var mesh = Assert.IsType<ModelMesh>(Assert.Single(model!.SubObjects).RenderObject);
        Assert.Equal(indexCount, Assert.Single(mesh.MeshParts).IndexCount);

        var animation = store.ModelAnimations.GetByName(UnitVisualMaterializer.RuntimeName(source, ClipKey));
        Assert.NotNull(animation);
        Assert.Equal(duration, animation!.Duration);
    }

    // ---- Brief item 2 ----------------------------------------------------------------------------

    [GraphicsFact]
    public void UnloadingTheLaterPublicationKeepsTheEarlierOneWhenEeIsEarlier()
    {
        using var graphics = new TestGraphicsContext();
        AssertLaterUnloadLeavesEarlierIntact(graphics, earlier: Ee2Source, later: OtherSource);
    }

    [GraphicsFact]
    public void UnloadingTheLaterPublicationKeepsTheEarlierOneWhenOtherIsEarlier()
    {
        using var graphics = new TestGraphicsContext();
        AssertLaterUnloadLeavesEarlierIntact(graphics, earlier: OtherSource, later: Ee2Source);
    }

    private static void AssertLaterUnloadLeavesEarlierIntact(TestGraphicsContext graphics, ContentSource earlier, ContentSource later)
    {
        var store = graphics.Context.AssetStore;
        var publisher = new UnitContentPublisher(store);
        var earlierInstaller = Installer(graphics, earlier, AnimatedGlb(quad: earlier == OtherSource, seconds: earlier == OtherSource ? 2f : 1f));
        var laterInstaller = Installer(graphics, later, AnimatedGlb(quad: later == OtherSource, seconds: later == OtherSource ? 2f : 1f));

        Publish(store, publisher, earlier, earlierInstaller);
        var laterPublication = Publish(store, publisher, later, laterInstaller);
        publisher.Unload(laterPublication);

        Assert.Null(store.Models.GetByName(UnitVisualMaterializer.RuntimeName(later, ModelKey)));
        Assert.Null(store.ModelAnimations.GetByName(UnitVisualMaterializer.RuntimeName(later, ClipKey)));
        Assert.Null(store.GetSourceContent(later).ObjectDefinitions.GetByName("Soldier"));

        AssertResolvesTo(
            store,
            earlier,
            indexCount: earlier == OtherSource ? 6u : 3u,
            duration: earlier == OtherSource ? TimeSpan.FromSeconds(2) : TimeSpan.FromSeconds(1));
        Assert.NotNull(store.GetSourceContent(earlier).ObjectDefinitions.GetByName("Soldier"));
    }

    // ---- Brief item 3 ----------------------------------------------------------------------------

    [GraphicsFact]
    public void FixedFunctionTexturesResolvePerSourceAndNeverToAHostBareName()
    {
        using var graphics = new TestGraphicsContext();
        var store = graphics.Context.AssetStore;

        // A Generals-style bare-name texture already registered in the host's global collection.
        var hostTexture = CreateTexture(graphics.Device, 8);
        store.Textures.Add(new TextureAsset(hostTexture, "foo"));

        var ee = new ImportedVisualInstaller(
            new FixedFunctionModelImporter(new GltfModelImporter(GltfImportOptions.Default), "foo"),
            new GltfAnimationImporter(GltfImportOptions.Default),
            new AssetImportContext(new MemoryFileSystem(), language: null),
            graphics.Context,
            textureProvider: new FakeTextureProvider(texelsPerSide: 2, "foo"));
        var other = new ImportedVisualInstaller(
            new FixedFunctionModelImporter(new GltfModelImporter(GltfImportOptions.Default), "foo"),
            new GltfAnimationImporter(GltfImportOptions.Default),
            new AssetImportContext(new MemoryFileSystem(), language: null),
            graphics.Context,
            textureProvider: new FakeTextureProvider(texelsPerSide: 4, "foo"));

        ee.Install([Request(Ee2Source, FixedFunctionKey)], store);
        other.Install([Request(OtherSource, FixedFunctionKey)], store);

        var material = FixedFunctionMaterial("foo");
        var eeTexture = ModelMesh.GetFixedFunctionTexture(material, "Texture0", Namespaced(graphics, Ee2Source.Id), string.Empty);
        var otherTexture = ModelMesh.GetFixedFunctionTexture(material, "Texture0", Namespaced(graphics, OtherSource.Id), string.Empty);

        Assert.Equal(2u, Assert.IsAssignableFrom<Texture>(eeTexture).Width);
        Assert.Same(store.Textures.GetByName("ee2:foo").Texture, eeTexture);
        Assert.Equal(4u, Assert.IsAssignableFrom<Texture>(otherTexture).Width);
        Assert.Same(store.Textures.GetByName("otherstudio:foo").Texture, otherTexture);

        // The host's bare-name texture is never the namespaced mesh's texture, and an unknown
        // source sees nothing: no fallback to the host's collection.
        Assert.NotSame(hostTexture, eeTexture);
        Assert.NotSame(hostTexture, otherTexture);
        Assert.Null(ModelMesh.GetFixedFunctionTexture(material, "Texture0", Namespaced(graphics, "nosuchsource"), string.Empty));

        // A non-namespaced context keeps the legacy bare-name lookup.
        Assert.Same(hostTexture, ModelMesh.GetFixedFunctionTexture(material, "Texture0", graphics.Context, string.Empty));
    }

    // ---- Brief item 4 ----------------------------------------------------------------------------

    [GraphicsFact]
    public void ExternalTextureOnlyInTheHostFileSystemIsAnErrorNamingSourceUnitAndKey()
    {
        // The host (Generals) holds the image; the source directory does not.
        var hostFiles = new MemoryFileSystem();
        hostFiles.AddFile(PbrTexturePath, ReadFixture("base-color.png"));
        using var graphics = new TestGraphicsContext(hostFiles);
        var installer = new ImportedVisualInstaller(
            new PbrModelImporter(),
            new GltfAnimationImporter(GltfImportOptions.Default),
            new AssetImportContext(new MemoryFileSystem(), language: null),
            graphics.Context);

        var diagnostics = installer.Verify([Request(Ee2Source, PbrKey, unit: "Soldier")]);

        var error = Assert.Single(diagnostics);
        Assert.True(error.IsError, error.Message);
        AssertNamesSourceUnitAndKey(error.Message, "ee2", "Soldier", PbrKey);
        Assert.Contains(PbrTexturePath, error.Message, StringComparison.Ordinal);
    }

    /// <summary>Positive control: the same external texture verifies once the source directory holds it.</summary>
    [Fact]
    public void ExternalTextureInTheSourceFileSystemVerifies()
    {
        var sourceFiles = new MemoryFileSystem();
        sourceFiles.AddFile(PbrTexturePath, ReadFixture("base-color.png"));
        var installer = new ImportedVisualInstaller(
            new PbrModelImporter(),
            new GltfAnimationImporter(GltfImportOptions.Default),
            new AssetImportContext(sourceFiles, language: null));

        Assert.Empty(installer.Verify([Request(Ee2Source, PbrKey, unit: "Soldier")]));
    }

    // ---- Brief item 5 ----------------------------------------------------------------------------

    [GraphicsFact]
    public void MissingCompanionDataIsReportedWithSourceUnitAndKeyEvenWhenGlobalBareNamesExist()
    {
        using var graphics = new TestGraphicsContext();
        var store = graphics.Context.AssetStore;

        // Global bare-name assets with exactly the missing keys, and a bare-name texture.
        var staticFiles = new MemoryFileSystem();
        staticFiles.AddFile("static-triangle.glb", ReadFixture("static-triangle.glb"));
        staticFiles.AddFile("unit.glb", AnimatedGlb(quad: false, seconds: 1f));
        var globalModel = ImportedModelMaterializer.MaterializeModel(
            new GltfModelImporter(GltfImportOptions.Default).ImportModel("static-triangle.glb", new AssetImportContext(staticFiles, null))!,
            graphics.Context);
        globalModel.AssignImportedName("W3DContainer", "missing.glb");
        store.Models.Add(globalModel);
        var globalClip = ImportedAnimationMaterializer.Materialize(
            new GltfAnimationImporter(GltfImportOptions.Default).ImportAnimation(ClipKey, new AssetImportContext(staticFiles, null))!);
        globalClip.AssignImportedName("ModelAnimation", "missing.glb#animation=0");
        store.ModelAnimations.Add(globalClip);
        store.Textures.Add(new TextureAsset(CreateTexture(graphics.Device, 2), "foo"));

        Assert.NotNull(store.Models.GetByName("missing.glb"));
        Assert.NotNull(store.ModelAnimations.GetByName("missing.glb#animation=0"));
        Assert.NotNull(store.Textures.GetByName("foo"));

        var installer = new ImportedVisualInstaller(
            new FixedFunctionModelImporter(new GltfModelImporter(GltfImportOptions.Default), "foo"),
            new GltfAnimationImporter(GltfImportOptions.Default),
            new AssetImportContext(new MemoryFileSystem(), language: null),
            graphics.Context,
            textureProvider: new FakeTextureProvider(texelsPerSide: 2));

        var diagnostics = installer.Verify(
        [
            Request(Ee2Source, "missing.glb", unit: "Soldier"),
            Request(Ee2Source, "missing.glb#animation=0", unit: "Soldier", kind: VisualAssetKind.Animation),
            Request(Ee2Source, FixedFunctionKey, unit: "Soldier"),
        ]);

        Assert.Equal(3, diagnostics.Count);

        var missingModel = Assert.Single(diagnostics, d => d.Message.Contains("'missing.glb'", StringComparison.Ordinal));
        Assert.True(missingModel.IsError);
        AssertNamesSourceUnitAndKey(missingModel.Message, "ee2", "Soldier", "missing.glb");

        var missingClip = Assert.Single(diagnostics, d => d.Message.Contains("'missing.glb#animation=0'", StringComparison.Ordinal));
        Assert.True(missingClip.IsError);
        AssertNamesSourceUnitAndKey(missingClip.Message, "ee2", "Soldier", "missing.glb#animation=0");

        var missingTexture = Assert.Single(diagnostics, d => d.Message.Contains("'foo'", StringComparison.Ordinal));
        Assert.Equal(ImportDiagnosticSeverity.Warning, missingTexture.Severity);
        AssertNamesSourceUnitAndKey(missingTexture.Message, "ee2", "Soldier", FixedFunctionKey);
    }

    private static void AssertNamesSourceUnitAndKey(string message, string source, string unit, string key)
    {
        Assert.Contains($"'{source}'", message, StringComparison.Ordinal);
        Assert.Contains($"'{unit}'", message, StringComparison.Ordinal);
        Assert.Contains(key, message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Headless verification checks source files only; fixed-function texture availability is judged
    /// when a graphics context materializes the model (the existing headless EE2 contracts rely on this).
    /// </summary>
    [Fact]
    public void HeadlessVerifyLeavesFixedFunctionTexturesToGraphicsMaterialization()
    {
        var installer = new ImportedVisualInstaller(
            new FixedFunctionModelImporter(new GltfModelImporter(GltfImportOptions.Default), "foo"),
            new GltfAnimationImporter(GltfImportOptions.Default),
            new AssetImportContext(new MemoryFileSystem(), language: null));

        Assert.Empty(installer.Verify([Request(Ee2Source, FixedFunctionKey)]));
    }

    // ---- Brief item 6 ----------------------------------------------------------------------------

    [Fact]
    public void CaseSensitiveSourceKeepsCaseOnlyNamesDistinctWhileCaseInsensitiveSourceMergesThem()
    {
        var store = new AssetStore(SageGame.CncGenerals, null!, null!, null!, null!, null!, null!, OnDemandAssetLoadStrategy.None);
        store.PushScope();

        var ee = store.GetSourceContent(Ee2Source);
        ee.ObjectDefinitions.Add(new ObjectDefinition("Foo"));
        ee.ObjectDefinitions.Add(new ObjectDefinition("foo"));
        Assert.Equal(2, ee.ObjectDefinitions.Count);
        Assert.Equal("Foo", ee.ObjectDefinitions.GetByName("Foo")!.Name);
        Assert.Equal("foo", ee.ObjectDefinitions.GetByName("foo")!.Name);
        Assert.Equal("foo", ee.Find(new ContentId(Ee2Source, ContentKind.Unit, "foo"))!.Name);

        var generals = store.GetSourceContent(ContentSource.Generals);
        generals.ObjectDefinitions.Add(new ObjectDefinition("Foo"));
        generals.ObjectDefinitions.Add(new ObjectDefinition("foo"));
        Assert.Equal(1, generals.ObjectDefinitions.Count);
        Assert.Equal("Foo", generals.ObjectDefinitions.GetByName("foo")!.Name);
    }

    [Fact]
    public void PublishingCaseOnlyDifferentUnitNamesIsAllowedInACaseSensitiveSource()
    {
        var store = new AssetStore(SageGame.CncGenerals, null!, null!, null!, null!, null!, null!, OnDemandAssetLoadStrategy.None);
        store.PushScope();
        var publisher = new UnitContentPublisher(store);
        var provenance = new Provenance(Ee2Source.Id, "unit.ini", 1);
        var upper = new UnitRecord(new ContentId(Ee2Source, ContentKind.Unit, "Foo"), provenance) { MaxHealth = Authored.Of(new Quantity(100, QuantityUnit.HitPoints)) };
        var lower = new UnitRecord(new ContentId(Ee2Source, ContentKind.Unit, "foo"), provenance) { MaxHealth = Authored.Of(new Quantity(100, QuantityUnit.HitPoints)) };
        var set = new UnitContentSet(Ee2Source, [upper, lower], [upper.Id, lower.Id]);

        var result = publisher.Publish(Materialize(store, publisher, set));

        Assert.True(result.Succeeded, string.Join("\n", result.Diagnostics));
        Assert.Equal(2, store.GetSourceContent(Ee2Source).ObjectDefinitions.Count);
    }

    // ---- Helpers ---------------------------------------------------------------------------------

    private static ImportedVisualInstaller Installer(TestGraphicsContext graphics, ContentSource source, byte[] glb)
    {
        var files = new MemoryFileSystem();
        files.AddFile(ModelKey, glb);
        return new ImportedVisualInstaller(
            new GltfModelImporter(GltfImportOptions.Default),
            new GltfAnimationImporter(GltfImportOptions.Default),
            new AssetImportContext(files, language: null),
            graphics.Context);
    }

    private static PublishedUnitContent Publish(AssetStore store, UnitContentPublisher publisher, ContentSource source, ImportedVisualInstaller installer)
    {
        var content = Materialize(store, publisher, VisualSet(source));
        var result = publisher.Publish(content, installer);
        Assert.True(result.Succeeded, string.Join("\n", result.Diagnostics));
        return result.Published!;
    }

    private static MaterializedUnitContent Materialize(AssetStore store, UnitContentPublisher publisher, UnitContentSet set)
    {
        var resolution = UnitImportResolution.Resolve(set, UnitCapabilityRegistry.CreateDefault());
        Assert.True(resolution.Succeeded, string.Join("\n", resolution.Diagnostics.Where(d => d.IsError)));
        return UnitRuntimeMaterializer.Materialize(
            resolution,
            new UnitMaterializationContext(new UnitConversionPolicy(SageGame.CncGenerals), publisher.Lookup, visualStore: store));
    }

    /// <summary>A unit named Soldier with a visual that uses the shared source keys.</summary>
    private static UnitContentSet VisualSet(ContentSource source)
    {
        var provenance = new Provenance(source.Id, "unit.ini", 1);
        var visualId = new ContentId(source, ContentKind.VisualState, "SoldierArt");
        var unitId = new ContentId(source, ContentKind.Unit, "Soldier");
        var clips = new Dictionary<string, Authored<string>>
        {
            ["Idle"] = Authored.Of(ClipKey),
            ["Move"] = Authored.Of(ClipKey),
            ["Attack"] = Authored.Of(ClipKey),
            ["Death"] = Authored.Of(ClipKey),
        };
        var visual = new VisualStateRecord(visualId, provenance) { ModelKey = Authored.Of(ModelKey), StateAnimations = clips };
        var unit = new UnitRecord(unitId, provenance)
        {
            MaxHealth = Authored.Of(new Quantity(100, QuantityUnit.HitPoints)),
            Visual = Authored.Of(visualId),
        };
        return new UnitContentSet(source, [unit, visual], [unitId]);
    }

    private static VisualAssetRequest Request(
        ContentSource source,
        string key,
        string unit = "Soldier",
        VisualAssetKind kind = VisualAssetKind.Model)
    {
        var subject = new ContentId(source, ContentKind.VisualState, "SoldierArt");
        return new VisualAssetRequest(subject, kind, key, UnitVisualMaterializer.RuntimeName(source, key), new ContentId(source, ContentKind.Unit, unit));
    }

    private static AssetLoadContext Namespaced(TestGraphicsContext graphics, string textureNamespace)
    {
        var context = graphics.Context;
        return new AssetLoadContext(
            context.FileSystem,
            context.Language,
            context.GraphicsDevice,
            context.StandardGraphicsResources,
            context.ShaderResources,
            context.ShaderSetStore,
            context.AssetStore,
            textureNamespace);
    }

    /// <summary>A square RGBA8 texture of the given size; contents are not uploaded because tests only check identity and size.</summary>
    private static Texture CreateTexture(GraphicsDevice device, uint texelsPerSide)
    {
        return device.ResourceFactory.CreateTexture(TextureDescription.Texture2D(
            texelsPerSide,
            texelsPerSide,
            1,
            1,
            PixelFormat.R8_G8_B8_A8_UNorm,
            TextureUsage.Sampled));
    }

    private static byte[] ReadFixture(string name) => File.ReadAllBytes(Path.Combine(FixtureRoot, name));

    /// <summary>
    /// A project-authored GLB: a single arm node holding a triangle or a quad, with one rotation clip
    /// that runs for <paramref name="seconds"/>. Sources differ in geometry and clip length.
    /// </summary>
    private static byte[] AnimatedGlb(bool quad, float seconds)
    {
        var root = SharpGLTF.Schema2.ModelRoot.CreateModel();
        var scene = root.UseScene(0);
        var node = scene.CreateNode("arm");
        var mesh = root.CreateMesh("armMesh");
        node.Mesh = mesh;
        var primitive = mesh.CreatePrimitive();

        Vector3[] positions = quad
            ? [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), new(1, 1, 0)]
            : [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)];
        ushort[] indices = quad ? [0, 1, 2, 2, 1, 3] : [0, 1, 2];

        primitive.SetVertexAccessor("POSITION", VertexAccessor(root, "POSITION", positions));
        primitive.SetVertexAccessor("NORMAL", VertexAccessor(root, "NORMAL", positions.Select(_ => Vector3.UnitZ).ToArray()));
        primitive.SetIndexAccessor(IndexAccessor(root, indices));

        var animation = root.CreateAnimation("spin");
        animation.CreateRotationChannel(
            node,
            new SortedDictionary<float, Quaternion>
            {
                [0f] = Quaternion.Identity,
                [seconds] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4),
            },
            linear: true);

        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.glb");
        try
        {
            root.SaveGLB(path);
            return File.ReadAllBytes(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static SharpGLTF.Schema2.Accessor VertexAccessor(SharpGLTF.Schema2.ModelRoot root, string name, Vector3[] values)
    {
        var floats = new float[values.Length * 3];
        for (var i = 0; i < values.Length; i++)
        {
            floats[i * 3] = values[i].X;
            floats[i * 3 + 1] = values[i].Y;
            floats[i * 3 + 2] = values[i].Z;
        }

        var bytes = new byte[floats.Length * 4];
        System.Buffer.BlockCopy(floats, 0, bytes, 0, bytes.Length);
        var accessor = root.CreateAccessor(name);
        accessor.SetVertexData(
            root.UseBufferView(bytes),
            0,
            values.Length,
            new AttributeFormat(DimensionType.VEC3, EncodingType.FLOAT));
        return accessor;
    }

    private static SharpGLTF.Schema2.Accessor IndexAccessor(SharpGLTF.Schema2.ModelRoot root, ushort[] indices)
    {
        var bytes = new byte[indices.Length * 2];
        System.Buffer.BlockCopy(indices, 0, bytes, 0, bytes.Length);
        var accessor = root.CreateAccessor("INDICES");
        accessor.SetIndexData(root.UseBufferView(bytes), 0, indices.Length, IndexEncodingType.UNSIGNED_SHORT);
        return accessor;
    }

    private static ImportedMaterial FixedFunctionMaterial(string texture0)
    {
        return new ImportedMaterial(
            ImportedMaterial.FixedFunctionFamily,
            ImportedCullMode.Back,
            depthWriteEnabled: true,
            depthComparison: ImportedDepthComparison.LessEqual,
            blendEnabled: false,
            sourceBlendFactor: ImportedBlendFactor.One,
            destinationColorBlendFactor: ImportedBlendFactor.Zero,
            destinationAlphaBlendFactor: ImportedBlendFactor.Zero,
            new ImportedFixedFunctionShading(
                diffuseLightingType: ImportedDiffuseLightingType.Modulate,
                specularEnabled: false,
                texturingEnabled: true,
                secondaryTextureColorBlend: ImportedSecondaryTextureBlend.Disable,
                secondaryTextureAlphaBlend: ImportedSecondaryTextureBlend.Disable,
                alphaTest: false,
                ambient: new Vector3(0.1f, 0.2f, 0.3f),
                diffuse: new Vector3(0.4f, 0.5f, 0.6f),
                specular: Vector3.Zero,
                emissive: Vector3.Zero,
                shininess: 1.0f,
                opacity: 1.0f,
                textureStageCount: 1,
                DefaultTextureMapping(),
                DefaultTextureMapping()),
            [ImportedMaterialProperty.FromTextureName("Texture0", texture0)]);
    }

    private static ImportedTextureMapping DefaultTextureMapping()
    {
        return new ImportedTextureMapping(
            ImportedTextureMappingType.Uv,
            Vector2.Zero,
            Vector2.One,
            Vector2.Zero,
            Vector2.One,
            Vector2.One,
            Vector2.Zero,
            Vector2.One,
            speed: 0.1f,
            fps: 1.0f,
            log2Width: 1,
            stepsPerSecond: 0.0f);
    }

    /// <summary>A one-triangle model carrying the given material.</summary>
    private static ImportedModel TriangleModel(string name, ImportedMaterial material)
    {
        var vertices = new[]
        {
            new ImportedVertex(new Vector3(0, 0, 0), Vector3.UnitZ),
            new ImportedVertex(new Vector3(1, 0, 0), Vector3.UnitZ),
            new ImportedVertex(new Vector3(0, 1, 0), Vector3.UnitZ),
        };
        var mesh = new ImportedMesh(
            vertices,
            [0, 1, 2],
            new AxisAlignedBoundingBox(new Vector3(0, 0, 0), new Vector3(1, 1, 0)),
            new BoundingSphere(new Vector3(0.5f, 0.5f, 0), 1f),
            hidden: false,
            cameraOriented: false,
            hasHouseColor: false,
            isSkinned: false,
            materials: [material],
            meshParts:
            [
                new ImportedMeshPart(
                    textureCoordinates0: [new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1)],
                    textureCoordinates1: null,
                    startIndex: 0,
                    indexCount: 3,
                    blendEnabled: false,
                    materialIndex: 0),
            ]);

        return new ImportedModel(
            name,
            new ImportedSkeleton("TestHierarchy", [new ImportedBone("root", -1, Vector3.Zero, Quaternion.Identity)]),
            [new ImportedSubObject("TestContainer.MeshA", "MeshA", 0, mesh)],
            ImportedSkeletonOrigin.Embedded);
    }

    /// <summary>A fixed-function model that names one texture by bare source name, plus a glTF fallback.</summary>
    private sealed class FixedFunctionModelImporter(IModelImporter fallback, string texture0) : IModelImporter
    {
        public string Id => "TEST_FIXED_FUNCTION";

        public ImportedModel? ImportModel(string name, AssetImportContext context)
        {
            return name == FixedFunctionKey
                ? TriangleModel("FixedFunctionModel", FixedFunctionMaterial(texture0))
                : fallback.ImportModel(name, context);
        }

        public ImportedSkeleton? ImportSkeleton(string name, AssetImportContext context) => null;
    }

    /// <summary>A PBR model whose base-colour texture is an external virtual path.</summary>
    private sealed class PbrModelImporter : IModelImporter
    {
        public string Id => "TEST_PBR";

        public ImportedModel? ImportModel(string name, AssetImportContext context)
        {
            if (name != PbrKey)
            {
                return null;
            }

            var baseColor = new ImportedTextureBinding(
                ImportedImageSource.CreateVirtualPath(PbrTexturePath),
                uvSet: 0,
                new ImportedSampler(),
                ImportedTextureRole.BaseColor);
            var payload = new ImportedPbrMetallicRoughness(baseColorTexture: baseColor);
            return TriangleModel("PbrModel", ImportedMaterial.CreatePbrMetallicRoughness(payload));
        }

        public ImportedSkeleton? ImportSkeleton(string name, AssetImportContext context) => null;
    }

    /// <summary>Supplies named textures of a fixed size, standing for a source's decoded texture cache.</summary>
    private sealed class FakeTextureProvider(int texelsPerSide = 1, params string[] names) : IImportedTextureProvider
    {
        public bool Exists(string name) => names.Contains(name, StringComparer.Ordinal);

        public Texture Create(GraphicsDevice device, string name)
        {
            return CreateTexture(device, (uint)texelsPerSide);
        }
    }
}
