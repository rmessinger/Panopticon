using System.Numerics;

namespace Panopticon.Tests.Content.Importing.Empire;

/// <summary>Position, normal, texture coordinate, tangent, and binormal of one synthetic rigid vertex.</summary>
internal readonly record struct RigidVertexSpec(Vector3 Position, Vector3 Normal, Vector2 Uv, Vector3 Tangent, Vector3 Binormal)
{
    /// <summary>A vertex with the X tangent and Y binormal, which the importer tests do not inspect.</summary>
    public static RigidVertexSpec At(Vector3 position, Vector3 normal, Vector2 uv)
    {
        return new RigidVertexSpec(position, normal, uv, new Vector3(1, 0, 0), new Vector3(0, 1, 0));
    }
}
