using System.Collections.Generic;
using System.Numerics;

namespace Panopticon.Terrain.Decals;

public sealed class ShadowDecalStore
{
    private readonly Dictionary<uint, ShadowDecal> _entries = new();
    public IReadOnlyCollection<ShadowDecal> Entries => _entries.Values;
    public int Count => _entries.Count;
    public int Version { get; private set; }

    public bool Set(uint id, string texture, Vector2 center, Vector2 halfExtents)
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

    public bool Remove(uint id)
    {
        if (!_entries.Remove(id))
        {
            return false;
        }

        Version++;
        return true;
    }

    public void Clear()
    {
        if (_entries.Count == 0)
        {
            return;
        }

        _entries.Clear();
        Version++;
    }
}
