#nullable enable

namespace Panopticon.Content.Importing.Units.Packages;

public static class UnitPackageImportPolicy
{
    public static SageGame Dialect(ContentSource source, SageGame hostDialect) =>
        source.Equals(ContentSource.Generals) && hostDialect is not SageGame.CncGenerals and not SageGame.CncGeneralsZeroHour
            ? SageGame.CncGenerals
            : hostDialect;

    public static UnitCapabilityRegistry Registry(ContentSource source) =>
        source.Equals(ContentSource.Generals)
            ? Panopticon.Content.Importing.Units.Generals.GeneralsUnitAdapter.CreateRegistry()
            : UnitCapabilityRegistry.CreateDefault();
}
