using System.Collections.Generic;
using System.Numerics;

namespace Panopticon.Terrain.Decals;

public sealed class ShadowDecalStore
{
    private readonly Dictionary<int, ShadowDecal> _entries = new();
    public IReadOnlyCollection<ShadowDecal> Entries => _entries.Values;
    public int Count => _entries.Count;
    public int Version { get; private set; }

    public bool Set(int id, string texture, Vector2 center, Vector2 halfExtents)
    {
        var decal = new ShadowDecal(id, texture, center, halfExtents);
        if (_entries.TryGetValue(id, out var existing) && existing == decal)
        {
            return false;
        }

        _entries[id] = decal;
        Version++;
        return true;
    }

    public bool Remove(int id)
    {
        if (!_entries.Remove(id))
        {
            return false;
        }

        Version++;
        return true;
    }
}
