#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// Reads THREE KINGDOMS variantmeshdefinition XML as an ordered tree. Model and definition paths are
/// normalized; every other attribute value is kept raw. Unknown elements or attributes fail the read,
/// so no structure is dropped silently.
/// </summary>
public sealed class ThreeKingdomsVariantMeshDefinitionFile
{
    private static readonly XName VariantMeshName = "VARIANT_MESH";
    private static readonly XName ReferenceName = "VARIANT_MESH_REFERENCE";
    private static readonly XName SlotName = "SLOT";
    private static readonly XName MetadataName = "META_DATA";
    private static readonly XName TintName = "TINT";

    private ThreeKingdomsVariantMeshDefinitionFile(string sourcePath, string? mask0, string? mask1, string? mask2, IReadOnlyList<Node> nodes)
    {
        SourcePath = sourcePath;
        Mask0 = mask0;
        Mask1 = mask1;
        Mask2 = mask2;
        Nodes = nodes;
    }

    /// <summary>Path the file was read from, repeated in diagnostics.</summary>
    public string SourcePath { get; }

    /// <summary>Raw root mask0 attribute. One installed file sets it on the root; no root has a model.</summary>
    public string? Mask0 { get; }

    /// <summary>Raw root mask1 attribute.</summary>
    public string? Mask1 { get; }

    /// <summary>Raw root mask2 attribute.</summary>
    public string? Mask2 { get; }

    /// <summary>Root children in document order.</summary>
    public IReadOnlyList<Node> Nodes { get; }

    /// <summary>Reads a variantmeshdefinition XML stream.</summary>
    public static ThreeKingdomsVariantMeshDefinitionFile Read(Stream stream, string path)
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
            throw new InvalidDataException($"'{path}' has invalid variantmeshdefinition XML: {exception.Message}", exception);
        }

        XElement root = document.Root!;
        if (root.Name != VariantMeshName)
        {
            throw Invalid(path, "root", $"must be VARIANT_MESH, found '{root.Name.LocalName}'");
        }

        RequireOnlyAttributes(root, path, "root", "mask0", "mask1", "mask2");
        return new ThreeKingdomsVariantMeshDefinitionFile(
            path,
            root.Attribute("mask0")?.Value,
            root.Attribute("mask1")?.Value,
            root.Attribute("mask2")?.Value,
            ReadNodes(root, path, "root"));
    }

    /// <summary>Entry inside a VARIANT_MESH root or choice.</summary>
    public abstract record Node;

    /// <summary>SLOT with its ordered choices and references. Names may repeat within one parent.</summary>
    public sealed record Slot(string Name, string? AttachPoint, IReadOnlyList<SlotEntry> Entries) : Node;

    /// <summary>Entry of a slot: an inline choice or a reference to another variantmeshdefinition.</summary>
    public abstract record SlotEntry;

    /// <summary>VARIANT_MESH choice. Mask values are raw; a choice without model may hold only nodes or nothing.</summary>
    public sealed record Choice(string? Model, string? Mask0, string? Mask1, string? Mask2, IReadOnlyList<Node> Nodes) : SlotEntry;

    /// <summary>VARIANT_MESH_REFERENCE to another variantmeshdefinition, normalized.</summary>
    public sealed record Reference(string Definition) : SlotEntry;

    /// <summary>META_DATA text, kept exactly as stored.</summary>
    public sealed record Metadata(string Value) : Node;

    /// <summary>TINT with raw attribute values.</summary>
    public sealed record Tint(string Red, string Green, string Blue, string RandomRange) : Node;

    private static IReadOnlyList<Node> ReadNodes(XElement container, string path, string context)
    {
        var nodes = new List<Node>();
        foreach (XElement element in ElementChildren(container, path, context))
        {
            nodes.Add(ReadNode(element, path, context));
        }

        return nodes;
    }

    private static Node ReadNode(XElement element, string path, string context)
    {
        if (element.Name == SlotName)
        {
            return ReadSlot(element, path, context);
        }

        if (element.Name == MetadataName)
        {
            return ReadMetadata(element, path, context);
        }

        if (element.Name == TintName)
        {
            return ReadTint(element, path, context);
        }

        throw Invalid(path, context, $"unknown element '{element.Name.LocalName}'");
    }

    private static Slot ReadSlot(XElement element, string path, string context)
    {
        RequireOnlyAttributes(element, path, context, "name", "attach_point");
        string name = RequiredText(element, "name", path, context);
        string slotContext = $"{context} > slot '{name}'";
        string? attachPoint = OptionalText(element, "attach_point", path, slotContext);

        var entries = new List<SlotEntry>();
        foreach (XElement child in ElementChildren(element, path, slotContext))
        {
            string entryContext = $"{slotContext} > entry {entries.Count + 1}";
            if (child.Name == VariantMeshName)
            {
                entries.Add(ReadChoice(child, path, entryContext));
            }
            else if (child.Name == ReferenceName)
            {
                entries.Add(ReadReference(child, path, entryContext));
            }
            else
            {
                throw Invalid(path, slotContext, $"unknown element '{child.Name.LocalName}' in SLOT");
            }
        }

        return new Slot(name, attachPoint, entries);
    }

    private static Choice ReadChoice(XElement element, string path, string context)
    {
        RequireOnlyAttributes(element, path, context, "model", "mask0", "mask1", "mask2");
        return new Choice(
            OptionalPath(element, "model", path, context),
            element.Attribute("mask0")?.Value,
            element.Attribute("mask1")?.Value,
            element.Attribute("mask2")?.Value,
            ReadNodes(element, path, context));
    }

    private static Reference ReadReference(XElement element, string path, string context)
    {
        RequireOnlyAttributes(element, path, context, "definition");
        RequireNoContent(element, path, context);
        return new Reference(RequiredPath(element, "definition", path, context));
    }

    private static Metadata ReadMetadata(XElement element, string path, string context)
    {
        RequireOnlyAttributes(element, path, context);
        if (element.HasElements)
        {
            throw Invalid(path, context, "META_DATA must not contain elements");
        }

        return new Metadata(element.Value);
    }

    private static Tint ReadTint(XElement element, string path, string context)
    {
        RequireOnlyAttributes(element, path, context, "red", "green", "blue", "random_range");
        RequireNoContent(element, path, context);
        return new Tint(
            RequiredRaw(element, "red", path, context),
            RequiredRaw(element, "green", path, context),
            RequiredRaw(element, "blue", path, context),
            RequiredRaw(element, "random_range", path, context));
    }

    /// <summary>Returns child elements and rejects non-whitespace text; comments are ignored.</summary>
    private static List<XElement> ElementChildren(XElement container, string path, string context)
    {
        var elements = new List<XElement>();
        foreach (XNode node in container.Nodes())
        {
            if (node is XElement element)
            {
                elements.Add(element);
            }
            else if (node is XText text && text.Value.Trim().Length > 0)
            {
                throw Invalid(path, context, $"unexpected text in {container.Name.LocalName}");
            }
        }

        return elements;
    }

    private static void RequireNoContent(XElement element, string path, string context)
    {
        if (element.HasElements || element.Nodes().OfType<XText>().Any(text => text.Value.Trim().Length > 0))
        {
            throw Invalid(path, context, $"{element.Name.LocalName} must be empty");
        }
    }

    private static void RequireOnlyAttributes(XElement element, string path, string context, params string[] allowed)
    {
        foreach (XAttribute attribute in element.Attributes())
        {
            if (attribute.Name.Namespace != XNamespace.None || Array.IndexOf(allowed, attribute.Name.LocalName) < 0)
            {
                throw Invalid(path, context, $"unknown attribute '{attribute.Name.LocalName}' on {element.Name.LocalName}");
            }
        }
    }

    private static string RequiredRaw(XElement element, string attribute, string path, string context)
    {
        XAttribute? value = element.Attribute(attribute);
        if (value is null)
        {
            throw Invalid(path, context, $"{element.Name.LocalName} is missing attribute '{attribute}'");
        }

        return value.Value;
    }

    private static string RequiredText(XElement element, string attribute, string path, string context)
    {
        string value = RequiredRaw(element, attribute, path, context);
        if (value.Trim().Length == 0)
        {
            throw Invalid(path, context, $"attribute '{attribute}' is blank");
        }

        return value;
    }

    private static string? OptionalText(XElement element, string attribute, string path, string context)
    {
        XAttribute? value = element.Attribute(attribute);
        if (value is null)
        {
            return null;
        }

        if (value.Value.Trim().Length == 0)
        {
            throw Invalid(path, context, $"attribute '{attribute}' is blank");
        }

        return value.Value;
    }

    private static string RequiredPath(XElement element, string attribute, string path, string context)
    {
        string normalized = ThreeKingdomsWsModelFile.Normalize(RequiredRaw(element, attribute, path, context));
        if (normalized.Length == 0)
        {
            throw Invalid(path, context, $"attribute '{attribute}' is blank");
        }

        return normalized;
    }

    private static string? OptionalPath(XElement element, string attribute, string path, string context)
    {
        if (element.Attribute(attribute) is null)
        {
            return null;
        }

        return RequiredPath(element, attribute, path, context);
    }

    private static InvalidDataException Invalid(string path, string context, string detail)
    {
        return new InvalidDataException($"'{path}' {context}: {detail}.");
    }
}
