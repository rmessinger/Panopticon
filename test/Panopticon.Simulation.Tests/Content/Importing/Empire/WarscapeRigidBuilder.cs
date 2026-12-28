using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>Writes legacy <c>.rigid_model</c> bytes from <see cref="WarscapeRigidMeshSpec"/> records. Install-free.</summary>
internal static class WarscapeRigidBuilder
{
    public const uint Signature = 0x12345678;

    public static readonly (Vector3 Min, Vector3 Max) DefaultBounds = (new Vector3(-10, -10, -10), new Vector3(10, 10, 10));

    public static byte[] Build(IReadOnlyList<WarscapeRigidMeshSpec> meshes, (Vector3 Min, Vector3 Max)? bounds = null)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write((uint)meshes.Count);
            foreach (WarscapeRigidMeshSpec mesh in meshes)
            {
                WriteMesh(writer, mesh);
            }

            (Vector3 min, Vector3 max) = bounds ?? DefaultBounds;
            WriteVector(writer, min);
            WriteVector(writer, max);
        }

        return stream.ToArray();
    }

    private static void WriteMesh(BinaryWriter writer, WarscapeRigidMeshSpec mesh)
    {
        writer.Write(mesh.Magic);
        writer.Write(mesh.Version);
        WriteTexture(writer, mesh.DiffuseFlag, mesh.Diffuse, mesh.DiffuseCharCountField);
        WriteTexture(writer, 0, mesh.Normal, null);
        WriteTexture(writer, 0, mesh.Gloss, null);
        WriteString(writer, mesh.UnknownName);

        writer.Write((uint)mesh.FloatParameters.Count);
        foreach ((string name, float value) in mesh.FloatParameters)
        {
            WriteString(writer, name);
            writer.Write(value);
        }

        writer.Write((uint)mesh.VectorParameters.Count);
        foreach ((string name, Vector4 value) in mesh.VectorParameters)
        {
            WriteString(writer, name);
            writer.Write(value.X);
            writer.Write(value.Y);
            writer.Write(value.Z);
            writer.Write(value.W);
        }

        writer.Write(mesh.VertexCountField ?? (uint)mesh.Vertices.Count);
        foreach (RigidVertexSpec vertex in mesh.Vertices)
        {
            WriteVector(writer, vertex.Position);
            WriteVector(writer, vertex.Normal);
            writer.Write(vertex.Uv.X);
            writer.Write(vertex.Uv.Y);
            WriteVector(writer, vertex.Tangent);
            WriteVector(writer, vertex.Binormal);
            for (int unknown = 0; unknown < 6; unknown++)
            {
                writer.Write(0f);
            }
        }

        writer.Write(mesh.IndexCountField ?? (uint)mesh.Indices.Count);
        foreach (uint index in mesh.Indices)
        {
            writer.Write(index);
        }
    }

    private static void WriteTexture(BinaryWriter writer, byte flag, string name, ushort? charCountField)
    {
        writer.Write(flag);
        if (charCountField is { } declared)
        {
            writer.Write(declared);
            return;
        }

        WriteString(writer, name);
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
