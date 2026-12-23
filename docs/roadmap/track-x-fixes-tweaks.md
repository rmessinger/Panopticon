# Track X: Miscellaneous Fixes and Tweaks

> Part of the [roadmap](README.md).
> Audience: human.

Open-ended queue for bounded fixes and presentation tweaks. Each phase has its own milestone and dependencies; the track has no terminal completion milestone. New entries receive the next unused phase number. Work already owned by another track stays there.

## Phases

| Phase | Goal | Milestone | Status | Depends on |
|---|---|---|---|---|
| X1. Imported-unit hit feedback | Bind explicit target-side damage effects and improve the mixed-source duel capture. | Rebel hits produce visible effects on the tank's Rebel-facing surface; a labeled, uncropped capture shows target impacts and damage on both units, with unchanged combat results. | Done | H2a, P9 |
| X2. Capacity-probe graphics resource fixes | Bound upload temporaries and reduce measured combat FX/model recreation. | Repeated uploads have bounded temporary ownership; a measured recreation owner reuses compatible resources with lifecycle tests, before/after memory and frame-time evidence, and preserved visuals. | Done | M1 |
| X3. Cursor modernization | Ship modernized in-repo cursor art and standard RTS hover-context mapping as the default under `Enhanced`, with original Generals art and mapping preserved under `Legacy`. | Under `Enhanced`, in-repo modernized art and RTS hover-context cursors load sharp at multiple sizes; under `Legacy`, the original art and mapping are unchanged. The recorded WI-X3-01 contact sheet, GIF at 1x and 2x, and loader assessment remain the evaluation evidence. | Done | none |
| X4. ReplaySketch TabControl shell | Replace the hand-built tab strip in the ReplaySketch `MainWindow` with an Avalonia `TabControl`. | All five tabs switch through one `TabControl` with their selection side effects and screenshot mode intact; the Model-after-Harness stacked-frame bug is gone, and captures of every tab show unchanged content. | Not started | — |
| X5. Render culling dispatch | Stop per-pass frustum culling from paying thread-pool dispatch for small or cheap work. | A CPU-sampling profile of the windowed capacity probe attributes per-pass culling cost; culling runs serially below a measured item threshold and in processor-sized chunks above it, with identical visible lists and before/after `shadowPass`/`forwardPass` medians recorded. | Not started | M1 |
| X6. AIUpdate navigation extraction | Move navigation logic out of `AIUpdate` into its own per-unit class. | `AIUpdate` delegates path requests, route application, blocked-movement, and give-way logic to a `UnitNavigation` class that does not reference `AIUpdate`; saves, determinism baselines, and the `NavigationDeadlock` report are unchanged. | Done | N11 |
| X7. Types subfolder organization | Group non-logic types (enums, data records, constants) into `Types/` subfolders in their domains. | Each domain with at least 3 qualifying files has a `Types/` subfolder; moves are pure renames with unchanged namespaces, and build, format, and determinism baselines are unchanged. | Not started | — |

## Phase resources

| Phase | Design | Diagrams | Cards |
|---|---|---|---|
| X1 | [Hit feedback](deep-dives/x1-imported-unit-hit-feedback.md) | [Architecture](deep-dives/x1-imported-unit-hit-feedback.md#architecture-diagrams) | [WI-X1-01..07](implementation/track-x-x1-hit-feedback.md) |
| X2 | [Capacity-probe fixes](implementation/track-x-x2-capacity-probe-fixes.md) | [Upload lifecycle](https://projects.reid-corp.com/work_packages/949); [projectile reuse diagrams](implementation/track-x-x2-capacity-probe-fixes.md#x2-02-design) | [WI-X2-01..02](implementation/track-x-x2-capacity-probe-fixes.md) |
| X3 | [Cursor modernization](implementation/track-x-x3-cursor-modernization.md) | [Loader diagrams](implementation/track-x-x3-cursor-modernization.md#loader-architecture-diagrams) | [WI-X3-01](implementation/track-x-x3-cursor-modernization.md) |
| X4 | [TabControl shell](implementation/track-x-x4-replaysketch-tabcontrol.md) | [Architecture](implementation/track-x-x4-replaysketch-tabcontrol.md#architecture-diagrams) | [WI-X4-01](implementation/track-x-x4-replaysketch-tabcontrol.md) |
| X5 | [Culling dispatch](implementation/track-x-x5-render-culling-dispatch.md) | [Architecture](implementation/track-x-x5-render-culling-dispatch.md#architecture-diagrams) | [WI-X5-01](implementation/track-x-x5-render-culling-dispatch.md) |
| X6 | [Navigation extraction](implementation/track-x-x6-aiupdate-navigation-extraction.md) | [Architecture](implementation/track-x-x6-aiupdate-navigation-extraction.md#architecture-diagrams) | [WI-X6-01](implementation/track-x-x6-aiupdate-navigation-extraction.md) |
| X7 | [Types subfolders](implementation/track-x-x7-types-subfolders.md) | File moves only | [WI-X7-01](implementation/track-x-x7-types-subfolders.md) |

X1 consumes the published M2 tank row, not the unresolved M2 aircraft or infantry contracts. `WI-M2-03` is a card-level prerequisite. X1 does not close M2 or introduce an EE2 effects importer.
