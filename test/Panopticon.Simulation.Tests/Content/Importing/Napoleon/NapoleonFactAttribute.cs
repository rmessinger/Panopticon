using System;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>
/// Fact for tests that need the installed NAPOLEON: Total War packs. Skips at discovery when
/// NAPOLEON_TOTAL_WAR_PATH is unset or the data directory is absent; it never throws for a missing install.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class NapoleonFactAttribute : FactAttribute
{
    public NapoleonFactAttribute()
    {
        if (!NapoleonInstall.TryGetDataDirectory(out _, out var skipReason))
        {
            Skip = skipReason;
        }
    }
}
