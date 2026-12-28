#nullable enable

using System;
using System.Collections.Generic;

namespace Panopticon;

/// <summary>
/// Owns disposables in insertion order. Add and removal by reference are O(1) amortized.
/// <see cref="Dispose"/> disposes the remaining items in reverse insertion order, as <see cref="DisposableBase"/> does.
/// </summary>
internal sealed class DisposableRegistry<T> : IDisposable
    where T : class, IDisposable
{
    private readonly Dictionary<T, int> _slotByItem = new(ReferenceEqualityComparer.Instance);

    // Removed items leave null holes. Holes are compacted once they outnumber live items, which keeps removal amortized O(1).
    private T?[] _slots = [];
    private int _slotCount;
    private bool _disposing;

    public int Count => _slotByItem.Count;

    public void Add(T item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (!_slotByItem.TryAdd(item, _slotCount))
        {
            throw new ArgumentException("Item is already registered.", nameof(item));
        }

        if (_slotCount == _slots.Length)
        {
            Array.Resize(ref _slots, Math.Max(4, _slots.Length * 2));
        }

        _slots[_slotCount++] = item;
    }

    public bool Contains(T item)
    {
        return _slotByItem.ContainsKey(item);
    }

    /// <summary>
    /// Unregisters an item without disposing it. Returns false if the item is not registered.
    /// </summary>
    public bool Remove(T? item)
    {
        if (item is null || !_slotByItem.Remove(item, out var slot))
        {
            return false;
        }

        _slots[slot] = null;

        // Holes are not compacted while Dispose walks the slots, so the walk's indices stay valid.
        if (!_disposing && (_slotCount - _slotByItem.Count) * 2 > _slotCount)
        {
            Compact();
        }

        return true;
    }

    public void Dispose()
    {
        if (_disposing)
        {
            return;
        }

        _disposing = true;
        try
        {
            // Items added during disposal sit past the starting index and are not visited, matching the list semantics.
            for (var i = _slotCount - 1; i >= 0; i--)
            {
                _slots[i]?.Dispose();
            }
        }
        finally
        {
            _disposing = false;
        }

        Array.Clear(_slots, 0, _slotCount);
        _slotByItem.Clear();
        _slotCount = 0;
    }

    private void Compact()
    {
        var write = 0;
        for (var read = 0; read < _slotCount; read++)
        {
            var item = _slots[read];
            if (item is null)
            {
                continue;
            }

            _slots[write] = item;
            _slotByItem[item] = write;
            write++;
        }

        Array.Clear(_slots, write, _slotCount - write);
        _slotCount = write;
    }
}
