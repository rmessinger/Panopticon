#nullable enable

using System;
using Panopticon.FileFormats.Pack;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>The DB schemas one title's unit binding reads. <see cref="Uniforms"/> is null for EMPIRE.</summary>
internal sealed record WarscapeSchemas(
    DbSchema Units,
    DbSchema UnitStatsLand,
    DbSchema WarscapeAnimated,
    DbSchema WarscapeAnimatedLod,
    DbSchema EquipmentItems,
    DbSchema EquipmentThemes,
    DbSchema AnimReferencePoses,
    DbSchema? Uniforms)
{
    /// <summary>The gun_types schema. Read by the artillery composer only; <see cref="WarscapeTables"/> does not require it.</summary>
    public static DbSchema GunTypesFor(WarscapeTitle title)
    {
        return title switch
        {
            WarscapeTitle.Empire => EmpireDbSchema.GunTypes,
            WarscapeTitle.Napoleon => NapoleonDbSchema.GunTypes,
            _ => throw new ArgumentOutOfRangeException(nameof(title), title, "Unknown Warscape title."),
        };
    }

    public static WarscapeSchemas For(WarscapeTitle title)
    {
        return title switch
        {
            WarscapeTitle.Empire => new WarscapeSchemas(
                EmpireDbSchema.Units,
                EmpireDbSchema.UnitStatsLand,
                EmpireDbSchema.WarscapeAnimated,
                EmpireDbSchema.WarscapeAnimatedLod,
                EmpireDbSchema.WarscapeEquipmentItems,
                EmpireDbSchema.WarscapeEquipmentThemes,
                EmpireDbSchema.AnimReferencePoses,
                null),
            WarscapeTitle.Napoleon => new WarscapeSchemas(
                NapoleonDbSchema.Units,
                NapoleonDbSchema.UnitStatsLand,
                NapoleonDbSchema.WarscapeAnimated,
                NapoleonDbSchema.WarscapeAnimatedLod,
                NapoleonDbSchema.WarscapeEquipmentItems,
                NapoleonDbSchema.WarscapeEquipmentThemes,
                NapoleonDbSchema.AnimReferencePoses,
                NapoleonDbSchema.Uniforms),
            _ => throw new ArgumentOutOfRangeException(nameof(title), title, "Unknown Warscape title."),
        };
    }
}
