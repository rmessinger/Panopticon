using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using Panopticon.Content.Providers;
using Panopticon.Data;
using Panopticon.Graphics;
using Panopticon.Input;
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

    /// <summary>
    /// A persistent non-lost error is reported once, as the original exception. The device's own disposal wait
    /// sees the same error again and must not report it a second time.
    /// </summary>
    [GraphicsFact]
    public void PersistentNonLostErrorIsReportedOnceAsTheOriginalException()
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

        VeldridException exception = Assert.IsType<VeldridException>(failure);
        Assert.Contains("vkQueueWaitIdle returned ErrorOutOfHostMemory", exception.Message);
        Assert.True(fixture.Provider.IsDisposed);
        Assert.True(deferred.Disposed);
        fixture.Game.Dispose();
    }

    /// <summary>
    /// Game's tail (input logger, UPnP, GC) runs even when the device disposal fails.
    /// </summary>
    [GraphicsFact]
    public void TailRunsAfterPersistentNonLostError()
    {
        using var fixture = new GameFixture();
        TailProbe tail = TailProbe.Install(fixture.Game);

        Device(fixture).TestQueueWaitIdleResult = VkResult.ErrorOutOfHostMemory;
        try
        {
            Assert.IsType<VeldridException>(Record.Exception(() => fixture.Game.Dispose()));
        }
        finally
        {
            Device(fixture).TestQueueWaitIdleResult = null;
        }

        tail.AssertRan(fixture.Game);
        fixture.Game.Dispose();
    }

    /// <summary>
    /// A different error raised by the device's own disposal wait is reported too, and both appear in the
    /// aggregate. The switch runs when the deferred disposal is flushed, which happens after the first wait.
    /// </summary>
    [GraphicsFact]
    public void DistinctSubsequentErrorAggregatesBothAndTailRuns()
    {
        using var fixture = new GameFixture();
        TailProbe tail = TailProbe.Install(fixture.Game);
        fixture.Game.GraphicsDevice.DisposeWhenIdle(new SeamSwitch(Device(fixture), VkResult.ErrorOutOfDeviceMemory));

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

        AggregateException aggregate = Assert.IsType<AggregateException>(failure);
        Assert.Equal(2, aggregate.InnerExceptions.Count);
        Assert.Contains("ErrorOutOfHostMemory", aggregate.InnerExceptions[0].Message);
        Assert.Contains("ErrorOutOfDeviceMemory", aggregate.InnerExceptions[1].Message);
        tail.AssertRan(fixture.Game);
        fixture.Game.Dispose();
    }

    /// <summary>
    /// A tail failure does not replace the idle failure: the aggregate carries both, and cleanup has completed.
    /// </summary>
    [GraphicsFact]
    public void TailFailureAfterPersistentNonLostErrorKeepsBothFailures()
    {
        using var fixture = new GameFixture();
        TailProbe.Install(fixture.Game, new FailingStream());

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

        AggregateException aggregate = Assert.IsType<AggregateException>(failure);
        Assert.Equal(2, aggregate.InnerExceptions.Count);
        Assert.IsType<VeldridException>(aggregate.InnerExceptions[0]);
        Assert.Contains("ErrorOutOfHostMemory", aggregate.InnerExceptions[0].Message);
        Assert.IsType<InvalidOperationException>(aggregate.InnerExceptions[1]);
        Assert.Contains("tail write failed", aggregate.InnerExceptions[1].Message);
        Assert.True(fixture.Provider.IsDisposed);
    }

    /// <summary>
    /// Writes fail, so the logger's final flush throws during the handler's disposal.
    /// </summary>
    private sealed class FailingStream : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new InvalidOperationException("tail write failed");
        }
    }

    private static VkGraphicsDevice Device(GameFixture fixture) => (VkGraphicsDevice)fixture.Game.GraphicsDevice;

    /// <summary>
    /// Sets the queue seam to a fixed result when disposed, so the result appears only during a later wait.
    /// </summary>
    private sealed class SeamSwitch : IDisposable
    {
        private readonly VkGraphicsDevice _device;
        private readonly VkResult _next;

        public SeamSwitch(VkGraphicsDevice device, VkResult next)
        {
            _device = device;
            _next = next;
        }

        public void Dispose()
        {
            _device.TestQueueWaitIdleResult = _next;
        }
    }

    /// <summary>
    /// Installs an input logger handler on a Game without running any constructor that writes to disk, and reports
    /// whether Game's disposal reached it.
    /// </summary>
    private sealed class TailProbe
    {
        private readonly object _logger;

        private TailProbe(object logger)
        {
            _logger = logger;
        }

        public static TailProbe Install(Game game) => Install(game, Stream.Null);

        public static TailProbe Install(Game game, Stream writerStream)
        {
            // The logger's constructor creates a log file, so the handler and logger are built without constructors.
            object logger = RuntimeHelpers.GetUninitializedObject(typeof(InputLogger));
            SetField(logger, "_writer", new StreamWriter(writerStream));
            object handler = RuntimeHelpers.GetUninitializedObject(typeof(InputLoggerMessageHandler));
            SetField(handler, "_logger", logger);
            SetField(game, "_inputLoggerHandler", handler);
            return new TailProbe(logger);
        }

        public void AssertRan(Game game)
        {
            Assert.Null(GetField(game, "_inputLoggerHandler"));
            Assert.True((bool)GetField(_logger, "_disposed"));
        }

        private static void SetField(object target, string name, object value)
        {
            target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
        }

        private static object GetField(object target, string name)
        {
            return target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);
        }
    }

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

    /// <summary>
    /// A persistent non-lost error is reported once, as the original exception, and cleanup still completes.
    /// </summary>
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

        VeldridException exception = Assert.IsType<VeldridException>(failure);
        Assert.Contains("vkQueueWaitIdle returned ErrorOutOfHostMemory", exception.Message);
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
