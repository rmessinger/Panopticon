using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using Panopticon.Content.Providers;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.Mods.BuiltIn;
using Panopticon.Tests.Content.Importing;
using Veldrid;
using Veldrid.Vk;
using Vulkan;
using Xunit;

namespace Panopticon.Tests.Graphics;

/// <summary>
/// Game disposal when the device wait fails. Failures are injected through the <see cref="VkGraphicsDevice"/>
/// result seams after the real wait has run, so the GPU is never faulted.
/// </summary>
[Collection("SerialGameTests")]
public sealed class GameDisposeIdleFailureCleanupTests
{
    [GraphicsFact]
    public void FirstDetectedLossCleansUpThenThrowsOnceAndSecondDisposeIsNoOp()
    {
        using var fixture = new GameFixture();
        var deferred = new TrackedDisposable();
        fixture.Game.GraphicsDevice.DisposeWhenIdle(deferred);

        Device(fixture).TestQueueWaitIdleResult = VkResult.ErrorDeviceLost;
        try
        {
            Assert.Throws<VeldridException>(() => fixture.Game.Dispose());
        }
        finally
        {
            Device(fixture).TestQueueWaitIdleResult = null;
        }

        Assert.True(fixture.Provider.IsDisposed);
        Assert.True(deferred.Disposed);
        fixture.Game.Dispose();
    }

    [GraphicsFact]
    public void IndeterminateWaitDestroysNothingAndRetryCleansUp()
    {
        using var fixture = new GameFixture();
        var deferred = new TrackedDisposable();
        fixture.Game.GraphicsDevice.DisposeWhenIdle(deferred);

        Device(fixture).TestQueueWaitIdleResult = VkResult.ErrorOutOfHostMemory;
        Device(fixture).TestDeviceWaitIdleResult = VkResult.ErrorOutOfHostMemory;
        try
        {
            Assert.Throws<VeldridException>(() => fixture.Game.Dispose());
        }
        finally
        {
            Device(fixture).TestQueueWaitIdleResult = null;
            Device(fixture).TestDeviceWaitIdleResult = null;
        }

        Assert.False(fixture.Provider.IsDisposed);
        Assert.False(deferred.Disposed);

        fixture.Game.Dispose();
        Assert.True(fixture.Provider.IsDisposed);
        Assert.True(deferred.Disposed);
    }

    [GraphicsFact]
    public void LossAlreadyReportedByExplicitWaitDisposeCompletesWithoutThrowing()
    {
        using var fixture = new GameFixture();
        var deferred = new TrackedDisposable();
        fixture.Game.GraphicsDevice.DisposeWhenIdle(deferred);

        Device(fixture).TestQueueWaitIdleResult = VkResult.ErrorDeviceLost;
        try
        {
            Assert.Throws<VeldridException>(() => fixture.Game.GraphicsDevice.WaitForIdle());
        }
        finally
        {
            Device(fixture).TestQueueWaitIdleResult = null;
        }

        fixture.Game.Dispose();
        Assert.True(fixture.Provider.IsDisposed);
        Assert.True(deferred.Disposed);
    }

    [GraphicsFact]
    public void NonLostQueueErrorWithIdleConfirmedCleansUpThenThrows()
    {
        using var fixture = new GameFixture();
        var deferred = new TrackedDisposable();
        fixture.Game.GraphicsDevice.DisposeWhenIdle(deferred);

        Device(fixture).TestQueueWaitIdleResult = VkResult.ErrorOutOfHostMemory;
        Exception failure;
        try
        {
            failure = Record.Exception(() => fixture.Game.Dispose());
        }
        finally
        {
            Device(fixture).TestQueueWaitIdleResult = null;
        }

        IdleFailureAssert.IsNonLostFailure(failure);
        Assert.True(fixture.Provider.IsDisposed);
        Assert.True(deferred.Disposed);
        fixture.Game.Dispose();
    }

    private static VkGraphicsDevice Device(GameFixture fixture) => (VkGraphicsDevice)fixture.Game.GraphicsDevice;

    /// <summary>
    /// A Game on the engine host with one ee2-shaped model provider loaded, so cleanup has an observable effect.
    /// </summary>
    private sealed class GameFixture : IDisposable
    {
        private readonly string _userRoot;
        private readonly string _install;

        public GameFixture()
        {
            _userRoot = NewSandboxRoot("game-idle-user");
            _install = NewEe2ShapedInstall();
            var installation = new GameInstallation(
                PanopticonEngineDefinition.Instance,
                () => PanopticonEngineContent.CreateFileSystem());
            Game = new Game(
                installation,
                null,
                new Configuration { NoAudio = true, UserDataRootPath = _userRoot },
                null);
            Provider = Assert.IsAssignableFrom<Ee2ModelProvider>(
                Assert.Single(Game.LoadModelProviders([Ee2Discovery(_install)])));
        }

        public Game Game { get; }

        public Ee2ModelProvider Provider { get; }

        public void Dispose()
        {
            try
            {
                Game.Dispose();
            }
            finally
            {
                Directory.Delete(_userRoot, recursive: true);
                Directory.Delete(_install, recursive: true);
            }
        }

        private static string NewSandboxRoot(string name)
        {
            var root = Path.Combine(Path.GetTempPath(), "opencode", name, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return root;
        }

        private static void ZipWithOneEntry(string path, string entryName)
        {
            using var stream = new FileStream(path, FileMode.CreateNew);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            using (archive.CreateEntry(entryName).Open())
            {
            }
        }

        private static string NewEe2ShapedInstall()
        {
            var root = NewSandboxRoot("game-idle-ee2-install");
            var zips = Directory.CreateDirectory(Path.Combine(root, "zips"));
            ZipWithOneEntry(Path.Combine(zips.FullName, "db.zip"), "db/Units/human.ddf");
            ZipWithOneEntry(Path.Combine(zips.FullName, "graphics.zip"), "cache/nifcache/lhi1_maceman_we.nifcache");
            ZipWithOneEntry(Path.Combine(zips.FullName, "textures.zip"), "cache/texcache/lhi1_maceman.texcache");
            return root;
        }

        private static ContentProviderDiscovery Ee2Discovery(string path)
        {
            return new ContentProviderDiscovery(
                ContentProviderCatalog.Find("ee2")!,
                ContentProviderAvailability.Available,
                path: path);
        }
    }
}

/// <summary>
/// <see cref="TestGraphicsContext"/> disposal when the device wait fails, with the same seam-driven scenarios.
/// </summary>
public sealed class TestGraphicsContextIdleFailureCleanupTests
{
    [GraphicsFact]
    public void HealthyDisposeSucceedsAndCleansUp()
    {
        var context = new TestGraphicsContext();
        var deferred = new TrackedDisposable();
        context.Device.DisposeWhenIdle(deferred);

        context.Dispose();

        AssertCleaned(context);
        Assert.True(deferred.Disposed);
        context.Dispose();
        AssertCleaned(context);
    }

    [GraphicsFact]
    public void FirstDetectedLossCleansUpThenThrowsOnceAndSecondDisposeIsNoOp()
    {
        var context = new TestGraphicsContext();
        var deferred = new TrackedDisposable();
        context.Device.DisposeWhenIdle(deferred);

        Device(context).TestQueueWaitIdleResult = VkResult.ErrorDeviceLost;
        try
        {
            Assert.Throws<VeldridException>(() => context.Dispose());
        }
        finally
        {
            Device(context).TestQueueWaitIdleResult = null;
        }

        AssertCleaned(context);
        Assert.True(deferred.Disposed);
        context.Dispose();
        AssertCleaned(context);
    }

    [GraphicsFact]
    public void IndeterminateWaitDestroysNothingAndRetryCleansUp()
    {
        var context = new TestGraphicsContext();
        var deferred = new TrackedDisposable();
        context.Device.DisposeWhenIdle(deferred);

        Device(context).TestQueueWaitIdleResult = VkResult.ErrorOutOfHostMemory;
        Device(context).TestDeviceWaitIdleResult = VkResult.ErrorOutOfHostMemory;
        try
        {
            Assert.Throws<VeldridException>(() => context.Dispose());
        }
        finally
        {
            Device(context).TestQueueWaitIdleResult = null;
            Device(context).TestDeviceWaitIdleResult = null;
        }

        AssertNotCleaned(context);
        Assert.False(deferred.Disposed);

        context.Dispose();
        AssertCleaned(context);
        Assert.True(deferred.Disposed);
    }

    [GraphicsFact]
    public void LossAlreadyReportedByExplicitWaitDisposeCompletesWithoutThrowing()
    {
        var context = new TestGraphicsContext();
        var deferred = new TrackedDisposable();
        context.Device.DisposeWhenIdle(deferred);

        Device(context).TestQueueWaitIdleResult = VkResult.ErrorDeviceLost;
        try
        {
            Assert.Throws<VeldridException>(() => context.Device.WaitForIdle());
        }
        finally
        {
            Device(context).TestQueueWaitIdleResult = null;
        }

        context.Dispose();
        AssertCleaned(context);
        Assert.True(deferred.Disposed);
    }

    [GraphicsFact]
    public void NonLostQueueErrorWithIdleConfirmedCleansUpThenThrows()
    {
        var context = new TestGraphicsContext();
        var deferred = new TrackedDisposable();
        context.Device.DisposeWhenIdle(deferred);

        Device(context).TestQueueWaitIdleResult = VkResult.ErrorOutOfHostMemory;
        Exception failure;
        try
        {
            failure = Record.Exception(() => context.Dispose());
        }
        finally
        {
            Device(context).TestQueueWaitIdleResult = null;
        }

        IdleFailureAssert.IsNonLostFailure(failure);
        AssertCleaned(context);
        Assert.True(deferred.Disposed);
        context.Dispose();
    }

    private static VkGraphicsDevice Device(TestGraphicsContext context) => (VkGraphicsDevice)context.Device;

    /// <summary>
    /// Reads <see cref="DisposableBase.IsDisposed"/>, which is set only after the object's Dispose(bool) returns.
    /// </summary>
    private static bool IsDisposed(DisposableBase resource)
    {
        return (bool)typeof(DisposableBase)
            .GetProperty("IsDisposed", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .GetValue(resource)!;
    }

    private static void AssertCleaned(TestGraphicsContext context)
    {
        Assert.True(IsDisposed(context.ShaderResources));
        Assert.True(IsDisposed(context.ShaderSetStore));
        Assert.True(IsDisposed(context.StandardResources));
    }

    private static void AssertNotCleaned(TestGraphicsContext context)
    {
        Assert.False(IsDisposed(context.ShaderResources));
        Assert.False(IsDisposed(context.ShaderSetStore));
        Assert.False(IsDisposed(context.StandardResources));
    }
}

internal sealed class TrackedDisposable : IDisposable
{
    public bool Disposed { get; private set; }

    public void Dispose()
    {
        Disposed = true;
    }
}

/// <summary>
/// A persistent non-lost queue error is reported by the pre-cleanup wait and again by the device's own wait inside
/// its Dispose, so the caller sees an AggregateException carrying the message twice. Accepting either shape keeps the
/// test on the observable contract: the failure surfaces, and cleanup has already run.
/// </summary>
internal static class IdleFailureAssert
{
    public static void IsNonLostFailure(Exception failure)
    {
        Assert.NotNull(failure);
        Assert.True(failure is VeldridException or AggregateException);
        Assert.Contains("ErrorOutOfHostMemory", failure.Message);
    }
}
