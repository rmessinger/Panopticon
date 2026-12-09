using System.Numerics;
using Panopticon.Terrain.Decals;
using Xunit;

namespace Panopticon.Tests.Terrain;

public sealed class ShadowDecalStoreTests
{
    [Fact]
    public void SetAndRemove_IncrementVersionOnlyWhenEntryChanges()
    {
        var store = new ShadowDecalStore();
        Assert.True(store.Set(4, "shadow", new Vector2(2, 3), new Vector2(7, 8)));
        Assert.Equal(1, store.Version);
        Assert.False(store.Set(4, "shadow", new Vector2(2, 3), new Vector2(7, 8)));
        Assert.Equal(1, store.Version);
        Assert.True(store.Set(4, "shadow", new Vector2(3, 3), new Vector2(7, 8)));
        Assert.Equal(2, store.Version);
        Assert.True(store.Set(4, "shadowi", new Vector2(3, 3), new Vector2(7, 8)));
        Assert.Equal(3, store.Version);
        Assert.True(store.Remove(4));
        Assert.Equal(4, store.Version);
        Assert.False(store.Remove(4));
        Assert.Equal(4, store.Version);
    }
}
