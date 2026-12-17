#nullable enable

using System;
using System.Collections.Generic;
using Panopticon.Content.Importing.Maps;

namespace Panopticon.Geospatial.Preview;

// Material class from source attributes, first matching rule wins. The rule name is recorded with the building.
internal static class GeneratedBuildingMaterialClassifier
{
    public const string NatureAttribute = "nature";
    public const string UsageAttribute = "usage_1";

    private const double ReinforcedConcreteMinimumMeters = 15d;

    private static readonly HashSet<string> HeavyMasonryNatures = new(StringComparer.Ordinal)
    {
        "Eglise",
        "Chapelle",
        "Ch\u00E2teau",
        "Fort",
        "Tour",
    };

    private static readonly HashSet<string> SteelFrameNatures = new(StringComparer.Ordinal)
    {
        "Serre",
        "Industriel, agricole ou commercial",
    };

    public const string CommercialAndServicesUsage = "Commercial et services";

    public static (BuildingMaterialClass MaterialClass, string Rule) Classify(IReadOnlyDictionary<string, string> attributes, double heightMeters)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        var nature = attributes.GetValueOrDefault(NatureAttribute, string.Empty);
        var usage = attributes.GetValueOrDefault(UsageAttribute, string.Empty);

        if (HeavyMasonryNatures.Contains(nature))
        {
            return (BuildingMaterialClass.HeavyMasonry, "NatureHeavyMasonry");
        }

        if (usage == "Religieux")
        {
            return (BuildingMaterialClass.HeavyMasonry, "UsageReligiousHeavyMasonry");
        }

        if (usage is "Industriel" or "Agricole")
        {
            return (BuildingMaterialClass.SteelFrame, "UsageIndustrialSteelFrame");
        }

        if (SteelFrameNatures.Contains(nature) && usage != CommercialAndServicesUsage)
        {
            return (BuildingMaterialClass.SteelFrame, "NatureSteelFrame");
        }

        if (usage == "Annexe")
        {
            return (BuildingMaterialClass.Timber, "UsageAnnexTimber");
        }

        if (heightMeters >= ReinforcedConcreteMinimumMeters)
        {
            return (BuildingMaterialClass.ReinforcedConcrete, "HeightReinforcedConcrete");
        }

        return (BuildingMaterialClass.Masonry, "FallbackMasonry");
    }
}
