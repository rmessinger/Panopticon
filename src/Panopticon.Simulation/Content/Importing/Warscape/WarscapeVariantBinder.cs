#nullable enable

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Panopticon.FileFormats.Shogun2;
using Panopticon.IO;

namespace Panopticon.Content.Importing.Warscape;

/// <summary>
/// Binds a NAPOLEON unit variant (VRNT) file to its part meshes and textures. A choice whose mesh path contains a
/// separator is a part; any other choice is an equipment name with no files. Part meshes and texture suffixes are
/// inferred from naming.
/// </summary>
internal static class WarscapeVariantBinder
{
    private const string PartMeshExtension = ".variant_part_mesh";
    private const string DiffuseSuffix = "_diffuse";
    private const string TextureExtension = ".dds";
    private const string TextureSuffixGroup = "(_diffuse|_normal|_gloss_map|_colour_mask)";

    private static readonly char[] PathSeparators = { '/', '\\' };

    public static BindingOutcome<UnitVariantBinding> Bind(FileSystem fileSystem, string path, string uniformName = "")
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(uniformName);

        if (!WarscapePaths.Exists(fileSystem, path))
        {
            return BindingOutcome<UnitVariantBinding>.Missing(WarscapePaths.MissingReason(path));
        }

        VrntFile variant;
        using (var stream = fileSystem.GetFile(path)!.Open())
        {
            variant = VrntFile.Read(stream, path);
        }

        var slots = new List<VariantSlotBinding>(variant.Slots.Count);
        foreach (var slot in variant.Slots)
        {
            var choices = new List<VariantChoiceBinding>(slot.Choices.Count);
            foreach (var choice in slot.Choices)
            {
                if (choice.MeshPath.IndexOfAny(PathSeparators) < 0)
                {
                    choices.Add(new VariantChoiceBinding(choice.MeshPath, null, Array.Empty<BoundFile>()));
                    continue;
                }

                var part = BindPart(fileSystem, slot.Name, choice);
                if (!part.IsBound)
                {
                    return BindingOutcome<UnitVariantBinding>.Missing(part.Reason!);
                }

                choices.Add(part.Value!);
            }

            slots.Add(new VariantSlotBinding(slot.Name, choices));
        }

        return BindingOutcome<UnitVariantBinding>.Bound(new UnitVariantBinding(
            new BoundFile(WarscapePaths.Normalize(path), WarscapeBindingSource.Inferred),
            slots,
            uniformName,
            variant.EmptySlotNames));
    }

    private static BindingOutcome<VariantChoiceBinding> BindPart(FileSystem fileSystem, string slot, VrntChoice choice)
    {
        var mesh = WarscapePaths.Normalize(choice.MeshPath) + PartMeshExtension;
        if (!WarscapePaths.Exists(fileSystem, mesh))
        {
            return BindingOutcome<VariantChoiceBinding>.Missing($"slot '{slot}' choice '{choice.MeshPath}': {WarscapePaths.MissingReason(mesh)}");
        }

        var textures = FindTextures(fileSystem, choice.TextureStem);
        if (!textures.Exists(texture => string.Equals(texture.Suffix, DiffuseSuffix, StringComparison.OrdinalIgnoreCase)))
        {
            return BindingOutcome<VariantChoiceBinding>.Missing(
                $"slot '{slot}' choice '{choice.MeshPath}': texture stem '{choice.TextureStem}' has no _diffuse.dds file in the packs");
        }

        var files = new List<BoundFile>(textures.Count);
        foreach (var texture in textures)
        {
            files.Add(new BoundFile(texture.Path, WarscapeBindingSource.Inferred));
        }

        return BindingOutcome<VariantChoiceBinding>.Bound(new VariantChoiceBinding(
            choice.MeshPath,
            new BoundFile(mesh, WarscapeBindingSource.Inferred),
            files));
    }

    /// <summary>
    /// Files named <c>stem[NN]_suffix.dds</c> in the stem's directory, where <c>[NN]</c> is optional and the suffix is one
    /// of the known texture suffixes. Sorted by path, ignoring case.
    /// </summary>
    private static List<TextureFile> FindTextures(FileSystem fileSystem, string textureStem)
    {
        var normalized = WarscapePaths.Normalize(textureStem);
        var separator = normalized.LastIndexOf('/');
        var directory = separator < 0 ? string.Empty : normalized[..separator];
        var name = separator < 0 ? normalized : normalized[(separator + 1)..];
        var pattern = new Regex(
            "^" + Regex.Escape(name) + @"(\[\d+\])?" + TextureSuffixGroup + Regex.Escape(TextureExtension) + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        var found = new List<TextureFile>();
        foreach (var entry in fileSystem.GetFilesInDirectory(directory))
        {
            var path = WarscapePaths.Normalize(entry.FilePath);
            var fileName = path[(path.LastIndexOf('/') + 1)..];
            var match = pattern.Match(fileName);
            if (match.Success)
            {
                found.Add(new TextureFile(path, match.Groups[2].Value));
            }
        }

        found.Sort((left, right) => string.CompareOrdinal(left.Path.ToLowerInvariant(), right.Path.ToLowerInvariant()));
        return found;
    }

    private sealed record TextureFile(string Path, string Suffix);
}
