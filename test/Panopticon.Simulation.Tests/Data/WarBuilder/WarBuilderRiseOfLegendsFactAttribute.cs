using System;
using Xunit;

namespace Panopticon.Tests.Data.WarBuilder;

[AttributeUsage(AttributeTargets.Method)]
public sealed class WarBuilderRiseOfLegendsFactAttribute : FactAttribute
{
    public WarBuilderRiseOfLegendsFactAttribute()
    {
        if (!WarBuilderRiseOfLegendsInstall.TryGetRoot(out _, out var reason))
        {
            Skip = reason;
        }
    }
}
