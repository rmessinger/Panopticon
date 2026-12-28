#nullable enable
using System.Numerics;

namespace Panopticon.FileFormats.Pack;

/// <summary>Axis-aligned file bounds in source space, stored once at the end of a rigid model.</summary>
public sealed record WarscapeRigidBounds(Vector3 Min, Vector3 Max);
