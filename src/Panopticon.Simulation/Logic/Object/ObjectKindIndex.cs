using System;
using System.Collections;
using System.Collections.Generic;

namespace Panopticon.Logic.Object;

internal sealed class ObjectKindIndex
{
    private readonly Dictionary<ObjectKinds, Bucket> _kindBuckets = new();
    private readonly Dictionary<ObjectDefinition, Bucket> _definitionBuckets = new();
    private int _version;

    public void Add(GameObject gameObject)
    {
        foreach (var pair in _kindBuckets)
        {
            if (gameObject.Definition.KindOf.Get(pair.Key))
            {
                pair.Value.Add(gameObject);
            }
        }

        if (_definitionBuckets.TryGetValue(gameObject.Definition, out var definitionBucket))
        {
            definitionBucket.Add(gameObject);
        }

        _version++;
    }

    public void Remove(GameObject gameObject)
    {
        foreach (var pair in _kindBuckets)
        {
            if (gameObject.Definition.KindOf.Get(pair.Key))
            {
                pair.Value.Remove(gameObject);
            }
        }

        if (_definitionBuckets.TryGetValue(gameObject.Definition, out var definitionBucket))
        {
            definitionBucket.Remove(gameObject);
        }

        _version++;
    }

    public IReadOnlyList<GameObject> GetObjectsByKind(ObjectKinds kind, IEnumerable<GameObject> existingObjects = null)
    {
        if (!_kindBuckets.TryGetValue(kind, out var bucket))
        {
            bucket = new Bucket();
            if (existingObjects != null)
            {
                foreach (var gameObject in existingObjects)
                {
                    if (gameObject != null && gameObject.Definition.KindOf.Get(kind))
                    {
                        bucket.Add(gameObject);
                    }
                }
            }

            _kindBuckets.Add(kind, bucket);
        }

        bucket.View ??= new BucketView(bucket, this);
        return bucket.View;
    }

    public IReadOnlyList<GameObject> GetObjectsByDefinition(ObjectDefinition definition, IEnumerable<GameObject> existingObjects = null)
    {
        if (!_definitionBuckets.TryGetValue(definition, out var bucket))
        {
            bucket = new Bucket();
            if (existingObjects != null)
            {
                foreach (var gameObject in existingObjects)
                {
                    if (gameObject != null && gameObject.Definition == definition)
                    {
                        bucket.Add(gameObject);
                    }
                }
            }

            _definitionBuckets.Add(definition, bucket);
        }

        bucket.View ??= new BucketView(bucket, this);
        return bucket.View;
    }

    private sealed class Bucket
    {
        private readonly List<GameObject> _objects = new();
        public BucketView View { get; set; }

        public int Count => _objects.Count;
        public GameObject this[int index] => _objects[index];

        public void Add(GameObject gameObject)
        {
            var index = _objects.BinarySearch(gameObject, GameObjectIdComparer.Instance);
            if (index < 0)
            {
                _objects.Insert(~index, gameObject);
            }
        }

        public void Remove(GameObject gameObject)
        {
            var index = _objects.BinarySearch(gameObject, GameObjectIdComparer.Instance);
            if (index < 0 || !ReferenceEquals(_objects[index], gameObject))
            {
                index = _objects.FindIndex(item => ReferenceEquals(item, gameObject));
            }

            if (index >= 0)
            {
                _objects.RemoveAt(index);
            }
        }
    }

    private sealed class BucketView(Bucket bucket, ObjectKindIndex owner) : IReadOnlyList<GameObject>
    {
        public int Count => bucket.Count;
        public GameObject this[int index] => bucket[index];
        public IEnumerator<GameObject> GetEnumerator() => new BucketEnumerator(bucket, owner, owner._version);
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class BucketEnumerator(Bucket bucket, ObjectKindIndex owner, int version) : IEnumerator<GameObject>
    {
        private int _index = -1;

        public GameObject Current
        {
            get
            {
                VerifyVersion();
                return bucket[_index];
            }
        }

        object IEnumerator.Current => Current;

        public bool MoveNext()
        {
            VerifyVersion();
            _index++;
            return _index < bucket.Count;
        }

        public void Reset()
        {
            VerifyVersion();
            _index = -1;
        }

        public void Dispose()
        {
        }

        private void VerifyVersion()
        {
            if (owner._version != version)
            {
                throw new InvalidOperationException("The object index was modified during enumeration.");
            }
        }
    }

    private sealed class GameObjectIdComparer : IComparer<GameObject>
    {
        public static readonly GameObjectIdComparer Instance = new();
        public int Compare(GameObject x, GameObject y) => x.Id.Index.CompareTo(y.Id.Index);
    }
}
