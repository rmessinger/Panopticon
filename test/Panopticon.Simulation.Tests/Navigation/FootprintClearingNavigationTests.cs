using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Data.Map;
using Panopticon.Mathematics;
using Panopticon.Terrain;
using Xunit;
using NavigationClass = Panopticon.Navigation.Navigation;

namespace Panopticon.Tests.Navigation;

/// <summary>A cleared footprint opens the nodes it covered: a path crosses the former footprint rows, and the version moves once per batch.</summary>
[Collection("Navigation")]
public class FootprintClearingNavigationTests
{
    private const int Size = 16;

    // Footprint: column x = 6 is impassable for y 0..9. Row 10 and above is open, so before clearing the path detours through row 10.
    private const int WallColumn = 6;

    private const int WallTop = 9;

    [Fact]
    public void ClearedFootprintLetsAPathCrossItsFormerNodes()
    {
        var feed = new bool[Size, Size];
        for (var y = 0; y <= WallTop; y++)
        {
            feed[WallColumn, y] = true;
        }

        var navigation = CreateNavigation(feed);
        var detour = CrossingRowOfPath(navigation, startY: 4, endY: 4);
        Assert.True(detour > WallTop, $"expected the detour to cross the wall above row {WallTop}, crossed at row {detour}");

        var before = navigation.PassabilityVersion;
        navigation.UpdateNodePassability(Enumerable.Range(0, WallTop + 1).Select(y => (WallColumn, y, true)).ToArray());

        Assert.Equal(before + 1, navigation.PassabilityVersion);
        Assert.True(navigation.Graph.GetNode(WallColumn, 4).IsPassable);

        var cleared = CrossingRowOfPath(navigation, startY: 4, endY: 4);
        Assert.True(cleared <= WallTop, $"expected the path through the former footprint, crossed at row {cleared}");
    }

    [Fact]
    public void BatchUpdateTouchesOnlyTheGivenNodes()
    {
        var navigation = CreateNavigation(new bool[Size, Size]);
        var before = navigation.PassabilityVersion;

        navigation.UpdateNodePassability([(3, 3, false), (4, 3, false)]);

        Assert.False(navigation.Graph.GetNode(3, 3).IsPassable);
        Assert.False(navigation.Graph.GetNode(4, 3).IsPassable);
        Assert.True(navigation.Graph.GetNode(5, 3).IsPassable);
        Assert.Equal(before + 1, navigation.PassabilityVersion);

        navigation.UpdateNodePassability([]);
        Assert.Equal(before + 1, navigation.PassabilityVersion);
    }

    private static NavigationClass CreateNavigation(bool[,] impassable)
    {
        var heightMap = new HeightMap(HeightMapData.Create(0, new ushort[16, 16]));
        return new NavigationClass(impassable, heightMap);
    }

    // Row of the path where it crosses the wall column; the path is planned from column 2 to column 10.
    private static float CrossingRowOfPath(NavigationClass navigation, int startY, int endY)
    {
        var start = new Vector3(2 * HeightMap.HorizontalScale, startY * HeightMap.HorizontalScale, 0f);
        var end = new Vector3(10 * HeightMap.HorizontalScale, endY * HeightMap.HorizontalScale, 0f);
        var path = navigation.CalculatePath(start, end, out _);

        var wallX = WallColumn * HeightMap.HorizontalScale;
        for (var i = 0; i + 1 < path.Count; i++)
        {
            var a = path[i];
            var b = path[i + 1];
            if ((a.X - wallX) * (b.X - wallX) > 0f || a.X == b.X)
            {
                continue;
            }

            var t = (wallX - a.X) / (b.X - a.X);
            return (a.Y + ((b.Y - a.Y) * t)) / HeightMap.HorizontalScale;
        }

        throw new InvalidOperationException("The path never crosses the wall column.");
    }
}
