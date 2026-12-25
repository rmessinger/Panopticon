#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace Panopticon.FileFormats.Pack;

/// <summary>Reads geometry and material references from THREE KINGDOMS wsmodel XML.</summary>
public sealed class ThreeKingdomsWsModelFile
{
    private ThreeKingdomsWsModelFile(string geometryPath, IReadOnlyList<ThreeKingdomsWsModelMaterial> materials)
    {
        GeometryPath = geometryPath;
        Materials = materials;
    }

    /// <summary>Normalized geometry path.</summary>
    public string GeometryPath { get; }

    /// <summary>Material references in document order.</summary>
    public IReadOnlyList<ThreeKingdomsWsModelMaterial> Materials { get; }

    /// <summary>Reads a wsmodel XML stream.</summary>
    public static ThreeKingdomsWsModelFile Read(Stream stream, string path)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(path);
        XDocument document;
        try
        {
            document = XDocument.Load(stream);
        }
        catch (XmlException exception)
        {
            throw new InvalidDataException($"'{path}' has invalid wsmodel XML: {exception.Message}", exception);
        }

        XElement? root = document.Root;
        if (root?.Name.LocalName != "model")
        {
            throw Invalid(path, "root must be model");
        }

        string? version = (string?)root.Attribute("version");
        if (version is not null && version != "1")
        {
            throw new NotSupportedException($"'{path}' has unsupported wsmodel version '{version}'.");
        }

        string geometryPath = Normalize(root.Element("geometry")?.Value ?? string.Empty);
        if (geometryPath.Length == 0)
        {
            throw Invalid(path, "geometry is missing");
        }

        var materials = new List<ThreeKingdomsWsModelMaterial>();
        foreach (XElement material in root.Element("materials")?.Elements("material") ?? Enumerable.Empty<XElement>())
        {
            bool hasPartIndex = int.TryParse((string?)material.Attribute("part_index"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int partIndex);
            bool hasLodIndex = int.TryParse((string?)material.Attribute("lod_index"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int lodIndex);
            if (!hasPartIndex || !hasLodIndex)
            {
                throw Invalid(path, "material part_index/lod_index is missing or not an integer");
            }

            materials.Add(new ThreeKingdomsWsModelMaterial(partIndex, lodIndex, Normalize(material.Value)));
        }

        return new ThreeKingdomsWsModelFile(geometryPath, materials);
    }

    internal static string Normalize(string value)
    {
        return value.Replace('\\', '/').Trim();
    }

    internal static InvalidDataException Invalid(string path, string detail)
    {
        return new InvalidDataException($"'{path}' {detail}.");
    }
}
