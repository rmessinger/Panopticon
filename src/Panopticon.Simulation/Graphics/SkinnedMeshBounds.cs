using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Graphics.Shaders;
using Panopticon.Mathematics;

namespace Panopticon.Graphics;

/// <summary>
/// Conservative model-space bounds of the positions a skinned mesh draws. The skinning shader sums
/// S[bone] * p * weight over four slots (p0 for slots 0, 2 and 3, p1 for slot 1), without normalising the weights.
/// Each bone gets a bind-space box; the posed boxes are unioned, then a weight-sum envelope bounds the weighted sum.
/// </summary>
internal sealed class SkinnedMeshBounds
{
    /// <summary>Box that is never culled. Small enough that plane dot products stay finite.</summary>
    public static readonly AxisAlignedBoundingBox Unbounded = new(new Vector3(-1e30f), new Vector3(1e30f));

    // Outward pad, relative to the coordinate magnitude, that absorbs float rounding in the centre and half-extent form.
    private const float RoundingPad = 1e-5f;

    // Sorted, distinct bones that carry a non-zero weight. Fixed at creation; morph does not change weights.
    private readonly uint[] _boneIds;
    private readonly AxisAlignedBoundingBox[] _boneBoxes;

    private float _positiveSumMin;
    private float _positiveSumMax;
    private float _negativeSumMax;
    private bool _unboundable;

    private SkinnedMeshBounds(uint[] boneIds)
    {
        _boneIds = boneIds;
        _boneBoxes = new AxisAlignedBoundingBox[boneIds.Length];
    }

    /// <summary>Builds the bind-pose bounds from the vertices.</summary>
    public static SkinnedMeshBounds Create(ReadOnlySpan<MeshShaderResources.MeshVertex.Basic> vertices)
    {
        var bones = new SortedSet<uint>();
        foreach (var vertex in vertices)
        {
            AddWeightedBone(bones, vertex.BoneIndex0, vertex.BoneWeight0);
            AddWeightedBone(bones, vertex.BoneIndex1, vertex.BoneWeight1);
            AddWeightedBone(bones, vertex.BoneIndex2, vertex.BoneWeight2);
            AddWeightedBone(bones, vertex.BoneIndex3, vertex.BoneWeight3);
        }

        var bounds = new SkinnedMeshBounds(new uint[bones.Count]);
        bones.CopyTo(bounds._boneIds);
        bounds.Rebuild(vertices);
        return bounds;
    }

    /// <summary>
    /// A same-layout copy with empty boxes. Call <see cref="Rebuild"/> before querying. Used for per-instance morph state.
    /// </summary>
    public SkinnedMeshBounds CreateCopy()
    {
        return new SkinnedMeshBounds(_boneIds);
    }

    /// <summary>
    /// Recomputes the boxes from the vertices, which must have the bone layout this instance was created from.
    /// Allocation-free.
    /// </summary>
    public void Rebuild(ReadOnlySpan<MeshShaderResources.MeshVertex.Basic> vertices)
    {
        for (var b = 0; b < _boneBoxes.Length; b++)
        {
            _boneBoxes[b] = new AxisAlignedBoundingBox(
                new Vector3(float.PositiveInfinity),
                new Vector3(float.NegativeInfinity));
        }

        _positiveSumMin = float.PositiveInfinity;
        _positiveSumMax = float.NegativeInfinity;
        _negativeSumMax = 0f;
        _unboundable = false;

        for (var i = 0; i < vertices.Length; i++)
        {
            var vertex = vertices[i];
            if (!float.IsFinite(vertex.BoneWeight0) || !float.IsFinite(vertex.BoneWeight1) ||
                !float.IsFinite(vertex.BoneWeight2) || !float.IsFinite(vertex.BoneWeight3))
            {
                _unboundable = true;
                return;
            }

            var positive = 0f;
            var negative = 0f;
            Include(vertex.BoneIndex0, vertex.BoneWeight0, vertex.Position0, ref positive, ref negative);
            Include(vertex.BoneIndex1, vertex.BoneWeight1, vertex.Position1, ref positive, ref negative);
            Include(vertex.BoneIndex2, vertex.BoneWeight2, vertex.Position0, ref positive, ref negative);
            Include(vertex.BoneIndex3, vertex.BoneWeight3, vertex.Position0, ref positive, ref negative);

            _positiveSumMin = MathF.Min(_positiveSumMin, positive);
            _positiveSumMax = MathF.Max(_positiveSumMax, positive);
            _negativeSumMax = MathF.Max(_negativeSumMax, negative);
        }

        if (_positiveSumMin == float.PositiveInfinity)
        {
            // No vertices: nothing is drawn.
            _positiveSumMin = 0f;
            _positiveSumMax = 0f;
        }
    }

    /// <summary>
    /// Model-space box of every drawn skinned position for the given skinning matrices (row-vector, as the shader reads them).
    /// Returns false when the box cannot be trusted: unboundable input, a bone index past the matrices, or a non-finite result.
    /// </summary>
    public bool TryGetPosedBounds(ReadOnlySpan<Matrix4x4> skinning, out AxisAlignedBoundingBox modelBounds)
    {
        modelBounds = Unbounded;
        if (_unboundable)
        {
            return false;
        }

        if (_boneIds.Length > 0 && _boneIds[^1] >= (uint)skinning.Length)
        {
            return false;
        }

        var low = Vector3.Zero;
        var high = Vector3.Zero;
        if (_boneIds.Length > 0)
        {
            low = new Vector3(float.PositiveInfinity);
            high = new Vector3(float.NegativeInfinity);
            for (var b = 0; b < _boneIds.Length; b++)
            {
                var box = _boneBoxes[b];
                var skin = skinning[(int)_boneIds[b]];
                var center = (box.Min + box.Max) * 0.5f;
                var half = (box.Max - box.Min) * 0.5f;

                // The w column (M14, M24, M34, M44) is ignored, as the shader's .xyz does.
                var posedCenter = Vector3.Transform(center, skin);
                var posedHalf = new Vector3(
                    MathF.Abs(skin.M11) * half.X + MathF.Abs(skin.M21) * half.Y + MathF.Abs(skin.M31) * half.Z,
                    MathF.Abs(skin.M12) * half.X + MathF.Abs(skin.M22) * half.Y + MathF.Abs(skin.M32) * half.Z,
                    MathF.Abs(skin.M13) * half.X + MathF.Abs(skin.M23) * half.Y + MathF.Abs(skin.M33) * half.Z);

                // Checked per bone: Vector3.Min and Max may drop a NaN operand.
                if (!IsFinite(posedCenter) || !IsFinite(posedHalf))
                {
                    return false;
                }

                low = Vector3.Min(low, posedCenter - posedHalf);
                high = Vector3.Max(high, posedCenter + posedHalf);
            }
        }

        // The positive weight sum s lies in [posMin, posMax] and each positive term is bounded by s * [low, high];
        // the negative sum t lies in [0, negMax], giving -t * [low, high] for the negative terms.
        var positiveLow = Vector3.Min(_positiveSumMin * low, _positiveSumMax * low);
        var positiveHigh = Vector3.Max(_positiveSumMin * high, _positiveSumMax * high);
        var negativeLow = Vector3.Min(Vector3.Zero, _negativeSumMax * low);
        var negativeHigh = Vector3.Max(Vector3.Zero, _negativeSumMax * high);

        var min = positiveLow - negativeHigh;
        var max = positiveHigh - negativeLow;

        var pad = (Vector3.Abs(min) + Vector3.Abs(max) + Vector3.One) * RoundingPad;
        min -= pad;
        max += pad;

        if (!IsFinite(min) || !IsFinite(max))
        {
            return false;
        }

        modelBounds = new AxisAlignedBoundingBox(min, max);
        return true;
    }

    private void Include(uint bone, float weight, Vector3 position, ref float positive, ref float negative)
    {
        if (weight == 0f)
        {
            return;
        }

        if (weight > 0f)
        {
            positive += weight;
        }
        else
        {
            negative -= weight;
        }

        if (!IsFinite(position))
        {
            _unboundable = true;
            return;
        }

        var index = Array.BinarySearch(_boneIds, bone);
        if (index < 0)
        {
            throw new InvalidOperationException($"Skinning bounds have no box for bone {bone}; the bone layout changed.");
        }

        var box = _boneBoxes[index];
        _boneBoxes[index] = new AxisAlignedBoundingBox(
            Vector3.Min(box.Min, position),
            Vector3.Max(box.Max, position));
    }

    private static void AddWeightedBone(SortedSet<uint> bones, uint bone, float weight)
    {
        if (weight != 0f)
        {
            bones.Add(bone);
        }
    }

    private static bool IsFinite(Vector3 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }
}
