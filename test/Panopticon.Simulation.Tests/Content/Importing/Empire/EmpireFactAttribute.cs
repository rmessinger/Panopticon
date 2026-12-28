using System;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>
/// Fact for tests that need the installed EMPIRE: Total War packs. Skips at discovery when
/// EMPIRE_TOTAL_WAR_PATH is unset or the data directory is absent; it never throws for a missing install.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class EmpireFactAttribute : FactAttribute
{
    public EmpireFactAttribute()
    {
        if (!EmpireInstall.TryGetDataDirectory(out _, out var skipReason))
        {
            Skip = skipReason;
        }
    }
}
