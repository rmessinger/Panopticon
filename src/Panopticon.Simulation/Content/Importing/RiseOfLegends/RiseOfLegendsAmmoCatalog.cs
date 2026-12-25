#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Linq;
using Panopticon.IO;

namespace Panopticon.Content.Importing.RiseOfLegends;

/// <summary>
/// Install-independent Rise of Legends ammo catalog over the text XML copy of
/// <c>data/ammo.xml</c>, the EXISTREF resource table behind attachment
/// references. The merged install file system serves a binary bxml copy of
/// the name, so <see cref="LoadFromInstall"/> reads the text copy from
/// <c>BIGS/multiplayer_data.big</c> through the same strict text-only parser
/// as the unit catalog (binary content is rejected, never decoded), and
/// <see cref="LoadFromFileSystem"/> serves the same entry through any
/// <see cref="FileSystem"/>. AMMO keys are case-insensitive; a duplicate row
/// keeps the first occurrence. Direct TEXTURE children carry the raw engine
/// role "Simple0" (the measured role of shipped mesh rows) and bind as the
/// diffuse map; rows with a PATH MATERIAL instead resolve their textures
/// through unit_materials.xml exactly like UNIT rows, and a material name
/// missing there is the diagnosed material_missing gap, not a per-row
/// failure. The file carries no offset, rotation, or scale attributes, so an
/// attachment binds to its node with none. Texture paths keep the art/units
/// prefix rule of the unit catalog, except that an already art/-prefixed
/// name is kept as written.
/// </summary>
internal sealed class RiseOfLegendsAmmoCatalog
{
    public const string AmmoPath = "data/ammo.xml";

    public const string MaterialMissingReason = RiseOfLegendsUnitCatalog.MaterialMissingReason;
    public const string AmmoRowMissingReason = "ammo_row_missing";

    /// <summary>The raw AMMO texture role of shipped mesh rows; bound as the diffuse map.</summary>
    private const string SimpleMapRole = "Simple0";

    private readonly List<string> _ammoNames = [];
    private readonly Dictionary<string, AmmoRow> _ammoRowsByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, LegendsMaterialDefinition> _materialsByName;

    /// <summary>
    /// Builds the catalog over the parsed ammo.xml and, for the MATERIAL-path
    /// texture variant, the parsed unit_materials.xml. A null materials
    /// document leaves every MATERIAL-path row untextured until resolve time
    /// diagnoses the missing material table.
    /// </summary>
    public RiseOfLegendsAmmoCatalog(XDocument ammo, XDocument? unitMaterials = null)
    {
        ArgumentNullException.ThrowIfNull(ammo);

        _materialsByName = unitMaterials is null
            ? new Dictionary<string, LegendsMaterialDefinition>(StringComparer.OrdinalIgnoreCase)
            : LegendsMaterialTable.Load(unitMaterials, RiseOfLegendsUnitCatalog.UnitMaterialsPath);
        LoadAmmo(ammo);
    }

    /// <summary>
    /// Loads the catalog from an installed game root: the text ammo.xml copy
    /// comes out of <c>BIGS/multiplayer_data.big</c> through a
    /// <see cref="WarBuilderArchive"/>, joined with the text unit_materials
    /// copy for the MATERIAL-path variant.
    /// </summary>
    public static RiseOfLegendsAmmoCatalog LoadFromInstall(string installRoot)
    {
        var archivePath = Path.Combine(installRoot, RiseOfLegendsUnitCatalog.TextArchiveRelativePath.Replace('/', Path.DirectorySeparatorChar));
        var archive = new WarBuilderArchive(archivePath);
        if (archive.Result.Status != WarBuilderArchiveStatus.Readable)
        {
            throw new InvalidDataException(
                $"Rise of Legends text XML archive '{archivePath}' is not readable: {archive.Result.Reason}");
        }

        return new RiseOfLegendsAmmoCatalog(
            RiseOfLegendsUnitCatalog.LoadTextCopy(archive, AmmoPath),
            RiseOfLegendsUnitCatalog.LoadTextCopy(archive, RiseOfLegendsUnitCatalog.UnitMaterialsPath));
    }

    /// <summary>
    /// Loads the catalog from a file system that serves the text ammo.xml
    /// entry directly through <see cref="FileSystem.GetFile"/> (no install
    /// root), parsed with the same strict text-only parser as
    /// <see cref="LoadFromInstall"/>.
    /// </summary>
    public static RiseOfLegendsAmmoCatalog LoadFromFileSystem(FileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        return new RiseOfLegendsAmmoCatalog(
            RiseOfLegendsUnitCatalog.LoadTextCopy(fileSystem, AmmoPath),
            RiseOfLegendsUnitCatalog.LoadTextCopy(fileSystem, RiseOfLegendsUnitCatalog.UnitMaterialsPath));
    }

    /// <summary>AMMO names in ammo.xml document order, first occurrence per key.</summary>
    public IReadOnlyList<string> AmmoNames => _ammoNames;

    /// <summary>
    /// Resolves one EXISTREF ref_name into an immutable binding: the
    /// normalized model path and every kept texture role. Unknown names
    /// diagnose <see cref="AmmoRowMissingReason"/> and return null; a
    /// MATERIAL-path row whose material is absent diagnoses
    /// <see cref="MaterialMissingReason"/> and resolves without textures,
    /// like a UNIT with a missing material.
    /// </summary>
    public RiseOfLegendsAmmoBinding? TryResolve(string refName, ExternalImportDiagnostics? diagnostics = null, string? unitKey = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(refName);

        if (!_ammoRowsByName.TryGetValue(refName, out var row))
        {
            diagnostics?.Add(
                ExternalImportStatus.ImportedWithDiagnostics,
                AmmoRowMissingReason,
                AmmoPath,
                unitKey,
                refName);
            return null;
        }

        var textures = new List<RiseOfLegendsUnitTexture>(row.Textures);
        if (row.MaterialName is not null)
        {
            if (_materialsByName.TryGetValue(row.MaterialName, out var material))
            {
                var modelDirectory = RiseOfLegendsUnitCatalog.GetModelDirectory(row.ModelPath);
                foreach (var texture in material.Textures)
                {
                    textures.Add(new RiseOfLegendsUnitTexture(texture.Role, RiseOfLegendsUnitCatalog.ResolveTexturePath(texture.Path, modelDirectory)));
                }
            }
            else
            {
                diagnostics?.Add(
                    ExternalImportStatus.ImportedWithDiagnostics,
                    MaterialMissingReason,
                    RiseOfLegendsUnitCatalog.UnitMaterialsPath,
                    unitKey,
                    row.MaterialName);
            }
        }

        return new RiseOfLegendsAmmoBinding(row.Name, row.ModelPath, textures);
    }

    private void LoadAmmo(XDocument document)
    {
        foreach (var row in document.Descendants("AMMO"))
        {
            var name = (string?)row.Attribute("name");
            if (string.IsNullOrEmpty(name))
            {
                // A row without a name attribute names no key and is skipped,
                // like a UNIT row without a type.
                continue;
            }

            // Duplicate keys keep the first row, as with UNIT keys.
            if (_ammoRowsByName.ContainsKey(name))
            {
                continue;
            }

            _ammoRowsByName.Add(name, BuildRow(name, row));
            _ammoNames.Add(name);
        }
    }

    private static AmmoRow BuildRow(string name, XElement row)
    {
        var description = $"AMMO '{name}' in '{AmmoPath}'";
        var modelPath = RiseOfLegendsUnitCatalog.NormalizePath(RiseOfLegendsUnitCatalog.RequiredAttribute(row.Element("MODEL"), "file", description));
        var modelDirectory = RiseOfLegendsUnitCatalog.GetModelDirectory(modelPath);

        var textures = new List<RiseOfLegendsUnitTexture>();
        foreach (var texture in row.Elements("TEXTURE"))
        {
            var role = (string?)texture.Attribute("role");
            if (string.IsNullOrEmpty(role) || !role.Equals(SimpleMapRole, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            textures.Add(new RiseOfLegendsUnitTexture(
                RiseOfLegendsTextures.DiffuseMapRole,
                ResolveTexturePath(RiseOfLegendsUnitCatalog.RequiredAttribute(texture, "file", description), modelDirectory)));
        }

        return new AmmoRow(name, modelPath, textures, (string?)row.Element("PATH")?.Element("MATERIAL")?.Attribute("name"));
    }

    /// <summary>
    /// Ammo texture path rule: normalize separators and strip a leading
    /// <c>./</c>; a name already carrying an <c>art/</c> prefix (the shipped
    /// form) is kept as written, other directory-carrying names go under
    /// <c>art/units/</c>, and a bare name under the model's directory.
    /// </summary>
    private static string ResolveTexturePath(string rawName, string modelDirectory)
    {
        var name = RiseOfLegendsUnitCatalog.NormalizePath(rawName);
        if (name.StartsWith("art/", StringComparison.OrdinalIgnoreCase))
        {
            return name;
        }

        return name.Contains('/') ? "art/units/" + name : modelDirectory + "/" + name;
    }

    /// <summary>One parsed AMMO row: the direct TEXTURE roles plus the unresolved MATERIAL name.</summary>
    private sealed record AmmoRow(
        string Name,
        string ModelPath,
        IReadOnlyList<RiseOfLegendsUnitTexture> Textures,
        string? MaterialName);
}

/// <summary>
/// One resolved AMMO row: the row name (the EXISTREF ref_name identity,
/// matched case-insensitively), the normalized install-relative model path,
/// and every kept texture role. Existence is not checked here; a missing
/// model or texture surfaces as an attachment diagnostic at import.
/// </summary>
/// <param name="Name">AMMO name attribute; identity of the row.</param>
/// <param name="ModelPath">Normalized install-relative model path with forward slashes.</param>
/// <param name="Textures">Kept texture roles in XML order, resolved to install-relative paths.</param>
internal sealed record RiseOfLegendsAmmoBinding(string Name, string ModelPath, IReadOnlyList<RiseOfLegendsUnitTexture> Textures);
