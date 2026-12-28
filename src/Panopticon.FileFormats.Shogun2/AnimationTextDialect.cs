namespace Panopticon.FileFormats.Shogun2;

/// <summary>
/// Syntax variant of the animation text files. <see cref="Empire"/> covers EMPIRE: TOTAL WAR and NAPOLEON: TOTAL WAR.
/// </summary>
public enum AnimationTextDialect
{
    /// <summary>SHOGUN 2 data: attributes after the first are comma-separated, and <c>default_equipment_display</c> takes at least one value.</summary>
    Shogun2,

    /// <summary>EMPIRE and NAPOLEON data: attributes are whitespace-separated, optionally with a comma, and <c>default_equipment_display</c> may be empty.</summary>
    Empire,
}
