using System;
using Panopticon.Graphics;
using Xunit;

namespace Panopticon.Tests;

/// <summary>
/// Runs the test only on hosts that can create a headless graphics device
/// (see GraphicsDeviceUtility.CanCreateHeadlessDevice). Other hosts report it as skipped.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class GraphicsFactAttribute : FactAttribute
{
    private const string GraphicsUnavailableReason = "No headless-capable graphics backend is available.";

    private static readonly bool HeadlessDeviceSupported = GraphicsDeviceUtility.CanCreateHeadlessDevice();

    public GraphicsFactAttribute()
    {
        if (!HeadlessDeviceSupported)
        {
            Skip = GraphicsUnavailableReason;
        }
    }
}
