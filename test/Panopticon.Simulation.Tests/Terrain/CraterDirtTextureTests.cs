using System;
using Panopticon.Terrain.Decals;
using Xunit;

namespace Panopticon.Tests.Terrain;

public sealed class CraterDirtTextureTests
{
    private const int Size = 384;
    private const int Cell = Size / 3;

    [Fact]
    public void BuildPixels_MarksEachVariantCentreAndKeepsCellCornersAndUnusedThirdClear()
    {
        var pixels = CraterDirtTexture.BuildPixels(Size);

        for (var cy = 0; cy < 2; cy++)
        {
            for (var cx = 0; cx < 2; cx++)
            {
                var originX = cx * Cell;
                var originY = cy * Cell;
                Assert.True(Alpha(pixels, originX + Cell / 2, originY + Cell / 2) > 200, $"Variant {cx},{cy} centre is not marked.");
                Assert.Equal(0, Alpha(pixels, originX, originY));
                Assert.Equal(0, Alpha(pixels, originX + Cell - 1, originY));
                Assert.Equal(0, Alpha(pixels, originX, originY + Cell - 1));
                Assert.Equal(0, Alpha(pixels, originX + Cell - 1, originY + Cell - 1));
            }
        }

        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                if (x >= 2 * Cell || y >= 2 * Cell)
                {
                    Assert.Equal(0, Alpha(pixels, x, y));
                }
            }
        }
    }

    [Fact]
    public void BuildPixels_IsDeterministicAndVariantsDiffer()
    {
        var first = CraterDirtTexture.BuildPixels(Size);
        Assert.Equal(first, CraterDirtTexture.BuildPixels(Size));
        Assert.NotEqual(CellBytes(first, 0, 0), CellBytes(first, 1, 0));
        Assert.NotEqual(CellBytes(first, 0, 1), CellBytes(first, 1, 1));
    }

    [Fact]
    public void BuildPixels_RejectsSizesThatAreNotMultiplesOfThree()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => CraterDirtTexture.BuildPixels(100));
    }

    [Fact]
    public void CraterDirt_IsGeneratedAndScorchIsNot()
    {
        Assert.True(TerrainDecalTemplate.CraterDirt.IsGenerated);
        Assert.False(TerrainDecalTemplate.Scorch.IsGenerated);
        Assert.Equal(2, TerrainDecalTemplate.CraterDirt.CellsPerRow);
    }

    private static byte Alpha(byte[] pixels, int x, int y) => pixels[(y * Size + x) * 4 + 3];

    private static byte[] CellBytes(byte[] pixels, int cx, int cy)
    {
        var bytes = new byte[Cell * Cell * 4];
        for (var y = 0; y < Cell; y++)
        {
            Array.Copy(pixels, ((cy * Cell + y) * Size + cx * Cell) * 4, bytes, y * Cell * 4, Cell * 4);
        }

        return bytes;
    }
}
