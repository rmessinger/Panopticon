#nullable enable
using System.Numerics;

namespace Panopticon.FileFormats.Pack;

/// <summary>A named float shader parameter of a rigid mesh.</summary>
public sealed record WarscapeRigidFloatParameter(string Name, float Value);

/// <summary>A named vector shader parameter of a rigid mesh.</summary>
public sealed record WarscapeRigidVectorParameter(string Name, Vector4 Value);
