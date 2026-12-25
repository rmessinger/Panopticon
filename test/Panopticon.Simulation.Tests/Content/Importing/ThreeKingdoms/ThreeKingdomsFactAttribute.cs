using System;
using Xunit;

namespace Panopticon.Tests.Content.Importing.ThreeKingdoms;

/// <summary>
/// Fact for tests that need the installed THREE KINGDOMS packs. Skips at discovery when
/// THREE_KINGDOMS_PATH is unset or the data directory is absent; it never throws for a missing install.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class ThreeKingdomsFactAttribute : FactAttribute
{
    public ThreeKingdomsFactAttribute()
    {
        if (!ThreeKingdomsInstall.TryGetDataDirectory(out _, out var skipReason))
        {
            Skip = skipReason;
        }
    }
}
