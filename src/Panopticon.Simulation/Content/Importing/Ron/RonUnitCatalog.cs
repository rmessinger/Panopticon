#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Ron;

/// <summary>
/// Install-independent Rise of Nations unit catalog. Loads <c>Data/unit_graphics.xml</c> and
/// <c>Data/anim_graphics.xml</c> through a <see cref="RonAssetIndex"/> and resolves UNIT rows into
/// immutable <see cref="RonUnitBinding"/>s with classified per-unit diagnostics. Missing
/// individual assets fail only the references that use them, so a census can resolve every unit;
/// unknown unit keys and unusable XML inputs throw a named <see cref="InvalidDataException"/>.
/// </summary>
internal sealed class RonUnitCatalog
{
    public const string UnitGraphicsPath = "Data/unit_graphics.xml";
    public const string AnimGraphicsPath = "Data/anim_graphics.xml";

    public const string AssetMissingReason = "asset_missing";
    public const string CaseCollisionReason = "case_collision";
    public const string InvalidXmlReason = "invalid_xml";
    public const string AnimationAmbiguousReason = "animation_ambiguous";
    public const string AnimationMissingReason = "animation_missing";
    public const string SkeletonMissingReason = "skeleton_missing";
    public const string TextureMissingReason = "texture_missing";

    private readonly RonAssetIndex _assetIndex;
    private readonly List<string> _unitKeys = [];
    private readonly Dictionary<string, XElement> _unitsByKey = new(StringComparer.Ordinal);
    private readonly List<RonSkeletonDefinition> _skeletons = [];
    private readonly Dictionary<string, RonSkeletonDefinition> _skeletonsByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _clipPathsByName = new(StringComparer.Ordinal);

    public RonUnitCatalog(FileSystem fileSystem)
        : this(new RonAssetIndex(fileSystem))
    {
    }

    public RonUnitCatalog(RonAssetIndex assetIndex)
    {
        ArgumentNullException.ThrowIfNull(assetIndex);

        _assetIndex = assetIndex;
        LoadUnitGraphics();
        LoadAnimGraphics();
    }

    /// <summary>Unit keys in <c>unit_graphics.xml</c> document order.</summary>
    public IReadOnlyList<string> UnitKeys => _unitKeys;

    /// <summary>Every parsed <c>&lt;SKELETON&gt;</c> definition in document order.</summary>
    public IReadOnlyList<RonSkeletonDefinition> Skeletons => _skeletons;

    /// <summary>
    /// Resolves one known UNIT row into an immutable binding plus classified per-unit diagnostics.
    /// Throws <see cref="InvalidDataException"/> naming the key when the unit is unknown.
    /// </summary>
    public RonUnitResolveResult ResolveUnit(string unitKey)
    {
        ArgumentNullException.ThrowIfNull(unitKey);

        if (!_unitsByKey.TryGetValue(unitKey, out var unit))
        {
            throw new InvalidDataException($"Unknown Rise of Nations unit '{unitKey}': no UNIT row in '{UnitGraphicsPath}'.");
        }

        var diagnostics = new ExternalImportDiagnostics();
        RonUnitBinding? binding = null;
        try
        {
            binding = BuildBinding(unitKey, unit, diagnostics);
        }
        catch (Exception exception) when (exception is InvalidDataException or FormatException or OverflowException or XmlException)
        {
            diagnostics.Add(ExternalImportStatus.Failed, InvalidXmlReason, UnitGraphicsPath, unitKey);
        }

        return new RonUnitResolveResult(unitKey, binding, diagnostics);
    }

    private RonUnitBinding BuildBinding(string unitKey, XElement unit, ExternalImportDiagnostics diagnostics)
    {
        var unitDescription = $"UNIT '{unitKey}' in '{UnitGraphicsPath}'";
        var modelPath = NormalizeUnitPath(unitKey, RequiredAttribute(unit, "model", unitDescription));
        var texturePath = NormalizeUnitPath(unitKey, RequiredAttribute(unit, "texture", unitDescription));
        var scale = float.Parse(RequiredAttribute(unit, "scale", unitDescription), CultureInfo.InvariantCulture);
        var boundingVolumes = ParseBoundingVolumes(unit, unitKey);
        var events = ParseEvents(unit, unitKey);

        var resolvedModelPath = ResolveAsset(modelPath, ExternalImportStatus.Failed, AssetMissingReason, unitKey, null, diagnostics);
        var resolvedTexturePath = ResolveAsset(texturePath, ExternalImportStatus.ImportedWithDiagnostics, TextureMissingReason, unitKey, null, diagnostics);
        var skeleton = ResolveSkeleton(unit, unitKey, diagnostics);
        var animations = ParseAnimationSlots(unitKey, unit, diagnostics);

        return new RonUnitBinding(
            unitKey,
            modelPath,
            resolvedModelPath,
            texturePath,
            resolvedTexturePath,
            scale,
            skeleton,
            animations,
            boundingVolumes,
            events);
    }

    private RonSkeletonDefinition? ResolveSkeleton(XElement unit, string unitKey, ExternalImportDiagnostics diagnostics)
    {
        var skeletonName = (string?)unit.Attribute("skeleton");
        if (skeletonName is null)
        {
            return null;
        }

        if (_skeletonsByName.TryGetValue(skeletonName, out var skeleton))
        {
            return skeleton;
        }

        diagnostics.Add(ExternalImportStatus.Failed, SkeletonMissingReason, UnitGraphicsPath, unitKey);
        return null;
    }

    private List<RonAnimSlotBinding> ParseAnimationSlots(string unitKey, XElement unit, ExternalImportDiagnostics diagnostics)
    {
        var unitDescription = $"UNIT '{unitKey}' in '{UnitGraphicsPath}'";
        var animations = new List<RonAnimSlotBinding>();
        foreach (var animation in unit.Elements("ANIM"))
        {
            var slot = RequiredAttribute(animation, "name", unitDescription);
            if (!slot.StartsWith("CHAR_", StringComparison.Ordinal))
            {
                continue;
            }

            var symbolicName = RequiredAttribute(animation, "file", $"{unitDescription}, slot '{slot}'");
            animations.Add(ResolveAnimationSlot(unitKey, slot, symbolicName, diagnostics));
        }

        return animations;
    }

    private RonAnimSlotBinding ResolveAnimationSlot(
        string unitKey,
        string slot,
        string symbolicName,
        ExternalImportDiagnostics diagnostics)
    {
        if (!_clipPathsByName.TryGetValue(symbolicName, out var clipPaths))
        {
            diagnostics.Add(ExternalImportStatus.Failed, AnimationMissingReason, AnimGraphicsPath, unitKey, slot);
            return new RonAnimSlotBinding(slot, symbolicName, null, null);
        }

        if (clipPaths.Count > 1)
        {
            foreach (var conflictingPath in clipPaths)
            {
                diagnostics.Add(ExternalImportStatus.Failed, AnimationAmbiguousReason, conflictingPath, unitKey, slot);
            }

            return new RonAnimSlotBinding(slot, symbolicName, null, null);
        }

        var clipPath = clipPaths[0];
        var resolvedClipPath = ResolveAsset(clipPath, ExternalImportStatus.Failed, AssetMissingReason, unitKey, slot, diagnostics);
        return new RonAnimSlotBinding(slot, symbolicName, clipPath, resolvedClipPath);
    }

    private string? ResolveAsset(
        string normalizedPath,
        ExternalImportStatus missingStatus,
        string missingReason,
        string unitKey,
        string? slot,
        ExternalImportDiagnostics diagnostics)
    {
        var entries = _assetIndex.Resolve(normalizedPath);
        if (entries.Count == 0)
        {
            diagnostics.Add(missingStatus, missingReason, normalizedPath, unitKey, slot);
            return null;
        }

        if (entries.Count == 1)
        {
            return RonPathNormalizer.Normalize(entries[0].FilePath);
        }

        foreach (var entry in entries)
        {
            diagnostics.Add(ExternalImportStatus.Failed, CaseCollisionReason, RonPathNormalizer.Normalize(entry.FilePath), unitKey, slot);
        }

        return null;
    }

    private static RonBoundingVolumes? ParseBoundingVolumes(XElement unit, string unitKey)
    {
        var volumes = unit.Element("BOUNDINGVOLUMES");
        if (volumes is null)
        {
            return null;
        }

        var spheres = new List<RonBoundingSphere>();
        var boxes = new List<RonBoundingBox>();
        foreach (var element in volumes.Elements())
        {
            if (element.Name.LocalName == "SPHERE")
            {
                spheres.Add(ParseBoundingSphere(element, unitKey));
            }
            else if (element.Name.LocalName == "BOX")
            {
                boxes.Add(ParseBoundingBox(element, unitKey));
            }
        }

        return new RonBoundingVolumes(spheres, boxes);
    }

    private static RonBoundingSphere ParseBoundingSphere(XElement sphere, string unitKey)
    {
        return new RonBoundingSphere(
            ParseInvariantFloat(sphere, "x", unitKey),
            ParseInvariantFloat(sphere, "y", unitKey),
            ParseInvariantFloat(sphere, "z", unitKey),
            ParseInvariantFloat(sphere, "rad", unitKey));
    }

    private static RonBoundingBox ParseBoundingBox(XElement box, string unitKey)
    {
        return new RonBoundingBox(
            ParseInvariantFloat(box, "x", unitKey),
            ParseInvariantFloat(box, "y", unitKey),
            ParseInvariantFloat(box, "z", unitKey),
            ParseInvariantFloat(box, "x_width", unitKey),
            ParseInvariantFloat(box, "y_width", unitKey),
            ParseInvariantFloat(box, "z_width", unitKey));
    }

    private static List<RonEventDefinition> ParseEvents(XElement unit, string unitKey)
    {
        var events = new List<RonEventDefinition>();
        foreach (var element in unit.Elements())
        {
            var kind = element.Name.LocalName;
            if (!kind.EndsWith("EVENT", StringComparison.Ordinal))
            {
                continue;
            }

            events.Add(new RonEventDefinition(
                kind,
                ParseOptionalInvariantTime(element, "starttime"),
                ParseOptionalInvariantTime(element, "endtime"),
                element.Attributes().ToDictionary(
                    attribute => attribute.Name.LocalName,
                    attribute => attribute.Value,
                    StringComparer.Ordinal)));
        }

        return events;
    }

    private static float? ParseOptionalInvariantTime(XElement element, string attributeName)
    {
        var value = (string?)element.Attribute(attributeName);
        if (value is null)
        {
            return null;
        }

        return float.Parse(value, CultureInfo.InvariantCulture);
    }

    private static float ParseInvariantFloat(XElement element, string attributeName, string unitKey)
    {
        var value = (string?)element.Attribute(attributeName);
        if (string.IsNullOrEmpty(value))
        {
            throw new InvalidDataException(
                $"'{attributeName}' is missing on the {element.Name.LocalName} of UNIT '{unitKey}' in '{UnitGraphicsPath}'.");
        }

        return float.Parse(value, CultureInfo.InvariantCulture);
    }

    private static string RequiredAttribute(XElement element, string attributeName, string ownerDescription)
    {
        var value = (string?)element.Attribute(attributeName);
        if (string.IsNullOrEmpty(value))
        {
            throw new InvalidDataException($"'{attributeName}' is missing on {ownerDescription}.");
        }

        return value;
    }

    private static string NormalizeUnitPath(string unitKey, string path)
    {
        try
        {
            return RonPathNormalizer.Normalize(path);
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException(
                $"Invalid path '{path}' on UNIT '{unitKey}' in '{UnitGraphicsPath}': {exception.Message}",
                exception);
        }
    }

    private static string NormalizeXmlPath(string path, string xmlPath)
    {
        try
        {
            return RonPathNormalizer.Normalize(path);
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException($"Invalid path '{path}' in '{xmlPath}': {exception.Message}", exception);
        }
    }

    private void LoadUnitGraphics()
    {
        var root = LoadXml(UnitGraphicsPath);
        var units = root.Element("UNITS");
        if (units is null)
        {
            throw new InvalidDataException($"'{UnitGraphicsPath}' has no UNITS element.");
        }

        foreach (var unit in units.Elements("UNIT"))
        {
            var unitKey = (string?)unit.Attribute("name");
            if (string.IsNullOrEmpty(unitKey))
            {
                throw new InvalidDataException($"A UNIT row in '{UnitGraphicsPath}' has no name attribute.");
            }

            if (_unitsByKey.ContainsKey(unitKey))
            {
                throw new InvalidDataException($"'{UnitGraphicsPath}' defines UNIT '{unitKey}' more than once.");
            }

            _unitsByKey.Add(unitKey, unit);
            _unitKeys.Add(unitKey);
        }

        var skeletons = root.Element("SKELETONS");
        if (skeletons is null)
        {
            return;
        }

        foreach (var skeleton in skeletons.Elements("SKELETON"))
        {
            var name = (string?)skeleton.Attribute("name");
            if (string.IsNullOrEmpty(name))
            {
                throw new InvalidDataException($"A SKELETON row in '{UnitGraphicsPath}' has no name attribute.");
            }

            if (_skeletonsByName.ContainsKey(name))
            {
                throw new InvalidDataException($"'{UnitGraphicsPath}' defines SKELETON '{name}' more than once.");
            }

            var skeletonDescription = $"SKELETON '{name}' in '{UnitGraphicsPath}'";
            var definition = new RonSkeletonDefinition(
                name,
                NormalizeXmlPath(RequiredAttribute(skeleton, "model", skeletonDescription), UnitGraphicsPath),
                NormalizeXmlPath(RequiredAttribute(skeleton, "texture", skeletonDescription), UnitGraphicsPath));

            _skeletonsByName.Add(name, definition);
            _skeletons.Add(definition);
        }
    }

    private void LoadAnimGraphics()
    {
        var root = LoadXml(AnimGraphicsPath);
        foreach (var animation in root.Descendants("ANIM"))
        {
            var name = (string?)animation.Attribute("name");
            if (string.IsNullOrEmpty(name))
            {
                throw new InvalidDataException($"An ANIM row in '{AnimGraphicsPath}' has no name attribute.");
            }

            var file = (string?)animation.Attribute("file");
            if (string.IsNullOrEmpty(file))
            {
                throw new InvalidDataException($"ANIM row '{name}' in '{AnimGraphicsPath}' has no file attribute.");
            }

            var clipPath = NormalizeXmlPath(file, AnimGraphicsPath);
            if (!_clipPathsByName.TryGetValue(name, out var clipPaths))
            {
                clipPaths = [];
                _clipPathsByName.Add(name, clipPaths);
            }

            // Duplicate rows naming the same install path are harmless and resolve once. Asset
            // paths are case-insensitive, so the dedupe is case-insensitive too; the first
            // row's casing is kept for resolution.
            if (!clipPaths.Exists(candidate => string.Equals(candidate, clipPath, StringComparison.OrdinalIgnoreCase)))
            {
                clipPaths.Add(clipPath);
            }
        }
    }

    private XElement LoadXml(string xmlPath)
    {
        var entries = _assetIndex.Resolve(xmlPath);
        if (entries.Count == 0)
        {
            throw new InvalidDataException($"Rise of Nations XML '{xmlPath}' is missing from the install.");
        }

        if (entries.Count > 1)
        {
            var actualPaths = string.Join("', '", entries.Select(entry => RonPathNormalizer.Normalize(entry.FilePath)));
            throw new InvalidDataException(
                $"Rise of Nations XML '{xmlPath}' matches {entries.Count} install files: '{actualPaths}'.");
        }

        try
        {
            using var stream = entries[0].Open();
            return XElement.Load(stream);
        }
        catch (XmlException exception)
        {
            throw new InvalidDataException($"Rise of Nations XML '{xmlPath}' is malformed: {exception.Message}", exception);
        }
    }
}
