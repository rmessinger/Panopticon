using System;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Shogun2;

/// <summary>
/// Fact for tests that need the installed SHOGUN 2 packs. Skips at discovery when SHOGUN2_PATH
/// is unset or the data directory is absent; it never throws for a missing install.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class Shogun2FactAttribute : FactAttribute
{
    public Shogun2FactAttribute()
    {
        if (!Shogun2Install.TryGetDataDirectory(out _, out var skipReason))
        {
            Skip = skipReason;
        }
    }
}
