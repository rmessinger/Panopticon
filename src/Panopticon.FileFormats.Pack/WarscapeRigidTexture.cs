#nullable enable

namespace Panopticon.FileFormats.Pack;

/// <summary>
/// One texture slot of a rigid mesh. <see cref="IsPath"/> is the stored flag: false for a bare name, true for a path
/// such as <c>RigidModels\DummyTextures\dummy_normal</c>. <see cref="Name"/> is kept as stored, backslashes included.
/// </summary>
public sealed record WarscapeRigidTexture(bool IsPath, string Name);
