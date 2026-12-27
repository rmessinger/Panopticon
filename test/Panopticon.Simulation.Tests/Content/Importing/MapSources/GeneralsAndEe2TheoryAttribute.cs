using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Xunit;

namespace Panopticon.Tests;

/// <summary>
/// Theory for cells that need both a Generals install and an Empire Earth II install. <see cref="GameTheoryAttribute"/>
/// is OR over SageGame only and cannot express EE2, so each missing title is named here with its variable and probe inputs.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class GeneralsAndEe2TheoryAttribute : TheoryAttribute
{
    public GeneralsAndEe2TheoryAttribute()
    {
        var reasons = new List<string>();

        var generals = GameInstallProbe.GetSkipReason([SageGame.CncGenerals]);
        if (generals is not null)
        {
            reasons.Add(generals);
        }

        var ee2 = ContentProviderCatalog.All.Single(provider => provider.Source.Id == "ee2");
        var availability = new InstallationDiscovery([ee2], [], InstallationDiscovery.ProcessEnvironment).Discover(ee2).Availability;
        if (availability != ContentProviderAvailability.Available)
        {
            reasons.Add(
                $"Requires an installation of Empire Earth II (set {ee2.EnvironmentVariable} to its install directory; " +
                $"probe inputs: {string.Join(", ", ee2.RequiredInstallFiles)}). Availability: {availability}.");
        }

        Skip = reasons.Count == 0 ? null : string.Join(" ", reasons);
    }
}
