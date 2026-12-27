namespace Panopticon.Tests.Guards;

/// <summary>Rules that flag implicit dependencies on the C&amp;C Generals install or its stock content.</summary>
public enum GeneralsDependencyRule
{
    /// <summary>Installation discovery that selects the first match.</summary>
    FirstMatchDiscovery,

    /// <summary>A read of CNC_GENERALS_PATH or CNC_GENERALS_ZH_PATH outside shared discovery.</summary>
    EnvironmentPathRead,

    /// <summary>GeneralsDefinition.Instance in a default value.</summary>
    DefinitionInstanceDefault,

    /// <summary>SageGame.CncGenerals in a default value, fallback, initializer, or argument.</summary>
    SageGameDefault,

    /// <summary>A stock content name inside a default value.</summary>
    StockContentNameDefault,
}
