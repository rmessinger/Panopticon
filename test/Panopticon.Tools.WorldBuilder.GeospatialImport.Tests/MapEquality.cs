using Panopticon.Content.Importing.Maps;
using Panopticon.Content.Importing.MapSources;
using Panopticon.Data.Map;
using Panopticon.Tools.WorldBuilder.Core;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>Structural equality of two editor maps for import round trips: heights, retained blend bytes, objects, and waypoints.</summary>
internal static class MapEquality
{
    public static void AssertSameMap(EditorMap expected, EditorMap actual, (int I, int J)? skipHeightCell = null)
    {
        var expectedHeights = expected.MapFile.HeightMapData;
        var actualHeights = actual.MapFile.HeightMapData;
        Assert.Equal(expectedHeights.Elevations.GetLength(0), actualHeights.Elevations.GetLength(0));
        Assert.Equal(expectedHeights.Elevations.GetLength(1), actualHeights.Elevations.GetLength(1));
        Assert.Equal((int)expectedHeights.BorderWidth, (int)actualHeights.BorderWidth);

        for (var j = 0; j < expectedHeights.Elevations.GetLength(1); j++)
        {
            for (var i = 0; i < expectedHeights.Elevations.GetLength(0); i++)
            {
                if (skipHeightCell is { } skip && skip == (i, j))
                {
                    continue;
                }

                Assert.True(
                    expectedHeights.Elevations[i, j] == actualHeights.Elevations[i, j],
                    $"Elevations differ at ({i}, {j}): {expectedHeights.Elevations[i, j]} != {actualHeights.Elevations[i, j]}.");
            }
        }

        var expectedBlend = RetainedBlendBytes(expected);
        var actualBlend = RetainedBlendBytes(actual);
        Assert.True(
            expectedBlend.Span.SequenceEqual(actualBlend.Span),
            $"Retained {BlendTileData.AssetName} section bytes differ ({expectedBlend.Length} vs {actualBlend.Length} bytes).");

        var expectedObjects = expected.MapFile.ObjectsList.Objects;
        var actualObjects = actual.MapFile.ObjectsList.Objects;
        Assert.Equal(expectedObjects.Length, actualObjects.Length);

        for (var index = 0; index < expectedObjects.Length; index++)
        {
            Assert.Equal(expectedObjects[index].TypeName, actualObjects[index].TypeName);
            Assert.Equal(expectedObjects[index].Position, actualObjects[index].Position);
        }

        var expectedWaypointObjects = expectedObjects
            .Where(o => o.TypeName.StartsWith("*Waypoints/", StringComparison.Ordinal))
            .ToArray();
        var actualWaypointObjects = actualObjects
            .Where(o => o.TypeName.StartsWith("*Waypoints/", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(expectedWaypointObjects.Length, actualWaypointObjects.Length);

        for (var index = 0; index < expectedWaypointObjects.Length; index++)
        {
            Assert.Equal(expectedWaypointObjects[index].TypeName, actualWaypointObjects[index].TypeName);
            Assert.Equal(expectedWaypointObjects[index].Position, actualWaypointObjects[index].Position);
        }

        Assert.Equal(
            expected.MapFile.WaypointsList.WaypointPaths.Length,
            actual.MapFile.WaypointsList.WaypointPaths.Length);
    }

    private static ReadOnlyMemory<byte> RetainedBlendBytes(EditorMap map) =>
        MapPackageConverter.ToInterchange(map.MapFile).RetainedSections
            .Single(section => section.SectionName == BlendTileData.AssetName)
            .Bytes;
}
