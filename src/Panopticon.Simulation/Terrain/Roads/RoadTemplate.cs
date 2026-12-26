using System;
using System.Globalization;
using Panopticon.Content;
using Panopticon.Data.Ini;
using Panopticon.Graphics;

namespace Panopticon.Terrain.Roads;

public sealed class RoadTemplate : BaseAsset
{
    internal static RoadTemplate Parse(IniParser parser)
    {
        return parser.ParseNamedBlock(
            (x, name) => x.SetNameAndInstanceId("RoadTemplate", name),
            FieldParseTable);
    }

    private static readonly IniParseTable<RoadTemplate> FieldParseTable = new IniParseTable<RoadTemplate>
    {
        { "Texture", (parser, x) => x.Texture = parser.ParseTextureReference() },
        { "RoadWidth", (parser, x) => x.RoadWidth = parser.ParseDistanceFloat() },
        { "RoadWidthInTexture", (parser, x) => x.RoadWidthInTexture = parser.ParseFloat() }
    };

    public RoadTemplate()
    {
    }

    /// <summary>
    /// Used in unit tests.
    /// </summary>
    internal RoadTemplate(string name)
    {
        SetNameAndInstanceId(nameof(RoadTemplate), name);
    }

    /// <summary>
    /// Used in unit tests.
    /// </summary>
    internal RoadTemplate(string name, float roadWidth, float roadWidthInTexture)
        : this(name)
    {
        RoadWidth = roadWidth;
        RoadWidthInTexture = roadWidthInTexture;
    }

    /// <summary>
    /// Map object property on generated road ends that scales the template width; the texture and
    /// texture proportions stay those of the named template.
    /// </summary>
    public const string GeneratedWidthScaleKey = "roadWidthScale";

    public LazyAssetReference<TextureAsset> Texture { get; private set; }

    /// <summary>Rebinds the texture to a map source's loader; the parsed reference is replaced.</summary>
    internal void BindTexture(LazyAssetReference<TextureAsset> texture)
    {
        Texture = texture;
    }

    public float RoadWidth { get; private set; }
    public float RoadWidthInTexture { get; private set; }

    /// <summary>The installed template a width-scaled template derives from; null for parsed templates.</summary>
    public RoadTemplate? BaseTemplate { get; private set; }

    /// <summary>
    /// A copy of this template whose road width is scaled. Callers share one instance per base and scale,
    /// because road networks only join segments of the same template instance.
    /// </summary>
    internal RoadTemplate WithWidthScale(float scale)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);

        var derived = new RoadTemplate(
            $"{Name}@{scale.ToString("R", CultureInfo.InvariantCulture)}",
            RoadWidth * scale,
            RoadWidthInTexture);
        derived.Texture = Texture;
        derived.BaseTemplate = this;
        return derived;
    }

    public override string ToString() => FullName;
}
