#nullable enable

using System;
using System.IO;
using System.Linq;
using Panopticon.Data;
using Panopticon.Mods.Generals;
using Xunit;

namespace Panopticon.Tests.Tools.WorldBuilder.GeospatialImport;

/// <summary>
/// Applied to tests that require an installed C&amp;C Generals game. When no installation is found,
/// the test skips with a recorded reason. Under strict mode (<c>PANOPTICON_STRICT_INSTALLED=1</c>)
/// the test stays active so that a missing installation fails the run.
/// Detection mirrors <c>InstalledAssetsFactAttribute</c> in Panopticon.Simulation.Tests.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class InstalledGeneralsFactAttribute : FactAttribute
{
    private const string StrictEnvironmentVariable = "PANOPTICON_STRICT_INSTALLED";

    public InstalledGeneralsFactAttribute()
    {
        if (IsStrict())
        {
            return;
        }

        var installation = GameInstallation.FindAll([GeneralsDefinition.Instance]).FirstOrDefault();

        if (installation is null || !Directory.Exists(installation.Path))
        {
            Skip = "Game installation 'C&C Generals' was not found. Set CNC_GENERALS_PATH pointing to the installation root directory.";
        }
    }

    private static bool IsStrict()
    {
        var rawValue = Environment.GetEnvironmentVariable(StrictEnvironmentVariable);
        return string.Equals(rawValue, "1", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(rawValue, "true", StringComparison.OrdinalIgnoreCase);
    }
}
