using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Panopticon.Content.Importing.Warscape;
using Panopticon.Tests.Content.Importing.Empire;
using Panopticon.Tests.Content.Importing.Shogun2;
using Panopticon.Tests.Data.Dds;

namespace Panopticon.Tests.Content.Importing.Napoleon;

/// <summary>One VMPF part: raw vertex block (stride by format and version) and its 16-bit indices.</summary>
internal sealed record NapoleonVmpfPart(byte[] Vertices, ushort[] Indices);

/// <summary>VMPF attachment: name (at most 15 characters), 16 floats in row-major column-vector form, and bone index.</summary>
internal sealed record NapoleonVmpfAttachment(string Name, float[] Floats, uint Bone);

/// <summary>Writes VMPF bytes per the layout the reader consumes: 36-byte header, parts, attachment, empty parameters, trailer.</summary>
internal static class NapoleonVmpfBuilder
{
    public static byte[] Build(
        uint version,
        uint format,
        IReadOnlyList<NapoleonVmpfPart> parts,
        NapoleonVmpfAttachment? attachment = null,
        int trailingBytes = 0)
    {
        var stride = format == 1 ? (version == 0 ? 40 : 48) : 64;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("VMPF"u8.ToArray());
        writer.Write(version);
        writer.Write(format);
        writer.Write(attachment is null ? 0u : 1u);
        writer.Write((uint)parts.Count);
        writer.Write((uint)parts.Sum(p => p.Vertices.Length / stride));
        writer.Write((uint)parts.Sum(p => p.Indices.Length));
        writer.Write(0u);
        writer.Write(0u);
        foreach (var part in parts)
        {
            writer.Write((uint)(part.Vertices.Length / stride));
            writer.Write((uint)part.Indices.Length);
            writer.Write(part.Vertices);
            foreach (var index in part.Indices)
            {
                writer.Write(index);
            }
        }

        if (attachment is not null)
        {
            WriteFixed(writer, attachment.Name, 32);
            foreach (var value in attachment.Floats)
            {
                writer.Write(value);
            }

            writer.Write(attachment.Bone);
        }

        for (var i = 0; i < trailingBytes; i++)
        {
            writer.Write((byte)0xEE);
        }

        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>Row-major column-vector matrix: identity rotation with the translation at elements 3, 7, 11.</summary>
    public static float[] Translation(float x, float y, float z)
    {
        return new[] { 1f, 0f, 0f, x, 0f, 1f, 0f, y, 0f, 0f, 1f, z, 0f, 0f, 0f, 1f };
    }

    private static void WriteFixed(BinaryWriter writer, string text, int bytes)
    {
        var field = new byte[bytes];
        Encoding.Unicode.GetBytes(text).CopyTo(field, 0);
        writer.Write(field);
    }
}

/// <summary>
/// Napoleon soldier content for composer tests: a unit with a uniform row, a version 0 VRNT variant, and real VMPF, DDS, and ANIM
/// bytes. The reference pose is a three-bone man: root, spine at (0,1,0), head at (0,0.5,0) from the spine, so head world is (0,1.5,0).
/// Install-free.
/// </summary>
internal static class NapoleonSoldierSynthetic
{
    public const string UnitKey = WarscapeSyntheticContent.NapoleonUnitKey;
    public const string Faction = WarscapeSyntheticContent.NapoleonFaction;
    public const string UniformName = "french_fusiliers";
    public const string VariantPath = WarscapeSyntheticContent.NapoleonVariantPath;
    public const string ReferencePath = "animations/reference/tpose.anim";
    public const string HeadMesh = "unitmodels/parts/head_b.variant_part_mesh";
    public const string HatMesh = "unitmodels/parts/hat_a.variant_part_mesh";
    public const string PlumeMesh = "unitmodels/parts/plumes_a.variant_part_mesh";
    public const string HeadStem = "unitmodels/parts/textures/head_b";
    public const string HeadMaskPath = "unitmodels/parts/textures/head_b_colour_mask.dds";
    public static readonly string[] HeadNames = { "head_b", "head_c", "head_d", "head_e" };

    private const uint Dxt1 = 0x31545844;

    /// <summary>The standard content: four head choices, one hat with a "plumes" attachment, one plume, one equipment slot, one empty slot.</summary>
    public static WarscapeSyntheticContent SoldierContent(
        Action<WarscapeSyntheticContent>? edit = null,
        byte[]? headBytes = null,
        NapoleonVmpfAttachment? hatAttachment = null,
        bool hatAttached = true)
    {
        var content = WarscapeSyntheticContent.Standard(WarscapeTitle.Napoleon);
        content.AddBytes(ReferencePath, ReferenceAnim());

        var heads = HeadNames.Select(name => new SyntheticVrntChoice(
            $"unitmodels/parts/{name}", $"unitmodels/parts/textures/{name}")).ToList();
        var categories = new List<SyntheticVrntCategory>
        {
            new("Heads", heads),
            new("Hats", new[] { new SyntheticVrntChoice("unitmodels/parts/hat_a", "unitmodels/parts/textures/hat_a") }),
            new("Plumes", new[] { new SyntheticVrntChoice("unitmodels/parts/plumes_a", "unitmodels/parts/textures/plumes_a") }),
            new("Muskets", new[] { new SyntheticVrntChoice("musket_01", string.Empty) }),
            new("Badges", Array.Empty<SyntheticVrntChoice>()),
        };
        content.AddBytes(VariantPath, SyntheticVrntBuilder.Build(0, categories));

        var head = headBytes ?? HeadBytes();
        foreach (var name in HeadNames)
        {
            content.AddBytes($"unitmodels/parts/{name}.variant_part_mesh", head);
            content.AddBytes($"unitmodels/parts/textures/{name}_diffuse.dds", Dds());
        }

        content.AddBytes(HatMesh, HatBytes(hatAttached ? hatAttachment ?? DefaultHatAttachment() : null));
        content.AddBytes("unitmodels/parts/textures/hat_a_diffuse.dds", Dds());
        content.AddBytes(PlumeMesh, PlumeBytes());
        content.AddBytes("unitmodels/parts/textures/plumes_a_diffuse.dds", Dds());
        edit?.Invoke(content);
        return content;
    }

    /// <summary>The hat attachment that places the plumes: translation (0.25, 0.5, 0) on the head bone.</summary>
    public static NapoleonVmpfAttachment DefaultHatAttachment()
    {
        return new NapoleonVmpfAttachment("plumes", NapoleonVmpfBuilder.Translation(0.25f, 0.5f, 0f), Bone: 2);
    }

    /// <summary>
    /// Head part: vertex A is single-influence on the head (bone 2); vertex B blends the spine (bone 1, weight 128) with the head
    /// (bone 2), whose second position lands on the same bind point.
    /// </summary>
    public static byte[] HeadBytes(float secondPositionY = -0.5f)
    {
        var a = SyntheticVmpfBuilder.SkinnedVertex(new SkinnedVertexSpec
        {
            Position0 = new Vector3(0f, 0f, 0f),
            Position1 = new Vector3(0f, 0f, 0f),
            Bone0 = 2,
            Bone1 = 2,
            Weight0 = 255,
        }, version: 0);
        var b = SyntheticVmpfBuilder.SkinnedVertex(new SkinnedVertexSpec
        {
            Position0 = new Vector3(0.25f, 0f, 0f),
            Position1 = new Vector3(0.25f, secondPositionY, 0f),
            Bone0 = 1,
            Bone1 = 2,
            Weight0 = 128,
        }, version: 0);
        return NapoleonVmpfBuilder.Build(0, 1, new[]
        {
            new NapoleonVmpfPart(SyntheticVmpfBuilder.ConcatBlocks(a, b), new ushort[] { 0, 1, 1 }),
        });
    }

    private static byte[] HatBytes(NapoleonVmpfAttachment? attachment)
    {
        var vertex = SyntheticVmpfBuilder.SkinnedVertex(new SkinnedVertexSpec
        {
            Position0 = new Vector3(0f, 0.25f, 0f),
            Position1 = new Vector3(0f, 0.25f, 0f),
            Bone0 = 2,
            Bone1 = 2,
            Weight0 = 255,
        }, version: 0);
        return NapoleonVmpfBuilder.Build(0, 1, new[] { new NapoleonVmpfPart(vertex, new ushort[] { 0, 0, 0 }) }, attachment);
    }

    /// <summary>Rigid plume at the model origin of its attachment space.</summary>
    public static byte[] PlumeBytes()
    {
        var vertex = SyntheticVmpfBuilder.RigidVertex(Vector3.Zero, new byte[] { 255, 128, 128 }, new byte[] { 128, 128, 255 }, new byte[] { 128, 255, 128 }, Vector2.Zero);
        return NapoleonVmpfBuilder.Build(0, 0, new[] { new NapoleonVmpfPart(vertex, new ushort[] { 0, 0, 0 }) });
    }

    /// <summary>Root at the origin, spine at (0,1,0), head at (0,0.5,0) from the spine. All rotations identity.</summary>
    public static byte[] ReferenceAnim()
    {
        var identity = Quaternion.Identity;
        var frame = new (Vector3 Translation, Quaternion Rotation)[]
        {
            (Vector3.Zero, identity),
            (new Vector3(0f, 1f, 0f), identity),
            (new Vector3(0f, 0.5f, 0f), identity),
        };
        return SyntheticAnimBuilder.Build(
            new[] { ("root", -1), ("spine", 0), ("head", 1) },
            new IReadOnlyList<(Vector3 Translation, Quaternion Rotation)>[] { frame });
    }

    /// <summary>A DXT1 texture: 4x4 black, enough for the probe and the tint decoder.</summary>
    public static byte[] Dds()
    {
        return SyntheticDdsBuilder.Build(4, 4, Dxt1, SyntheticDdsBuilder.BuildPayload(4, 4, 8));
    }

}
