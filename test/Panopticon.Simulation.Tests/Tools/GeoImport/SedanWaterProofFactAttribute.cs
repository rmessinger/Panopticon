using System;
using System.IO;
using Xunit;

namespace Panopticon.Tests.Tools.GeoImport;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class SedanWaterProofFactAttribute : FactAttribute
{
    internal const string ProofRoot = "/mnt/pit2/panopticon/geo-proof/r5-g6-meuse-water-v3";

    public SedanWaterProofFactAttribute()
    {
        var manifest = Path.Combine(ProofRoot, "manifest-water.json");
        if (!Directory.Exists(ProofRoot))
        {
            Skip = $"WP1074 water proof root is missing: {ProofRoot}";
        }
        else if (!File.Exists(manifest))
        {
            Skip = $"WP1074 water proof manifest is missing: {manifest}";
        }
    }
}
