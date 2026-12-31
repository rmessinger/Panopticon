using System;
using Panopticon.Content;
using Panopticon.Content.Loaders;
using Panopticon.Graphics;
using Panopticon.Graphics.Rendering;
using Panopticon.Graphics.Shaders;
using Panopticon.IO;
using Panopticon.Mods.BuiltIn;
using Panopticon.Rendering;
using Veldrid;

namespace Panopticon.Tests.Content.Importing;

/// <summary>
/// Headless graphics device plus a fully wired asset store and load context for
/// GPU-backed materialization tests. The file system and load strategy are injectable so
/// installed-asset tests can resolve real textures through the legacy loaders.
/// </summary>
internal sealed class TestGraphicsContext : IDisposable
{
    public GraphicsDevice Device { get; }
    public StandardGraphicsResources StandardResources { get; }
    public ShaderSetStore ShaderSetStore { get; }
    public ShaderResourceManager ShaderResources { get; }
    public AssetLoadContext Context { get; }

    private bool _disposed;

    public TestGraphicsContext(
        FileSystem? fileSystem = null,
        OnDemandAssetLoadStrategy? loadStrategy = null)
    {
        Device = GraphicsDeviceUtility.CreateGraphicsDevice(null, null);
        StandardResources = new StandardGraphicsResources(Device, GraphicsSettings.Legacy());
        ShaderSetStore = new ShaderSetStore(Device, RenderPipeline.CreateGameOutputDescription(GraphicsSettings.Legacy()));
        ShaderResources = new ShaderResourceManager(Device, StandardResources, ShaderSetStore);

        fileSystem ??= new MemoryFileSystem();

        var assetStore = new AssetStore(
            SageGame.CncGenerals,
            fileSystem,
            "english",
            Device,
            StandardResources,
            ShaderResources,
            ShaderSetStore,
            loadStrategy ?? OnDemandAssetLoadStrategy.None);

        Context = new AssetLoadContext(
            fileSystem,
            "english",
            Device,
            StandardResources,
            ShaderResources,
            ShaderSetStore,
            assetStore);

        // On-demand asset resolution requires an active scope; the game pushes one at startup.
        assetStore.PushScope();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        // Disposed members may still have command lists in flight; lavapipe segfaults if their resources die first.
        // An unconfirmed wait throws before anything is destroyed, leaving the context retriable.
        Exception idleFailure = Device.WaitForIdleBeforeCleanup();
        _disposed = true;
        try
        {
            ShaderResources.Dispose();
            ShaderSetStore.Dispose();
            StandardResources.Dispose();
            Device.Dispose();
        }
        catch (Exception cleanupFailure) when (idleFailure != null)
        {
            throw new AggregateException(idleFailure, cleanupFailure);
        }

        if (idleFailure != null)
        {
            throw idleFailure;
        }
    }
}
