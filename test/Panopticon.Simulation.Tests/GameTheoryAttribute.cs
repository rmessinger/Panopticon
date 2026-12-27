using System;
using System.Linq;
using Xunit;

namespace Panopticon.Tests;

/// <summary>
/// Theory counterpart of <see cref="GameFactAttribute"/>. When none of the requested games is installed,
/// every data row is reported as skipped with the same named reason. An explicit <c>Skip</c> named argument
/// still takes precedence.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class GameTheoryAttribute : TheoryAttribute
{
    public readonly SageGame[] Games;

    public GameTheoryAttribute(SageGame game, params SageGame[] otherGames)
    {
        Games = new[] { game }.Union(otherGames).ToArray();
        Skip = GameInstallProbe.GetSkipReason(Games);
    }
}
