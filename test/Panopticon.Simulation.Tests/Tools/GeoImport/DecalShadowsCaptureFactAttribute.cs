using System;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class DecalShadowsCaptureFactAttribute : FactAttribute
{
    internal const string OutputVariable = "PANOPTICON_DECAL_SHADOWS_CAPTURE_DIR";

    public DecalShadowsCaptureFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OutputVariable)))
        {
            Skip = $"Set {OutputVariable} to a fresh capture run directory.";
        }
    }
}
