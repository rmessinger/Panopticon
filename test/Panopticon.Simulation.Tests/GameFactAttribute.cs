using System;
using System.Linq;
using Xunit;
using Xunit.Sdk;

namespace Panopticon.Tests;

/// <summary>
/// Fact for tests that need one of the listed installed games. The test is always discovered; when none
/// of the requested games is installed it is reported as skipped with the missing game names, environment
/// variables and probe inputs. An explicit <c>Skip</c> named argument still takes precedence.
/// </summary>
[XunitTestCaseDiscoverer("Panopticon.Tests.GameTestDiscoverer", "Panopticon.Simulation.Tests")]
[AttributeUsage(AttributeTargets.Method)]
public sealed class GameFactAttribute : FactAttribute
{
    public readonly SageGame[] Games;

    public bool RequiresGraphicsDevice { get; set; }

    public GameFactAttribute(SageGame game, params SageGame[] otherGames)
    {
        Games = new[] { game }.Union(otherGames).ToArray();
        Skip = GameInstallProbe.GetSkipReason(Games);
    }
}
