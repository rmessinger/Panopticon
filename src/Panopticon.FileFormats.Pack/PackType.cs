namespace Panopticon.FileFormats.Pack;

/// <summary>
/// Base pack type, the low nibble of the header type word. Packs load in ascending value.
/// </summary>
public enum PackType
{
    Boot = 0,
    Release = 1,
    Patch = 2,
    Mod = 3,
    Movie = 4,
}
