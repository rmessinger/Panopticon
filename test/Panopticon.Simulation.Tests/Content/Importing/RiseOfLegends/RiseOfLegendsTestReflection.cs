#nullable enable

using System.Numerics;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// The independent expected-value side of the source-to-engine boundary tests: the Y reflection
/// applied to a whole composed world matrix, so an expectation can be written as "the reflection
/// of the raw stored composition" without touching the importers under test. Reflection across
/// the engine XZ plane, the map of <see cref="Panopticon.Content.Importing.RiseOfLegends.RiseOfLegendsCoordinates"/>
/// read in reverse.
/// </summary>
internal static class RiseOfLegendsTestReflection
{
    /// <summary>
    /// Reflects one composed world matrix across the Y = 0 plane: the linear part conjugates by
    /// the reflection and the translation's Y negates, so for the row-vector composition
    /// <c>v * M</c> the reflected transform is <c>v * (R * M * R)</c> with R the diagonal
    /// reflection.
    /// </summary>
    internal static Matrix4x4 Reflect(Matrix4x4 world)
    {
        var reflection = Matrix4x4.Identity;
        reflection.M22 = -1f;
        return reflection * world * reflection;
    }
}
