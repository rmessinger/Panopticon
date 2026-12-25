#nullable enable

using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Content.Importing.RiseOfLegends;
using Xunit;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Install-free units for the Legends source-to-engine coordinate boundary:
/// the Y reflection on positions and directions, the conjugated rotation
/// quaternions, and the winding-flipping index swap. Coverage: the exact
/// component mapping, the composition identity that makes converted frames
/// behave like reflected source frames, involution (applying twice is
/// identity), and compatibility with quaternion inversion, over
/// non-axis-aligned rotations.
/// </summary>
public sealed class RiseOfLegendsCoordinatesTests
{
    // Non-axis-aligned rotations: arbitrary axes, angles away from multiples
    // of 90 degrees, so no component stays trivially fixed.
    public static TheoryData<Quaternion, Vector3> NonAxisAlignedCases { get; } = new()
    {
        { Rotation(normalize(1f, 2f, 3f), 0.7f), new Vector3(1f, -2f, 3f) },
        { Rotation(normalize(-2f, 5f, 3f), 1.9f), new Vector3(0.5f, 0.25f, -1.75f) },
        { Rotation(normalize(3f, -1f, 2f), 2.5f), new Vector3(-3f, 7f, 2.5f) },
        { Rotation(normalize(0.3f, 0.5f, -0.8f), 0.9f), new Vector3(-1.25f, 4f, -0.5f) },
    };

    [Fact]
    public void Components_FollowTheReflectedConvention()
    {
        Assert.Equal(new Vector3(1f, -2f, 3f), RiseOfLegendsCoordinates.TransformPosition(new Vector3(1f, 2f, 3f)));
        Assert.Equal(new Vector3(-1f, -2f, -3f), RiseOfLegendsCoordinates.TransformPosition(new Vector3(-1f, 2f, -3f)));
        Assert.Equal(
            new Quaternion(-0.25f, 0.5f, -0.75f, 0.125f),
            RiseOfLegendsCoordinates.TransformRotation(new Quaternion(0.25f, 0.5f, 0.75f, 0.125f)));
    }

    [Theory]
    [MemberData(nameof(NonAxisAlignedCases))]
    public void PositionAndRotation_ComposeAcrossTheBoundary(Quaternion rotation, Vector3 position)
    {
        // Reflecting the pair (position, rotation) equals reflecting the position
        // of the source-composed frame: reflect after rotate == rotate after reflect.
        var reflectedFirst = Vector3.Transform(
            RiseOfLegendsCoordinates.TransformPosition(position),
            RiseOfLegendsCoordinates.TransformRotation(rotation));
        var reflectedLast = RiseOfLegendsCoordinates.TransformPosition(Vector3.Transform(position, rotation));
        AssertClose3(reflectedLast, reflectedFirst);
    }

    [Theory]
    [MemberData(nameof(NonAxisAlignedCases))]
    public void ApplyingTwice_IsIdentity(Quaternion rotation, Vector3 position)
    {
        var coordinates = RiseOfLegendsCoordinates.TransformPosition(
            RiseOfLegendsCoordinates.TransformPosition(position));
        AssertClose3(position, coordinates);

        var twice = RiseOfLegendsCoordinates.TransformRotation(
            RiseOfLegendsCoordinates.TransformRotation(rotation));
        AssertClose4(rotation, twice);
    }

    [Theory]
    [MemberData(nameof(NonAxisAlignedCases))]
    public void RotationOfInverse_IsInverseOfRotation(Quaternion rotation, Vector3 position)
    {
        _ = position;
        var converted = RiseOfLegendsCoordinates.TransformRotation(Quaternion.Inverse(rotation));
        var inverted = Quaternion.Inverse(RiseOfLegendsCoordinates.TransformRotation(rotation));
        AssertClose4(converted, inverted);
    }

    [Fact]
    public void Indices_EveryTriangleSwapsItsSecondAndThirdIndex()
    {
        var indices = new ushort[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 };
        RiseOfLegendsCoordinates.TransformIndices(indices);
        Assert.Equal(new ushort[] { 0, 2, 1, 3, 5, 4, 6, 8, 7 }, indices);

        // The swap is its own inverse, matching the involution on positions.
        RiseOfLegendsCoordinates.TransformIndices(indices);
        Assert.Equal(new ushort[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 }, indices);
    }

    private static Vector3 normalize(float x, float y, float z)
    {
        return Vector3.Normalize(new Vector3(x, y, z));
    }

    private static Quaternion Rotation(Vector3 axis, float angle)
    {
        return new Quaternion(axis * MathF.Sin(angle / 2f), MathF.Cos(angle / 2f));
    }

    private static void AssertClose3(Vector3 expected, Vector3 actual)
    {
        Assert.True(Vector3.Distance(expected, actual) <= 1e-4f, $"expected {expected}, actual {actual}");
    }

    private static void AssertClose4(Quaternion expected, Quaternion actual)
    {
        Assert.True(
            MathF.Abs(expected.X - actual.X) <= 1e-4f
            && MathF.Abs(expected.Y - actual.Y) <= 1e-4f
            && MathF.Abs(expected.Z - actual.Z) <= 1e-4f
            && MathF.Abs(expected.W - actual.W) <= 1e-4f,
            $"expected {expected}, actual {actual}");
    }
}
