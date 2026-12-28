using System.IO;
using System.Numerics;
using System.Text;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>Writes <c>.variant_weighted_mesh</c> bytes from <see cref="WarscapeWeightedFileSpec"/> records. Install-free.</summary>
internal static class WarscapeWeightedBuilder
{
    public const uint Signature = 0x12345678;

    // Rigid file layout: u32 mesh count, then per mesh u32 magic and u32 version before the body, then 24 bounds bytes.
    private const int RigidBodyStart = 4 + 4 + 4;
    private const int RigidBoundsBytes = 24;

    public static byte[] Build(WarscapeWeightedFileSpec spec)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            if (spec.Magic)
            {
                writer.Write(Signature);
                writer.Write(spec.Version);
                writer.Write(spec.FloatCountField ?? (uint)spec.FloatParameters.Count);
                foreach ((string name, float value) in spec.FloatParameters)
                {
                    WriteString(writer, name);
                    writer.Write(value);
                }

                writer.Write((uint)spec.VectorParameters.Count);
                foreach ((string name, Vector4 value) in spec.VectorParameters)
                {
                    WriteString(writer, name);
                    writer.Write(value.X);
                    writer.Write(value.Y);
                    writer.Write(value.Z);
                    writer.Write(value.W);
                }
            }

            writer.Write(spec.PartCountField ?? (uint)spec.Parts.Count);
            foreach (WarscapeWeightedPartSpec part in spec.Parts)
            {
                WriteString(writer, part.Name);
                writer.Write(part.TableVertexCount ?? (uint)part.Vertices.Count);
                writer.Write(part.TableIndexCount ?? (uint)part.Indices.Count);
            }

            foreach (WarscapeWeightedPartSpec part in spec.Parts)
            {
                WritePart(writer, part);
            }

            writer.Write((uint)spec.Equipment.Count);
            foreach (WarscapeWeightedEquipmentSpec equipment in spec.Equipment)
            {
                WriteEquipment(writer, equipment);
            }

            writer.Write(spec.TrailingBytes);
        }

        return stream.ToArray();
    }

    private static void WritePart(BinaryWriter writer, WarscapeWeightedPartSpec part)
    {
        writer.Write(part.VertexCountField ?? (uint)part.Vertices.Count);
        foreach (WarscapeWeightedVertexSpec vertex in part.Vertices)
        {
            WriteVertex(writer, vertex);
        }

        writer.Write(part.IndexCountField ?? (uint)part.Indices.Count);
        foreach (uint index in part.Indices)
        {
            writer.Write(index);
        }
    }

    private static void WriteVertex(BinaryWriter writer, WarscapeWeightedVertexSpec vertex)
    {
        writer.Write(vertex.TextureCoordinates.X);
        writer.Write(vertex.TextureCoordinates.Y);
        WriteVector(writer, vertex.VectorA);
        WriteVector(writer, vertex.VectorB);
        writer.Write(vertex.InfluenceCountField ?? (uint)vertex.Influences.Count);
        foreach (WarscapeWeightedInfluenceSpec influence in vertex.Influences)
        {
            writer.Write(influence.Joint);
            WriteVector(writer, influence.Position);
            WriteVector(writer, influence.Normal);
            writer.Write(influence.Weight);
        }

        writer.Write(vertex.Tail);
    }

    private static void WriteEquipment(BinaryWriter writer, WarscapeWeightedEquipmentSpec equipment)
    {
        writer.Write(equipment.Magic);
        writer.Write(equipment.Version);
        WriteString(writer, equipment.Name);
        writer.Write(equipment.Code);

        byte[] rigid = WarscapeRigidBuilder.Build([equipment.Mesh]);
        writer.Write(rigid, RigidBodyStart, rigid.Length - RigidBodyStart - RigidBoundsBytes);
    }

    private static void WriteString(BinaryWriter writer, string text)
    {
        byte[] encoded = Encoding.Unicode.GetBytes(text);
        writer.Write((ushort)(encoded.Length / 2));
        writer.Write(encoded);
    }

    private static void WriteVector(BinaryWriter writer, Vector3 value)
    {
        writer.Write(value.X);
        writer.Write(value.Y);
        writer.Write(value.Z);
    }
}
