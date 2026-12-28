using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Xunit;

namespace Panopticon.Tests;

public class RadarItemCollectionTests : StatePersisterTest
{
    private static readonly ColorRgba Red = new(0xff, 0, 0, 0xff);

    // Two-item Generals radar collection, the same bytes RadarTests uses.
    private static readonly byte[] GeneralsBlueRadarItemCollection = [0x02, 0x00, 0x01, 0x07, 0x00, 0x00, 0x00, 0xfe, 0x68, 0x43, 0xff, 0x01, 0x08, 0x00, 0x00, 0x00, 0xfe, 0x68, 0x43, 0xff];

    [Fact]
    public void RandomMutations_EnumerateInPlainListOrder()
    {
        var random = new Random(1341);
        var collection = new RadarItemCollection();
        var reference = new List<RadarItem>();
        var nextId = 1u;

        for (var step = 0; step < 5000; step++)
        {
            if (reference.Count == 0 || random.Next(3) != 0)
            {
                var item = new RadarItem(new ObjectId(nextId++), Red);
                collection.Add(item);
                reference.Add(item);
            }
            else
            {
                var victim = reference[random.Next(reference.Count)];
                reference.Remove(victim);
                Assert.True(collection.Remove(victim.ObjectId));
            }

            Assert.Equal(reference.Count, collection.Count);
            Assert.Equal<RadarItem>(reference, collection);
        }

        Assert.All(reference, item => Assert.True(collection.TryGetValue(item.ObjectId, out var found) && ReferenceEquals(found, item)));
    }

    [Fact]
    public void RandomMutations_SaveBytesMatchReferenceOrder()
    {
        var random = new Random(1341);
        var collection = new RadarItemCollection();
        var reference = new List<RadarItem>();
        var nextId = 1u;

        for (var step = 0; step < 2000; step++)
        {
            if (reference.Count == 0 || random.Next(3) != 0)
            {
                var item = new RadarItem(new ObjectId(nextId++), Red);
                collection.Add(item);
                reference.Add(item);
            }
            else
            {
                var victim = reference[random.Next(reference.Count)];
                reference.Remove(victim);
                collection.Remove(victim.ObjectId);
            }
        }

        var rebuilt = new RadarItemCollection();
        foreach (var item in reference)
        {
            rebuilt.Add(new RadarItem(item.ObjectId, item.Color));
        }

        Assert.Equal(Save(rebuilt), Save(collection));
    }

    [Fact]
    public void LoadThenRemove_KeepsRemainingOrder()
    {
        var collection = Load(GeneralsBlueRadarItemCollection);
        var ids = collection.Select(item => item.ObjectId).ToList();
        Assert.Equal(2, ids.Count);

        Assert.True(collection.Remove(ids[0]));

        Assert.Single(collection);
        Assert.Equal(ids[1], collection.Single().ObjectId);
        Assert.False(collection.Contains(ids[0]));
    }

    [Fact]
    public void ReAddAfterRemove_AppendsAtEnd()
    {
        var collection = new RadarItemCollection();
        collection.Add(new RadarItem(new ObjectId(1), Red));
        collection.Add(new RadarItem(new ObjectId(2), Red));
        collection.Add(new RadarItem(new ObjectId(3), Red));

        Assert.True(collection.Remove(new ObjectId(1)));
        collection.Add(new RadarItem(new ObjectId(1), Red));

        Assert.Equal(new[] { new ObjectId(2), new ObjectId(3), new ObjectId(1) }, collection.Select(item => item.ObjectId).ToArray());
    }

    [Fact]
    public void Add_DuplicateId_Throws()
    {
        var collection = new RadarItemCollection();
        collection.Add(new RadarItem(new ObjectId(4), Red));

        Assert.Throws<ArgumentException>(() => collection.Add(new RadarItem(new ObjectId(4), Red)));
        Assert.Single(collection);
    }

    [Fact]
    public void Remove_UnknownIdOrTwice_ReturnsFalse()
    {
        var collection = new RadarItemCollection();
        collection.Add(new RadarItem(new ObjectId(9), Red));

        Assert.False(collection.Remove(new ObjectId(8)));
        Assert.True(collection.Remove(new ObjectId(9)));
        Assert.False(collection.Remove(new ObjectId(9)));
        Assert.Empty(collection);
    }

    [Fact]
    public void Indexer_MissingId_Throws()
    {
        var collection = new RadarItemCollection();

        Assert.Throws<KeyNotFoundException>(() => collection[new ObjectId(3)]);
    }

    [Fact]
    public void Enumeration_ThrowsWhenModifiedDuringLoop()
    {
        var collection = new RadarItemCollection();
        collection.Add(new RadarItem(new ObjectId(1), Red));
        collection.Add(new RadarItem(new ObjectId(2), Red));

        Assert.Throws<InvalidOperationException>(() =>
        {
            foreach (var item in collection)
            {
                collection.Remove(item.ObjectId);
            }
        });
    }

    private static byte[] Save(RadarItemCollection collection)
    {
        using var stream = new MemoryStream();
        using (var writer = new StateWriter(stream, SageGame.CncGenerals))
        {
            writer.PersistObject(collection);
        }

        return stream.ToArray();
    }

    private RadarItemCollection Load(byte[] data)
    {
        var stream = SaveData(data);
        var reader = new StateReader(stream, Generals);
        var collection = new RadarItemCollection();
        collection.Persist(reader);
        return collection;
    }
}
