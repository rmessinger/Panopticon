using System;
using System.Collections.Generic;

namespace Panopticon.Rendering;

public static class RenderListOrdering
{
    // Inserts after the last element whose key is <= the new key, so equal keys keep insertion order.
    public static int InsertStable<T>(List<T> list, T item, int key, Func<T, int> keySelector)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(keySelector);

        var low = 0;
        var high = list.Count;
        while (low < high)
        {
            var mid = low + ((high - low) >> 1);
            if (keySelector(list[mid]) <= key)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        list.Insert(low, item);

        return low;
    }

    public static int IndexOfReferencePair<TFirst, TSecond>(
        List<(TFirst, TSecond)> list,
        TFirst first,
        TSecond second)
        where TFirst : class
        where TSecond : class
    {
        ArgumentNullException.ThrowIfNull(list);

        for (var i = 0; i < list.Count; i++)
        {
            var entry = list[i];
            if (ReferenceEquals(entry.Item1, first) && ReferenceEquals(entry.Item2, second))
            {
                return i;
            }
        }

        return -1;
    }
}
