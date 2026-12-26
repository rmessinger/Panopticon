using Panopticon.Content;
using Panopticon.Data.Ini;
using Panopticon.Data.Map;
using Panopticon.Graphics;
using Panopticon.Mathematics;

namespace Panopticon.Terrain;

public sealed class WaterSet : BaseAsset
{
    internal static WaterSet Parse(IniParser parser)
    {
        return parser.ParseNamedBlock(
            (x, name) =>
            {
                x.SetNameAndInstanceId("WaterSet", name);
                x.TimeOfDay = IniParser.ScanEnum<TimeOfDay>(new IniToken(name, default));
            },
            FieldParseTable);
    }

    private static readonly IniParseTable<WaterSet> FieldParseTable = new IniParseTable<WaterSet>
    {
        { "SkyTexture", (parser, x) => x.SkyTexture = parser.ParseTextureReference() },
        { "WaterTexture", (parser, x) => x.WaterTexture = parser.ParseTextureReference() },
        { "Vertex00Color", (parser, x) => x.Vertex00Color = parser.ParseColorRgba() },
        { "Vertex10Color", (parser, x) => x.Vertex10Color = parser.ParseColorRgba() },
        { "Vertex01Color", (parser, x) => x.Vertex01Color = parser.ParseColorRgba() },
        { "Vertex11Color", (parser, x) => x.Vertex11Color = parser.ParseColorRgba() },
        { "DiffuseColor", (parser, x) => x.DiffuseColor = parser.ParseColorRgba() },
        { "TransparentDiffuseColor", (parser, x) => x.TransparentDiffuseColor = parser.ParseColorRgba() },
        { "UScrollPerMS", (parser, x) => x.UScrollPerMS = parser.ParseFloat() },
        { "VScrollPerMS", (parser, x) => x.VScrollPerMS = parser.ParseFloat() },
        { "SkyTexelsPerUnit", (parser, x) => x.SkyTexelsPerUnit = parser.ParseFloat() },
        { "WaterRepeatCount", (parser, x) => x.WaterRepeatCount = parser.ParseInteger() },
    };

    public TimeOfDay TimeOfDay { get; private set; }

    public LazyAssetReference<TextureAsset> SkyTexture { get; private set; }
    public LazyAssetReference<TextureAsset> WaterTexture { get; private set; }

    /// <summary>
    /// Rebinds the water texture, and the sky texture when this set declares one, to a map source's loader.
    /// </summary>
    internal void BindTextures(LazyAssetReference<TextureAsset> waterTexture, LazyAssetReference<TextureAsset> skyTexture)
    {
        WaterTexture = waterTexture;

        if (SkyTexture is not null && skyTexture is not null)
        {
            SkyTexture = skyTexture;
        }
    }

    public ColorRgba Vertex00Color { get; private set; }
    public ColorRgba Vertex10Color { get; private set; }
    public ColorRgba Vertex01Color { get; private set; }
    public ColorRgba Vertex11Color { get; private set; }
    public ColorRgba DiffuseColor { get; private set; }
    public ColorRgba TransparentDiffuseColor { get; private set; }
    public float UScrollPerMS { get; private set; }
    public float VScrollPerMS { get; private set; }
    public float SkyTexelsPerUnit { get; private set; }
    public int WaterRepeatCount { get; private set; }
}
