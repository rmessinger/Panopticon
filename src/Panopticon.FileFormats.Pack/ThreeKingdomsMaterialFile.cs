#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace Panopticon.FileFormats.Pack;

/// <summary>Reads name, shader, and texture references from THREE KINGDOMS material XML.</summary>
public sealed class ThreeKingdomsMaterialFile
{
    private ThreeKingdomsMaterialFile(string name, string shader, IReadOnlyDictionary<string, string> textures)
    {
        Name = name;
        Shader = shader;
        Textures = textures;
    }

    /// <summary>Material name.</summary>
    public string Name { get; }

    /// <summary>Material shader path.</summary>
    public string Shader { get; }

    /// <summary>Texture paths keyed by material slot.</summary>
    public IReadOnlyDictionary<string, string> Textures { get; }

    /// <summary>Reads material XML from a stream.</summary>
    public static ThreeKingdomsMaterialFile Read(Stream stream, string path)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(path);
        XElement? root;
        try
        {
            root = XDocument.Load(stream).Root;
        }
        catch (XmlException exception)
        {
            throw new InvalidDataException($"'{path}' has invalid material XML: {exception.Message}", exception);
        }

        if (root?.Name.LocalName != "material")
        {
            throw ThreeKingdomsWsModelFile.Invalid(path, "root must be material");
        }

        var textures = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (XElement texture in root.Element("textures")?.Elements("texture") ?? Array.Empty<XElement>())
        {
            string slot = ThreeKingdomsWsModelFile.Normalize(texture.Element("slot")?.Value ?? string.Empty);
            string source = ThreeKingdomsWsModelFile.Normalize(texture.Element("source")?.Value ?? string.Empty);
            if (slot.Length > 0 && source.Length > 0 && !textures.ContainsKey(slot))
            {
                textures.Add(slot, source);
            }
        }

        return new ThreeKingdomsMaterialFile(
            root.Element("name")?.Value ?? string.Empty,
            root.Element("shader")?.Value ?? string.Empty,
            textures);
    }
}
