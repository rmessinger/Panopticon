#nullable enable
using System;
using System.Collections.Generic;

namespace Panopticon.FileFormats.Pack;

/// <summary>Which of the two <c>.variant_weighted_mesh</c> layouts a file was read as.</summary>
public enum WarscapeWeightedLayout
{
    /// <summary>Starts with the 0x12345678 signature and a version of 1.</summary>
    Magic,

    /// <summary>No signature. Starts at the part count and has no parameter tables.</summary>
    Headerless,
}

/// <summary>
/// Legacy EMPIRE and NAPOLEON <c>.variant_weighted_mesh</c>: shader parameters (magic layout only), parts with
/// skinned vertices, and equipment records. Vertices hold joint influences; see <see cref="WarscapeWeightedVertex"/>.
/// </summary>
public sealed class WarscapeWeightedMeshFile
{
    private WarscapeWeightedMeshFile(
        string path,
        WarscapeWeightedLayout layout,
        IReadOnlyList<WarscapeRigidFloatParameter> floatParameters,
        IReadOnlyList<WarscapeRigidVectorParameter> vectorParameters,
        IReadOnlyList<WarscapeWeightedPart> parts,
        IReadOnlyList<WarscapeWeightedEquipment> equipment)
    {
        Path = path;
        Layout = layout;
        FloatParameters = floatParameters;
        VectorParameters = vectorParameters;
        Parts = parts;
        Equipment = equipment;
    }

    /// <summary>Source path supplied to the reader.</summary>
    public string Path { get; }

    /// <summary>Layout the file was read as.</summary>
    public WarscapeWeightedLayout Layout { get; }

    /// <summary>File-level float parameters, in stored order. Always empty for the headerless layout.</summary>
    public IReadOnlyList<WarscapeRigidFloatParameter> FloatParameters { get; }

    /// <summary>File-level vector parameters, in stored order. Always empty for the headerless layout.</summary>
    public IReadOnlyList<WarscapeRigidVectorParameter> VectorParameters { get; }

    /// <summary>Parts in table order.</summary>
    public IReadOnlyList<WarscapeWeightedPart> Parts { get; }

    /// <summary>Equipment records in file order. Empty in every measured file.</summary>
    public IReadOnlyList<WarscapeWeightedEquipment> Equipment { get; }

    /// <summary>
    /// Reads a weighted mesh. A file that starts with the signature is read as the magic layout. Any other file is
    /// read as the headerless layout when it parses exactly. Otherwise throws <see cref="NotSupportedException"/>.
    /// Malformed magic-layout data throws <see cref="InvalidDataException"/>.
    /// </summary>
    public static WarscapeWeightedMeshFile Read(byte[] bytes, string path)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(path);

        if (WarscapeWeightedReader.HasSignature(bytes))
        {
            return WarscapeWeightedReader.ReadMagicLayout(bytes, path);
        }

        WarscapeWeightedMeshFile? headerless = WarscapeWeightedReader.TryReadHeaderless(bytes, path);
        if (headerless is not null)
        {
            return headerless;
        }

        string observation = WarscapeWeightedReader.ShannonBitsPerByte(bytes) > WarscapeWeightedReader.HighEntropyBitsPerByte
            ? "high-entropy payload"
            : "unrecognised payload";
        throw new NotSupportedException($"WEIGHTED '{path}': no magic, not the headerless layout, {observation}.");
    }

    internal static WarscapeWeightedMeshFile Create(
        string path,
        WarscapeWeightedLayout layout,
        IReadOnlyList<WarscapeRigidFloatParameter> floatParameters,
        IReadOnlyList<WarscapeRigidVectorParameter> vectorParameters,
        IReadOnlyList<WarscapeWeightedPart> parts,
        IReadOnlyList<WarscapeWeightedEquipment> equipment)
    {
        return new WarscapeWeightedMeshFile(path, layout, floatParameters, vectorParameters, parts, equipment);
    }
}
