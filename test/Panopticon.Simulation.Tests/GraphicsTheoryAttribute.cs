using System;
using Xunit;

namespace Panopticon.Tests;

/// <summary>
/// Theory counterpart of <see cref="GraphicsFactAttribute"/>. When no headless graphics device can be created,
/// the whole theory is reported as one skipped test with the same reason. An explicit <c>Skip</c> named argument
/// still takes precedence.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class GraphicsTheoryAttribute : TheoryAttribute
{
    public GraphicsTheoryAttribute()
    {
        if (!GraphicsFactDiscoverer.HeadlessDeviceSupported)
        {
            Skip = GraphicsFactDiscoverer.GraphicsUnavailableReason;
        }
    }
}
