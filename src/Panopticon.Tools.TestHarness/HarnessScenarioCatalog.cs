using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Panopticon.Tools.ReplaySketch.Model.Capture;
using Panopticon.Tools.ReplaySketch.Model.HarnessLauncher;
using Panopticon.Tools.ReplaySketch.Services;

namespace Panopticon.Tools.TestHarness;

internal static class HarnessScenarioCatalog
{
    public static HarnessCatalog Build() => new(HarnessCatalogJson.CurrentSchemaVersion, Scenarios(), Parameters());

    // AddedOrder is the BuiltInScenario declaration index: scenarios are appended to the enum as
    // they are authored, so the highest value is the newest addition. The launcher menu defaults
    // to newest-first.
    public static IReadOnlyList<HarnessScenarioDescriptor> Scenarios() =>
        Enum.GetValues<BuiltInScenario>().Select((scenario, index) => Scenario(scenario, index)).ToArray();
    public static IReadOnlyList<HarnessParameterDescriptor> Parameters()
    {
        var defaults = JsonSerializer.SerializeToNode(new TestHarnessConfig(), Program.JsonOptions)!;
        return typeof(TestHarnessConfig).GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Select(property =>
            {
                var attribute = property.GetCustomAttribute<HarnessParameterAttribute>()
                    ?? throw new InvalidOperationException($"TestHarnessConfig.{property.Name} is missing HarnessParameterAttribute.");
                var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                var kind = type == typeof(bool) ? HarnessParameterKind.Bool
                    : type == typeof(int) ? HarnessParameterKind.Int
                    : type == typeof(float) ? HarnessParameterKind.Float
                    : type == typeof(string) ? (property.Name.EndsWith("Path", StringComparison.Ordinal) || property.Name.EndsWith("Root", StringComparison.Ordinal) ? HarnessParameterKind.Path : HarnessParameterKind.String)
                    : type.IsEnum ? HarnessParameterKind.Enum : HarnessParameterKind.Json;
                var enumValues = type.IsEnum ? Enum.GetNames(type) : [];
                return new HarnessParameterDescriptor(property.Name, attribute.Group, kind, enumValues,
                    defaults[property.Name]?.DeepClone(), attribute.Description, attribute.Scenarios);
            }).ToArray();
    }

    private static HarnessScenarioDescriptor Scenario(BuiltInScenario scenario, int index)
    {
        var id = scenario.ToString();
        var category = id.StartsWith("Alpine", StringComparison.Ordinal) ? HarnessScenarioCategory.Replay
            : id.StartsWith("MassBattle", StringComparison.Ordinal) || id == nameof(BuiltInScenario.RenderingScaleProbe) || id is nameof(BuiltInScenario.PathfindingLoad) or nameof(BuiltInScenario.NavigationDeadlock) ? HarnessScenarioCategory.MassBattle
            : id == nameof(BuiltInScenario.UnitValidationGround) ? HarnessScenarioCategory.ValidationGround
            : id is nameof(BuiltInScenario.EngagementCapture) or nameof(BuiltInScenario.ScenarioCapture) ? HarnessScenarioCategory.Capture
            : id == nameof(BuiltInScenario.PhysicsStack) ? HarnessScenarioCategory.Physics : HarnessScenarioCategory.Proof;
        var headlessOnly = scenario is BuiltInScenario.EngagementCapture or BuiltInScenario.ScenarioCapture or BuiltInScenario.VisualRegression or BuiltInScenario.PhysicsStack
            or BuiltInScenario.PbrMaterialProof or BuiltInScenario.GltfRuntimeProof or BuiltInScenario.Ee2NifProof
            or BuiltInScenario.Ee2PropertyProof or BuiltInScenario.Ee2ScaleProof or BuiltInScenario.Ee2MorphProof
            or BuiltInScenario.Ee2ParticleProof or BuiltInScenario.Ee2LegacyKfProof or BuiltInScenario.TerrainZoomProof or BuiltInScenario.TerrainTextureBake
            or BuiltInScenario.PathfindingLoad
            or BuiltInScenario.NavigationDeadlock
            or BuiltInScenario.BehavioralParity
            or BuiltInScenario.Shogun2Proof
            or BuiltInScenario.RonBh3Proof
            or BuiltInScenario.RonBhaProof
            or BuiltInScenario.RiseOfLegendsBh3Proof
            or BuiltInScenario.RiseOfLegendsBhaProof
            or BuiltInScenario.ThreeKingdomsStaticProof
            or BuiltInScenario.WarscapeStaticProof
            or BuiltInScenario.NapoleonCompositionProof
            or BuiltInScenario.EmpireAnimatedProof
            or BuiltInScenario.NapoleonAnimatedProof
            or BuiltInScenario.SageW3dProof
            or BuiltInScenario.EmpireEquipmentProof
            or BuiltInScenario.NapoleonEquipmentProof
            or BuiltInScenario.EmpireArtilleryProof
            or BuiltInScenario.NapoleonArtilleryProof
            or BuiltInScenario.WarscapeTextureProof
            or BuiltInScenario.WarscapeElephantProof;
        var profiles = scenario == BuiltInScenario.ScenarioCapture ? CaptureProfileLoader.EmbeddedCaptureProfileNames().ToArray()
            : scenario is BuiltInScenario.TerrainZoomProof or BuiltInScenario.TerrainTextureBake ? new[] { "vr-terrain-grazing.json", "vr-terrain-default.json" } : [];
        var input = scenario is BuiltInScenario.ScenarioCapture or BuiltInScenario.TerrainZoomProof or BuiltInScenario.TerrainTextureBake ? HarnessProfileInput.FileOrEmbedded
            : scenario is BuiltInScenario.AlpineAssaultUSAvGLA or BuiltInScenario.AlpineAssaultUSAvGLAFullBuild ? HarnessProfileInput.File : HarnessProfileInput.None;
        var codes = new Dictionary<int, string> { [0] = "success", [1] = "setup or input error" };
        if (category == HarnessScenarioCategory.Capture) { codes[1] = "profile or setup error"; codes[4] = "camera or weapon setup error"; codes[5] = "expectation not met"; }
        if (scenario == BuiltInScenario.UnitValidationGround) { codes[2] = "baseline regression or timeout"; codes[3] = "timeout"; }
        if (scenario == BuiltInScenario.PhysicsStack) codes[5] = "unmet settle or scatter bound";
        if (scenario is BuiltInScenario.MassBattleDeployment or BuiltInScenario.MassBattleCapacityProbe) codes[5] = "unmet acceptance or engagement check";
        if (scenario == BuiltInScenario.VisualRegression) { codes[2] = "visual regression or chrome audit failure"; codes[5] = "silhouette failure"; codes[6] = "host mismatch"; }
        if (scenario == BuiltInScenario.TerrainZoomProof) codes[2] = "temporal texture error worsened";
        if (scenario == BuiltInScenario.Shogun2Proof) { codes[3] = "Generals Ranger model missing"; codes[5] = "missing texture, absent capture, missing animation target, or failed squad composition or determinism check"; }
        if (scenario == BuiltInScenario.RonBh3Proof) codes[5] = "untextured import, absent capture, or overwrite guard failure";
        if (scenario == BuiltInScenario.RonBhaProof) codes[5] = "untextured import, absent capture, or coverage, motion, determinism, or GIF failure";
        if (scenario == BuiltInScenario.RiseOfLegendsBh3Proof) codes[5] = "untextured import, absent capture, or overwrite guard failure";
        if (scenario == BuiltInScenario.ThreeKingdomsStaticProof) codes[5] = "missing texture, absent capture, or overwrite guard failure";
        if (scenario == BuiltInScenario.WarscapeStaticProof) { codes[1] = "setup error: no title install configured"; codes[5] = "missing diffuse texture, import or materialization failure, absent capture, or overwrite guard failure"; }
        if (scenario == BuiltInScenario.NapoleonCompositionProof) { codes[1] = "setup error: NAPOLEON_TOTAL_WAR_PATH unset or no data directory"; codes[5] = "composition, texture, origin, pick-signature, near-plane, pixel-height, or capture failure"; }
        if (scenario == BuiltInScenario.NapoleonAnimatedProof) { codes[1] = "setup error: NAPOLEON_TOTAL_WAR_PATH unset, EMPIRE_TOTAL_WAR_PATH set, or no data directory"; codes[5] = "composition, texture, bone target, pixel, near-plane, motion, or capture failure"; }
        if (scenario == BuiltInScenario.WarscapeTextureProof) { codes[1] = "setup error: EMPIRE_TOTAL_WAR_PATH or NAPOLEON_TOTAL_WAR_PATH unset, C13E_VARIANT invalid, or no data directory"; codes[5] = "missing or unbound base colour or normal map (variant with), missing texture, import, materialization, near-plane, or capture failure, or overwrite guard failure"; }
        if (scenario == BuiltInScenario.WarscapeElephantProof) { codes[1] = "setup error: EMPIRE_TOTAL_WAR_PATH unset, no data directory, or output already exists"; codes[5] = "unit chain, import, clip binding, V1 engine check, near-plane, capture, or GIF failure"; }
        if (scenario == BuiltInScenario.EmpireAnimatedProof) { codes[1] = "setup error: EMPIRE_TOTAL_WAR_PATH unset, NAPOLEON_TOTAL_WAR_PATH set, or no data directory"; codes[5] = "composition, texture, bone target, pixel, near-plane, motion, or capture failure"; }
        if (scenario == BuiltInScenario.EmpireEquipmentProof) { codes[1] = "setup error: EMPIRE_TOTAL_WAR_PATH unset, NAPOLEON_TOTAL_WAR_PATH set, or no data directory"; codes[5] = "composition, texture, equipment pick signature, pixel, near-plane, or capture failure"; }
        if (scenario == BuiltInScenario.NapoleonEquipmentProof) { codes[1] = "setup error: NAPOLEON_TOTAL_WAR_PATH unset, EMPIRE_TOTAL_WAR_PATH set, or no data directory"; codes[5] = "composition, texture, equipment pick signature, pixel, near-plane, or capture failure"; }
        if (scenario == BuiltInScenario.EmpireArtilleryProof) { codes[1] = "setup error: EMPIRE_TOTAL_WAR_PATH unset, NAPOLEON_TOTAL_WAR_PATH set, or no data directory"; codes[5] = "composition, clip binding, seam, texture, pixel, near-plane, or capture failure, or report failure"; }
        if (scenario == BuiltInScenario.NapoleonArtilleryProof) { codes[1] = "setup error: NAPOLEON_TOTAL_WAR_PATH unset, EMPIRE_TOTAL_WAR_PATH set, or no data directory"; codes[5] = "composition, clip binding, seam, texture, pixel, near-plane, or capture failure, or report failure"; }
        if (scenario == BuiltInScenario.RiseOfLegendsBhaProof) codes[5] = "untextured import, absent capture, or missing animation target, attachment resolution, coverage, motion, determinism, GIF, or scale-still failure";
        var summary = scenario switch
        {
            BuiltInScenario.AlpineAssaultUSAvGLA => "Replay a USA versus GLA assault on Alpine Assault.",
            BuiltInScenario.AlpineAssaultUSAvGLAFullBuild => "Replay a full USA base build and assault against GLA.",
            BuiltInScenario.UnitValidationGround => "Measure unit actions against validation baselines.",
            BuiltInScenario.MassBattleDeployment => "Deploy armies and verify map acceptance probes.",
            BuiltInScenario.MassBattleCapacityProbe => "Measure a large-army engagement and capacity limits.",
            BuiltInScenario.MassBattle => "Run the mixed-roster mass battle under army AI to a decided outcome.",
            BuiltInScenario.MassBattleBatch => "Run the mass battle over a seed range and aggregate win rates.",
            BuiltInScenario.EngagementCapture => "Capture a configured attacker and target engagement.",
            BuiltInScenario.ScenarioCapture => "Capture a file or embedded scene profile.",
            BuiltInScenario.VisualRegression => "Compare scenario captures with visual baselines.",
            BuiltInScenario.TerrainZoomProof => "Measure terrain zoom shimmer against a supersampled sequence.",
            BuiltInScenario.TerrainTextureBake => "Build offline-prefiltered terrain mip data without a GPU.",
            BuiltInScenario.PhysicsStack => "Verify physics settling and scatter bounds.",
            BuiltInScenario.RenderingScaleProbe => "Measure rendering cost for a repeated-model field.",
            BuiltInScenario.PathfindingLoad => "Measure multi-unit order pathfinding cost by case.",
            BuiltInScenario.NavigationDeadlock => "Reproduce each navigation deadlock mechanism and record the baseline.",
            BuiltInScenario.Shogun2Proof => "Capture SHOGUN 2 static models and parts textured beside a Generals Ranger, then animate a seeded yari squad charge and horse idle through the animation tables.",
            BuiltInScenario.RonBh3Proof => "Capture installed RoN units textured in bind pose through RonUnitCatalog and RonModelImporter, plus one unscaled lineup beside a Generals Ranger.",
            BuiltInScenario.RonBhaProof => "Capture installed RoN BHA animation clips as textured frame sequences and GIFs through RonUnitCatalog, RonModelImporter, and RonAnimationImporter.",
            BuiltInScenario.RiseOfLegendsBh3Proof => "Capture installed Rise of Legends units textured in bind pose through RiseOfLegendsUnitCatalog and RiseOfLegendsModelImporter, plus grounded scale comparisons beside a Generals Ranger.",
            BuiltInScenario.ThreeKingdomsStaticProof => "Capture installed Three Kingdoms felt helmet and horse body textures, scale comparisons beside a Generals Ranger, and separate closeups.",
            BuiltInScenario.NapoleonCompositionProof => "Capture composed NAPOLEON Inf_Line_French_Fusiliers soldiers (seed 1, france) textured and tinted: a front and side figure, a six-soldier squad from the front and on the heads, and one soldier beside the Generals Ranger on a long lens.",
            BuiltInScenario.WarscapeStaticProof => "Capture installed EMPIRE and NAPOLEON legacy rigid models textured, one title per fresh Game, from fixed views; EMPIRE also captures the weighted euro_line_infantry soldier (front, side, cross-belt close-up), a bind-pose scale pair beside the Generals Ranger placed by model origin, and the weighted horse side view.",
            BuiltInScenario.EmpireAnimatedProof => "Capture the composed animated EMPIRE euro_line_infantry soldier (seed 1): bind, idle and march clips as GIFs and frames, a weapon close-up pair, a six-soldier squad march, and a weapon-free scale pair beside the Generals Ranger.",
            BuiltInScenario.NapoleonAnimatedProof => "Capture the composed animated NAPOLEON Inf_Line_French_Fusiliers soldier (faction france, seed 1): bind, idle and march clips as GIFs and frames, a weapon close-up pair, a six-soldier squad march, and a weapon-free scale pair beside the Generals Ranger.",
            BuiltInScenario.SageW3dProof => "Capture eight BFME-family models (BFME, BFME2, Rise of the Witch-king) in bind pose with a long lens, plus an all-models and a human-scale (gumaarms_skn) comparison per game beside a Generals Ranger with BFME-family models scaled by 0.6834, supplementary shader-material models (NormalMapped, Simple fallback) captured alone, and animated two-bone and compressed clips as byte-compared frames and GIFs.",
            BuiltInScenario.SageW3dProof => "Capture eight BFME-family models (BFME, BFME2, Rise of the Witch-king) in bind pose with a long lens, plus one scale comparison per game beside a Generals Ranger, supplementary shader-material models (NormalMapped, Simple fallback) captured alone, and animated two-bone and compressed clips as byte-compared frames and GIFs.",
            BuiltInScenario.EmpireEquipmentProof => "Capture the EMPIRE euro_line_infantry soldier (faction britain, seed 1) with its tinted parts and untinted musket and attached equipment: bind stills from four sides, a close-up per attached item, rear idle and march GIFs, a six-soldier rear squad still, and an items table of body distances.",
            BuiltInScenario.NapoleonEquipmentProof => "Capture the NAPOLEON Inf_Line_French_Fusiliers soldier (faction france, seed 1) with its musket and attached equipment: bind stills from four sides, a close-up per attached item, rear idle and march GIFs, a six-soldier rear squad still, and an items table of body distances.",
            BuiltInScenario.EmpireArtilleryProof => "Capture the EMPIRE 12_lber_land_cannon piece: front, side, three-quarter and barrel close-up stills; FIRE stills and a FIRE then RETURN_TO_FIRING_POSITION GIF on a fixed side camera; destruction stills and GIF; one scale capture beside a Generals Ranger; and a text report with source dimensions, wheel diameters, the resolved chain, and diagnostics.",
            BuiltInScenario.NapoleonArtilleryProof => "Capture the NAPOLEON Art_Foot_French_12_lber piece: front, side, three-quarter and barrel close-up stills; FIRE stills and a FIRE then RETURN_TO_FIRING_POSITION GIF on a fixed side camera; destruction stills and GIF; one scale capture beside a Generals Ranger; and a text report with source dimensions, wheel diameters, the resolved chain, and diagnostics.",
            BuiltInScenario.WarscapeTextureProof => "Capture the EMPIRE and NAPOLEON texture bindings: composed bind-pose soldiers (seed 1, front and head-chest, britain and france faction colour) and three-quarter BGRA rigid models, with bound base colour and normal counts logged. C13E_VARIANT selects the with or without label.",
            BuiltInScenario.WarscapeElephantProof => "Render one EMPIRE elephant twice from identical cameras (current skinning, full influence): a charge-attack ear and head closeup and whole-animal side view, a walk frame from the side, the walk clip as side and front GIFs, and the worst LOD3 death frame as a closeup and side view.",
            BuiltInScenario.RiseOfLegendsBhaProof => "Capture installed Rise of Legends idle and walk BHA clips as textured frame sequences and GIFs through RiseOfLegendsUnitCatalog, RiseOfLegendsAnimationImporter.ImportStance, and ModelInstance playback, plus posed idle-frame-0 scale stills beside a Generals Ranger.",
            _ => $"Capture and validate {id.Replace("Proof", string.Empty, StringComparison.Ordinal)} rendering features.",
        };
        return new HarnessScenarioDescriptor(
            id,
            category,
            summary + ScenarioContentRequirements.CatalogSummary(scenario),
            headlessOnly ? HarnessRunModes.Headless : HarnessRunModes.Headless | HarnessRunModes.Windowed,
            input,
            profiles,
            codes,
            index);
    }
}
