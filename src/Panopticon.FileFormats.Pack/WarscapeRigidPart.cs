#nullable enable

namespace Panopticon.FileFormats.Pack;

/// <summary>One rigid mesh of an EMPIRE or NAPOLEON animatable model, bound to the bone it follows.</summary>
public sealed record WarscapeRigidPart(WarscapeRigidMesh Mesh, uint BoneIndex);
