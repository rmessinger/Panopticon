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

    public LazyAssetReference<TextureAsset> Texture { get; private set; }
    public float RoadWidth { get; private set; }
    public float RoadWidthInTexture { get; private set; }

    public override string ToString() => FullName;
}
