using System;
using Xunit;

namespace Panopticon.Tests.Content.Importing.Ron;

/// <summary>
/// Fact for tests that need the installed Rise of Nations tree. Skips at discovery when
/// RON_PATH is unset or does not name a valid install; it never throws for a missing install.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class RonFactAttribute : FactAttribute
{
    public RonFactAttribute()
    {
        if (!RonInstall.TryGetRoot(out _, out var skipReason))
        {
            Skip = skipReason;
        }
    }
}
