using System;
using System.Collections.Generic;
using Panopticon.Content.Loaders;

namespace Panopticon.Graphics;

internal sealed class ProjectileModelInstancePool : DisposableBase
{
    /// <summary>Approximate peak in-flight projectile drawables per model.</summary>
    public const int MaxRetainedPerModel = 128;

    private readonly Dictionary<Model, Stack<ModelInstance>> _retained = new();
    private readonly HashSet<ModelInstance> _leased = new();
    private bool _disposed;

    public int TotalRetained { get; private set; }
    public int OutstandingCount => _leased.Count;
    public int PeakOutstanding { get; private set; }
    public int CreatedCount { get; private set; }
    public int ReusedCount { get; private set; }

    public ModelInstance Acquire(Model model, AssetLoadContext context)
    {
        ModelInstance instance;
        if (_retained.TryGetValue(model, out var instances) && instances.Count != 0)
        {
            instance = instances.Pop();
            TotalRetained--;
            ReusedCount++;
            instance.ResetForReuse();
        }
        else
        {
            instance = model.CreateInstance(context);
            CreatedCount++;
        }

        _leased.Add(instance);
        PeakOutstanding = Math.Max(PeakOutstanding, _leased.Count);
        return instance;
    }

    public bool TryRelease(ModelInstance instance)
    {
        if (!_leased.Remove(instance))
        {
            throw new InvalidOperationException("Model instance is not leased by this pool.");
        }

        if (_disposed)
        {
            instance.Dispose();
            return false;
        }

        if (!_retained.TryGetValue(instance.Model, out var instances))
        {
            instances = new Stack<ModelInstance>();
            _retained.Add(instance.Model, instances);
        }

        if (instances.Count >= MaxRetainedPerModel)
        {
            instance.Dispose();
            return false;
        }

        instances.Push(instance);
        TotalRetained++;
        return true;
    }

    public void Clear()
    {
        foreach (var instances in _retained.Values)
        {
            while (instances.Count != 0)
            {
                instances.Pop().Dispose();
            }
        }

        _retained.Clear();
        TotalRetained = 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _disposed = true;
            Clear();
        }

        base.Dispose(disposing);
    }
}
