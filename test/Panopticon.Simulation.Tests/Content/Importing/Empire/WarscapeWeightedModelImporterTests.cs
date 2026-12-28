using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.Warscape;
using Panopticon.FileFormats.Pack;
using Panopticon.IO;
using Panopticon.Tests.Content;
using Panopticon.Tests.Content.Importing.Shogun2;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>Install-free tests of the weighted-mesh importer: skeleton fit, bind geometry, reduction, basis, equipment.</summary>
public sealed class WarscapeWeightedModelImporterTests
{
    private const string ModelPath = "unitmodels/test/unit_lod1.variant_weighted_mesh";
    private const string TPosePath = "animations/reference/tpose.anim";
    private const float Epsilon = 1e-4f;

    private static readonly Vector3[] HumanOffsets = [new(0, 0, 0), new(-1, 0, 0), new(1, 0, 0), new(0, 2, 0)];
    private static readonly string[] HumanNames = ["Hips", "LeftFoot", "RightFoot", "Head"];
    private static readonly Vector3[] SixOffsets = [new(0, 0, 0), new(2, 0, 0), new(4, 0, 0), new(6, 0, 0), new(8, 0, 0), new(10, 0, 0)];
    private static readonly Vector3 Zero = Vector3.Zero;

    [Fact]
    public void OneFitSucceedsAndNamesTheSkeleton()
    {
        byte[] bytes = BuildFile(
            Consistent(new Vector3(0, 1, 0), HumanOffsets, (0u, 0.5f), (1u, 0.5f)),
            Consistent(new Vector3(0.5f, 1, 0), HumanOffsets, (0u, 0.5f), (1u, 0.5f)),
            Consistent(new Vector3(0, 1, 0.5f), HumanOffsets, (0u, 0.5f), (1u, 0.5f)));

        ImportedModel model = Import(bytes, [Reference("human", HumanOffsets)]);

        Assert.Equal("human", model.Skeleton.Name);
        Assert.Equal(ImportedSkeletonOrigin.Referenced, model.SkeletonOrigin);
    }

    [Fact]
    public void NoSkeletonFitsIsInvalidData()
    {
        byte[] bytes = BuildFile(Inconsistent(), Inconsistent(), Inconsistent());

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Import(bytes, [Reference("human", HumanOffsets)]));

        Assert.Contains(ModelPath, exception.Message, StringComparison.Ordinal);
        Assert.Contains("no skeleton fits", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoEligibleFitsAreAmbiguous()
    {
        byte[] bytes = BuildFile(
            Consistent(new Vector3(0, 1, 0), HumanOffsets, (0u, 0.5f), (1u, 0.5f)),
            Consistent(new Vector3(0.5f, 1, 0), HumanOffsets, (0u, 0.5f), (1u, 0.5f)),
            Consistent(new Vector3(0, 1, 0.5f), HumanOffsets, (0u, 0.5f), (1u, 0.5f)));
        var horse = Reference("horse", [HumanOffsets[0], HumanOffsets[1]]);

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Import(bytes, [Reference("human", HumanOffsets), horse]));

        Assert.Contains("ambiguous", exception.Message, StringComparison.Ordinal);
        Assert.Contains("human", exception.Message, StringComparison.Ordinal);
        Assert.Contains("horse", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void JointCountMatchingNoSkeletonIsInvalidData()
    {
        byte[] bytes = BuildFile(
            Vertex(Inf(5u, Zero, 0.5f), Inf(0u, Zero, 0.5f)),
            Vertex(Inf(5u, Zero, 0.5f), Inf(0u, Zero, 0.5f)),
            Vertex(Inf(5u, Zero, 0.5f), Inf(0u, Zero, 0.5f)));

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Import(
            bytes,
            [Reference("human", HumanOffsets), Reference("horse", [HumanOffsets[0], HumanOffsets[1], HumanOffsets[2]])]));

        Assert.Contains("joint count matches no skeleton", exception.Message, StringComparison.Ordinal);
        Assert.Contains("joint 5", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FileWithoutFitEvidenceIsInvalidData()
    {
        byte[] bytes = BuildFile(Vertex(Inf(0u, Zero, 1f)), Vertex(Inf(0u, Zero, 1f)), Vertex(Inf(0u, Zero, 1f)));

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Import(bytes, [Reference("human", HumanOffsets)]));

        Assert.Contains("no fit evidence", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OutOfRangeJointOnZeroWeightInfluenceIsInvalidData()
    {
        byte[] bytes = BuildFile(
            Consistent(new Vector3(0, 1, 0), HumanOffsets, (0u, 0.5f), (1u, 0.5f)),
            Consistent(new Vector3(0.5f, 1, 0), HumanOffsets, (0u, 0.5f), (1u, 0.5f)),
            Vertex(Inf(0u, Zero, 1f), Inf(9u, Zero, 0f)));

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() => Import(bytes, [Reference("human", HumanOffsets)]));

        Assert.Contains("joint 9", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void BindGeometryUsesEveryInfluenceBeforeReduction()
    {
        var worlds = SixOffsets.Select(offset => Matrix4x4.CreateTranslation(offset)).ToArray();
        float[] weights = [0.3f, 0.25f, 0.2f, 0.15f, 0.07f, 0.03f];
        var influences = new List<WarscapeWeightedInfluence>();
        for (int index = 0; index < weights.Length; index++)
        {
            influences.Add(new WarscapeWeightedInfluence((uint)index, new Vector3(index, 1, 0), new Vector3(0, 1, 0), weights[index]));
        }

        WarscapeWeightedBindVertex bind = WarscapeWeightedBindGeometry.Bind(influences, worlds);

        Vector3 expected = Vector3.Zero;
        for (int index = 0; index < weights.Length; index++)
        {
            expected += weights[index] * (new Vector3(index, 1, 0) + SixOffsets[index]);
        }

        Vector3 reducedFirst = Vector3.Zero;
        for (int index = 0; index < 4; index++)
        {
            reducedFirst += weights[index] * (new Vector3(index, 1, 0) + SixOffsets[index]);
        }

        reducedFirst /= 0.9f;
        AssertNear(expected, bind.Position);
        Assert.True(Vector3.Distance(reducedFirst, bind.Position) > 0.01f, "bind must differ from the reduced-first position");
        AssertNear(new Vector3(0, 1, 0), bind.Normal);
        Assert.Equal(WarscapeWeightedNormalSource.Summed, bind.NormalSource);
    }

    [Fact]
    public void CancellingNormalsFallBackToTheHighestWeightInfluence()
    {
        var worlds = new[] { Matrix4x4.Identity, Matrix4x4.Identity };
        var influences = new[]
        {
            new WarscapeWeightedInfluence(0, Zero, new Vector3(0, 1, 0), 0.5f),
            new WarscapeWeightedInfluence(1, Zero, new Vector3(0, -1, 0), 0.5f),
        };

        WarscapeWeightedBindVertex bind = WarscapeWeightedBindGeometry.Bind(influences, worlds);

        Assert.Equal(WarscapeWeightedNormalSource.HighestWeight, bind.NormalSource);
        AssertNear(new Vector3(0, 1, 0), bind.Normal);
    }

    [Fact]
    public void FourLargestAreKeptRenormalisedAndReportedOnce()
    {
        var diagnostics = new ExternalImportDiagnostics();
        byte[] bytes = BuildFile(
            Consistent(new Vector3(1, 0, 0), SixOffsets, Six()),
            Consistent(new Vector3(0, 1, 0), SixOffsets, Six()),
            Consistent(new Vector3(0, 0, 1), SixOffsets, Six()));

        ImportedModel model = Import(bytes, [Reference("human", SixOffsets)], diagnostics);

        ExternalImportDiagnostic diagnostic = Assert.Single(diagnostics.Entries, entry => entry.Reason == "influences_reduced");
        Assert.Contains("3 vertices", diagnostic.Slot, StringComparison.Ordinal);
        Assert.Contains("max dropped weight 0.1000", diagnostic.Slot, StringComparison.Ordinal);

        var mesh = (ImportedMesh)model.SubObjects[0].RenderObject;
        Assert.Equal(0u, mesh.Vertices[0].BoneIndex0);
        Assert.Equal(3u, mesh.Vertices[0].BoneIndex3);
        Assert.True(MathF.Abs(mesh.Vertices[0].BoneWeight0 - 0.3f / 0.9f) < Epsilon);
        Assert.True(MathF.Abs(mesh.Vertices[0].BoneWeight3 - 0.15f / 0.9f) < Epsilon);
    }

    [Fact]
    public void ReducerKeepsStoredOrderOnTies()
    {
        var influences = new[]
        {
            Inf(4u, Zero, 0.2f), Inf(3u, Zero, 0.2f), Inf(2u, Zero, 0.2f), Inf(1u, Zero, 0.2f), Inf(0u, Zero, 0.2f),
        }.Select(spec => new WarscapeWeightedInfluence(spec.Joint, spec.Position, spec.Normal, spec.Weight)).ToList();

        WarscapeWeightedSlots slots = WarscapeWeightedInfluenceReducer.Reduce(ModelPath, "body", 0, influences, 6);

        Assert.Equal(new uint[] { 4, 3, 2, 1 }, slots.Joints);
        foreach (float weight in slots.Weights)
        {
            Assert.True(MathF.Abs(weight - 0.25f) < Epsilon);
        }

        Assert.True(MathF.Abs(slots.DroppedWeight - 0.2f) < Epsilon);
    }

    [Fact]
    public void RepeatedJointIsMergedAndFlagged()
    {
        var influences = new List<WarscapeWeightedInfluence>
        {
            new(0, Zero, Vector3.UnitZ, 0.5f),
            new(0, Zero, Vector3.UnitZ, 0.5f),
        };

        WarscapeWeightedSlots slots = WarscapeWeightedInfluenceReducer.Reduce(ModelPath, "body", 0, influences, 6);

        Assert.True(slots.RepeatsJoint);
        Assert.Equal(0u, slots.Joints[0]);
        Assert.True(MathF.Abs(slots.Weights[0] - 1f) < Epsilon);
    }

    [Fact]
    public void ReducerRejectsJointOutsideTheSkeleton()
    {
        var influences = new List<WarscapeWeightedInfluence> { new(9, Zero, Vector3.UnitZ, 0f), new(0, Zero, Vector3.UnitZ, 1f) };

        InvalidDataException exception = Assert.Throws<InvalidDataException>(() =>
            WarscapeWeightedInfluenceReducer.Reduce(ModelPath, "body", 0, influences, 6));

        Assert.Contains("outside the skeleton's 6 bones", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SkinIsIdentityAtBindAndRotatedBoneMovesItsVertices()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(TPosePath, TPoseAnim());
        fileSystem.AddFile(ModelPath, BuildFile(
            Consistent(new Vector3(0, 1, 0), HumanOffsets, (0u, 0.5f), (1u, 0.5f)),
            Consistent(new Vector3(0.5f, 1, 0), HumanOffsets, (0u, 0.5f), (1u, 0.5f)),
            Consistent(new Vector3(0, 1, 0.5f), HumanOffsets, (0u, 0.5f), (1u, 0.5f))));
        ImportedModel model = new WarscapeWeightedModelImporter(null).ImportModel(ModelPath, new AssetImportContext(fileSystem, null))!;
        var mesh = (ImportedMesh)model.SubObjects[0].RenderObject;

        Matrix4x4[] bind = model.Skeleton.Bones.Select(bone => bone.InverseBindMatrix * bone.BindLocalMatrix).ToArray();
        foreach (Matrix4x4 skin in bind)
        {
            AssertMatrixNear(Matrix4x4.Identity, skin);
        }

        Matrix4x4[] posed = (Matrix4x4[])bind.Clone();
        posed[1] = model.Skeleton.Bones[1].InverseBindMatrix * (Matrix4x4.CreateRotationZ(0.5f) * model.Skeleton.Bones[1].BindLocalMatrix);

        foreach (ImportedVertex vertex in mesh.Vertices)
        {
            Vector3 atBind = Skin(vertex, bind);
            AssertNear(vertex.Position, atBind);

            Vector3 moved = Skin(vertex, posed);
            Vector3 expected = 0.5f * vertex.Position + 0.5f * Vector3.Transform(vertex.Position, posed[1]);
            AssertNear(expected, moved);
            Assert.True(Vector3.Distance(moved, vertex.Position) > 0.01f, "a vertex weighted to the rotated bone must move");
        }
    }

    [Fact]
    public void BasisPlacesForwardOnEngineXAndLeftJointsOnPositiveY()
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(TPosePath, TPoseAnim());
        fileSystem.AddFile(ModelPath, BuildFile(
            Consistent(new Vector3(0, 0, 1), HumanOffsets, (0u, 0.5f), (1u, 0.5f)),
            Consistent(new Vector3(0, 1, 0), HumanOffsets, (0u, 0.5f), (1u, 0.5f)),
            Consistent(new Vector3(1, 0, 0), HumanOffsets, (0u, 0.5f), (1u, 0.5f))));

        ImportedModel model = new WarscapeWeightedModelImporter(null).ImportModel(ModelPath, new AssetImportContext(fileSystem, null))!;
        var mesh = (ImportedMesh)model.SubObjects[0].RenderObject;

        Assert.Equal("LeftFoot", model.Skeleton.Bones[1].Name);
        Assert.True(model.Skeleton.Bones[1].BindTranslation.Y > 0);
        Assert.Equal("RightFoot", model.Skeleton.Bones[2].Name);
        Assert.True(model.Skeleton.Bones[2].BindTranslation.Y < 0);
        AssertNear(new Vector3(1, 0, 0), mesh.Vertices[0].Position);
        AssertNear(new Vector3(0, 0, 1), mesh.Vertices[1].Position);
    }

    [Fact]
    public void FaceNormalsAgreeWithVertexNormalsAfterWindingSwap()
    {
        var model = Import(BuildFile(
            Consistent(Zero, HumanOffsets, (0u, 0.5f), (1u, 0.5f)),
            Consistent(new Vector3(1, 0, 0), HumanOffsets, (0u, 0.5f), (1u, 0.5f)),
            Consistent(new Vector3(0, 1, 0), HumanOffsets, (0u, 0.5f), (1u, 0.5f))), [Reference("human", HumanOffsets)]);
        var mesh = (ImportedMesh)model.SubObjects[0].RenderObject;

        Assert.Equal(new ushort[] { 0, 2, 1 }, mesh.Indices);
        Vector3 p0 = mesh.Vertices[mesh.Indices[0]].Position;
        Vector3 p1 = mesh.Vertices[mesh.Indices[1]].Position;
        Vector3 p2 = mesh.Vertices[mesh.Indices[2]].Position;
        Vector3 face = Vector3.Cross(p1 - p0, p2 - p0);
        Assert.True(Vector3.Dot(face, mesh.Vertices[0].Normal) > 0);
    }

    [Fact]
    public void EquipmentRecordIsHiddenWithOneDiagnostic()
    {
        var diagnostics = new ExternalImportDiagnostics();
        byte[] bytes = WarscapeWeightedBuilder.Build(new WarscapeWeightedFileSpec
        {
            Parts =
            [
                new WarscapeWeightedPartSpec
                {
                    Name = "body",
                    Vertices =
                    [
                        Consistent(new Vector3(0, 1, 0), HumanOffsets, (0u, 0.5f), (1u, 0.5f)),
                        Consistent(new Vector3(0.5f, 1, 0), HumanOffsets, (0u, 0.5f), (1u, 0.5f)),
                        Consistent(new Vector3(0, 1, 0.5f), HumanOffsets, (0u, 0.5f), (1u, 0.5f)),
                    ],
                    Indices = [0, 1, 2],
                },
            ],
            Equipment = [new WarscapeWeightedEquipmentSpec()],
        });

        ImportedModel model = Import(bytes, [Reference("human", HumanOffsets)], diagnostics);

        Assert.Equal(2, model.SubObjects.Count);
        Assert.False(((ImportedMesh)model.SubObjects[0].RenderObject).Hidden);
        Assert.True(((ImportedMesh)model.SubObjects[1].RenderObject).Hidden);
        ExternalImportDiagnostic diagnostic = Assert.Single(diagnostics.Entries, entry => entry.Reason == "equipment_records_hidden");
        Assert.Contains("1 records, codes [42]", diagnostic.Slot, StringComparison.Ordinal);
    }

    [Fact]
    public void EquipmentOnlyFileImportsEveryRecordHidden()
    {
        var diagnostics = new ExternalImportDiagnostics();
        byte[] bytes = WarscapeWeightedBuilder.Build(new WarscapeWeightedFileSpec
        {
            Equipment = [new WarscapeWeightedEquipmentSpec { Code = 7 }],
        });

        ImportedModel model = Import(bytes, [], diagnostics);

        ImportedSubObject sub = Assert.Single(model.SubObjects);
        Assert.True(((ImportedMesh)sub.RenderObject).Hidden);
        Assert.Equal(ImportedSkeletonOrigin.Default, model.SkeletonOrigin);
        ExternalImportDiagnostic hidden = Assert.Single(diagnostics.Entries, entry => entry.Reason == "equipment_records_hidden");
        Assert.Contains("1 records, codes [7]", hidden.Slot, StringComparison.Ordinal);
    }

    [Fact]
    public void ShipPathIsNotSupported()
    {
        using var fileSystem = new MemoryFileSystem();
        var importer = new WarscapeWeightedModelImporter(null, []);

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() =>
            importer.ImportModel("CampaignPieces/Ship_Frigate.variant_weighted_mesh", new AssetImportContext(fileSystem, null)));

        Assert.Equal("ship content is out of scope", exception.Message);
    }

    [Fact]
    public void StoredTangentAndBinormalBlendEveryInfluenceByItsWeight()
    {
        // Joint 0 turns 90 degrees about Z. Joint 1 turns 90 degrees about X and sits 3 m along X. Row-vector convention.
        // Weights 0.7 on joint 0 and 0.3 on joint 1. The stored vectors are the same local vectors for every vertex.
        Matrix4x4[] worlds =
        [
            Matrix4x4.CreateRotationZ(MathF.PI / 2f),
            Matrix4x4.CreateRotationX(MathF.PI / 2f) * Matrix4x4.CreateTranslation(3f, 0f, 0f),
        ];
        Matrix4x4[] inverses = worlds.Select(world => { Matrix4x4.Invert(world, out Matrix4x4 inverse); return inverse; }).ToArray();
        var reference = new WarscapeWeightedReference(
            "human",
            new ImportedSkeleton(
                "human",
                [
                    new ImportedBone("bone0", -1, Vector3.Zero, Quaternion.Identity),
                    new ImportedBone("bone1", -1, Vector3.Zero, Quaternion.Identity),
                ]),
            worlds);

        Vector3[] points = [new(1f, 2f, 3f), new(2f, 0f, 1f), new(0f, 1f, 2f)];
        var vertices = points.Select(p => new WarscapeWeightedVertexSpec
        {
            VectorA = new Vector3(1f, 0f, 0f),
            VectorB = new Vector3(0f, 1f, 0f),
            Influences =
            [
                Inf(0u, Vector3.Transform(p, inverses[0]), 0.7f),
                Inf(1u, Vector3.Transform(p, inverses[1]), 0.3f),
            ],
        }).ToArray();
        var bytes = WarscapeWeightedBuilder.Build(new WarscapeWeightedFileSpec
        {
            Parts = [new WarscapeWeightedPartSpec { Name = "body", Vertices = vertices, Indices = [0, 1, 2] }],
        });

        ImportedMesh mesh = (ImportedMesh)Assert.Single(Import(bytes, [reference]).SubObjects).RenderObject;

        // Each influence rotates the stored vector with its own world (joint 0: (1,0,0)->(0,1,0), (0,1,0)->(-1,0,0);
        // joint 1: (1,0,0)->(1,0,0), (0,1,0)->(0,0,1)). Blend by 0.7 and 0.3 in the source space, then engine (z, -x, y):
        //   tangent  0.7*(0,1,0) + 0.3*(1,0,0) = (0.3, 0.7, 0)   -> engine (0, -0.3, 0.7)   -> (0, -0.39392, 0.91915)
        //   binormal 0.7*(-1,0,0) + 0.3*(0,0,1) = (-0.7, 0, 0.3) -> engine (0.3, 0.7, 0)    -> (0.39392, 0.91915, 0)
        // First-influence-only, an unweighted average, swapped weights, or an untransformed vector each give other values.
        for (int index = 0; index < vertices.Length; index++)
        {
            ImportedVertex actual = mesh.Vertices[index];
            AssertWithin(new Vector3(0f, -0.39392f, 0.91915f), actual.Tangent!.Value, 1e-4f);
            AssertWithin(new Vector3(0.39392f, 0.91915f, 0f), actual.Binormal!.Value, 1e-4f);
        }
    }

    private static void AssertWithin(Vector3 expected, Vector3 actual, float tolerance)
    {
        Assert.InRange(Vector3.Distance(expected, actual), 0, tolerance);
    }

    private static WarscapeWeightedInfluenceSpec Inf(uint joint, Vector3 local, float weight)
    {
        return new WarscapeWeightedInfluenceSpec(joint, local, Vector3.UnitZ, weight);
    }

    private static (uint Joint, float Weight)[] Six()
    {
        return [(0u, 0.3f), (1u, 0.25f), (2u, 0.2f), (3u, 0.15f), (4u, 0.07f), (5u, 0.03f)];
    }

    private static WarscapeWeightedVertexSpec Vertex(params WarscapeWeightedInfluenceSpec[] influences)
    {
        return new WarscapeWeightedVertexSpec { Influences = influences };
    }

    /// <summary>Influences whose local positions put every joint's prediction at the world point <paramref name="p"/>.</summary>
    private static WarscapeWeightedVertexSpec Consistent(Vector3 p, Vector3[] offsets, params (uint Joint, float Weight)[] weights)
    {
        return new WarscapeWeightedVertexSpec
        {
            Influences = weights.Select(weight => Inf(weight.Joint, p - offsets[weight.Joint], weight.Weight)).ToList(),
        };
    }

    /// <summary>Two influences whose predictions are 1 m apart.</summary>
    private static WarscapeWeightedVertexSpec Inconsistent()
    {
        return Vertex(Inf(0u, new Vector3(0, 1, 0), 0.5f), Inf(1u, new Vector3(0, 1, 0), 0.5f));
    }

    private static WarscapeWeightedReference Reference(string family, Vector3[] offsets)
    {
        var bones = new ImportedBone[offsets.Length];
        var worlds = new Matrix4x4[offsets.Length];
        for (int index = 0; index < offsets.Length; index++)
        {
            bones[index] = new ImportedBone($"bone{index}", -1, offsets[index], Quaternion.Identity);
            worlds[index] = Matrix4x4.CreateTranslation(offsets[index]);
        }

        return new WarscapeWeightedReference(family, new ImportedSkeleton(family, bones), worlds);
    }

    private static byte[] BuildFile(params WarscapeWeightedVertexSpec[] vertices)
    {
        return WarscapeWeightedBuilder.Build(new WarscapeWeightedFileSpec
        {
            Parts = [new WarscapeWeightedPartSpec { Name = "body", Vertices = vertices, Indices = [0, 1, 2] }],
        });
    }

    private static ImportedModel Import(
        byte[] bytes,
        IReadOnlyList<WarscapeWeightedReference> references,
        ExternalImportDiagnostics? diagnostics = null)
    {
        using var fileSystem = new MemoryFileSystem();
        fileSystem.AddFile(ModelPath, bytes);
        var importer = new WarscapeWeightedModelImporter(diagnostics, references);
        return importer.ImportModel(ModelPath, new AssetImportContext(fileSystem, null))!;
    }

    private static byte[] TPoseAnim()
    {
        var bones = HumanNames.Select(name => (name, -1)).ToList();
        var frame = HumanOffsets.Select(offset => (offset, Quaternion.Identity)).ToList();
        return SyntheticAnimBuilder.Build(bones, new List<IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>> { frame });
    }

    private static Vector3 Skin(ImportedVertex vertex, Matrix4x4[] skins)
    {
        var slots = new[] { vertex.BoneIndex0, vertex.BoneIndex1, vertex.BoneIndex2, vertex.BoneIndex3 };
        var weights = new[] { vertex.BoneWeight0, vertex.BoneWeight1, vertex.BoneWeight2, vertex.BoneWeight3 };
        Vector3 sum = Vector3.Zero;
        for (int slot = 0; slot < 4; slot++)
        {
            sum += weights[slot] * Vector3.Transform(vertex.Position, skins[slots[slot]]);
        }

        return sum;
    }

    private static void AssertNear(Vector3 expected, Vector3 actual)
    {
        Assert.True(Vector3.Distance(expected, actual) <= Epsilon, $"expected {expected}, actual {actual}");
    }

    private static void AssertMatrixNear(Matrix4x4 expected, Matrix4x4 actual)
    {
        Assert.True(
            MathF.Abs(expected.M11 - actual.M11) < Epsilon && MathF.Abs(expected.M22 - actual.M22) < Epsilon
            && MathF.Abs(expected.M33 - actual.M33) < Epsilon && MathF.Abs(expected.M44 - actual.M44) < Epsilon
            && MathF.Abs(expected.M41 - actual.M41) < Epsilon && MathF.Abs(expected.M42 - actual.M42) < Epsilon
            && MathF.Abs(expected.M43 - actual.M43) < Epsilon,
            $"expected {expected}, actual {actual}");
    }
}
