using System;
using System.Linq;
using Xunit;
using Xunit.Sdk;

namespace Panopticon.Tests;

[XunitTestCaseDiscoverer("Panopticon.Tests.GameTestDiscoverer", "Panopticon.Simulation.Tests")]
[AttributeUsage(AttributeTargets.Method)]
public sealed class GameFactAttribute : FactAttribute
{
    public readonly SageGame[] Games;

    public bool RequiresGraphicsDevice { get; set; }

    public GameFactAttribute(SageGame game, params SageGame[] otherGames)
    {
        Games = new[] { game }.Union(otherGames).ToArray();
    }
}
