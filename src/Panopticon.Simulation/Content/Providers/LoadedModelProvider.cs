#nullable enable

using System;
using Panopticon.Content.Importing.Units;

namespace Panopticon.Content.Providers;

/// <summary>
/// A model provider whose content is open for a game. Disposing releases the archives it mounted.
/// </summary>
public abstract class LoadedModelProvider : IDisposable
{
    protected LoadedModelProvider(ContentSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Source = source;
    }

    public ContentSource Source { get; }

    public bool IsDisposed { get; private set; }

    public void Dispose()
    {
        if (IsDisposed)
        {
            return;
        }

        IsDisposed = true;
        ReleaseResources();
    }

    protected abstract void ReleaseResources();
}
