namespace Panopticon.Graphics;

/// <summary>
/// Immutable graphics fidelity settings owned by the game. Values mirror the pre-G2 hardcoded
/// renderer state recorded by the WI-G2-01 audit; render construction reads them instead of
/// literals once WI-G2-03 wires them in.
/// </summary>
public sealed class GraphicsSettings
{
    private GraphicsSettings(
        int sampleCount,
        AlphaTestMode alphaTestMode,
        ColourSpaceMode colourSpaceMode,
        int anisotropy,
        float mipLodBias,
        ShadowTier shadowTier,
        UiMode uiMode,
        bool realisticProportions,
        bool prefilteredTerrainTextures = false,
        int terrainDecalLimit = 500,
        TerrainDecalLighting terrainDecalLighting = TerrainDecalLighting.LegacyTint,
        bool shadowDecals = true,
        CursorMappingPolicy cursorPolicy = CursorMappingPolicy.Legacy,
        string cursorPackPath = null)
    {
        SampleCount = sampleCount;
        AlphaTestMode = alphaTestMode;
        ColourSpaceMode = colourSpaceMode;
        Anisotropy = anisotropy;
        MipLodBias = mipLodBias;
        ShadowTier = shadowTier;
        UiMode = uiMode;
        RealisticProportions = realisticProportions;
        PrefilteredTerrainTextures = prefilteredTerrainTextures;
        TerrainDecalLimit = terrainDecalLimit;
        TerrainDecalLighting = terrainDecalLighting;
        ShadowDecals = shadowDecals;
        CursorPolicy = cursorPolicy;
        CursorPackPath = string.IsNullOrWhiteSpace(cursorPackPath) ? null : cursorPackPath;
    }

    /// <summary>
    /// The pre-Track G renderer, member for member. Owned by later phases until they land:
    /// G4 sample count, G5 alpha test, G6 colour space, G7 anisotropy and mip bias,
    /// G8 shadow slope bias, G9 UI, G10 proportions.
    /// </summary>
    public static GraphicsSettings Legacy() => new(
        1,
        AlphaTestMode.LegacyCutoff,
        ColourSpaceMode.LegacyGamma,
        4,
        0f,
        ShadowTier.Original,
        UiMode.LegacyArt,
        realisticProportions: false,
        cursorPolicy: CursorMappingPolicy.Legacy,
        cursorPackPath: null);

    /// <summary>
    /// The game default. Differs from <see cref="Legacy"/> on the shadow tier, the sample
    /// count, the alpha test, the colour space, the anisotropy and the UI mode: 4x MSAA (G4)
    /// plus the four-cascade 2048 shadow tier (G4), coverage-preserving alpha with
    /// alpha-to-coverage (G5), linear shading with a single sRGB output transfer (G6),
    /// anisotropy raised to the 16x ceiling with prefiltered terrain data (G7),
    /// and role-aware UI art sampling (G9).
    /// Other members stay Legacy until their owning phase lands.
    /// </summary>
    public static GraphicsSettings Enhanced() => new(
        4,
        AlphaTestMode.CoveragePreserving,
        ColourSpaceMode.Linear,
        16,
        0f,
        ShadowTier.High,
        UiMode.DynamicHud,
        realisticProportions: false,
        prefilteredTerrainTextures: true,
        terrainDecalLimit: 2000,
        terrainDecalLighting: TerrainDecalLighting.TerrainLit,
        cursorPolicy: CursorMappingPolicy.Enhanced,
        cursorPackPath: null);

    /// <summary>
    /// Builds a settings value from explicit members. Used by the capability-clamping
    /// controller and tests; presets remain the public entry points.
    /// </summary>
    internal static GraphicsSettings Create(
        int sampleCount,
        AlphaTestMode alphaTestMode,
        ColourSpaceMode colourSpaceMode,
        int anisotropy,
        float mipLodBias,
        ShadowTier shadowTier,
        UiMode uiMode,
        bool realisticProportions,
        bool prefilteredTerrainTextures = false,
        int terrainDecalLimit = 500,
        TerrainDecalLighting terrainDecalLighting = TerrainDecalLighting.LegacyTint,
        bool shadowDecals = true,
        CursorMappingPolicy cursorPolicy = CursorMappingPolicy.Legacy,
        string cursorPackPath = null) => new(
        sampleCount,
        alphaTestMode,
        colourSpaceMode,
        anisotropy,
        mipLodBias,
        shadowTier,
        uiMode,
        realisticProportions,
        prefilteredTerrainTextures,
        terrainDecalLimit,
        terrainDecalLighting,
        shadowDecals,
        cursorPolicy,
        cursorPackPath);

    /// <summary>Multisample count for 3D render targets; 1 is single-sample.</summary>
    public int SampleCount { get; }
    public int TerrainDecalLimit { get; }
    public TerrainDecalLighting TerrainDecalLighting { get; }
    public bool ShadowDecals { get; }

    /// <summary>Cursor source policy: <see cref="CursorMappingPolicy.Legacy"/> or <see cref="CursorMappingPolicy.Enhanced"/>.</summary>
    public CursorMappingPolicy CursorPolicy { get; }

    /// <summary>
    /// Optional directory searched for <c>.ani</c> and <c>.cur</c> cursors under <see cref="CursorMappingPolicy.Enhanced"/>.
    /// Null when unset. Whitespace-only values normalize to null.
    /// </summary>
    public string CursorPackPath { get; }

    public GraphicsSettings WithTerrainDecals(int limit, TerrainDecalLighting lighting) => new(
        SampleCount, AlphaTestMode, ColourSpaceMode, Anisotropy, MipLodBias,
        ShadowTier, UiMode, RealisticProportions, PrefilteredTerrainTextures, limit, lighting, ShadowDecals,
        CursorPolicy, CursorPackPath);

    /// <summary>Returns a copy with the cursor source policy replaced. Every other member is carried over.</summary>
    public GraphicsSettings WithCursorPolicy(CursorMappingPolicy cursorPolicy) => new(
        SampleCount, AlphaTestMode, ColourSpaceMode, Anisotropy, MipLodBias,
        ShadowTier, UiMode, RealisticProportions, PrefilteredTerrainTextures, TerrainDecalLimit, TerrainDecalLighting, ShadowDecals,
        cursorPolicy, CursorPackPath);

    /// <summary>Returns a copy with the cursor pack path replaced. Every other member is carried over.</summary>
    public GraphicsSettings WithCursorPackPath(string cursorPackPath) => new(
        SampleCount, AlphaTestMode, ColourSpaceMode, Anisotropy, MipLodBias,
        ShadowTier, UiMode, RealisticProportions, PrefilteredTerrainTextures, TerrainDecalLimit, TerrainDecalLighting, ShadowDecals,
        CursorPolicy, cursorPackPath);

    public AlphaTestMode AlphaTestMode { get; }

    public ColourSpaceMode ColourSpaceMode { get; }

    /// <summary>Maximum anisotropic filtering level; 4 is today's fixed sampler.</summary>
    public int Anisotropy { get; }

    /// <summary>Mip level-of-detail bias applied to game samplers.</summary>
    public float MipLodBias { get; }

    /// <summary>Loads offline-prefiltered terrain mip data when available. Fixed for the session.</summary>
    public bool PrefilteredTerrainTextures { get; }

    /// <summary>Overrides terrain data selection only; a new session is required.</summary>
    public GraphicsSettings WithPrefilteredTerrainTextures(bool enabled) => new(
        SampleCount, AlphaTestMode, ColourSpaceMode, Anisotropy, MipLodBias,
        ShadowTier, UiMode, RealisticProportions, enabled, TerrainDecalLimit, TerrainDecalLighting, ShadowDecals,
        CursorPolicy, CursorPackPath);

    public GraphicsSettings WithShadowDecals(bool enabled) => new(
        SampleCount, AlphaTestMode, ColourSpaceMode, Anisotropy, MipLodBias,
        ShadowTier, UiMode, RealisticProportions, PrefilteredTerrainTextures, TerrainDecalLimit, TerrainDecalLighting, enabled,
        CursorPolicy, CursorPackPath);

    public ShadowTier ShadowTier { get; }

    public UiMode UiMode { get; }

    /// <summary>Render-only proportion scaling; explicit opt-in, never a default.</summary>
    public bool RealisticProportions { get; }

    /// <summary>
    /// Returns a copy with the proportions option replaced (WI-G10-03). Every other member is
    /// carried over unchanged; the flag is an explicit opt-in, never implied by a preset.
    /// </summary>
    public GraphicsSettings WithRealisticProportions(bool realisticProportions) => new(
        SampleCount,
        AlphaTestMode,
        ColourSpaceMode,
        Anisotropy,
        MipLodBias,
        ShadowTier,
        UiMode,
        realisticProportions,
        PrefilteredTerrainTextures,
        TerrainDecalLimit,
        TerrainDecalLighting,
        ShadowDecals,
        CursorPolicy,
        CursorPackPath);
}

/// <summary>
/// Cursor source selection. <c>Legacy</c> resolves only the original <c>Data/Cursors</c> art.
/// <c>Enhanced</c> consults the optional cursor pack and built-in source before falling back per cursor.
/// </summary>
public enum CursorMappingPolicy
{
    /// <summary>Original Generals cursor art from <c>Data/Cursors</c>; the cursor pack is never read.</summary>
    Legacy,

    /// <summary>Cursor pack, then built-in enhanced source, then original art, per cursor.</summary>
    Enhanced
}

public enum AlphaTestMode
{
    /// <summary>Fixed-function style discard against a constant alpha cutoff.</summary>
    LegacyCutoff,

    /// <summary>Coverage-preserving cutout rendering via alpha-to-coverage.</summary>
    CoveragePreserving
}

public enum ColourSpaceMode
{
    /// <summary>Direct UNorm output; shading happens on encoded values.</summary>
    LegacyGamma,

    /// <summary>Linear shading with exactly one sRGB transfer at output.</summary>
    Linear
}

public enum ShadowTier
{
    /// <summary>One cascade at 1024, matching today's defaults.</summary>
    Original,

    /// <summary>Four cascades at 2048, via the existing switchable shadow path.</summary>
    High
}

public enum UiMode
{
    /// <summary>Original panel, button and frame bitmaps.</summary>
    LegacyArt,

    /// <summary>Native resolution chrome; portraits, icons and the minimap stay textures.</summary>
    DynamicHud
}
