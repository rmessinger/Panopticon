#nullable enable

namespace Panopticon.Content.Importing.Units.Generals;

public sealed class GeneralsBootUnitImport(SageGame game, UnitContentStaging staging) : IBootUnitImport
{
    public UnitContentStaging Staging { get; } = staging;

    public BootUnitImportReport Run(AssetStore store) => GeneralsUnitImport.Run(store, game, Staging);
}
