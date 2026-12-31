# Screenshot capture and sharing

> Environment-specific recipes for producing and sharing screenshots from agent shells on the
> Linux dev host. Amend this file whenever a new capability or limitation is found, so the
> working method never has to be re-derived.

## Sharing with the user

Copy the PNG into `/mnt/pit2/Network Storage/temp/` (the path contains spaces; quote it). That
directory is served read-only by the live screenshot viewer, which
shows the newest image automatically: no refresh, upload, or login. Each iteration uses a unique
versioned filename and frame directory. Preserve existing entries as progress evidence; no
overwrite or removal without explicit operator approval. Historical recaptures include
`reconstructed` in their filenames and record the source commit.

Layout:
- Top level: meaningful demonstrations of progress only (proof stills, before/after comparisons,
  animation GIFs). Animated results ship as GIFs, not frame series.
- `frames/<topic>/`: granular per-frame captures (animation sample stills, frame sequences), e.g.
  `frames/sc2-anim/`.

```sh
cp /tmp/panopticon_captures/capture_0100.png "/mnt/pit2/Network Storage/temp/shot.png"
```

### Publication acceptance checklist

Before reporting a capture as published:

- Final stills and GIFs sit at the top level of `/mnt/pit2/Network Storage/temp/`. Subdirectories are storage and provenance, not viewer display. Frame sequences stay under `frames/<topic-version>/`.
- The filename is unique and versioned; no existing entry was overwritten.
- The file is readable and nonzero in size.
- If a live viewer listing is available, the file appears there.
- If no viewer is available, report exactly `published; viewer visibility unverified`.

Filesystem placement alone does not count as seen. Naming and layout rules: see [Sharing with the user](#sharing-with-the-user).

## Model height comparisons

`StandaloneModelCapture.CaptureGroundedPair` grounds both bind-pose meshes at world Z = 0,
matches their foot depth, and preserves the supplied scales. Grounding uses rendered mesh vertices
with the renderer's skinning transforms, not culling or non-rendered collision bounds.
The angled perspective camera preserves surface detail. A projected world-ground line
marks the shared baseline. `CapturePair` remains available for arbitrary world transforms.

`StandaloneCaptureOptions.GroundGrid` overlays a projected world-Z-zero grid for animated
depth motion. Lines affect background pixels only; this diagnostic is not a depth-tested floor.

## macOS reference screenshots

Operator screenshots: `~/OneDrive/Screenshots (MacOS)/`. Select the most recently modified
image when referring to the latest screenshot.

## Environment facts (Linux dev host)

| Item | Status |
|---|---|
| Real X server (`:0`) | Present, but agent shells cannot authenticate (`Xauthority` mismatch); windowed apps cannot use it |
| `Xvfb` / `xvfb-run` | Available; virtual displays work for X clients |
| GPU | NVIDIA GeForce RTX 5060 Ti (NVIDIA ICD) as of 2026-12-17; works for offscreen Vulkan (headless device creation). Reference host `duchessa` swapped its AMD Radeon RX 7600 (RADV) for this GPU; the visual-regression goldens and manifest pin were recaptured on the RTX 5060 Ti on 2026-12-21, so `VisualRegression` compares pixels here and reports `HostMismatch` (exit 6) only on other GPUs |
| OpenGL backend | Unusable: Veldrid.SPIRV's GLSL emitter crashes cross-compiling the `FixedFunction` shader (bundled native bug) |
| llvmpipe / lavapipe | Software Vulkan ICD at `/usr/share/vulkan/icd.d/lvp_icd.json`; renders but never presents to Xvfb within usable time |
| `ffmpeg` | Available; `x11grab` captures a virtual display to PNG |
| `xdotool` / ImageMagick `import` | Not installed; no key/mouse injection into Xvfb from agent shells |
| `PIL` (python3) | Available; used for pixel-level A/B verification of captures |

## EE2 particle attachment diagnostics

`Ee2ParticleProof` writes 17 frames to `ee2-particle-proof/` under the working directory,
including early muzzle samples at 0.033, 0.1, 0.2, and 0.3 seconds.
Both `CNC_GENERALS_PATH` and `EMPIRE_EARTH_II_PATH` must resolve installed games.
`EE2_PARTICLE_PROOF_HIDE_MODEL=1` omits the tank draw while retaining the same camera,
bone attachment, and particle seed. Run this diagnostic from a separate working directory
to preserve the composited proofs. Compare matching muzzle frames to isolate barrel occlusion.
`EE2_PARTICLE_PROOF_SIDE_VIEW=1` rotates the camera orbit 90 degrees for a side-angle reference.
The muzzle binding uses the tank's `Muzzle_FiringShell` DDF entry at scale `0.09`.
The tank uses `HeavyMounted1_13.ForceScale = 0.09`. The model and effect scales
are independent; materialized particle motion does not inherit the model scale again.

`EE2_PARTICLE_PROOF_MODEL` selects an additional model reference. Each profile writes
seven muzzle frames and a source/scale guide to `ee2-particle-proof/<profile>/`.
`EE2_PARTICLE_PROOF_SIDE_VIEW=1` also applies to these profiles.

| Profile | Model | ForceScale | Effect | EffectScale |
|---|---|---|---|---|
| `assault-tank` | `lhm12_assaulttank` | 0.09 | `fx_muzzle_tank` | 0.09 |
| `heavy-artillery` | `lha12_selfpropelled` | 0.09 | `fx_muzzle_heavyartillery_1` | 0.08 |
| `myrmidon-tank` | `lhm15_myrmidontank` | 0.07 | `fx_muzzle_tank` | 0.09 |

Sources: `HeavyMounted1_12`, `HeavyArtillery_12`, `HeavyMounted1_15` and their
`ChildNames` in `db/Units/`, with effects from `db/Visuals/visual_fx_weapon.ddf`.
All use `tag_muzzle_1` with no added barrel offset. The Myrmidon proof shows only
the first muzzle, not its second muzzle or secondary dust effect. Captures verify
import/render placement, not original-game attack timing or animation parity.

Tracked model references live under `ee2-particle-proof/<profile>/front/` and
`side/`. Selected profiles initialize only their muzzle effect. Repeatability
checks compare identical builds and initialization sequences, not earlier
captures that also initialized explosion and splash resources.

Capture timestamps are nonuniform. Reference GIF frame durations follow timestamp differences,
with a final-frame pause. Filename order alone does not imply a constant frame rate.

## Recipe: 3D scene screenshots (headless, reliable)

The generic GIF annotator supports `--health` for measured per-actor health panels outside the
rendered scene. `--labels` retains the static legend mode. Imported model bounds can exceed the
manifest's gameplay-derived `RadiusPixels`; increase `--padding` to retain complete models and
effects. The X1 duel uses `--health --labels --padding 260` and captures every logic frame.
Health panels are not proof of target-impact rendering.

`ScenarioCapture` currently ignores actor `MaxHealth` overrides. Health proofs must use the
manifest's observed `Health` and `MaxHealth` values.

`ShaderSetStore` ids are a checked byte, so one process can create at most 256 shader sets; each
`StandaloneModelCapture` call creates a render pipeline that allocates one. A scenario with
hundreds of captures has to reuse one scene and pipeline (example:
`RiseOfLegendsBhaProofScenario`).

The TestHarness renders offscreen with Vulkan and captures PNGs; no display is needed.

A long-lens capture (small field of view, camera far from the subject) needs a near plane close to the subject, or depth precision causes surfaces to bleed through. Set `StandaloneCaptureOptions.NearPlaneDistance` for that case; the default is the enclosing diagonal over 100, and the near plane must stay below the 365.76 unit shadow distance, because the shadow pass sets the far plane to that value.

`MassBattleDeploymentScreenshotPath` captures the armies after deployment in either mode.
`MassBattleDeployment` runs reachability probes before spawning the armies. Windowed mode
keeps rendering after the report until the window closes; headless mode exits after the report.
`MassBattleDeploymentPreview: true` skips the probes and proof report, spawning the armies
immediately for windowed viewing or profiling. Screenshot capture remains available.

The G6 linear output pass originally inverted the composed framebuffer on top-left-origin
backends. `OutputColour.frag` samples by framebuffer coordinates instead of clip-space Y.
Orientation validation: `OutputColourOrientationTests` checks asymmetric texture rows and
columns at even and odd viewport sizes. Captures require direct visual inspection; agreement
with a golden does not establish orientation. Enhanced goldens were regenerated after the fix
(2026-10-09 manifest update); faithful goldens were byte-identical before and after.
PNG export requires no compensating flip for this defect.

Replay scenarios: set `"CaptureFrames": true` in `TestHarness.json` and run `--headless`; a
capture is written after every completed replay action.

Unit Validation Ground: set the `TESTHARNESS_VG_CAPTURE` environment variable; every logic step
renders and captures a frame (capped at 500 files) into `/tmp/panopticon_captures/capture_NNNN.png`.

```sh
rm -f /tmp/panopticon_captures/*
CNC_GENERALS_PATH="/home/rmessinger/dev/Command and Conquer Generals" \
TESTHARNESS_VG_CAPTURE=1 \
dotnet run --project src/Panopticon.Tools.TestHarness --no-build -- --headless
ls /tmp/panopticon_captures/
```

Exit code 3 from a VG run means "frame cap with no baseline", which is expected when the
scenario outlives its frame budget; captures remain valid.

Validation-ground map surveys must exclude submerged terrain using polygon `IsWater`/`IsRiver`
and the polygon's first-point Z. Generals water is represented by polygon triggers, not only
`StandingWaterAreas`. A flat heightmap region can be a lakebed. Dry placement must be checked
before treating a timing run or contact sheet as a valid map-switch proof.

## Recipe: windowed runs and the ImGui overlay (Xvfb + llvmpipe)

Status: does not work. llvmpipe renders (CPU fully busy) but no frame was ever presented to the
Xvfb X server in 10+ minutes; the captured screen stays at the window background. Documented so
the attempt is not repeated blindly:

```sh
Xvfb :99 -screen 0 1600x1000x24 &
DISPLAY=:99 VK_ICD_FILENAMES=/usr/share/vulkan/icd.d/lvp_icd.json dotnet run --project src/Panopticon.Tools.TestHarness
ffmpeg -y -f x11grab -video_size 1600x1000 -i :99 -frames:v 1 out.png   # captures only the window background
```

RADV cannot present under Xvfb either (no DRI3), the OpenGL backend dies in the Veldrid.SPIRV
GLSL bug, and the real X server rejects agent-shell auth. Use the offscreen recipe below instead.

## Recipe: overlay / tooltip screenshots (headless, reliable)

Unit hover tooltips are enabled by default wherever `HarnessOverlay` is used, including the
windowed mass-battle capacity probe. Tooltips do not require `FullHud` or validation controls.

The validation-ground ImGui overlay can be rendered offscreen into the same framebuffer as the
scene, so tooltips and the status window are capturable without any display. This is the
documented way to screenshot overlay visuals.

The shared performance panel appears at the upper-left in overlay captures. Windowed scenarios
show it by default; `-`/`+` collapses/expands it independently of the validation-ground F1 window.
FPS, frame time, CPU, and GPU timings include capture overhead in offscreen captures, so these
images verify layout, not windowed performance. GPU frame time requires the Vulkan or Direct3D
11 backend and reports `n/a` on others. On macOS, Metal supports the
same offscreen recipe; `TMPDIR` selects the capture root and should use a unique directory per run.

```sh
CNC_GENERALS_PATH="/home/rmessinger/dev/Command and Conquer Generals" \
TESTHARNESS_VG_OVERLAY_SHOT=1 \
TESTHARNESS_VG_HOVER_OBJECT=AmericaInfantryRanger \
dotnet run --project src/Panopticon.Tools.TestHarness --no-build -- --headless
# frames with scene + tooltip land in /tmp/panopticon_captures/capture_NNNN.png
```

- `TESTHARNESS_VG_HOVER_OBJECT=<definition name>` pins the mouse on the first object with that
  definition each frame (follows camera motion). Small infantry can project to a point that
  misses their own collider (ray pick fails, no tooltip); if that happens, pick a larger unit.
- `TESTHARNESS_VG_HOVER=x,y` pins the mouse at a fixed screen position instead.
- F1-key visibility and status-window rendering are unchanged; the synthetic mouse only feeds
  the tooltip.
- Verify the result with a pixel scan: the tooltip is a dark translucent panel docked at the
  right edge above the bottom HUD, with a bright owner-colored text line (red for USA in the
  validation ground) and white text below; a crop and 3x upscale makes it reviewable.

## Recipe: annotated engagement GIFs (headless, reliable)

Captures one unit attacking another, with per-frame screen projections computed inside the
engine so overlays land exactly on the units. Two committed pieces:

- `EngagementCapture`, a TestHarness built-in scenario
  (`src/Panopticon.Tools.TestHarness/EngagementCaptureRunner.cs`). It spawns an attacker and a
  target, auto-fits the camera to them, commands the weapon directly, writes one PNG per logic
  frame, and writes `manifest.json` with per-frame screen positions, radii, health, and
  projectile positions.
- `scripts/annotate_engagement_gif.py`, which turns that directory into an annotated GIF.

```sh
CNC_GENERALS_PATH="/home/rmessinger/dev/Command and Conquer Generals" \
dotnet run --project src/Panopticon.Tools.TestHarness -- \
  --headless --built-in-scenario EngagementCapture

python3 scripts/annotate_engagement_gif.py /tmp/panopticon_engagement \
  "/mnt/pit2/Network Storage/temp/engagement.gif"
```

Tuning lives under `EngagementCapture` in `TestHarness.json` (map, attacker/target definition
names, labels, separation, `TargetHp`, frame count, `DesiredSpanFraction`, output directory).

Two options matter for recognizability. `AxisAngleDegrees` rotates the attacker-to-target axis:
firing FX are far larger than the unit firing them, so the default 180 orients the pair left to
right with the backblast venting behind the attacker rather than over him. `HideHud` closes every
GUI window before capturing so the minimap does not intrude on the crop, and hides floating cash
text such as "$200". Measured comparisons of other angles are in `docs/system-investigations/engagement-capture-findings.md`.
The runner exits non-zero when a definition is missing, the camera cannot be fitted, the
attacker has no weapon, or no projectile is ever observed, so a silent empty capture is not
possible.
Labels come from `ObjectDefinition.DisplayName` run through `.Translate()`; the raw value is a
localization key. `Player.Side` returns raw faction names ("FactionCivilian") and is not
suitable for labels; the annotator uses ATTACKER/TARGET/MISSILE roles instead.

## Recipe: generic scenario capture (headless)

For scripted scenes beyond a two-unit engagement, `ScenarioCapture` runs a declarative capture
profile: actors, a fixed or auto-fitted camera, frame-scheduled `Attack`/`Construct`/
`ApplyImpulse` commands, and expectations (projectile observed, actor damaged/destroyed,
construction progressed/completed, minimum displacement). Checked-in example profiles:
`capture-construction.json` (a dozer builds a barracks, tracked from placement through
completion) and `capture-impulse.json` (a physics impulse slides a civilian car).

```sh
CNC_GENERALS_PATH="/path/to/Command and Conquer Generals" \
dotnet run --project src/Panopticon.Tools.TestHarness -- --headless \
  --built-in-scenario ScenarioCapture --scenario capture-construction.json
python3 scripts/annotate_capture_gif.py /tmp/panopticon_capture_construction out.gif --labels
```

`--scenario` takes a file path or an embedded profile name; the profile schema and failure
behavior are documented in `src/Panopticon.Tools.TestHarness/AGENTS.md`. Output lands in
`$TMPDIR/panopticon_capture_<name>/` (PNG sequence plus a schema-2 manifest that extends the
engagement manifest with world positions, velocities, construction state, and command/
expectation results). Exit codes: 1 profile or setup error, 4 camera fit failure, 5 unmet
expectation. Playback defaults to real time (each PNG held for the logic frames it covers at
30 Hz, derived from the manifest); `--speed` scales it and `--frame-ms` overrides it. The
generic annotator crops and scales like the engagement one but draws no engagement-specific
overlays; `--labels` adds a static actor legend.

Parked jets: a plain `ScenarioCapture` actor with `JetAIUpdate` has no airfield (`JetAIUpdate.Base`
is null), so `ParkingOffset` and `MinHeight` do not apply. Captures that need a parked jet require a
temporary harness change that parks the jet the way `ProductionUpdate.ProduceObject` does:
`ParkingPlaceBehaviour.ReportSpawn`, the Taxiing locomotor, `JetAIUpdate.Base`, the Parked state, and
the create transform. Before/after comparisons of a climbing jet need an `Explicit` camera, because
`Follow` frames each side differently and loses the jet.

Terrain deformation: a profile `Craters` list (`Frame`, `X`, `Y`, `Radius`, `Depth`) applies
`TerrainLogic.ApplyDeformation` stamps before the given capture frame. Reference profile:
`capture-terrain-crater.json` (grazing camera; craters on the railroad, under a scorch, and on
the asphalt road). A crater under the explicit camera `LookAt` moves the camera, because the
height is relative to the ground there. Diff the same frame of a run without `Craters`;
consecutive frames are not pixel-stable.

Weapon craters: `capture-weapon-crater.json` fires a Scud Launcher at a BattleMaster and the
ground burst leaves the weapon's default crater. Profile `TerrainDeformation` (default `true`)
sets `Configuration.TerrainDeformation`; copy the profile with `"TerrainDeformation": false` for
the comparison run. An actor with `"Tracked": false` is left out of the explicit camera's
on-screen check, so a distant shooter can stay off screen. Crater dirt extends to 2.5 times the
crater radius (the ejecta ring), wider than the actors, so `scripts/annotate_capture_gif.py`
needs `--padding 320` on this profile for the crop to keep the whole ring and the road corner;
the default padding crops to the actors and projectile.

Corpse barrage: `capture-missile-corpse.json` kills a lone Ranger with one off-screen burst and
lands 15 `WeaponImpact` SCUDs on its corpse over 3 s, starting 1 s after the death animation ends,
each from its own direction. They dive at a real SCUD-B's impact speed of 1400 m/s, 44 to 54
degrees below the horizon. That is 47 m per frame, so each one crosses the view as a motion-blurred
streak just before its impact. `HideInjuries` takes the Ranger straight from the burst into its
death animation. The low camera is 75 m from the Ranger and about 9 m above it. The view there is
wider than a rifle's range, so the shooter stands outside it and its `Attack` sets `IgnoreRange`.
`LookAt` sits beyond the craters, because a crater under it would move the camera. The crater rim
hides the corpse after the first impacts. The glow of 15 SCUD explosions adds up and whites out the
sky until about 8 s after the last impact, so the clip runs until it clears. Run it with
`--fixed-render-clock` so the death animation plays at simulation speed.

Repeat hits: `capture-crater-repeat.json` lands the same 15 m stamp on one spot at three frames,
so one capture shows the bowl deepening to 1, 1.41, and 1.73 times the single depth with a growing
rim. A and B are the last captured frame before the first stamp and the final frame. The scripted
crater profile needs `--padding 380` for a full-frame crop. The explicit camera puts `LookAt` at
the screen centre and measures its height from the ground there, so `LookAt` sits just outside the
37.5 m ejecta ring; the ring is 75 m wide and the vertical field of view is 37.5 degrees, so
`Height` 34 with `PitchDegrees` 10 frames it (positive `PitchDegrees` tilts from the 37.5 degree
default toward the horizon).

Crater bursts: each new crater plays the stock `MortarDebris` and `MortarDust` systems at its
centre (section 5.5 of the terrain deformation deep dive); debris lives 100 logic frames and dust
150, so a burst needs about 150 frames to play out. On `capture-weapon-crater.json` the first Scud
missile lands near logic frame 94 and the second near 412. In a copy with `"CaptureStride": 1` and
`"DurationFrames": 200` (capture frame 0 is logic frame 6) the impact is at capture frame 90, the
missile's fireball peaks from about frame 98 to 130, and the burst reads best from about frame
136 to 156, when the debris falls back through the dust over the crater. On
`capture-terrain-crater.json` the 40 frames end nine frames after the last stamp; a copy with
`"DurationFrames": 96` shows the bursts rising from about frame 14 and merging into a haze over the
upper two thirds of the frame from about frame 40, which thins from about frame 78.

Projectile-orientation profiles can use a `ProjectileOrientation` expectation to require a
minimum local `+X` versus sampled-travel dot product and optional ascent or descent samples.
Pass `--projectile-orientation` to draw travel in white and local `+X` in cyan. Reference
profiles: `capture-projectile-orientation-shell.json`,
`capture-projectile-orientation-missile.json`, and
`capture-projectile-orientation-scud.json`.

Verify content before sharing: the manifest's target `Health` should fall across the sequence
and a non-trivial number of frames should list a projectile.

Stock particle-system evidence uses the same route: the profile triggers the effect through
combat and its comment names the stock particle system. No command plays an FXList or particle
system by name. `FX_DamageInfantryStruck` (a tank shell hitting infantry) plays
`InfantryMortarDebris`, the sibling of `MortarDebris`. Among stock FX lists only
`WeaponFX_BattleshipTargetExplode` names `MortarDebris`, and its sole emitter is the model-less
`AmericaBattleshipBogusTarget`: `Drawable.GetWeaponFireFXBoneTransform` returns null for it and
`FiringWeaponState` skips the fire FX. `MortarDebris` still reaches a capture through the crater
ejecta burst of any ground burst that leaves a crater (`capture-weapon-crater.json` and
`capture-scud-missile.json`; see "Crater bursts").

### Routing diagnostics

`RoutingChoke` captures live partition memberships, unit collision circles, and remaining
`AIUpdate.TargetPoints` alongside each PNG. Existing captures require a rerun for this metadata.
The scenario hides the particle render layer, including building smoke, without changing
particle updates or simulation RNG consumption. Other scenarios retain particle rendering.
The capture camera looks straight down with north (`+Y`) at the top of the image.
Runs stop when all units arrive, paths are exhausted, or no unit moves at least one legacy
world foot (0.3048 m) for `RoutingChokeProgressTimeoutFrames` (default 90, three seconds). Retained waypoints
alone do not prevent deadlock termination. The terminal frame is captured even off stride.
`RoutingChokeHasTimedGate` suppresses early termination for scenarios with a gate or moving
barrier that can reopen. The current static wall has no such gate. The report records
`terminationReason`; the frame limit remains the fallback.

```sh
python3 scripts/annotate_capture_gif.py <fresh-capture-dir> routing.gif --navigation \
  --annotated-dir <new-annotated-frame-dir>
```

Grid numbers count actual broadphase object memberships, including scenery and structures.
An object can overlap several cells. These are not navigation reservations or terrain
passability values. Orange cells contain objects; red cells include structures. Cyan outlines
use `Geometry.BoundingCircleRadius`, the movement collision footprint. Colored lines connect
each unit's current position to its remaining planned waypoints; dots mark waypoints.
The grid covers the routing corridor, projected onto the terrain. The header records the
logic frame and cell size. Per-pair movement clearance also adds 2.5 legacy feet (0.762 m)
beyond the combined radii; that extra clearance is not part of the cyan outlines.

## Recipe: physics seam test scene (headless)

The `PhysicsStack` built-in scenario validates the object physics seam
(`docs/roadmap/plans/physics-seam.md`). Two phases: a pure-seam Bepu benchmark (100/1k/10k
stacked boxes, ms per `Timestep`, loose settle bounds, run-to-run stability probe), then a
visual stack of 40 cars falling and settling through the game on the Bepu backend,
post-validated against loose scatter bounds. Exit codes: 0 pass, 1 setup error, 5 unmet bound.

```sh
CNC_GENERALS_PATH="/home/rmessinger/dev/Command and Conquer Generals" \
dotnet run --project src/Panopticon.Tools.TestHarness --no-build -- \
  --headless --built-in-scenario PhysicsStack
python3 scripts/annotate_capture_gif.py /tmp/panopticon_physics_stack \
  "/mnt/pit2/Network Storage/temp/physics_stack.gif" --labels
```

A capture profile selects the Bepu backend for a whole run via `"PhysicsBackend": "Bepu"`
(checked-in example: `capture-impulse-bepu.json`, the impulse car on Bepu for loose comparison
against the legacy `capture-impulse.json`; actor `"Z"` spawns height above ground for
falling/stacking scenes).

## Recipe: phase proof captures at PR setup (headless)

End-of-session rule: when a phase or card ships visually verifiable behavior, capture it from
the exact PR branch tip and put the artifacts in the viewer before opening or updating the PR.
Run from a detached worktree so the capture reflects the PR state, not the current checkout:

```sh
git worktree add /tmp/opencode/<phase-proof> <pr-branch-tip> --detach
cd /tmp/opencode/<phase-proof>
CNC_GENERALS_PATH="/home/rmessinger/dev/Command and Conquer Generals" \
EMPIRE_EARTH_II_PATH="/home/rmessinger/dev/Empire Earth II Gold" \
SHOGUN2_PATH="/mnt/pit2/Network Storage/Transfer/Shogun 2 Complete Edition" \
  dotnet run --project src/Panopticon.Tools.TestHarness -- \
  --headless --built-in-scenario <PhaseProofScenario>
git worktree remove --force /tmp/opencode/<phase-proof>
```

Verified example (C4h, commit of PR #134): `Ee2ParticleProof` writes nine 512 px PNGs (three
effects at 0.0/0.5/1.0 s) plus `validation_guide.md` into `ee2-particle-proof/`.
`Shogun2Proof` (WI-C12b-05) writes four 512 px PNGs plus `validation_guide.md` into
`shogun2-static-proof/`, with `SHOGUN2_PATH` set as in the environment list above. Deterministic
seed scope means reruns reproduce identical frames. Assemble one GIF per effect and share:

```sh
ffmpeg -y -framerate 1 -pattern_type glob -i 'ee2-particle-proof/fx_explosion_1-particle-*.png' \
  -vf "split[a][b];[a]palettegen[p];[b][p]paletteuse" out.gif
cp out.gif "/mnt/pit2/Network Storage/temp/c4h_<effect>.gif"
```

Verify before sharing: unique-color counts should grow across the 0000/0500/1000 frames, and
pixel diffs between consecutive frames should be non-trivial for evolving effects. Subtle
effects can be legitimate: `fx_muzzle_tank` diffs only 97-122 px because its puffs are small
next to the tank; the validation guide is the authority on expected magnitude.

## Camera framing contract for close-ups

Unit meshes render at any camera height once they are actually in view. The failure mode that
looks like "meshes draw as specks at close zoom" is the tactical camera's map constraint: when
the visible ground exceeds the map (far zoom), the constraint pins the look-at point to the
map centre, and `LookAt` calls are clamped against the constraint for the CURRENT height. So
aiming before changing the height lands the camera hundreds of units off target, off-screen
objects are frustum-culled, and nothing of the subject renders.

Working order (see `TacticalViewConstraintTests`):

```csharp
view.InitHeightForMap();
view.SetAngleAndPitchToDefault();
view.SnapHeightAboveGround(180f);   // height FIRST
view.LookAt(new Vector3(630, 600, 0)); // then aim
```

At height 180 a tank renders ~120px and an infantryman ~40px, large enough for unit-level GIFs
without upscaling. The terrain pass still has a separate hole: heights roughly 900-1500 render
fog gray instead of terrain (see `ValidationGroundCamera.MinimumSafeCameraHeight`); pick
framing heights outside that band.

A second cause of the same symptom was fixed in `GlobalShaderResourceData`: every render pass
shared one global constants buffer, so on Vulkan the forward pass drew with the shadow pass's
light-space matrix and the frame showed a map-wide view regardless of camera height. Each pass
now acquires its own buffer and resource set per frame (`AcquireSlot`, reset by `BeginFrame`
from `RenderPipeline.Execute`). If a "camera is ignored" symptom reappears, check that
`BeginFrame` is still being called once per frame.

## Recipe: ReplaySketch validation-ground editor (2D, no display)

```sh
CNC_GENERALS_PATH="/home/rmessinger/dev/Command and Conquer Generals" \
dotnet run --project src/Panopticon.Tools.ReplaySketch.Avalonia --no-build -- \
  --screenshot "/mnt/pit2/Network Storage/temp/vg_avalonia.png"
```

Renders the editor scene via SkiaSharp, headless; works on Linux. The current Avalonia front-end's screenshot mode (`REPLAYSKETCH_SCREENSHOT_PATH`, see
`src/Panopticon.Tools.ReplaySketch.Avalonia/AGENTS.md`) runs on Linux under Xvfb with software
GL (verified recipe below). The former MAUI front-end was removed.

```sh
setsid nohup Xvfb :99 -screen 0 1600x1000x24 -nolisten tcp >/dev/null 2>&1 &
DISPLAY=:99 LIBGL_ALWAYS_SOFTWARE=1 \
REPLAYSKETCH_SCREENSHOT_PATH=/tmp/shot.png REPLAYSKETCH_SCREENSHOT_TAB=model \
  dotnet run --project src/Panopticon.Tools.ReplaySketch.Avalonia --no-build
```

The Harness tab (`REPLAYSKETCH_SCREENSHOT_TAB=harness`) loads the sibling TestHarness catalog. Build TestHarness before the capture.

The Model tab (`REPLAYSKETCH_SCREENSHOT_TAB=model`) uses a deterministic fake session
(`ExternalModelScreenshotFixture`) and starts no TestHarness process, so its capture is
reproducible. Map-tab captures need `CNC_GENERALS_PATH` and a longer settle delay (8 s).

## Recipe: headless run-bundle results export (WI-A5-20)

Exports one frame of a recorded run bundle (WI-A5-09 layout: `run.json` + `state.bin` +
`events.json`) as `frame.png`, `chart.png`, and a self-contained `report.html` with both images
inlined plus metric-series and event tables. No window, no GPU, no install needed:

```sh
dotnet run --project src/Panopticon.Tools.ReplaySketch.Avalonia -- \
  --export-results /path/to/run.json --frame 17 --out /tmp/export
```

`--frame` clamps to the last recorded frame; the bundle argument also accepts the bundle
directory. Output is deterministic for identical input (fixed image sizes, invariant culture,
ordinal sorts).


## Recipe: offline terrain texture bake

```powershell
dotnet run --project src/Panopticon.Tools.TestHarness -- --headless --built-in-scenario TerrainTextureBake
```

CPU-only preprocessing of the installed game's declared terrain images. No graphics device is
created. Game lookup uses the normal harness configuration. Default output:
`%LOCALAPPDATA%\Panopticon\DerivedTerrain` on Windows, or the platform's local application-data
directory elsewhere. `PANOPTICON_TERRAIN_TEXTURE_PACK` selects another pack root for both baking
and rendering.

`--scenario vr-terrain-grazing.json` limits baking to the capture profile's map and required
array size. A profile file, another embedded profile, or an installation-relative `.map` path
can select another map. Omit `--scenario` to prepare all available declared terrain sources and
their array-size variants.

Outputs: immutable source-hashed mip packs and a uniquely named bake report. Repeated runs reuse
validated packs. Missing source images are listed in the report; corrupt existing outputs are
preserved and require a different root or explicit operator repair. Original game files are
never overwritten. Derived game content is local data, not repository content.

Enhanced loads matching prebuilt levels during map load; Legacy uses the original generation
path. Missing or stale packs fall back with a warning. A session restart is required after
baking or changing terrain-data selection. Algorithm and integrity details:
[G7 offline terrain texture packs](roadmap/implementation/track-g-g7-texture-filtering.md#offline-terrain-texture-packs).

## Recipe: terrain zoom temporal comparison

```powershell
$env:TESTHARNESS_TERRAIN_ZOOM_OUTPUT_DIR = "$env:LOCALAPPDATA\Temp\opencode\terrain-zoom"
dotnet run --project src/Panopticon.Tools.TestHarness -- --headless --built-in-scenario TerrainZoomProof
```

Requires a Generals installation, baked terrain data, and an offscreen-capable graphics backend. The normal harness
installation and renderer settings apply; `TestHarness.json` is not modified. The output variable
is optional. Every invocation creates a unique evidence directory beneath it.

Default profile: `vr-terrain-grazing.json`. `--scenario vr-terrain-default.json` checks the normal
tactical pitch. A file profile can select another map or viewpoint; it must use an explicit camera
without actors, commands or expectations. The proof overrides duration, stride, height, HUD and
output directory to retain the same controlled zoom sequence.

Run comparisons sequentially. Concurrent harness processes can collide on `panopticon.log` in
the shared temporary directory; separate `TEMP`/`TMP` directories isolate that log on Windows.

The proof captures 33 matching grazing-angle views, zooming from height 260 to 520 and back.
All runs use Enhanced shading, MSAA and the original shader sampling. The 4x control and 16x
baseline use original texture data. The 16x candidate loads baked terrain levels. A fourth
sequence uses the original-data 16x baseline at twice the viewport dimensions and is box-downsampled.
Logic is paused after settling; the fixed render clock keeps presentation timing matched.

Outputs: four raw PNG sequences, `reference-downsampled/`, schema-3 `report.json`, and
`validation_guide.md`. Inspect matching frames and playback, especially the measured normalized
rectangle `(0.4, 0.7, 0.25, 0.18)` for the grazing profile, or `(0.4, 0.82, 0.25, 0.14)` for
`vr-terrain-default`. The latter excludes the railroad at near zoom. Non-terrain content invalidates a
terrain-only interpretation. Original frames remain available for checking masks and seams.

Metric: RMS of the change in native-minus-reference luminance error between adjacent frames,
divided by two. Reference subtraction removes expected camera-induced image change. This is a
screen-space sampling-error proxy, not world-space reprojection or proof of zero shimmer.
Sharpness accompanies each pair to expose blur tradeoffs. The 2x reference is not perfect ground
truth.

Exit codes: 0 when baked-data 16x mean temporal error is at most `baseline16x * 1.05 + 0.00001`,
with complete baked-data coverage; 1 for setup errors, missing baked levels, or device fallbacks;
2 for a temporal-error increase beyond that
regression tolerance. No golden store or simulation baseline is changed.

## Recipe: pixel-diff A/B verification

When a visual change must be verified without a human, capture two runs that differ only in the
change (for example an env-gated disable flag), then diff the same frame numbers:

```python
from PIL import Image
a = Image.open("tracer_on/capture_0100.png").convert("RGB")
b = Image.open("tracer_off/capture_0100.png").convert("RGB")
pa, pb = a.load(), b.load()
diff = [(x, y) for y in range(a.height) for x in range(a.width)
        if max(abs(pa[x,y][0]-pb[x,y][0]), abs(pa[x,y][1]-pb[x,y][1]), abs(pa[x,y][2]-pb[x,y][2])) > 30]
```

Runs are near-deterministic, so the diff isolates exactly the change's pixels. Brighter-in-enabled
counts confirm additive effects (tracers, muzzle flashes).

Caveat (measured on alpine assault): full-frame pixel identity does not hold between runs of the
same binary on maps with ambient effects; two same-binary runs differ by 300k-550k pixels per
frame (ambient particles, water shimmer). For behavior-level A/B verification compare manifest
trajectories instead (bit-identical when the simulation is unchanged); reserve pixel diffs for
controlled scenes without ambient effects.

Generated-building proofs gate frame changes on building surfaces by rasterizing mesh triangles
with the shot camera; segment variants 0 to 3 are walls, and 4 to 7 are roofs. Surface classes are
eroded by 2 pixels before luminance statistics, and scrolling water is excluded from change counts.
`test/Panopticon.Simulation.Tests/Tools/GeoImport/SedanBuildingTexturesProofFlow.cs` and
`SedanBuildingTexturesProofSurfaces.cs` are the reference implementation. Diagnostic frames
`<shot>-surface-classes.png` and `<shot>-gate-masks.png` show surface classes and gated pixels.

Frame medians are stable inside one process and move between processes, so generated-package load
and frame comparisons use paired, interleaved loads. One `Game` loads baseline and target packages
in turn for four alternations, swapping order on odd alternations. `test/Panopticon.Simulation.Tests/Tools/GeoImport/BuildingKitLoadMeasure.cs`
samples one package per process, including static sizes, package reads, load time, GPU and managed
memory, and two cameras. `scripts/r6-g1-building-kit/measure_load_impact.py` repeats samples in
fresh processes, rotates package order, and aggregates medians and spread into
`receipts/load-impact.json`. The Vulkan memory manager counter behind the GPU figures does not
decrease when chunked sub-allocations are freed, so GPU memory is read only from fresh-process
single samples, never from paired samples.

## Recipe: NavigationDeadlock case captures (WI-N6 GIF record)

The `NavigationDeadlock` scenario captures per-case frame sequences for
`scripts/annotate_capture_gif.py`, reusing the RoutingChoke capture path (Panel.EnsureFrame,
fixed render timestep, hidden Particles bucket, popped Scene2D windows, manifest with unit
actors and the navigation overlay). Knobs: `--n6-capture-dir <dir>` writes one subdirectory
per case (cleared first), `--n6-capture-stride <n>` sets the frame stride (default 30; a final
frame is always captured). Behavior flags combine freely, for example
`--n6-blocked-resolution true --n6-validate-offsets true` reproduces the N8 group behavior.
Captures of merged groups build from their branch tips with the same support; when the harness
config conflicts on cherry-pick, re-apply the two `NavigationDeadlockCapture*` knobs by hand.
Annotate with `python3 scripts/annotate_capture_gif.py <capture-dir> <out.gif> --navigation
--annotated-dir <frames-dir>`.

## Recipe: WorldBuilder package edit capture (headless)

WI-H6-02 extended WorldBuilder headless capture with package addressing and a scripted
edit / save / reload workflow. `CNC_GENERALS_PATH` is required.

```sh
# Convert a corpus map to an H3 package (absolute input path required).
dotnet run --project src/Panopticon.Tools.H5Migrate --no-build -- \
  convert-map --input "/path/to/Generals/maps/deepdivide/deepdivide.map" \
  --out /tmp/opencode/h6-02/deepdivide-pkg

# Legacy single-shot form: <mapPath> may be a legacy .map (archive-capable, unchanged)
# or an H3 package directory containing manifest.json.
CNC_GENERALS_PATH="/path/to/Generals" dotnet run \
  --project src/Panopticon.Tools.WorldBuilder.Avalonia --no-build -- \
  --screenshot out.png /tmp/opencode/h6-02/deepdivide-pkg

# Full workflow: before-edit / after-edit / after-reload stills plus 6 ordered real
# frames per stage under frames/<stage>/.
CNC_GENERALS_PATH="/path/to/Generals" dotnet run \
  --project src/Panopticon.Tools.WorldBuilder.Avalonia --no-build -- \
  --screenshot /tmp/opencode/h6-02/deepdivide-pkg --wb-workflow /tmp/opencode/h6-02/capture
```

Workflow stages: open the package through `EditorMap.OpenPackage`, render it through the
runtime's directory-package load branch (`Game.LoadMap` accepts a package directory with
`manifest.json`), apply one `HeightBrushTool` mound stroke and one `PlaceObjectTool`
placement plus a companion edit through the editor's public edit surface, save through the
package save path, reopen, and render after-edit and after-reload stages from the saved
package. The workflow prints a `Reload equality:` line and exits non-zero on mismatch or a
conversion diagnostic. GIF assembly orders the three stage directories chronologically:

```sh
ffmpeg -y -framerate 2 -pattern_type glob -i 'ordered/*.png' \
  -vf "split[a][b];[a]palettegen[p];[b][p]paletteuse" out.gif
```

Limitations found by this recipe:

- Rendering the live edited editor state by materializing it to a legacy `.map`
  (`MapFile.WriteTo`) fails on Generals maps with polygon triggers:
  `PolygonTrigger.WriteTo` writes `LayerName` and the water/river fields unconditionally,
  while `PolygonTrigger.Parse` gates them on asset version 4/2/3. Re-serialized bytes
  misalign on read and the next parse fails in `ReadPoint3D`. The workflow therefore
  renders the saved package instead; all after stills come from the runtime package
  branch. The asymmetry is Simulation-side (`src/Panopticon.Simulation`).
- `HeightBrushTool` strokes cannot be undone: `OnPointerUp` calls `HeightMapEdit.Capture`
  with a no-op action after the stroke already applied, so the pushed edit's before and
  after patches are identical. Discovered by a WI-H6-02 round-trip test; the test was
  dropped and the defect is reported rather than encoded.
- The package save rejects edits that push an elevation outside the 0..255 representable
  range with a named `height-representable` diagnostic. Re-running the workflow on an
  already-edited package can therefore exceed the range; convert a fresh package for a
  repeat run.

## Recipe: WorldBuilder import command capture (Xvfb self-capture)

`--wb-import-capture <outputDirectory> <manifestPath>` drives the real File > Import
Geospatial Map command through the real Avalonia windows and controls: it imports the
synthetic manifest, captures progress per stage, previews (a headless 2D terrain and
imagery overview of the candidate, `GeospatialImportOverview`) and accepts, discards,
declines the real unsaved-changes prompt, cancels mid-run, and runs a failing import,
writing PNG frames for every stage plus state files and a native menu text dump. Requires
`CNC_GENERALS_PATH` (the terrain texture catalog comes from the install).

```sh
# 1. Xvfb display large enough for the 1600x900 main window.
setsid nohup Xvfb :104 -screen 0 1920x1080x24 -nolisten tcp >/dev/null 2>&1 &

# 2. Materialize the synthetic import project (FixtureExport_WhenRequested is a no-op
#    unless WB_IMPORT_FIXTURE_OUTPUT is set).
WB_IMPORT_FIXTURE_OUTPUT=/tmp/opencode/r4-g3/fixture \
CNC_GENERALS_PATH="/home/rmessinger/dev/Command and Conquer Generals" \
  dotnet test test/Panopticon.Tools.WorldBuilder.GeospatialImport.Tests/Panopticon.Tools.WorldBuilder.GeospatialImport.Tests.csproj \
  --filter "FullyQualifiedName~ExportFixture_WhenRequested"

# 3. Run the capture; prints "Capture complete:" and exits 0 on success.
DISPLAY=:104 CNC_GENERALS_PATH="/home/rmessinger/dev/Command and Conquer Generals" \
  dotnet run --project src/Panopticon.Tools.WorldBuilder.Avalonia --no-build -- \
  --wb-import-capture /tmp/opencode/r4-g3/capture /tmp/opencode/r4-g3/fixture/manifest.json
```

Output layout: `menu.txt` (native menu headers), `textures.json` (the plaza material
binding the capture imports with), `frames/<scenario>/*.png` for initial, progress,
progress-decline, preview, preview-decline, accepted, discard, prompt, declined,
cancel-progress, cancelled, and error, a `<scenario>/state.txt` next to the frames for
accepted, discard, declined, cancelled, and error, and
`capture-manifest.txt` listing every produced file with its pixel size. The report
scenarios also capture `frames/report-empty/window.png` (the modeless Import Report
window's explicit empty state), `frames/report/window.png` (the accepted import's report),
`frames/report/window-lower.png` (the same window scrolled to the Limitations and
control-point sections), `frames/report-reloaded-retained/window.png` (the overlap
import's retained report after File > Reload Saved Package, with the historical note),
`frames/report-reopened-same-path/window.png` (the empty state after an ordinary open of
the same saved package clears the report) and `frames/report-reopened-unrelated/window.png`
(the empty state after an ordinary open of an unrelated package, imported and saved on
disk without ever becoming the active document) with `report/state.txt`,
`report-reloaded-retained/state.txt`, `report-reopened-same-path/state.txt`, and
`report-reopened-unrelated/state.txt` summaries, and `frames/report-reload-stale/main.png` with
`report-reload-stale/state.txt` plus `frames/report-reload-stale/report.png` (the newer
report shown after the stale completion): a reload intent planned on the retained report is
completed after a newer import, ends stale, and leaves the newer map, its report and its
status untouched.
The positioned-diagnostic scenarios capture `frames/report-positioned/window.png` (a selected
diagnostics row with a map position and the enabled Center viewport button),
`frames/report-center/unsaved-main.png` (the honest no-scene status for an unsaved
document), and `frames/report-center/before.png` and `frames/report-center/after.png` (the
camera move) with `report-center/state.txt` summaries. The camera move is captured after
Save As Package reloads the viewport on the same document instance, so the report stays
bound while the 3D scene exists, and the camera-move frames are the renderer's rendered
output because the viewport's animation loop does not run under Xvfb. The overlap manifest
(the plaza passability rule listed twice) is the synthetic project's real stable-ID
diagnostic source: the converter's documented overlapping-mappings case emits `GEO-PKG-008`
for the plaza stable ID, which the report resolves to the retained plaza feature position.
An import that ends
in an unexpected cancelled or failed outcome is captured under `frames/outcome*/` and fails
the run. A failure writes `capture-error.txt` and exits non-zero. GIF assembly orders the
scenario directories chronologically with the shared palette pass:

```sh
ffmpeg -y -framerate 2 -pattern_type glob -i 'ordered/*.png' \
  -vf "split[a][b];[a]palettegen[p];[b][p]paletteuse" out.gif
```

Limitations found by this recipe:

- The native menu bar is not rendered inside the X11 window under Xvfb, so the File menu is
  evidenced by `menu.txt`.
- Progress frames are captured per stage start, not on a fixed clock.
- The pre-accept preview is the 2D terrain and imagery overview of the candidate, not a
  3D render.
- The main window renders its toolbar, work area, and bottom status bar in the capture;
  the 3D viewport area stays blank because the candidate is unsaved, and the editor's 3D
  preview refuses any unsaved document until Save As Package (pre-existing
  `GameViewportRenderer` rule: only maps inside the game installation or validated
  packages on disk are admitted). Dialog frames (fixed size) are unaffected.
- The viewport animation loop does not run under Xvfb, so the capture initializes the main
  renderer and renders its frames directly; a frozen frame version ends a wait after a
  grace period instead of hanging the capture.

## Recipe: WorldBuilder import round-trip capture (Xvfb self-capture)

`--wb-import-roundtrip <outputDirectory> <manifestPath>` drives the user-visible R4 round-trip
proof on one imported document through the real windows and controls: the real File > Import
Geospatial Map dialog and acceptance, a first Save As Package whose scene load stays on the same
document instance, a height stroke and a placed ranger injected as real routed pointer events on
the viewport control, edit-only Undo and Redo, a second save of the same instance, File > Reload
Saved Package, fixed-step play, waypoint identity on the edited final package, and a cancelled
import checked for byte identity against the open document. A resave block after the package
identity step reopens the saved package ordinarily through Open Package (no report attaches, the
undo history starts fresh), strokes the terrain at a second site, saves in place, reopens
ordinarily a second time, strokes a third site, saves the document as the `resaved-package`
package, then opens that package ordinarily and saves in place with a byte-identical result.
Requires `CNC_GENERALS_PATH` and an
Xvfb display, and the synthetic import fixture from the recipe above.

```sh
# 1. Xvfb display large enough for the 1600x900 main window.
setsid nohup Xvfb :104 -screen 0 1920x1080x24 -nolisten tcp >/dev/null 2>&1 &

# 2. Materialize the synthetic import project (the capture writes textures.json
#    into its output directory).
WB_IMPORT_FIXTURE_OUTPUT=/tmp/opencode/r4-g5/fixture \
CNC_GENERALS_PATH="/home/rmessinger/dev/Command and Conquer Generals" \
  dotnet test test/Panopticon.Tools.WorldBuilder.GeospatialImport.Tests/Panopticon.Tools.WorldBuilder.GeospatialImport.Tests.csproj \
  --filter "FullyQualifiedName~ExportFixture_WhenRequested"

# 3. Run the capture; prints "Capture complete:" and exits 0 on success.
DISPLAY=:104 CNC_GENERALS_PATH="/home/rmessinger/dev/Command and Conquer Generals" \
  dotnet run --project src/Panopticon.Tools.WorldBuilder.Avalonia --no-build -- \
  --wb-import-roundtrip /tmp/opencode/r4-g5/roundtrip /tmp/opencode/r4-g5/fixture/manifest.json
```

Output layout: window captures per stage under `frames/<step>/` (initial, imported, first save,
edit site before and after each edit, undo, redo, second save, reopened, play, cancel, resave,
resave elsewhere), a
`<step>/state.txt` per step, with the resave block writing `roundtrip-resave`,
`roundtrip-resave-elsewhere`, and `roundtrip-resave-idempotent` and its renderer frames under
`roundtrip-resave/` and `roundtrip-resave-elsewhere/`, a frame ledger under
`roundtrip-frames/state.txt` listing every
renderer frame so a reviewer can see which frames are distinct, and `capture-manifest.txt` with
every produced file. The renderer frames are 1280x800 renderer textures captured to PNG. The
closer site framing goes through the renderer's existing scroll input, wheel notches at the viewport
centre; the editor offers no camera pitch control, so the default pitch stays. A failure writes
`capture-error.txt` and exits non-zero.

## Recipe: WorldBuilder import round-trip workflow (headless)

`--screenshot <manifest.json> --wb-import-workflow <outputDirectory> [--textures <textures.json>]`
is the console twin of the capture above: it imports the manifest, saves the setup package,
applies the same scripted tool edits with explicit world positions on the imported document,
saves that instance again, and reopens the saved package, all without a window or display.
Stills: `before-edit`, `after-edit`, `after-reload` and `after-reload-site` (the reopened
document at the default framing, then at the mound-and-ranger camera site), each with six
ordered frames under `frames/<stage>/`, plus a `frames/play/` sequence sampling fixed-step
logic every thirtieth frame. Every check lands in `workflow-report.txt` as OK or MISMATCH
alongside measurements and the produced file list. Exit 0 when every check is OK, 2 on a
mismatch, 1 on an import diagnostic. `--textures` supplies the texture binding for the import;
the capture recipes write a usable `textures.json`.

```sh
CNC_GENERALS_PATH="/home/rmessinger/dev/Command and Conquer Generals" \
  dotnet run --project src/Panopticon.Tools.WorldBuilder.Avalonia --no-build -- \
  --screenshot /tmp/opencode/r4-g5/fixture/manifest.json \
  --wb-import-workflow /tmp/opencode/r4-g5/workflow \
  --textures /tmp/opencode/r4-g5/capture/textures.json
```

Limitations that matter for a capture in both round-trip recipes:

- Placed objects are visible in the 3D preview only after a reopen: the preview renders the
  saved package's scene, and an unsaved document has no 3D scene at all (the brush ignores a
  pointer event without a picked terrain point). Both recipes therefore show the ranger from
  the reopened document on, not at edit time.
- The dialog's default texture map does not bind the fixture's paved palette (`GEO-PKG-016`),
  so both recipes take a textures file: the capture writes one into its output directory, and
  the workflow accepts `--textures`.

## Recipe: generated bridge deck-end capture (headless, reliable)

Scene facts that mislead captures of a generated bridge (level deck, graded corridor):

- Four towers stand at the deck corners, taller than a vehicle. A side-on or wall-side low
  camera is blocked at a deck end when the vehicle runs nearer that wall. Views that stay clear
  through a deck end: behind-left and ahead-left, low, three-quarter (eye `(-48, -58, 17)` look
  `(0, 2, -3)`; eye `(-62, 70, 24)` look `(0, 3, -3)`, relative to the vehicle translation).
- Deck ends are nearly straight across with slanted outer corners. The asphalt/grass edge
  crosses under the vehicle straight, so far-side wheels reach it at the same frames as
  near-side wheels.
- The approach terrain is graded flush with the deck and the deck model's end triangles lie in
  the same plane. The forward pass compares less-or-equal, so terrain shows through those
  near-coincident surfaces as small grass-coloured specks within a few units of each deck end at
  close range. Display only: the deck stays the contact surface and wheel gates hold.
  `src/Veldrid` has no depth bias or polygon offset in any pipeline state, so no render-only fix
  exists without extending it.

Vehicle setup:

- `GameObjects.CreateObject` plus `SetTranslation` sets no facing. An unordered vehicle stands
  across the roadway; an ordered one turns over its first 60 logic frames and can run about 15
  units off the order line. Record heading per frame.
- For standing stills place the vehicle by the surface it stands on: the larger of terrain
  height and `TerrainLogic.GetGeneratedBridgeSurfaceHeight(x, y)`. Raw ground height at
  mid-span is the gorge floor.
- Create one vehicle and move it. One vehicle per position accumulates overlapping vehicles.

Capture discipline:

- One traversal, several camera rigs rendered at the same logic frame after a single
  `game.Update`; 960x600; 20 centiseconds per GIF frame (about 50 MB per 147 frames).
- Dense frames inside every window under judgement (every second logic frame), sparse
  elsewhere, and never a trimmed departure.
- A manifest per run: source binding (repository path, HEAD, `git diff HEAD | sha256sum`,
  capture test SHA-256), boundaries computed from the recorded trace, per-frame tyre extremes,
  file hashes.
- Judge occlusion by whether a wheel bottom or the edge is hidden, not by image overlap: a tower
  behind the vehicle overlaps it without hiding anything.

Test filters:

- Three tests publish into the shared viewer and must never run in a routine suite:
  `DozerCrossing_CaptureTwoAngles_TraceAndGifFrames`,
  `BridgePackage_BridgesRenderAtEndpoints_AreAbsentWithoutRules`,
  `RoadBearingSedanPayload_PaintsCorridors_ConvertsAndLoadsWithVisibleCorridors`. Exclude them
  by name.
- In `dotnet test --filter` AND binds before OR: write
  `Category!=Interactive&(FullyQualifiedName~A|FullyQualifiedName~B)`, or the category clause
  applies to `A` only.

## Recipe: wheel-roll GIF evidence (headless, reliable)

`GeneratedPackageBridgeTraversalTests.DozerWheelRoll_CaptureOneTickPerFrame_GroundAndBridge`
renders one frame per logic tick on raw ground and on the bridge deck above the gorge, and
writes unedited PNG frames, a radians trace per window, and one GIF per window. It publishes
nothing. Set `PANOPTICON_WHEEL_ROLL_CAPTURE_DIR` to keep the capture; without it the capture
lands under the scratch root in the temp directory.

- Real-time playback: GIF delays cycle 3, 3, 4 centiseconds, 33.3 ms on average, one tick at
  30 Hz.
- Judge rotation by the five hub lug nuts (72 degrees apart). At the engine roll rate the dozer
  tire turns 0.2 rad (11.5 degrees) per tick, below the 36 degree half-period, so the nuts
  cannot alias. The tread lugs (16 around, 22.5 degrees apart) alias at 30 Hz and can appear to
  creep backward while the hubs roll forward.
- The capture faces the vehicle with `SetOrientation` before the move order (see Vehicle setup
  above) so the wheels stay square to the camera.
- The test takes about 30 seconds and writes about 45 MB; exclude it by name from routine full
  runs when that matters.

## Recipe: Rise of Nations BHA proof (C14c, headless)

Scenario: `RonBhaProof` (`src/Panopticon.Tools.TestHarness/RonBhaProofScenario.cs`). It imports three installed clips through the C14 importers and writes frame sequences and GIFs. Measured results and limitations: [C14 deep dive, section 2.8](roadmap/deep-dives/c14-rise-of-nations-models.md#28-c14c-proof-and-hoplite-neck-evidence).

| Variable | Value | Role |
|---|---|---|
| `RON_PATH` | Rise of Nations install root | Required. Read-only source through `DiskFileSystem` |
| `CNC_GENERALS_PATH` | Generals install | Rendering host only. No Generals Ranger is loaded or drawn |
| `RON_BHA_NECK_VISUAL` | Any non-empty value | Optional. Adds the neck diagnostic (below). Unset leaves the proof output unchanged |

`ffmpeg` must be on `PATH`. Without it, frames and `hashes.txt` are still written, no GIF is written, and the run exits 5.

Launch, from the directory that should contain `artifacts/`:

```sh
RON_PATH="/mnt/pit2/Network Storage/Transfer/Rise of Nations" \
CNC_GENERALS_PATH="/home/rmessinger/dev/Command and Conquer Generals" \
  dotnet run --project src/Panopticon.Tools.TestHarness -- \
  --headless --built-in-scenario RonBhaProof
```

Diagnostic: prefix `RON_BHA_NECK_VISUAL=1` to the same command.

Output, relative to the working directory:

```text
artifacts/proofs/ron-bha-proof/ron-c14c-<yyyyMMddTHHmmssfff>/
  frames/<clip>-NNN.png     sampled frames, 1024 x 1024
  <clip>.gif                written only for clips that pass every check
  hashes.txt                SHA-256 of frames and GIFs, relative paths
  validation_guide.md       per-clip checks, camera, scale, and warm-up handling
  neck-visual/              diagnostic only
```

Exit codes: 0 every clip captured and every GIF written; 1 setup error (`RON_PATH` unset or missing, run directory exists, unit catalog failure); 5 a clip failed a check or a GIF was not written. Neck-diagnostic failures are counted in a log line and do not change the exit code.

Run directories are never reused: an existing one causes exit 1. The scenario deletes nothing inside a run directory. Each run's `validation_guide.md` states how warm-up and repeat-render images are handled. That file is authoritative for the run.

Determinism: `hashes.txt` uses relative paths and contains no run-specific text. Compare two runs with:

```sh
diff <runA>/hashes.txt <runB>/hashes.txt
```

Empty output means every listed frame and GIF is byte-identical. Results for a measured pair of runs: deep dive section 2.8.

GIFs: the scenario encodes each clip from `frames/<clip>-*.png` at 12 fps with ffmpeg's `palettegen` and `paletteuse` filter, inside the run directory. At 12 fps each frame lasts 83.3 ms, but GIF delays are whole centiseconds, so individual delays read 80 or 90 ms.

Visibility: this recipe publishes nothing. Copy files to the shared viewer only after review, following [Sharing with the user](#sharing-with-the-user) and the [publication acceptance checklist](#publication-acceptance-checklist).

### Neck diagnostic (`RON_BHA_NECK_VISUAL`)

The diagnostic adds `neck-visual/` to the run directory. It holds:

- bind pose and `CHAR_WALK` frames 004 to 007 on blue and white backgrounds, with a proof-camera subset;
- a double-sided variant of the same poses (cloned import, `DoubleSided = true`). This is diagnostic only; the shipped import keeps the single-sided opaque policy;
- side-by-side `pairs/` of the captured pixels, with no resampling;
- `pose-evidence/` text dumps of bone transforms and deformed vertices at each capture time;
- `metrics.txt` with coverage, enclosed-background pixels, pixel differences, and SHA-256 per file.

The presentation yaw is -60 degrees about Z. The diagnostic changes no geometry, scale, texture, or alpha policy. The proof-camera bind capture is refused, not cropped, when the bind pose does not fit that camera. Warm-up and repeat images are described in `neck-visual/validation_guide.md`.

Limit: the diagnostic images show dependence on pose and sidedness only. They do not establish source-geometry causality on their own.

## Recipe: generated road bend junction capture (headless)

- `SedanRoadEndsCaptureTests` renders one package per run from `PANOPTICON_ROAD_ENDS_SHOTS`. Each shot may set `angle`, the camera yaw in radians, applied after the default angle and pitch. The default yaw is blocked by trees at most Sedan dirt bends; select a yaw with a clear junction view.
- A junction directly under the camera shows no parallax. To capture a height step between adjoining rows, place the look-at a few metres along the lower piece; 5 m worked. Capture straight down at 60 game units and one oblique view at 120.
- Frames at the 1x dirt bend are dark, with mean luma about 35 of 255, because the bank is shadowed. Gamma-0.45 copies aid review; retain raw frames as the record.
- The capture uses `Category=Interactive` and writes local output only.

## Recipe: SageW3dProof BFME-family captures (C8b, headless)

Scenario: `SageW3dProof` (`src/Panopticon.Tools.TestHarness/SageW3dProofScenario.cs`). It imports the proof models from installed BFME, BFME2, and Rise of the Witch-king archives and captures each one in bind pose, then two scale comparisons per game where BFME-family models are scaled by `BfmeFamilyScale.ToGeneralsUnits` 0.6834 (see [Scale beside other games (C8d)](roadmap/deep-dives/c8-sage-family-w3d.md#scale-beside-other-games-c8d)). Measured results, known limitations, and evidence: [C8 deep dive, section 5](roadmap/deep-dives/c8-sage-family-w3d.md#proof-results-c8b).

| Variable | Value | Role |
|---|---|---|
| `CNC_GENERALS_PATH` | Generals install | Required. Rendering host and the Generals Ranger (`AIRNGR_SKN`) scale reference |
| `BFME_PATH` | BFME install root | Optional. Unset skips BFME |
| `BFME2_PATH` | BFME2 install root | Optional. Unset skips BFME2 |
| `BFME2_ROTWK_PATH` | Rise of the Witch-king install root | Optional. Unset skips RotWK. RotWK is layered over BFME2 |

The installs are read only. Warm-up and measurement images go to the system temporary directory.

```sh
BFME_PATH="/path/to/Battle for Middle-earth" \
BFME2_PATH="/path/to/Battle for Middle-earth II" \
BFME2_ROTWK_PATH="/path/to/Rise of the Witch-king" \
CNC_GENERALS_PATH="/home/rmessinger/dev/Command and Conquer Generals" \
  dotnet run --project src/Panopticon.Tools.TestHarness -- \
  --headless --built-in-scenario SageW3dProof
```

Output, relative to the working directory:

```text
artifacts/proofs/sage-w3d-proof/
  <game>-<model>-<view>.png     one capture per model and view, 512 x 512
  <game>-scale-front.png        one scale comparison per game, with the Generals Ranger
  <game>-scale-close-front.png  gumaarms_skn and the Generals Ranger, BFME-family model scaled by 0.6834
  sage-w3d-proof-report.txt     heights, ratios, unit checks, texture bindings, pass or fail per check
```

Each run overwrites these files. Copy the directory away before another run.

Exit codes: 0 every check passed; 1 setup error (no BFME-family variable set, or a set variable does not resolve to an install); 3 the Generals Ranger is missing from the asset store; 5 a check failed, a texture was unresolved, or a game aborted.

Determinism: two runs must produce byte-identical files. Compare them with `diff -r <runA> <runB>`; empty output means identical.

Publishing: copy a reviewed capture to `/mnt/pit2/Network Storage/temp/` as `c8b-<stamp>-<file name>`, where `<stamp>` is the run's `yyyyMMdd-HHmmss`. Follow [Sharing with the user](#sharing-with-the-user) and the [publication acceptance checklist](#publication-acceptance-checklist). This recipe publishes nothing itself.

Stamps for C8b evidence:

- `20261228-131442`: valid. Two byte-identical runs.
- `20261228-120047`: superseded, kept in place. The proof installer's loader skipped sRGB decoding of colour textures.
- `20261228-124020`: superseded, kept in place. Simple meshes were mirrored in V and normal maps were decoded as sRGB. Fixed under OP #565.

Stamps for C8d scale evidence (OP #1353): publish the three `<game>-scale-front.png`, the three `<game>-scale-close-front.png` and the report as `c8d-<stamp>-<game>-<name>.png` and `c8d-<stamp>-report.txt`. `20261229-212636` is valid: two byte-identical runs, model-alone and animated captures unchanged from the C8b and C8c stamps.

### Animated captures (C8c)

The same scenario then captures six clips into `artifacts/proofs/sage-w3d-proof/animated/`: one frame directory and one GIF per clip and view, and the first, middle, and last three-quarter stills. A missing bone target, a failed silhouette check, or a frame difference between the two passes gives exit code 5. GIFs need `ffmpeg`. Publish with the prefix `c8c-<stamp>-`, frames under `frames/c8c-<stamp>/`. Results: [C8 deep dive, section 5](roadmap/deep-dives/c8-sage-family-w3d.md#proof-results-c8c).

Stamp `20261228-145330` is valid: two byte-identical runs.

## History

Past session transcripts are stored in `~/.local/share/opencode/opencode.db` (SQLite, `part`
table); mining them for `xvfb`/`ffmpeg`/`pit2` commands recovers prior solutions.
