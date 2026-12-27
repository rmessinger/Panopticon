using System;

namespace Panopticon.Tests.Guards;

/// <summary>Allowlist codes for each rule.</summary>
public static class GeneralsRuleCatalog
{
    public static string Code(GeneralsDependencyRule rule)
    {
        return rule switch
        {
            GeneralsDependencyRule.FirstMatchDiscovery => "first-match",
            GeneralsDependencyRule.EnvironmentPathRead => "env-path",
            GeneralsDependencyRule.DefinitionInstanceDefault => "definition-default",
            GeneralsDependencyRule.SageGameDefault => "sagegame-default",
            GeneralsDependencyRule.StockContentNameDefault => "stock-name-default",
            _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, null),
        };
    }

    public static bool TryParse(string code, out GeneralsDependencyRule rule)
    {
        foreach (var candidate in Enum.GetValues<GeneralsDependencyRule>())
        {
            if (Code(candidate) == code)
            {
                rule = candidate;
                return true;
            }
        }

        rule = default;
        return false;
    }
}
