using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Content.Importing;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Measures whether the stored tangent and binormal of normal-mapped sub-objects agree with the surface UV gradient. Each
/// triangle corner counts once. The tangent is compared with dP/du (engine U). The binormal is compared with dP/dv of the
/// stored V, which is 1 - engine V, so its gradient is the negated engine-V gradient. Vectors are normalized; a zero vector
/// does not align. Triangles with a degenerate UV or position footprint are skipped and counted.
/// </summary>
internal static class WarscapeTangentFrameMeasure
{
    /// <summary>Gradient dot product above which a stored direction counts as aligned.</summary>
    internal const float AlignThreshold = 0.5f;

    private const float DegenerateDeterminant = 1e-12f;

    /// <summary>Counts over every normal-mapped part of the given sub-objects.</summary>
    internal readonly record struct Result(
        long Corners,
        long TangentAligned,
        long BinormalAligned,
        long SkippedTriangles,
        long ZeroTangents,
        long ZeroBinormals,
        long TangentOpposed,
        long BinormalOpposed)
    {
        public double TangentFraction => Corners == 0 ? 0.0 : (double)TangentAligned / Corners;

        public double BinormalFraction => Corners == 0 ? 0.0 : (double)BinormalAligned / Corners;
    }

    /// <summary>
    /// Measures the parts of the given sub-objects. With <paramref name="normalMappedOnly"/> true, only parts whose material
    /// binds a normal texture count; false measures every part with UVs, whatever its binding.
    /// </summary>
    internal static Result Measure(IEnumerable<ImportedSubObject> subObjects, bool normalMappedOnly = true)
    {
        long corners = 0;
        long tangentAligned = 0;
        long binormalAligned = 0;
        long skipped = 0;
        long zeroTangents = 0;
        long zeroBinormals = 0;
        long tangentOpposed = 0;
        long binormalOpposed = 0;
        foreach (ImportedSubObject sub in subObjects)
        {
            if (sub.RenderObject is not ImportedMesh mesh)
            {
                continue;
            }

            foreach (ImportedMeshPart part in mesh.MeshParts)
            {
                ImportedMaterial material = mesh.Materials[part.MaterialIndex];
                if ((normalMappedOnly && material.PbrMetallicRoughness?.NormalTexture is null) || part.TextureCoordinates0 is null)
                {
                    continue;
                }

                for (uint start = part.StartIndex; start + 2 < part.StartIndex + part.IndexCount; start += 3)
                {
                    int i0 = mesh.Indices[(int)start];
                    int i1 = mesh.Indices[(int)start + 1];
                    int i2 = mesh.Indices[(int)start + 2];
                    if (!TriangleGradients(mesh, part, i0, i1, i2, out Vector3 dPdu, out Vector3 dPdvStored))
                    {
                        skipped++;
                        continue;
                    }

                    foreach (int index in new[] { i0, i1, i2 })
                    {
                        ImportedVertex vertex = mesh.Vertices[index];
                        corners++;
                        Vector3 tangent = vertex.Tangent ?? Vector3.Zero;
                        Vector3 binormal = vertex.Binormal ?? Vector3.Zero;
                        if (tangent.LengthSquared() == 0.0f)
                        {
                            zeroTangents++;
                        }

                        if (binormal.LengthSquared() == 0.0f)
                        {
                            zeroBinormals++;
                        }

                        float tangentDot = Dot(tangent, dPdu);
                        float binormalDot = Dot(binormal, dPdvStored);
                        if (tangentDot > AlignThreshold)
                        {
                            tangentAligned++;
                        }
                        else if (tangentDot < -AlignThreshold)
                        {
                            tangentOpposed++;
                        }

                        if (binormalDot > AlignThreshold)
                        {
                            binormalAligned++;
                        }
                        else if (binormalDot < -AlignThreshold)
                        {
                            binormalOpposed++;
                        }
                    }
                }
            }
        }

        return new Result(
            corners,
            tangentAligned,
            binormalAligned,
            skipped,
            zeroTangents,
            zeroBinormals,
            tangentOpposed,
            binormalOpposed);
    }

    /// <summary>Unit gradients of position with respect to engine U and stored V. False when the UV footprint is degenerate.</summary>
    private static bool TriangleGradients(
        ImportedMesh mesh,
        ImportedMeshPart part,
        int i0,
        int i1,
        int i2,
        out Vector3 dPdu,
        out Vector3 dPdvStored)
    {
        dPdu = Vector3.Zero;
        dPdvStored = Vector3.Zero;
        IReadOnlyList<Vector2> uv = part.TextureCoordinates0!;
        Vector3 p0 = mesh.Vertices[i0].Position;
        Vector3 x1 = mesh.Vertices[i1].Position - p0;
        Vector3 x2 = mesh.Vertices[i2].Position - p0;
        float s1 = uv[i1].X - uv[i0].X;
        float s2 = uv[i2].X - uv[i0].X;
        float t1 = uv[i1].Y - uv[i0].Y;
        float t2 = uv[i2].Y - uv[i0].Y;
        float determinant = s1 * t2 - s2 * t1;
        if (MathF.Abs(determinant) < DegenerateDeterminant)
        {
            return false;
        }

        Vector3 gradientU = (x1 * t2 - x2 * t1) / determinant;
        Vector3 gradientV = (x2 * s1 - x1 * s2) / determinant;
        if (gradientU.LengthSquared() == 0.0f || gradientV.LengthSquared() == 0.0f
            || !float.IsFinite(gradientU.X) || !float.IsFinite(gradientV.X))
        {
            return false;
        }

        dPdu = Vector3.Normalize(gradientU);
        dPdvStored = -Vector3.Normalize(gradientV);
        return true;
    }

    /// <summary>Dot product of the unit direction of <paramref name="direction"/> with the unit <paramref name="unit"/>; zero when the direction is zero.</summary>
    private static float Dot(Vector3 direction, Vector3 unit)
    {
        return direction.LengthSquared() == 0.0f ? 0.0f : Vector3.Dot(Vector3.Normalize(direction), unit);
    }

    /// <summary>Prints one line with the counts and fractions.</summary>
    internal static string Describe(string label, Result result)
    {
        return $"{label}: corners {result.Corners}, tangent aligned {result.TangentAligned} ({result.TangentFraction:P2}), "
            + $"binormal aligned {result.BinormalAligned} ({result.BinormalFraction:P2}), skipped triangles {result.SkippedTriangles}, "
            + $"zero tangents {result.ZeroTangents}, zero binormals {result.ZeroBinormals}, "
            + $"tangent opposed {result.TangentOpposed}, binormal opposed {result.BinormalOpposed}";
    }
}
