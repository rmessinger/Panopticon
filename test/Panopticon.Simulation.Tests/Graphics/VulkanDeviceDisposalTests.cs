using System;
using System.Collections;
using System.Reflection;
using Panopticon.Graphics;
using Veldrid;
using Veldrid.Vk;
using Vulkan;
using Xunit;

namespace Panopticon.Tests.Graphics;

/// <summary>
/// Device lifecycle and queue-wait failure handling. Device loss and failed waits are simulated through the
/// <see cref="VkGraphicsDevice"/> result seams after the real Vulkan call has run; the GPU is never faulted.
/// Leftover entries are unsignaled fences that were never submitted.
/// </summary>
public sealed class VulkanDeviceDisposalTests
{
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    [GraphicsFact]
    public void DisposeDrainsOutstandingSubmissionsAndUploads()
    {
        for (int cycle = 0; cycle < 20; cycle++)
        {
            GraphicsDevice device = GraphicsDeviceUtility.CreateGraphicsDevice(null, null);
            ResourceFactory factory = device.ResourceFactory;

            for (int i = 0; i < 4; i++)
            {
                CommandList cl = factory.CreateCommandList();
                cl.Begin();
                cl.End();
                device.SubmitCommands(cl);
                device.DisposeWhenIdle(cl);
            }

            Fence fence = factory.CreateFence(false);
            CommandList fenced = factory.CreateCommandList();
            fenced.Begin();
            fenced.End();
            device.SubmitCommands(fenced, fence);
            device.DisposeWhenIdle(fenced);
            device.DisposeWhenIdle(fence);

            DeviceBuffer buffer = factory.CreateBuffer(new BufferDescription(64 * 1024, BufferUsage.VertexBuffer));
            device.UpdateBuffer(buffer, 0, new byte[64 * 1024]);
            device.DisposeWhenIdle(buffer);

            Texture texture = factory.CreateTexture(new TextureDescription(
                256, 256, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled, TextureType.Texture2D));
            device.UpdateTexture(texture, new byte[256 * 256 * 4], 0, 0, 0, 256, 256, 1, 0, 0);
            device.DisposeWhenIdle(texture);

            device.Dispose();
        }
    }

    [GraphicsFact]
    public void ExplicitWaitReportsDeviceLossWithoutRetiringThenDisposeCleansUp()
    {
        VkGraphicsDevice device = CreateDevice();
        InjectUnsignaledLeftover(device);

        device.TestQueueWaitIdleResult = VkResult.ErrorDeviceLost;
        try
        {
            VeldridException ex = Assert.Throws<VeldridException>(() => device.WaitForIdle());
            Assert.Contains("vkQueueWaitIdle returned VK_ERROR_DEVICE_LOST", ex.Message);
        }
        finally
        {
            device.TestQueueWaitIdleResult = null;
        }

        Assert.Equal(1, SubmittedCount(device));

        device.Dispose();
        Assert.Equal(0, SubmittedCount(device));
    }

    [GraphicsFact]
    public void WaitForIdleFailurePropagatesOutOfUsingBlockUnmasked()
    {
        VkGraphicsDevice device = CreateDevice();
        InjectUnsignaledLeftover(device);
        device.TestQueueWaitIdleResult = VkResult.ErrorDeviceLost;

        VeldridException fromWait = null;
        Exception propagated = Record.Exception(() =>
        {
            try
            {
                device.WaitForIdle();
            }
            catch (VeldridException e)
            {
                fromWait = e;
                throw;
            }
            finally
            {
                device.TestQueueWaitIdleResult = null;
                device.Dispose();
            }
        });

        Assert.NotNull(fromWait);
        Assert.Same(fromWait, propagated);
        Assert.Equal(0, SubmittedCount(device));
    }

    [GraphicsFact]
    public void FirstDetectedDeviceLossDisposesThenThrows()
    {
        VkGraphicsDevice device = CreateDevice();
        InjectUnsignaledLeftover(device);
        var deferred = new TrackedDisposable();
        device.DisposeWhenIdle(deferred);

        device.TestQueueWaitIdleResult = VkResult.ErrorDeviceLost;
        VeldridException ex;
        try
        {
            ex = Assert.Throws<VeldridException>(() => device.Dispose());
        }
        finally
        {
            device.TestQueueWaitIdleResult = null;
        }

        Assert.Contains("VK_ERROR_DEVICE_LOST", ex.Message);
        Assert.Equal(0, SubmittedCount(device));
        Assert.True(deferred.Disposed);
    }

    [GraphicsFact]
    public void NonLostQueueErrorWithIdleConfirmedDrainsThenWaitThrows()
    {
        VkGraphicsDevice device = CreateDevice();
        SubmitHealthy(device, 3);

        device.TestQueueWaitIdleResult = VkResult.ErrorOutOfHostMemory;
        try
        {
            VeldridException ex = Assert.Throws<VeldridException>(() => device.WaitForIdle());
            Assert.Contains("vkQueueWaitIdle returned ErrorOutOfHostMemory", ex.Message);
        }
        finally
        {
            device.TestQueueWaitIdleResult = null;
        }

        Assert.Equal(0, SubmittedCount(device));
        device.Dispose();
    }

    [GraphicsFact]
    public void NonLostQueueErrorWithIdleConfirmedDisposeCleansUpThenThrows()
    {
        VkGraphicsDevice device = CreateDevice();
        SubmitHealthy(device, 3);
        var deferred = new TrackedDisposable();
        device.DisposeWhenIdle(deferred);

        device.TestQueueWaitIdleResult = VkResult.ErrorOutOfHostMemory;
        try
        {
            Assert.Throws<VeldridException>(() => device.Dispose());
        }
        finally
        {
            device.TestQueueWaitIdleResult = null;
        }

        Assert.Equal(0, SubmittedCount(device));
        Assert.True(deferred.Disposed);
    }

    [GraphicsFact]
    public void IndeterminateWaitsDestroyNothingAndRetryDisposeSucceeds()
    {
        VkGraphicsDevice device = CreateDevice();
        SubmitHealthy(device, 3);
        InjectUnsignaledLeftover(device);
        var deferred = new TrackedDisposable();
        device.DisposeWhenIdle(deferred);
        int before = SubmittedCount(device);

        device.TestQueueWaitIdleResult = VkResult.ErrorOutOfHostMemory;
        device.TestDeviceWaitIdleResult = VkResult.ErrorOutOfHostMemory;
        try
        {
            Assert.Throws<VeldridException>(() => device.Dispose());
        }
        finally
        {
            device.TestQueueWaitIdleResult = null;
            device.TestDeviceWaitIdleResult = null;
        }

        Assert.Equal(before, SubmittedCount(device));
        Assert.False(deferred.Disposed);

        // The injected leftover can never signal, so it is removed (its fence is left to vkDestroyDevice)
        // before the retry; the healthy submissions drain normally.
        SubmittedList(device).RemoveAt(SubmittedCount(device) - 1);
        device.Dispose();
        Assert.Equal(0, SubmittedCount(device));
        Assert.True(deferred.Disposed);
    }

#if DEBUG
    [GraphicsFact]
    public void HealthyWaitWithLeftoverEntryStillAsserts()
    {
        VkGraphicsDevice device = CreateDevice();
        InjectUnsignaledLeftover(device);

        bool asserted = false;
        try
        {
            device.Dispose();
        }
        catch (Exception e) when (e.Message.Contains("_submittedFences.Count == 0"))
        {
            asserted = true;
        }

        Assert.True(asserted);

        // The assert is the first statement of PlatformDispose, so no destruction has happened yet.
        // Dropping the leftover entry lets the remaining teardown run exactly once.
        SubmittedList(device).Clear();
        InvokePrivate(device, "PlatformDispose");
    }
#endif

    [GraphicsFact]
    public void LossAbandonsSubmittedStagingBufferAndSharedPoolWork()
    {
        VkGraphicsDevice device = CreateDevice();
        DeviceBuffer buffer = device.ResourceFactory.CreateBuffer(new BufferDescription(64 * 1024, BufferUsage.VertexBuffer));
        device.UpdateBuffer(buffer, 0, new byte[64 * 1024]);
        device.DisposeWhenIdle(buffer);

        Assert.NotEqual(0, DictionaryCount(device, "_submittedStagingBuffers"));
        Assert.NotEqual(0, DictionaryCount(device, "_submittedSharedCommandPools"));

        AssertLossDisposalAbandons(device);
        Assert.Equal(0, DictionaryCount(device, "_submittedStagingBuffers"));
        Assert.Equal(0, DictionaryCount(device, "_submittedSharedCommandPools"));
        Assert.Equal(0, SubmittedCount(device));
    }

    [GraphicsFact]
    public void LossAbandonsSubmittedStagingTextureWork()
    {
        VkGraphicsDevice device = CreateDevice();
        Texture texture = device.ResourceFactory.CreateTexture(new TextureDescription(
            256, 256, 1, 1, 1, PixelFormat.R8_G8_B8_A8_UNorm, TextureUsage.Sampled, TextureType.Texture2D));
        device.UpdateTexture(texture, new byte[256 * 256 * 4], 0, 0, 0, 256, 256, 1, 0, 0);
        device.DisposeWhenIdle(texture);

        Assert.NotEqual(0, DictionaryCount(device, "_submittedStagingTextures"));

        AssertLossDisposalAbandons(device);
        Assert.Equal(0, DictionaryCount(device, "_submittedStagingTextures"));
        Assert.Equal(0, SubmittedCount(device));
    }

    [GraphicsFact]
    public void LossAbandonsSubmittedCommandListUpdateWork()
    {
        VkGraphicsDevice device = CreateDevice();
        DeviceBuffer buffer = device.ResourceFactory.CreateBuffer(new BufferDescription(64, BufferUsage.VertexBuffer));
        CommandList cl = device.ResourceFactory.CreateCommandList();
        cl.Begin();
        cl.UpdateBuffer(buffer, 0, new byte[64]);
        cl.End();
        device.SubmitCommands(cl);
        device.DisposeWhenIdle(cl);
        device.DisposeWhenIdle(buffer);

        Assert.NotEqual(0, SubmittedCount(device));

        AssertLossDisposalAbandons(device);
        Assert.Equal(0, SubmittedCount(device));
    }

    /// <summary>
    /// Simulates a first-detected loss at disposal. The real wait has already confirmed idle, so the abandoned
    /// work is genuinely complete; the failure is rethrown only after cleanup finishes.
    /// </summary>
    private static void AssertLossDisposalAbandons(VkGraphicsDevice device)
    {
        device.TestQueueWaitIdleResult = VkResult.ErrorDeviceLost;
        try
        {
            Assert.Throws<VeldridException>(() => device.Dispose());
        }
        finally
        {
            device.TestQueueWaitIdleResult = null;
        }
    }

    private static int DictionaryCount(VkGraphicsDevice device, string fieldName)
    {
        return ((ICollection)typeof(VkGraphicsDevice).GetField(fieldName, AnyInstance).GetValue(device)).Count;
    }

    [GraphicsFact]
    public void RepeatedPersistentQueueErrorIsReturnedOnceByCleanupWaits()
    {
        VkGraphicsDevice device = CreateDevice();
        try
        {
            device.TestQueueWaitIdleResult = VkResult.ErrorOutOfHostMemory;
            Assert.NotNull(device.WaitForIdleBeforeCleanup());
            Assert.Null(device.WaitForIdleBeforeCleanup());
            Assert.Null(device.WaitForIdleBeforeCleanup());
        }
        finally
        {
            device.TestQueueWaitIdleResult = null;
            device.Dispose();
        }
    }

    [GraphicsFact]
    public void DifferentQueueErrorIsReturnedAgain()
    {
        VkGraphicsDevice device = CreateDevice();
        try
        {
            device.TestQueueWaitIdleResult = VkResult.ErrorOutOfHostMemory;
            Assert.NotNull(device.WaitForIdleBeforeCleanup());

            device.TestQueueWaitIdleResult = VkResult.ErrorOutOfDeviceMemory;
            Assert.NotNull(device.WaitForIdleBeforeCleanup());
            Assert.Null(device.WaitForIdleBeforeCleanup());
        }
        finally
        {
            device.TestQueueWaitIdleResult = null;
            device.Dispose();
        }
    }

    [GraphicsFact]
    public void SuccessfulQueueWaitRearmsPersistentError()
    {
        VkGraphicsDevice device = CreateDevice();
        try
        {
            device.TestQueueWaitIdleResult = VkResult.ErrorOutOfHostMemory;
            Assert.NotNull(device.WaitForIdleBeforeCleanup());

            device.TestQueueWaitIdleResult = VkResult.Success;
            Assert.Null(device.WaitForIdleBeforeCleanup());

            device.TestQueueWaitIdleResult = VkResult.ErrorOutOfHostMemory;
            Assert.NotNull(device.WaitForIdleBeforeCleanup());
        }
        finally
        {
            device.TestQueueWaitIdleResult = null;
            device.Dispose();
        }
    }

    [GraphicsFact]
    public void ExplicitWaitStillThrowsForPersistentErrorAndDoesNotConsultTheRecord()
    {
        VkGraphicsDevice device = CreateDevice();
        try
        {
            device.TestQueueWaitIdleResult = VkResult.ErrorOutOfHostMemory;
            Assert.Throws<VeldridException>(() => device.WaitForIdle());
            Assert.Throws<VeldridException>(() => device.WaitForIdle());

            // The explicit waits did not record the error, so the first cleanup wait still reports it.
            Assert.NotNull(device.WaitForIdleBeforeCleanup());
        }
        finally
        {
            device.TestQueueWaitIdleResult = null;
            device.Dispose();
        }
    }

    private static VkGraphicsDevice CreateDevice()
    {
        return (VkGraphicsDevice)GraphicsDeviceUtility.CreateGraphicsDevice(null, null);
    }

    private static void SubmitHealthy(GraphicsDevice device, int count)
    {
        for (int i = 0; i < count; i++)
        {
            CommandList cl = device.ResourceFactory.CreateCommandList();
            cl.Begin();
            cl.End();
            device.SubmitCommands(cl);
            device.DisposeWhenIdle(cl);
        }
    }

    private static void InjectUnsignaledLeftover(VkGraphicsDevice device)
    {
        object fence = InvokePrivate(device, "GetFreeSubmissionFence");
        Type entryType = typeof(VkGraphicsDevice).GetNestedType("FenceSubmissionInfo", BindingFlags.NonPublic);
        Type commandBufferType = entryType.GetConstructors()[0].GetParameters()[2].ParameterType;
        object entry = Activator.CreateInstance(entryType, fence, null, Activator.CreateInstance(commandBufferType));
        SubmittedList(device).Add(entry);
    }

    private static IList SubmittedList(VkGraphicsDevice device)
    {
        return (IList)typeof(VkGraphicsDevice).GetField("_submittedFences", AnyInstance).GetValue(device);
    }

    private static int SubmittedCount(VkGraphicsDevice device)
    {
        return SubmittedList(device).Count;
    }

    private static object InvokePrivate(VkGraphicsDevice device, string name)
    {
        return typeof(VkGraphicsDevice).GetMethod(name, AnyInstance).Invoke(device, null);
    }

}
