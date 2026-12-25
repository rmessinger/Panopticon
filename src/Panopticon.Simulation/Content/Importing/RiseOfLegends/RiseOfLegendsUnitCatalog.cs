#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Panopticon.IO;

namespace Panopticon.Content.Importing.RiseOfLegends;

/// <summary>
/// Install-independent Rise of Legends unit catalog over the text XML copies,
/// <c>data/unit_graphics.xml</c>, <c>data/unit_materials.xml</c>, and
/// <c>data/unit_skeletons.xml</c>. The merged install file system resolves
/// all three names to binary bxml copies in data.big, so
/// <see cref="LoadFromInstall"/> reads the text copies from
/// <c>BIGS/multiplayer_data.big</c> directly; binary content is rejected with
/// a clear <see cref="InvalidDataException"/> and never decoded. Patch
/// precedence is not implemented here (tracked as #1282).
/// <see cref="LoadFromFileSystem"/> serves the same three entries through any
/// <see cref="FileSystem"/> with the same strict text-only parser, so
/// install-independent file systems work without an install root.
/// UNIT keys are case-insensitive; a duplicate UNIT row keeps the first
/// occurrence and a row without a type attribute names no key and is skipped.
/// The catalog parses every LOD level with its own model, material, textures,
/// and SKELETON EXISTREF resources, and joins the unit's skeleton by name to
/// its STANCEANIM rows with weighted ANIM choices and Exist attachments. A
/// skeleton name missing from unit_skeletons.xml is a diagnosed gap, not a
/// per-unit failure. Other per-unit problems classify as diagnostics: a
/// missing material fails only the texture references that use it, while an
/// unknown unit key, an unusable unit row, a duplicate or invalid LOD level,
/// or malformed stance data throw a named <see cref="InvalidDataException"/>
/// that <see cref="ResolveUnit"/> classifies as <see cref="InvalidXmlReason"/>.
/// </summary>
internal sealed class RiseOfLegendsUnitCatalog
{
    public const string UnitGraphicsPath = "data/unit_graphics.xml";
    public const string UnitMaterialsPath = "data/unit_materials.xml";
    public const string UnitSkeletonsPath = "data/unit_skeletons.xml";
    public const string TextArchiveRelativePath = "BIGS/multiplayer_data.big";

    public const string MaterialMissingReason = "material_missing";
    public const string SkeletonMissingReason = "skeleton_missing";
    public const string InvalidXmlReason = "invalid_xml";

    private const string ExistEventType = "Exist";

    private readonly List<string> _unitKeys = [];
    private readonly Dictionary<string, XElement> _unitsByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, LegendsMaterialDefinition> _materialsByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, XElement> _skeletonsByName = new(StringComparer.OrdinalIgnoreCase);
    private bool _skeletonsLoaded;

    public RiseOfLegendsUnitCatalog(XDocument unitGraphics, XDocument unitMaterials, XDocument? unitSkeletons = null)
    {
        ArgumentNullException.ThrowIfNull(unitGraphics);

        ArgumentNullException.ThrowIfNull(unitMaterials);

        LoadUnitGraphics(unitGraphics);
        LoadUnitMaterials(unitMaterials);
        if (unitSkeletons is not null)
        {
            LoadUnitSkeletons(unitSkeletons);
        }
    }

    /// <summary>
    /// Loads the catalog from an installed game root: all three text XML copies
    /// come out of <c>BIGS/multiplayer_data.big</c> through a
    /// <see cref="WarBuilderArchive"/>, because the merged file system serves
    /// the binary bxml copies for these names.
    /// </summary>
    public static RiseOfLegendsUnitCatalog LoadFromInstall(string installRoot)
    {
        var archivePath = Path.Combine(installRoot, TextArchiveRelativePath.Replace('/', Path.DirectorySeparatorChar));
        var archive = new WarBuilderArchive(archivePath);
        if (archive.Result.Status != WarBuilderArchiveStatus.Readable)
        {
            throw new InvalidDataException(
                $"Rise of Legends text XML archive '{archivePath}' is not readable: {archive.Result.Reason}");
        }

        return new RiseOfLegendsUnitCatalog(
            LoadTextCopy(archive, UnitGraphicsPath),
            LoadTextCopy(archive, UnitMaterialsPath),
            LoadTextCopy(archive, UnitSkeletonsPath));
    }

    /// <summary>
    /// Loads the catalog from a file system that serves the three text XML
    /// entries directly through <see cref="FileSystem.GetFile"/> (no install
    /// root), parsing them with the same strict text-only parser as
    /// <see cref="LoadFromInstall"/>. A merged install file system that
    /// resolves these names to binary bxml copies is rejected the same way.
    /// </summary>
    public static RiseOfLegendsUnitCatalog LoadFromFileSystem(FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        return new RiseOfLegendsUnitCatalog(
            LoadTextCopy(fileSystem, UnitGraphicsPath),
            LoadTextCopy(fileSystem, UnitMaterialsPath),
            LoadTextCopy(fileSystem, UnitSkeletonsPath));
    }

    /// <summary>Unit keys in <c>unit_graphics.xml</c> document order, first occurrence per key.</summary>
    public IReadOnlyList<string> UnitKeys => _unitKeys;

    /// <summary>
    /// Resolves one known UNIT row into an immutable binding plus classified
    /// per-unit diagnostics. Throws <see cref="InvalidDataException"/> naming
    /// the key when the unit is unknown or its row is unusable.
    /// </summary>
    public RiseOfLegendsUnitResolveResult ResolveUnit(string unitKey)
    {
        ArgumentNullException.ThrowIfNull(unitKey);

        if (!_unitsByKey.TryGetValue(unitKey, out var unit))
        {
            throw new InvalidDataException($"Unknown Rise of Legends unit '{unitKey}': no UNIT row in '{UnitGraphicsPath}'.");
        }

        var diagnostics = new ExternalImportDiagnostics();
        RiseOfLegendsUnitBinding? binding = null;
        try
        {
            binding = BuildBinding(unitKey, unit, diagnostics);
        }
        catch (Exception exception) when (exception is InvalidDataException or FormatException or OverflowException or XmlException)
        {
            diagnostics.Add(ExternalImportStatus.Failed, InvalidXmlReason, UnitGraphicsPath, unitKey);
        }

        return new RiseOfLegendsUnitResolveResult(unitKey, binding, diagnostics);
    }

    /// <summary>
    /// Normalizes one XML asset path: collapses repeated backslash and slash
    /// separators, strips a leading <c>./</c>, and rejects empty, rooted, or
    /// <c>..</c>-carrying paths. Case is preserved; resolution is
    /// case-insensitive at the file system.
    /// </summary>
    internal static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidDataException($"A Rise of Legends asset path must not be empty (got '{path}').");
        }

        var normalized = path.Replace('\\', '/');
        while (normalized.Contains("//", StringComparison.Ordinal))
        {
            normalized = normalized.Replace("//", "/", StringComparison.Ordinal);
        }

        if (normalized.StartsWith('/'))
        {
            throw new InvalidDataException($"Rise of Legends asset path '{path}' must not be rooted.");
        }

        if (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        if (normalized.Length == 0 || normalized.Split('/').Any(segment => segment.Length == 0 || segment is "." or ".."))
        {
            throw new InvalidDataException($"Rise of Legends asset path '{path}' has an empty or relative path segment.");
        }

        return normalized;
    }

    private RiseOfLegendsUnitBinding BuildBinding(string unitKey, XElement unit, ExternalImportDiagnostics diagnostics)
    {
        var lodZero = BuildLod(unitKey, 0, unit, diagnostics);
        var lods = new List<RiseOfLegendsUnitLod> { lodZero };
        var levels = new HashSet<int> { 0 };
        foreach (var lodElement in unit.Elements("LOD"))
        {
            var level = ParseLodLevel(lodElement, unitKey);
            if (!levels.Add(level))
            {
                throw new InvalidDataException($"UNIT '{unitKey}' in '{UnitGraphicsPath}' declares LOD level {level} more than once.");
            }

            lods.Add(BuildLod(unitKey, level, lodElement, diagnostics));
        }

        var stances = new List<RiseOfLegendsStance>();
        if (lodZero.SkeletonName is not null && _skeletonsLoaded)
        {
            if (_skeletonsByName.TryGetValue(lodZero.SkeletonName, out var skeleton))
            {
                stances.AddRange(BuildStances(unitKey, lodZero.SkeletonName, skeleton));
            }
            else
            {
                // A skeleton name with no unit_skeletons.xml row is a diagnosed
                // gap (like material_missing); the binding keeps empty stances.
                diagnostics.Add(ExternalImportStatus.ImportedWithDiagnostics, SkeletonMissingReason, UnitSkeletonsPath, unitKey, lodZero.SkeletonName);
            }
        }

        return new RiseOfLegendsUnitBinding(unitKey, lodZero.ModelPath, lodZero.MaterialName, ParseScale(unit, unitKey), lodZero.Textures)
        {
            SkeletonName = lodZero.SkeletonName,
            ExistRefs = lodZero.ExistRefs,
            Lods = lods,
            Stances = stances,
        };
    }

    /// <summary>Parses one LOD scope (the UNIT's direct children, or a LOD element) into a level record.</summary>
    private RiseOfLegendsUnitLod BuildLod(string unitKey, int level, XElement scope, ExternalImportDiagnostics diagnostics)
    {
        var description = level == 0
            ? $"UNIT '{unitKey}' in '{UnitGraphicsPath}'"
            : $"LOD {level} of UNIT '{unitKey}' in '{UnitGraphicsPath}'";
        var modelPath = NormalizePath(RequiredAttribute(scope.Element("MODEL"), "file", description));
        var materialName = (string?)scope.Element("PATH")?.Element("MATERIAL")?.Attribute("name");

        var textures = new List<RiseOfLegendsUnitTexture>();
        if (materialName is not null)
        {
            if (_materialsByName.TryGetValue(materialName, out var material))
            {
                var modelDirectory = GetModelDirectory(modelPath);
                foreach (var texture in material.Textures)
                {
                    textures.Add(new RiseOfLegendsUnitTexture(texture.Role, ResolveTexturePath(texture.Path, modelDirectory)));
                }
            }
            else
            {
                diagnostics.Add(ExternalImportStatus.ImportedWithDiagnostics, MaterialMissingReason, UnitMaterialsPath, unitKey, materialName);
            }
        }

        var skeleton = scope.Element("SKELETON");
        var skeletonName = string.IsNullOrEmpty((string?)skeleton?.Attribute("name")) ? null : (string)skeleton!.Attribute("name")!;
        var existRefs = new List<RiseOfLegendsExistRef>();
        if (skeleton is not null)
        {
            foreach (var existRef in skeleton.Elements("EXISTREF"))
            {
                existRefs.Add(new RiseOfLegendsExistRef(
                    RequiredAttribute(existRef, "type", description),
                    RequiredAttribute(existRef, "name", description),
                    RequiredAttribute(existRef, "ref_name", description)));
            }
        }

        return new RiseOfLegendsUnitLod(level, modelPath, materialName, textures, skeletonName, existRefs);
    }

    private static int ParseLodLevel(XElement lodElement, string unitKey)
    {
        var raw = (string?)lodElement.Attribute("level");
        if (string.IsNullOrEmpty(raw)
            || !int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var level)
            || level < 0)
        {
            throw new InvalidDataException($"UNIT '{unitKey}' in '{UnitGraphicsPath}' carries an invalid LOD level '{raw}'.");
        }

        return level;
    }

    /// <summary>
    /// Parses the STANCEANIM rows of one joined skeleton. Duplicate stance
    /// names keep the first row, as with UNIT keys.
    /// </summary>
    private List<RiseOfLegendsStance> BuildStances(string unitKey, string skeletonName, XElement skeleton)
    {
        var stances = new List<RiseOfLegendsStance>();
        var stanceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var stanceElement in skeleton.Elements("STANCEANIM"))
        {
            var stanceName = RequiredAttribute(stanceElement, "anim", $"SKELETON '{skeletonName}' in '{UnitSkeletonsPath}'");
            if (!stanceNames.Add(stanceName))
            {
                continue;
            }

            var choices = stanceElement.Elements("ANIM")
                .Select(animElement => BuildStanceChoice(unitKey, skeletonName, stanceName, animElement))
                .ToList();
            stances.Add(new RiseOfLegendsStance(stanceName, choices));
        }

        return stances;
    }

    private RiseOfLegendsStanceChoice BuildStanceChoice(string unitKey, string skeletonName, string stanceName, XElement animElement)
    {
        var ownerDescription = $"ANIM of stance '{stanceName}' in SKELETON '{skeletonName}' of UNIT '{unitKey}'";
        var animationPath = NormalizePath(RequiredAttribute(animElement, "file", ownerDescription));

        var weight = 1.0;
        var rawWeight = (string?)animElement.Attribute("weight");
        if (rawWeight is not null)
        {
            weight = double.Parse(rawWeight, CultureInfo.InvariantCulture);
            if (!double.IsFinite(weight) || weight < 0.0)
            {
                throw new InvalidDataException(
                    $"{ownerDescription} carries weight {rawWeight}; weights are non-negative finite numbers.");
            }
        }

        var loops = 1;
        var rawLoops = (string?)animElement.Attribute("loops");
        if (rawLoops is not null)
        {
            loops = int.Parse(rawLoops, CultureInfo.InvariantCulture);
            if (loops < 1)
            {
                throw new InvalidDataException(
                    $"{ownerDescription} carries loops {rawLoops}; loop counts are positive.");
            }
        }

        var attachments = new List<RiseOfLegendsExistAttachment>();
        foreach (var eventElement in animElement.Elements("EVENT"))
        {
            // Only Exist events become attachment records; every other EVENT
            // type (EyeCandy, Sound, Release, DynamicExist, ...) and every
            // GAMEEVENT stays deferred. Exist events without a ref (the
            // type-keyed flavor) name no resource and are skipped.
            if (!string.Equals((string?)eventElement.Attribute("event_type"), ExistEventType, StringComparison.Ordinal))
            {
                continue;
            }

            var refName = (string?)eventElement.Attribute("ref");
            if (string.IsNullOrEmpty(refName))
            {
                continue;
            }

            attachments.Add(new RiseOfLegendsExistAttachment(
                RequiredAttribute(eventElement, "node", ownerDescription),
                refName,
                RequiredInt(eventElement, "start", ownerDescription),
                RequiredInt(eventElement, "end", ownerDescription)));
        }

        return new RiseOfLegendsStanceChoice(animationPath, weight, loops, attachments);
    }

    /// <summary>
    /// Texture path rule: normalize separators and strip a leading
    /// <c>./</c>; a name with a directory component is prefixed with
    /// <c>art/units/</c>, a bare file name with the model's directory.
    /// </summary>
    private static string ResolveTexturePath(string rawName, string modelDirectory)
    {
        var name = NormalizePath(rawName);
        return name.Contains('/') ? "art/units/" + name : modelDirectory + "/" + name;
    }

    private static string GetModelDirectory(string modelPath)
    {
        var directory = Path.GetDirectoryName(modelPath)?.Replace('\\', '/') ?? string.Empty;
        return directory.Length == 0 ? "art/units" : directory;
    }

    private static float ParseScale(XElement unit, string unitKey)
    {
        var raw = (string?)unit.Attribute("scale");
        if (string.IsNullOrEmpty(raw))
        {
            return 1f;
        }

        var scale = float.Parse(raw, CultureInfo.InvariantCulture);
        if (!float.IsFinite(scale) || scale <= 0f)
        {
            throw new InvalidDataException($"UNIT '{unitKey}' in '{UnitGraphicsPath}' carries scale {raw}; scales are positive.");
        }

        return scale;
    }

    private static string RequiredAttribute(XElement? element, string attributeName, string ownerDescription)
    {
        var value = (string?)element?.Attribute(attributeName);
        if (string.IsNullOrEmpty(value))
        {
            throw new InvalidDataException($"'{attributeName}' is missing on {ownerDescription}.");
        }

        return value;
    }

    private static int RequiredInt(XElement element, string attributeName, string ownerDescription)
    {
        return int.Parse(RequiredAttribute(element, attributeName, ownerDescription), CultureInfo.InvariantCulture);
    }

    private void LoadUnitGraphics(XDocument document)
    {
        foreach (var unit in document.Descendants("UNIT"))
        {
            var unitKey = (string?)unit.Attribute("type");
            if (string.IsNullOrEmpty(unitKey))
            {
                // One shipped UNIT row carries no type; it names no unit key and is skipped.
                continue;
            }

            // Duplicate keys exist in the shipped file ('caravan' twice); the first row wins.
            if (!_unitsByKey.ContainsKey(unitKey))
            {
                _unitsByKey.Add(unitKey, unit);
                _unitKeys.Add(unitKey);
            }
        }
    }

    private void LoadUnitMaterials(XDocument document)
    {
        foreach (var material in document.Descendants("MATERIAL"))
        {
            var materialName = (string?)material.Attribute("material_name");
            if (string.IsNullOrEmpty(materialName))
            {
                throw new InvalidDataException($"A MATERIAL row in '{UnitMaterialsPath}' has no material_name attribute.");
            }

            // Duplicate material names keep the first row, as with UNIT keys.
            if (_materialsByName.ContainsKey(materialName))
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

            _materialsByName.Add(materialName, new LegendsMaterialDefinition(materialName, textures));
        }
    }

    private void LoadUnitSkeletons(XDocument document)
    {
        _skeletonsLoaded = true;
        foreach (var skeleton in document.Descendants("SKELETON"))
        {
            var skeletonName = (string?)skeleton.Attribute("name");
            if (string.IsNullOrEmpty(skeletonName))
            {
                throw new InvalidDataException($"A SKELETON row in '{UnitSkeletonsPath}' has no name attribute.");
            }

            // Duplicate skeleton names keep the first row, as with UNIT keys.
            if (_skeletonsByName.ContainsKey(skeletonName))
            {
                continue;
            }

            _skeletonsByName.Add(skeletonName, skeleton);
        }
    }

    private static XDocument LoadTextCopy(WarBuilderArchive archive, string entryPath)
    {
        var entry = archive.Entries.FirstOrDefault(candidate => candidate.FullName.Equals(entryPath, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"Rise of Legends text XML '{entryPath}' is missing from '{archive.Result.ArchivePath}'.");
        using var stream = archive.Open(entry);
        return ParseTextXml(stream, entryPath);
    }

    private static XDocument LoadTextCopy(FileSystem fileSystem, string entryPath)
    {
        var entry = fileSystem.GetFile(entryPath)
            ?? throw new InvalidDataException($"Rise of Legends text XML '{entryPath}' is missing from the file system.");
        using var stream = entry.Open();
        return ParseTextXml(stream, entryPath);
    }

    private static XDocument ParseTextXml(Stream stream, string path)
    {
        byte[] bytes;
        using (var buffered = new MemoryStream())
        {
            stream.CopyTo(buffered);
            bytes = buffered.ToArray();
        }

        var start = 0;
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            start = 3;
        }

        if (bytes.Length == start || bytes[start] != (byte)'<')
        {
            throw new InvalidDataException(
                $"Rise of Legends XML '{path}' is not text XML (binary bxml content); the catalog reads only the text copies from {TextArchiveRelativePath}.");
        }

        try
        {
            return XDocument.Load(new MemoryStream(bytes));
        }
        catch (XmlException exception)
        {
            throw new InvalidDataException($"Rise of Legends XML '{path}' is malformed: {exception.Message}", exception);
        }
    }

    /// <summary>One parsed MATERIAL row: its name and the kept texture roles in XML order.</summary>
    /// <param name="Name">The material_name attribute; identity, matched case-insensitively.</param>
    /// <param name="Textures">TEXTURE rows with a kept role, raw names unresolved.</param>
    private sealed record LegendsMaterialDefinition(string Name, IReadOnlyList<RiseOfLegendsUnitTexture> Textures);
}
