#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Linq;

namespace Panopticon.Content.Importing.RiseOfLegends;

/// <summary>
/// One parsed unit_materials.xml MATERIAL row: its name and the kept texture
/// roles in XML order. Shared by the unit and ammo catalogs, which resolve the
/// raw texture names against their own model directories.
/// </summary>
/// <param name="Name">The material_name attribute; identity, matched case-insensitively.</param>
/// <param name="Textures">TEXTURE rows with a kept role, raw names unresolved.</param>
internal sealed record LegendsMaterialDefinition(string Name, IReadOnlyList<RiseOfLegendsUnitTexture> Textures);

/// <summary>
/// Reads unit_materials.xml MATERIAL rows into <see cref="LegendsMaterialDefinition"/>
/// records: duplicate material names keep the first row, a row without a
/// material_name attribute throws, and only the diffusemap, normalmap, and
/// teamcolormap roles are kept (in XML order, lowercased).
/// </summary>
internal static class LegendsMaterialTable
{
    public static Dictionary<string, LegendsMaterialDefinition> Load(XDocument document, string path)
    {
        ArgumentNullException.ThrowIfNull(document);

        var materials = new Dictionary<string, LegendsMaterialDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var material in document.Descendants("MATERIAL"))
        {
            var materialName = (string?)material.Attribute("material_name");
            if (string.IsNullOrEmpty(materialName))
            {
                throw new InvalidDataException($"A MATERIAL row in '{path}' has no material_name attribute.");
            }

            // Duplicate material names keep the first row, as with UNIT keys.
            if (materials.ContainsKey(materialName))
            {
                continue;
            }

            var textures = new List<RiseOfLegendsUnitTexture>();
            foreach (var texture in material.Elements("TEXTURE"))
            {
                var role = (string?)texture.Attribute("role");
                var name = (string?)texture.Attribute("name");
                if (string.IsNullOrEmpty(role) || string.IsNullOrEmpty(name))
                {
                    continue;
                }

                var normalizedRole = role.ToLowerInvariant();
                if (normalizedRole is RiseOfLegendsTextures.DiffuseMapRole or RiseOfLegendsTextures.NormalMapRole or RiseOfLegendsTextures.TeamColorMapRole)
                {
                    textures.Add(new RiseOfLegendsUnitTexture(normalizedRole, name));
                }
            }

            materials.Add(materialName, new LegendsMaterialDefinition(materialName, textures));
        }

        return materials;
    }
}
