# X3: Cursor modernization

> Audience: human + agent.
> Phase and dependencies: [Track X](../track-x-fixes-tweaks.md). No dependencies. Sharp cursors at non-unity scale interact with Track G G1. Scope revised 2026-12-12: standard RTS hover-context mapping and modernized in-repo default art ship under `Enhanced`. `Legacy` (`Faithful`) keeps the original Generals art and mapping unchanged. The `Faithful`/`Enhanced` convention follows Track G G2.

Architecture: [loader architecture diagrams](#loader-architecture-diagrams). Current flow and the proposed Enhanced/Legacy seam are grounded in `WI-X3-01`.

| Card | Status | Scope | Prerequisites |
|---|---|---|---|
| [WI-X3-01](https://projects.reid-corp.com/work_packages/951) | Developed | Evaluate Bibata and game-icons.net cursors, produce comparison examples, assess the loader | none |

Proposed follow-ups are listed in [proposed follow-up work packages](#proposed-follow-up-work-packages). `X3-2` through `X3-5` are OpenProject tickets in status `Developed`. `X3-6` was dropped by the operator.

## Starting point

- The original set is 52 `.ani` files in the install's loose `Data/Cursors/` tree, mapped from `MouseCursor` INI blocks.
- Loose disk files override archive entries, so same-named `.ani`/`.cur` replacements load without code changes.
- `Cursor` builds SDL hardware cursors from one image per frame. At non-unity `CursorScale`, it resizes that image with ImageSharp, which blurs 32 px originals.
- Desktop cursor themes cover only pointer, busy, and scroll roles. RTS action cursors need a separate source.

## Recommended path

Scope revision (2026-12-12). The operator expanded X3 from user-installed replacement art to:

- Standard RTS hover-context-to-cursor mapping, shown under `Enhanced` (default) and `Legacy` (original Generals) in [hover context convention table](#hover-context-to-cursor-convention-table).
- Modernized default art under `Enhanced`, shipped in-repo and built deterministically from Panopticon-authored SVG sources. See [default-shipped art licensing re-evaluation](#default-shipped-art-licensing-re-evaluation).
- `Legacy` (`Faithful`) keeps the original Generals art and mapping unchanged. Optional user-installed packs remain supported through `CursorPackPath`.

Superseded: the table below is the initial `WI-X3-01` evaluation baseline. It assumed user-installed-only art with the original Generals mapping and is kept as evidence. It is no longer the recommendation for the default.

| Role | Source | License |
|---|---|---|
| Pointer, scroll, animated busy | Bibata Cursor, Windows build | GPL-3.0 |
| Action and invalid-action | game-icons.net SVGs, rasterized | CC BY 3.0 |

Decision (operator, 2026-12-12): fully original in-repo Panopticon SVG art under `LICENSE.md` (GPL-3.0), built into multi-size `.ani` files by a committed deterministic script, with the generated `.ani` outputs committed. Ships as the default under `Enhanced`. `Legacy` keeps the Generals originals.

## WI-X3-01 results

Status: Done. The inventory, pinned sources, example comparison, artifacts, load-check outcomes, and loader assessment below are the evidence for the card.

### Original inventory

Source: installed `Data/Cursors/` and `INI.big:Data\INI\Mouse.ini` (extracted to `/tmp/x3-cursors/inventory52.json`). All 52 files are 32x32, 4 bpp, uncompressed DIB, with one sub-image per `icon` chunk. Rate values are jiffies at 60 Hz. `default 10` means the file has no `rate` chunk.

- 37 `MouseCursor` blocks in `INI.big:Data\INI\Mouse.ini`. No block sets `HotSpot`. Only `Scroll` sets `Directions = 8`.
- 26 files match a `MouseCursor.Image` directly, 8 match the `Scroll` block, and 18 are unmapped.
- Seven filenames are lowercase (`sccattack.ani`, `sccmove.ani`, `sccpointer.ani`, `sccscroll0.ani` to `sccscroll3.ani`). `CursorManager.cs:64-68` retries the lowercase name when the PascalCase lookup fails.
- 14 files are single-frame, 38 are multi-frame: 8 with `seq `, 30 without.
- Roles: `pointer` 1, `scroll` 8, `invalid-action` 7, `action` 36.
- Scroll compass directions from the `INAM` index: 0=E, 1=SE, 2=S, 3=SW, 4=W, 5=NW, 6=N, 7=NE. `SCCScroll4.ani` to `SCCScroll7.ani` use the same index.

Superseded note (2026-12-12): the mapping and role columns record the original Generals mapping. `Legacy` keeps it unchanged. Under `Enhanced`, the mapping is replaced by the [hover context convention table](#hover-context-to-cursor-convention-table). The inventory itself stays valid as the `Legacy` reference set.

| File | MouseCursor name(s) | Role | Frames / steps | Size / bpp | Hotspot | Rate (jiffies @ 60 Hz) / seq | Notes |
|---|---|---|---|---|---|---|---|
| `sccpointer.ani` | `Normal`, `Arrow` | pointer | 1 / 1 | 32x32 / 4 | `13,13` | static | INAM `Pointer` |
| `sccscroll0.ani` | `Scroll` (Directions = 8) | scroll | 1 / 1 | 32x32 / 4 | `22,16` | static | Scroll direction E (INAM index); INAM `Scroll - E` |
| `sccscroll1.ani` | `Scroll` (Directions = 8) | scroll | 1 / 1 | 32x32 / 4 | `24,24` | static | Scroll direction SE (INAM index); INAM `Scroll - SE` |
| `sccscroll2.ani` | `Scroll` (Directions = 8) | scroll | 1 / 1 | 32x32 / 4 | `16,22` | static | Scroll direction S (INAM index); INAM `Scroll - S` |
| `sccscroll3.ani` | `Scroll` (Directions = 8) | scroll | 1 / 1 | 32x32 / 4 | `7,24` | static | Scroll direction SW (INAM index); INAM `Scroll - SW` |
| `SCCScroll4.ani` | `Scroll` (Directions = 8) | scroll | 1 / 1 | 32x32 / 4 | `9,16` | static | Scroll direction W (INAM index); INAM `Scroll - W` |
| `SCCScroll5.ani` | `Scroll` (Directions = 8) | scroll | 1 / 1 | 32x32 / 4 | `7,7` | static | Scroll direction NW (INAM index); INAM `Scroll - NW` |
| `SCCScroll6.ani` | `Scroll` (Directions = 8) | scroll | 1 / 1 | 32x32 / 4 | `16,9` | static | Scroll direction N (INAM index); INAM `Scroll - N` |
| `SCCScroll7.ani` | `Scroll` (Directions = 8) | scroll | 1 / 1 | 32x32 / 4 | `24,7` | static | Scroll direction NE (INAM index); INAM `Scroll - NE` |
| `sccattack.ani` | `Target`, `AttackObj`, `ForceAttackObj`, `ForceAttackGround`, `OutRange` | action | 8 / 10 | 32x32 / 4 | `15,15` | seq 0,1,2,3,4,5,6,4,7,0; rate 4 x10 | INAM `Attack` |
| `SCCAttack_S.ani` | unmapped | action | 2 / 2 | 32x32 / 4 | `15,15` | default 10 | INAM `Attack - Small`; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCAttMov.ani` | `AttackMove` | action | 7 / 12 | 32x32 / 4 | `15,15` | seq 0,1,2,3,4,5,6,5,4,3,2,1; rate 4 x12 | INAM `Attack-Move` |
| `SCCAttMov_S.ani` | unmapped | action | 2 / 2 | 32x32 / 4 | `15,15` | default 10 | INAM `Attack Move - Small`; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCCashHack.ani` | `Hack` | action | 10 / 10 | 32x32 / 4 | `3,3` | rate 4 x10 | INAM `Sell`; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCEnter.ani` | `EnterFriendly`, `Dock`, `GetRepaired`, `GetHealed` | action | 3 / 3 | 32x32 / 4 | `15,15` | default 10 | INAM `Enter/Garrison`; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCEnter_S.ani` | unmapped | action | 3 / 3 | 32x32 / 4 | `15,16` | default 10 | INAM `Enter/Garrison Small`; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCExit.ani` | `EnterAggressive` | action | 3 / 3 | 32x32 / 4 | `15,15` | default 10 | INAM `Exit/Deploy`; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCFriendly.ani` | `Defector` | action | 8 / 8 | 32x32 / 4 | `15,15` | rate 4 x8 | INAM `Friendly`; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCFriendly_S.ani` | unmapped | action | 8 / 8 | 32x32 / 4 | `15,15` | rate 6 x8 | INAM `Friendly Action - Small`; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCGuard.ani` | unmapped | action | 2 / 2 | 32x32 / 4 | `4,4` | default 10 | no INFO chunk; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCHeal.ani` | unmapped | action | 3 / 4 | 32x32 / 4 | `5,5` | seq 0,1,2,1; rate 5 x2, 30, 5 | INAM `Heal` |
| `SCCHostile.ani` | `FireBomb`, `LaserGuidedMissiles`, `FireFlame` | action | 4 / 6 | 32x32 / 4 | `15,15` | seq 0,1,2,3,2,1; rate 4 x6 | INAM `Hostile` |
| `SCCHostile2.ani` | `CaptureBuilding` | action | 11 / 11 | 32x32 / 4 | `16,26` | rate 5 x11 | no INFO chunk; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCHostile3.ani` | `DisguiseAsVehicle` | action | 33 / 33 | 32x32 / 4 | `13,13` | rate 1 x33 | INAM `Pointer`; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCHostile_S.ani` | unmapped | action | 2 / 2 | 32x32 / 4 | `15,15` | default 10 | INAM `Hostile Action - Small`; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCKnifeAttack.ani` | `StabAttack` | action | 5 / 5 | 32x32 / 4 | `0,0` | rate 20, 4 x4 | no INFO chunk; no `seq`, frozen at frame 0 by `CursorFile` |
| `sccmove.ani` | `Move` | action | 7 / 12 | 32x32 / 4 | `15,15` | seq 0,1,2,3,4,5,6,5,4,3,2,1; rate 4 x12 | INAM `Move` |
| `SCCMove_S.ani` | unmapped | action | 2 / 2 | 32x32 / 4 | `15,15` | default 10 | INAM `Move - Small`; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCPlace.ani` | unmapped | action | 2 / 2 | 32x32 / 4 | `15,15` | rate 15 x2 | INAM `Place Object`; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCPlaceBeacon.ani` | `PlaceBeacon` | action | 9 / 9 | 32x32 / 4 | `15,10` | rate 3 x8, 20 | no INFO chunk; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCRallyPnt.ani` | `SetRallyPoint` | action | 5 / 8 | 32x32 / 4 | `15,15` | seq 0,1,2,3,4,3,2,1; rate 5 x8 | INAM `Rally Point` |
| `SCCRallyPnt_S.ani` | unmapped | action | 2 / 2 | 32x32 / 4 | `15,16` | default 10 | INAM `Rally Point Small`; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCRemoteChg.ani` | `PlaceRemoteCharge` | action | 12 / 12 | 32x32 / 4 | `6,8` | rate 5 x12 | no INFO chunk; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCRepair.ani` | `DoRepair` | action | 7 / 12 | 32x32 / 4 | `4,4` | seq 0,1,2,3,2,1,0,4,5,6,5,4; rate 4 x12 | INAM `Repair` |
| `SCCResumeC.ani` | `ResumeConstruction` | action | 23 / 23 | 32x32 / 4 | `4,4` | rate 5 x23 | no INFO chunk; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCSDIUplink.ani` | `ParticleUplinkCannon` | action | 21 / 21 | 32x32 / 4 | `15,16` | rate 4 x21 | INAM `Attack-Move`; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCSelect.ani` | `Select` | action | 8 / 14 | 32x32 / 4 | `15,16` | seq 0,1,2,3,4,5,6,7,6,5,4,3,2,1; rate 20, 4 x13 | no INFO chunk |
| `SCCSell.ani` | unmapped | action | 2 / 2 | 32x32 / 4 | `3,3` | rate 15 x2 | INAM `Sell`; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCSniper.ani` | `SnipeVehicle` | action | 20 / 20 | 32x32 / 4 | `15,16` | rate 4 x10, 15, 4 x9 | no INFO chunk; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCSpyDrone.ani` | unmapped | action | 2 / 2 | 32x32 / 4 | `25,6` | rate 21 x2 | no INFO chunk; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCStop.ani` | unmapped | action | 1 / 1 | 32x32 / 4 | `15,15` | static | INAM `Stop` |
| `SCCTimedChg.ani` | `PlaceTimedCharge` | action | 11 / 11 | 32x32 / 4 | `6,7` | rate 60 x11 | no INFO chunk; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCTNTAttack.ani` | `TankHunterTNTAttack` | action | 6 / 6 | 32x32 / 4 | `5,5` | rate 3 x6 | no INFO chunk; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCWaypoint.ani` | `Waypoint` | action | 2 / 2 | 32x32 / 4 | `16,16` | rate 20 x2 | INAM `Waypoint`; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCWaypoint_S.ani` | unmapped | action | 2 / 2 | 32x32 / 4 | `15,16` | rate 20 x2 | INAM `Waypoint Small`; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCNoAction.ani` | `GenericInvalid` | invalid-action | 1 / 1 | 32x32 / 4 | `15,15` | static | INAM `No Action` |
| `SCCNoAction_S.ani` | unmapped | invalid-action | 1 / 1 | 32x32 / 4 | `15,15` | static | INAM `No Action Small` |
| `SCCNoBomb.ani` | `PlaceChargeInvalid` | invalid-action | 1 / 1 | 32x32 / 4 | `15,15` | static | INAM `No Action` |
| `SCCNoEntry.ani` | unmapped | invalid-action | 2 / 2 | 32x32 / 4 | `0,0` | rate 15 x2 | INAM `No Entry`; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCNoEntry_S.ani` | unmapped | invalid-action | 2 / 2 | 32x32 / 4 | `15,16` | rate 15 x2 | INAM `No Entry Small`; no `seq`, frozen at frame 0 by `CursorFile` |
| `SCCNoKnife.ani` | `StabAttackInvalid` | invalid-action | 1 / 1 | 32x32 / 4 | `15,15` | static | INAM `No Action` |
| `SCCOutrange.ani` | unmapped | invalid-action | 21 / 21 | 32x32 / 4 | `15,16` | rate 4 x21 | INAM `Attack-Move`; no `seq`, frozen at frame 0 by `CursorFile`; OutRange block maps to `sccattack.ani` in inventory |

### Example subset

Ten cursors cover pointer, scroll, select, move, attack, attack-move, guard, no-action, repair, and enter. Seven are multi-frame (five with `seq`, two without). Candidate hotspots are measured in `loadcheck_results.json`. Bibata candidates (`sccpointer.ani`, `sccscroll0.ani`) preserve Bibata's native per-size hotspots: arrow tip `6,2` / `10,3` / `13,4` and center `16,16` / `24,24` / `32,32`. game-icons.net candidates place hotspots semantically at reticle center (`s/2, s/2`) or upper-left tool/pointer tip (`s/8, s/8`) to match each original cursor's click semantics, per `hot_for` in `build_candidates.py`.

Superseded note (2026-12-12): these candidates are evaluation evidence only. game-icons.net art is excluded from default-shipped art because CC BY 3.0 is not GPL-3.0 compatible. The `Enhanced` default uses in-repo art, and the original hotspots remain the `Legacy` reference.

| Cursor | Original file | Role | Candidate source | Target sizes | Original hotspot | Candidate hotspot (32 / 48 / 64 px) | Steps and timing (original) |
|---|---|---|---|---|---|---|---|
| Arrow (`Normal`, `Arrow`) | `sccpointer.ani` | pointer | Bibata `Pointer.cur` sub-image per size | 32 / 48 / 64 px | `13,13` | `6,2` / `10,3` / `13,4` | static, 1 frame |
| Scroll East | `sccscroll0.ani` | scroll | Bibata `Horz.cur` sub-image per size (double-headed, see gap below) | 32 / 48 / 64 px | `22,16` | `16,16` / `24,24` / `32,32` | static, 1 frame |
| Select | `SCCSelect.ani` | action | game-icons `expand` (`delapouite`), centered | 32 / 48 / 64 px | `15,16` | `16,16` / `24,24` / `32,32` | 14 steps; seq 0,1,2,3,4,5,6,7,6,5,4,3,2,1; rate 20, 4 x13 (1200 ms cycle) |
| Move | `sccmove.ani` | action | game-icons `move` (`delapouite`), centered | 32 / 48 / 64 px | `15,15` | `16,16` / `24,24` / `32,32` | 12 steps; seq 0,1,2,3,4,5,6,5,4,3,2,1; rate 4 x12 (800 ms cycle) |
| Attack (`AttackObj`) | `sccattack.ani` | action | game-icons `crosshair` (`delapouite`), centered, frame 7 red flash | 32 / 48 / 64 px | `15,15` | `16,16` / `24,24` / `32,32` | 10 steps; seq 0,1,2,3,4,5,6,4,7,0; rate 4 x10 (666.7 ms cycle) |
| Attack-move (`AttackMove`) | `SCCAttMov.ani` | action | game-icons `targeting` (`lorc`), centered | 32 / 48 / 64 px | `15,15` | `16,16` / `24,24` / `32,32` | 12 steps; seq 0,1,2,3,4,5,6,5,4,3,2,1; rate 4 x12 (800 ms cycle) |
| Guard (unmapped) | `SCCGuard.ani` | action | geometric arrow primitive plus game-icons `checked-shield` (`lorc`) | 32 / 48 / 64 px | `4,4` | corner: `4,4` / `6,6` / `8,8` | 2 steps; no `seq`, default rate 10 (333.3 ms); candidate writes seq 0,1 and rate 10,10 |
| No action (`GenericInvalid`) | `SCCNoAction.ani` | invalid-action | game-icons `cancel` (`sbed`), centered | 32 / 48 / 64 px | `15,15` | `16,16` / `24,24` / `32,32` | static, 1 frame |
| Repair (`DoRepair`) | `SCCRepair.ani` | action | game-icons `spanner` (`lorc`), flipped, corner hotspot | 32 / 48 / 64 px | `4,4` | corner: `4,4` / `6,6` / `8,8` | 12 steps; seq 0,1,2,3,2,1,0,4,5,6,5,4; rate 4 x12 (800 ms cycle) |
| Enter (`EnterFriendly`) | `SCCEnter.ani` | action | game-icons `entry-door` (`delapouite`), centered | 32 / 48 / 64 px | `15,15` | `16,16` / `24,24` / `32,32` | 3 frames, no `seq`, default rate 10 (500 ms); candidate writes seq 0,1,2 and rate 10,10,10 |

Gaps:

- Bibata Windows supplies double-headed resize cursors (`Horz.cur`, `Vert.cur`, `Dgn1.cur`, `Dgn2.cur`) and 4-way `Move.cur`. It does not supply 8 single-headed compass scroll arrows. The `sccscroll0.ani` candidate uses `Horz.cur`.
- Single-headed directional scroll arrows are not pinned. Superseded (2026-12-12): the `Enhanced` default draws its own single-headed compass arrow in-repo and rotates it in 45-degree increments for `scroll0..7`. No external arrow is pinned for the default. `delapouite/plain-arrow.svg` is not used.
- `SCCGuard.ani` combines a geometric pointer primitive with `lorc/checked-shield.svg`. This keeps the original `(4,4)` pointer and shield semantic without mixing GPL-3.0 and CC BY 3.0 assets in one file.

### Pinned sources and licensing

Bibata Cursor:

- Repository: `ful1e5/Bibata_Cursor`. Author: Abdulkaiz Khatri (`ful1e5`).
- Release: `v2.0.7`, published `2024-06-18`. Tag commit `35ccfe209a808e40d6c2ca60a46cbe4faf68b690`.
- Archive: `https://github.com/ful1e5/Bibata_Cursor/releases/download/v2.0.7/Bibata-Modern-Classic-Windows.zip`, SHA-256 `b98eca4077d6e7796ff7e710e4d220ca13439f1118160d1e7b3db9e91fdec2be`.
- License file: `https://raw.githubusercontent.com/ful1e5/Bibata_Cursor/v2.0.7/LICENSE`, GPL-3.0, SHA-256 `fe92c7ac268ce17193b98298336d3793a843a94eba9efc7ad112f9f48ad9b214`.
- Attribution and obligations: retain the copyright notice, GPL-3.0 license text, and modification notices. Provide GPL-3.0 Section 6 Corresponding Source (SVGs and build configuration) for any conveyed binary `.cur` or `.ani` file.
- Verdict: `User-installed optional pack` (recommended). Superseded (2026-12-12): this verdict covered the initial user-installed-only scope. Bibata is no longer a default-shipped source. The optional third-party pack builder (`X3-6`) was dropped; users may still point `CursorPackPath` at a self-built pack. The default-shipped set is in [default-shipped art licensing re-evaluation](#default-shipped-art-licensing-re-evaluation).
- Original verdict text: GPL-3.0 matches `LICENSE.md`, and Bibata is standalone non-EA asset data separable from the EA-ported code governed by `LICENSE-EA.md`. Shipping compiled `.cur` and `.ani` files alone fails GPL-3.0 Section 6. Committing the multi-megabyte sources conflicts with repository hygiene and the operator-built pack convention in Track G G12.

game-icons.net SVGs:

- Repository: `https://github.com/game-icons/icons`, pinned commit `82d948812bfe3f269ef8f731dcdb07b08160edc4` (committed `2026-04-23`).
- License file: `https://raw.githubusercontent.com/game-icons/icons/82d948812bfe3f269ef8f731dcdb07b08160edc4/license.txt`, CC BY 3.0 (`https://creativecommons.org/licenses/by/3.0/`), SHA-256 `fac95252798668fab5ea2cb08338f2ebc6bf894a72b19a15af1ca62f0a6d2e79`.
- Each page URL and pinned raw SVG URL was verified (HTTP 200) and hashed.

| Icon path | Author | Icon | game-icons.net page | Pinned raw SVG URL | SHA-256 | License |
|---|---|---|---|---|---|---|
| `sbed/cancel.svg` | sbed | Cancel | `https://game-icons.net/1x1/sbed/cancel.html` | `https://raw.githubusercontent.com/game-icons/icons/82d948812bfe3f269ef8f731dcdb07b08160edc4/sbed/cancel.svg` | `e8d3551075bea82946e201c20ac6958a6a150644a6e8010aeabecafdd86daa8a` | CC BY 3.0 |
| `lorc/checked-shield.svg` | Lorc | Checked shield | `https://game-icons.net/1x1/lorc/checked-shield.html` | `https://raw.githubusercontent.com/game-icons/icons/82d948812bfe3f269ef8f731dcdb07b08160edc4/lorc/checked-shield.svg` | `9bbb465f5272eae12dfa536a31f0204eb6d65259607db5e86618d55881c945a0` | CC BY 3.0 |
| `delapouite/crosshair.svg` | Delapouite | Crosshair | `https://game-icons.net/1x1/delapouite/crosshair.html` | `https://raw.githubusercontent.com/game-icons/icons/82d948812bfe3f269ef8f731dcdb07b08160edc4/delapouite/crosshair.svg` | `d4c05e105e7604d9d9257d3941659ea1addbe42d9ede32a22bd18c984f2ddeab` | CC BY 3.0 |
| `delapouite/entry-door.svg` | Delapouite | Entry door | `https://game-icons.net/1x1/delapouite/entry-door.html` | `https://raw.githubusercontent.com/game-icons/icons/82d948812bfe3f269ef8f731dcdb07b08160edc4/delapouite/entry-door.svg` | `76ec0afea07be14c28b550fa7d38181ffac3856c52f8103b3e0ae1f89f3e2900` | CC BY 3.0 |
| `delapouite/expand.svg` | Delapouite | Expand | `https://game-icons.net/1x1/delapouite/expand.html` | `https://raw.githubusercontent.com/game-icons/icons/82d948812bfe3f269ef8f731dcdb07b08160edc4/delapouite/expand.svg` | `eb1f8dcc7dc8ee4bc097ee869a0bd530169d9e16590eccc813a1e9d5d4959f2a` | CC BY 3.0 |
| `delapouite/move.svg` | Delapouite | Move | `https://game-icons.net/1x1/delapouite/move.html` | `https://raw.githubusercontent.com/game-icons/icons/82d948812bfe3f269ef8f731dcdb07b08160edc4/delapouite/move.svg` | `90f5994ee2d8e12da8964c20717b57e23e76dc66431ab60c08d7c3078c56b588` | CC BY 3.0 |
| `lorc/spanner.svg` | Lorc | Spanner | `https://game-icons.net/1x1/lorc/spanner.html` | `https://raw.githubusercontent.com/game-icons/icons/82d948812bfe3f269ef8f731dcdb07b08160edc4/lorc/spanner.svg` | `1832bbcfc7df2dc192d97fcb88e40b05e9f02977fbf8ef0e95197191ce800eb7` | CC BY 3.0 |
| `lorc/targeting.svg` | Lorc | Targeting | `https://game-icons.net/1x1/lorc/targeting.html` | `https://raw.githubusercontent.com/game-icons/icons/82d948812bfe3f269ef8f731dcdb07b08160edc4/lorc/targeting.svg` | `db042c3dee6b8e10aff67344b0e59c596372e260456600755e7425461655b470` | CC BY 3.0 |

- Attribution and obligations: credit each author with `Icons made by Delapouite, Lorc, and sbed. Available on https://game-icons.net`, link to CC BY 3.0, and state each modification (recoloring, outline, shadow, rotation, animation).
- Verdict: `User-installed optional pack` (required). CC BY 3.0 is not GPL-3.0 compatible and cannot be relicensed under `LICENSE.md` or `LICENSE-EA.md`. An opt-in pack with a generated `ATTRIBUTIONS.md` keeps CC BY 3.0 assets out of the GPL-3.0 codebase. This verdict still holds under the scope revision: game-icons.net is never default-shipped, and no repository script builds it (`X3-6` dropped).

### Inspection artifacts

Published to `/mnt/pit2/Network Storage/temp/`:

| Artifact | Dimensions | Details | Bytes |
|---|---|---|---|
| `x3-cursor-contact-sheet.png` | 1131x1224 | PNG, one image | 560521 |
| `x3-cursor-animated.gif` | 787x888 | GIF, 80 frames, 50 ms per frame (4.0 s loop) | 7771973 |
| `frames/x3-cursors/` | 416x168 per cell | 50 per-cell PNGs, one per cursor and variant | not applicable |

Terrain backgrounds for the 1x and 2x comparisons are read-only crops from `Terrain.big`: `Art/Terrain/TLSnow01a.tga` (light, mean luminance 239.6) and `Art/Terrain/TLCliff04a.tga` (dark, mean luminance 74.2).

### Reproduction

Tool versions: Python 3.14.4, Pillow 12.1.1, numpy 2.3.5, scipy 1.18.1, GdkPixbuf 2.44.5, librsvg 2.61.3 (`librsvg2-common` `2.61.3+dfsg-3ubuntu0.1`), .NET SDK 10.0.109 (.NET runtime 10.0.9, `net10.0`), SixLabors.ImageSharp 4.1.3.

Scripts live outside the repository in `/tmp/x3-cursors/`:

```sh
python3 /tmp/x3-cursors/build_candidates.py
dotnet run --project /tmp/x3-cursors/loadcheck/LoadCheck.csproj
python3 /tmp/x3-cursors/compose_artifacts.py
```

Operator-only trial (never run by the agent): back up `Data/Cursors/`, copy the candidate `.ani` files into `Data/Cursors/`, launch with `CNC_GENERALS_PATH` set to the install root, then restore the backup.

### Load-check results

`CursorFile.FromFileSystemEntry` results from the scratch harness at `/tmp/x3-cursors/loadcheck/` (`/tmp/x3-cursors/loadcheck_results.json`). The `Pass` rule covers dimensions, hotspots, frame counts, durations, and pixel channel checks. The JSON records no stack traces, so the failure sites below come from reading the code.

| Group | Files | Pass | Result |
|---|---|---|---|
| Original `.ani` | 52 | 52 | 14 single-frame, 8 animated with `seq `, 30 multi-frame without `seq ` (`AnimationFrames.Length == 0`) |
| Stock Bibata v2.0.7 Windows (Extra-Large and Regular): `Pointer.cur`, `Horz.cur`, `Move.cur`, `Unavailable.cur`, `Busy.ani`, `Work.ani` | 12 | 0 | All throw `System.NotSupportedException` ("Specified method is not supported."). Static `.cur` fail at `IconChunkContent.cs:25` (`numImages != 1`, multi-size 32/48/64/96/128 with PNG sub-images). `Busy.ani` and `Work.ani` (96x96) fail at `IconImage.cs:17-19` because sub-images are PNG-encoded. |
| Generated candidate `.ani` (10 cursors x 32/48/64 px) | 30 | 30 | Dimensions, hotspots, frame counts, `seq `/jiffy rates, non-blank bounds, and channel dominance verified |
| Generated candidate `.cur` (3 static cursors x 32/48/64 px) | 9 | 9 | Same checks as candidate `.ani` |
| No-`seq` variants `SCCGuard_noseq.ani`, `SCCEnter_noseq.ani` | 2 | 2 | `ImageCount` 2 and 3, `AnimationFrames.Length == 0`, confirming the sequential-animation omission at `CursorFile.cs:20-38` |

Totals: 105 records, 93 pass, 12 fail (the stock Bibata set). The `mustPassFailures` count is 0.

### Loader assessment

Verdict: no. The current loader cannot show sharp 48 px or 64 px cursors at their intended 32-logical-px size at `CursorScale` 1.0 and 2.0 without a code change.

Blockers observed in code:

1. Scale: `Cursor.cs:42-61` uses the image size unchanged at `windowScale == 1.0`, so a 64 px image renders at twice the 32 px size. At other scales it resamples the image with ImageSharp to `windowScale` times its size, so a 64 px image becomes 128 px at 2.0.
2. Image count: `IconChunkContent.cs:25` rejects `numImages != 1`. `AniFile.cs:67` and `CurFile.cs:20` hardcode `GetImage(0)`.
3. Encoding: `IconImage.cs:15-19` decodes only uncompressed BMP DIBs (`Compression == 0`) and rejects PNG-encoded sub-images shipped by stock Bibata Windows releases.
4. Sequence: `CursorFile.cs:20-38` builds `AnimationFrames` only when `aniFile.Sequence` is not null. The 30 multi-frame originals without `seq ` freeze on frame 0.

Secondary observations:

- `CursorManager.cs:52-68` appends `.ani` only and never tries `.cur`.
- `MouseCursor.Directions` (`MouseCursor.cs:19,25`) is parsed but not expanded by `CursorManager`.
- `Cursor.cs:44-53` (`fixed`) and `Cursor.cs:68-77` (`pixelSpan.Pin()`) release the pixel pin before `SDL_CreateColorCursor` at `Cursor.cs:84`, which consumes the surface.
- `RiffChunk.cs:59` rejects unknown RIFF chunks (`JUNK`, extra `INFO` subchunks). `InfoChunkContent.cs` rejects padded `INAM` and `IART` strings.

Smallest working change. Superseded (2026-12-12): the opt-in and default wording in the last bullet below is replaced. `Enhanced` now defaults to in-repo modernized art, `Legacy` never loads packs, and `CursorPackPath` is an optional seam. Standard multi-size `.ani` and `.cur` files carry PNG frames that `SixLabors.ImageSharp` already references, so no new sprite-sheet format is needed:

- `src/Panopticon.Simulation/Data/Ani/IconChunkContent.cs`: accept `numImages >= 1`, store all entries (mapping 0 to 256), and add `GetBestImage(int targetSize)`.
- `src/Panopticon.Simulation/Data/Ani/IconImage.cs`: detect the PNG signature (`89 50 4E 47 0D 0A 1A 0A`) and decode PNG frames with `SixLabors.ImageSharp`.
- `src/Panopticon.Simulation/Data/Ani/AniFile.cs`, `CurFile.cs`, `CursorFile.cs`: accept an optional `targetPixelSize` (default 32) for best-size selection. Synthesize sequential frames `0..Images.Length-1` using `Rates` or `DefaultFrameDisplayRate` when `Sequence` is null and `Images.Length > 1`.
- `src/Panopticon.Simulation/Input/Cursors/Cursor.cs`: request `targetPx = (int)MathF.Round(32f * windowScale)`. Resize only when `image.Width != targetPx`, applying `targetPx / (float)image.Width` to size and hotspot. Keep the pixel pin alive through `SDL_CreateColorCursor`.
- `src/Panopticon.Simulation/Input/Cursors/CursorManager.cs` and `src/Panopticon.Simulation/Graphics/GraphicsSettings.cs`: add an optional user cursor pack path. It defaults to `null` in `GraphicsSettings.Legacy()`. Superseded (2026-12-12): `GraphicsSettings.Enhanced()` defaults to the in-repo modernized set rather than `null`. `Legacy` never loads user packs. Outside `Legacy`, a set pack path makes `CursorManager` check `<packDir>/<name>.ani` then `.cur`, with per-cursor fallback to the active default set.

## Scope revision (2026-12-12)

The revision adds hover-context cursor behavior and default-shipped art to X3. Loader evidence from `WI-X3-01` is unchanged. Paths are relative to `src/`.

### Current hover-to-cursor code audit

Frame pipeline:

1. `Panopticon.Simulation/Game.cs:729-730` constructs `CursorManager` and sets `"Arrow"`.
2. `Panopticon.Simulation/Game.cs:1206` pumps input messages in priority order: `WndInputMessageHandler` (`UIPriority`), `LookAtTranslator` (`MoveCameraPriority`), `SelectionMessageHandler`, then `OrderGeneratorInputHandler` (`OrderGeneratorPriority`).
3. `Panopticon.Simulation/Scene3D.cs:561` calls `_orderGeneratorInputHandler.Update()`, which runs `OrderGeneratorSystem.UpdatePosition` (`OrderGeneratorInputHandler.cs:40-45`, `OrderGeneratorSystem.cs:40-48`). This sets `OrderGenerator.WorldPosition` and `WorldObject = game.Selection.FindClosestObject(mousePosition)` (`OrderGenerator.cs:28-32`).
4. `Panopticon.Simulation/Scene3D.cs:577-579` calls `_orderGeneratorSystem.Update(gameTime, _orderGeneratorInputHandler.KeyModifiers)`, which calls `ActiveGenerator.GetCursor(keyModifiers)` (`OrderGeneratorSystem.cs:98-110`). A non-null cursor sets `Game.Cursors.IsCursorVisible = true` and calls `SetCursor(cursor, time)`. A `null` cursor sets `IsCursorVisible = false`.
5. `Panopticon.Simulation/Game.cs:1230` calls `Cursors.Update(RenderTime)` (`Cursor.cs:129-140`).

Code gaps:

1. Scroll directions are not expanded. `CursorManager` ignores `MouseCursor.Directions = 8` (`MouseCursor.cs:19,25`, `CursorManager.cs:40-80`). `LookAtTranslator.SetScrolling` (`LookAtTranslator.cs:71`) saves `_prevCursor` and `StopScrolling` (`LookAtTranslator.cs:83`) restores it, but no code calls `_cursorManager.SetCursor` for scroll directions.
2. Frozen no-`seq` frames. `CursorFile.cs:20-38` builds `AnimationFrames` only when `Sequence` is not null, so 30 multi-frame originals freeze on frame 0.
3. Hidden build-placement cursor. `ConstructBuildingOrderGenerator.cs:159-165` computes `IsPlacementInvalid`, but `GetCursor()` returns `null`, which hides the OS cursor (`OrderGeneratorSystem.cs:106-109`).
4. Stuck area powers. `SpecialPowerOrderGenerator.cs:70-78,151-155` returns `CursorName` or `InvalidCursorName`. Area and radius powers leave `CursorName` empty (`CommandButton.ini`, `RadiusCursorType`). `CursorManager.cs:46-50` then receives `mouseCursor == null` and leaves the previous cursor in place.
5. Dead waypoint modifier path. `UnitOrderGenerator.cs:63-66` returns `OrderType.AddWaypoint` (`Cursors.cs:86`, `"Waypoint"`) on `KeyModifiers.Alt`. `OrderGeneratorInputHandler.cs:148-166` tracks only `ControlLeft` and `ControlRight`, never `Alt` or `Shift`. `UnitOrderGenerator.cs:46` throws `NotImplementedException`.
6. Minimap cursor lock. `WndInputMessageHandler.cs:46-55` sets `"Arrow"` and `Cursors.IsCursorLocked = true` while hovering any WND control. `CursorManager.cs:42` returns early when locked. `ControlBarCallbacks.cs:53-86` (`LeftHUDInput`) handles `MouseDown` (moves selected units) and `MouseRightDown` (pans camera) on the radar, ignores `MouseMove`, and stays on `"Arrow"`.
7. Missing `Guard` handler. `CommandButton.cs:255-261` yields `CommandType.Guard*`, which `CommandButtonCallback.cs:25-198` does not handle (`default: throw new NotImplementedException()`). No `GuardOrderGenerator` exists, and `SCCGuard.ani` is unmapped in `Mouse.ini`.
8. Shared gather cursor. `UnitOrderGenerator.cs:124-131,353-361` emits `OrderType.GatherDumpSupplies`, which `Cursors.cs:83` maps to `"EnterFriendly"` (`SCCEnter.ani`), the same cursor as garrison entry.
9. Repair-dock check. `UnitOrderGenerator.cs:189` tests `u.BodyModule.Health < 1` instead of `< MaxHealth`, so damaged vehicles at a repair dock or airfield are not detected correctly (`UnitOrderGenerator.cs:119-122,185-217`).
10. Immediate sell. `CommandButtonCallback.cs:61-64` emits `OrderType.Sell` on the selected building with no targeting cursor. `SCCSell.ani` is unmapped in `Mouse.ini`.
11. Unchecked attack-move. `AttackMoveOrderGenerator.cs:31-34` returns `"AttackMove"` without checking passability (started at `CommandButtonCallback.cs:83-85`, `OrderGeneratorSystem.cs:182-185`).
12. Fog of war stub. `UnitOrderGenerator.cs:83-88,334-337` skips unrevealed-fog handling because `TerrainUnderTargetIsRevealed()` returns `true`.

Default world hover and modal generators (reference for the table below):

- No selection, or a non-owned selection (`UnitOrderGenerator.cs:55-59`): `OrderType.SetSelection` over an object, else `OrderType.Zero`. Both map to `"Arrow"` (`Cursors.cs:71-74`). `Scene25D.cs:144-160` (`DrawHoverCursorOutline`) draws a 20x20 white screen-space square when `LocalPlayer.HoveredUnit` is selectable (`SelectionSystem.cs:68`).
- Force-fire (`UnitOrderGenerator.cs:68-71,143-172,219-227`): `KeyModifiers.Ctrl` gives `OrderType.ForceAttackGround` (`sccattack.ani`). `AttackObject` and `ForceAttackObject` use `sccattack.ani`. `SetSelection` over self maps to `"Arrow"`, and `null` maps to `"GenericInvalid"`.
- Selected structure (`UnitOrderGenerator.cs:77-80,235-261`): `SetRallyPoint` over ground when `AutoRallyPoint`, `AttackObject` over an attackable enemy, `SetSelection` over a non-enemy, else `null`.
- Terrain (`UnitOrderGenerator.cs:91-94,263-266`): `MoveTo` (`"Move"`) if passable or cliff-capable, else `null`.
- Enemy (`UnitOrderGenerator.cs:97-100,268-271`): `AttackObject` (`"AttackObj"`) if attackable, else `null`.
- Friendly structure with Dozer (`UnitOrderGenerator.cs:102-117`): `ResumeBuild` (`"ResumeConstruction"`) or `RepairStructure` (`"DoRepair"`).
- Repair dock or airfield (`UnitOrderGenerator.cs:119-122,185-217`): `RepairVehicle` (`"GetRepaired"`, `SCCEnter.ani`).
- Enterable garrison or transport (`UnitOrderGenerator.cs:134-137,273-276,364-374`): `Enter` (`"EnterFriendly"`) or `SetSelection`.
- Other friendly or neutral objects (`UnitOrderGenerator.cs:139`): `SetSelection` (`"Arrow"`).
- Rally point mode (`RallyPointOrderGenerator.cs:67-76`, started at `CommandButtonCallback.cs:79-81`, `OrderGeneratorSystem.cs:177-180`): `"SetRallyPoint"` over ground, `"Arrow"` over any object.
- Construct placement (`ConstructBuildingOrderGenerator.cs:159-165`, started at `CommandButtonCallback.cs:50-52`, `OrderGeneratorSystem.cs:153-175`): see gap 3.
- Special-power targeting (`SpecialPowerOrderGenerator.cs:70-78,151-155`, started at `CommandButtonCallback.cs:114-160`, using `CommandButton.CursorName` and `InvalidCursorName` parsed at `CommandButton.cs:34-35,101-102`). Covers `CaptureBuilding`, `Hack`, laser-guided missiles, charges, beacons, and radius powers.

Camera scrolling (`LookAtTranslator.cs:26,64-85,311-338,438-515`): `IsEdgeScrollingEnabled` defaults to `false` (`LookAtTranslator.cs:26`). Edge scrolling has no cursor path (gap 1).

### Hover context to cursor convention table

Standard RTS genre conventions for hover context: pointer by default, a select cursor over own units, a move cursor over passable ground, a no-action cursor over invalid targets, an attack cursor over enemies, and dedicated cursors for modes and actions such as attack-move, guard, repair, capture, gather, sell, rally, and waypoint. The `Enhanced` shapes are original Panopticon art and do not reproduce any specific game's cursors. `Legacy` shows the original Generals behavior from the code audit above.

| Hover context | Convention cursor shape | Enhanced behavior (default) | Legacy behavior (original Generals) | Code seam |
|---|---|---|---|---|
| No selection over ground or UI | `pointer` | Pointer over ground and UI | `Arrow` (`Zero` over ground, `Arrow` lock over UI) | `Game.cs:730`, `WndInputMessageHandler.cs:46-55`, `UnitOrderGenerator.cs:55-59`, `Cursors.cs:71` |
| Hover own selectable unit | `select` | Select cursor over own selectable units (replaces `Scene25D.DrawHoverCursorOutline` square) | `Arrow` (`SetSelection`) plus `Scene25D` 20x20 white hover outline | `UnitOrderGenerator.cs:55-59`, `Cursors.cs:74`, `SelectionSystem.cs:68`, `Scene25D.cs:144-160` |
| Selected unit(s) over passable ground | `move` | Move cursor | `Move` (`MoveTo`) | `UnitOrderGenerator.cs:91-94,263-266` |
| Selected unit(s) over impassable terrain or invalid target | `no-action` | No-action cursor | `GenericInvalid` (`null`) | `UnitOrderGenerator.cs:91-94,263-266` |
| Selected combat unit(s) over attackable enemy | `attack` | Attack cursor | `AttackObj` (`AttackObject`) | `UnitOrderGenerator.cs:97-100,268-271` |
| Attack-move mode | `attack-move` | Attack-move cursor shown only over passable ground, `no-action` otherwise | `AttackMove` for any target (no passability check) | `AttackMoveOrderGenerator.cs:31-34`, `CommandButtonCallback.cs:83-85` |
| Force-fire or attack-ground (`Ctrl` held) | `force-attack` | Distinct force-attack cursor over ground and objects | `sccattack.ani` for `ForceAttackGround` and `ForceAttackObject` | `UnitOrderGenerator.cs:68-71,143-172,219-227` |
| Guard mode | `guard` | Guard cursor, once a guard order generator exists | Unhandled (`NotImplementedException`), `SCCGuard.ani` unmapped | `CommandButton.cs:255-261`, `CommandButtonCallback.cs:25-198` |
| Selected unit(s) over garrisonable building or transport | `enter` | Enter cursor | `EnterFriendly` (`Enter`) | `UnitOrderGenerator.cs:134-137,273-276,364-374` |
| Repair-capable unit over damaged friendly structure, or damaged vehicle or aircraft over friendly repair dock or airfield | `repair` | Repair cursor for structures and dock or airfield; corrected damage check | `DoRepair` for structures, `GetRepaired` (`SCCEnter.ani`) for docks, with the `< 1` check | `UnitOrderGenerator.cs:102-117,119-122,185-217` |
| Infantry capture-building targeting | `capture` | Capture cursor over capturable structures, `no-action` otherwise | `CaptureBuilding` (`SCCHostile2.ani`) through `CursorName` | `SpecialPowerOrderGenerator.cs:70-78,151-155`, `CommandButton.cs:34-35,101-102` |
| Harvester over supply warehouse or drop-off center | `gather` | Dedicated gather cursor, distinct from `enter` | `EnterFriendly` (`SCCEnter.ani`) | `UnitOrderGenerator.cs:124-131,353-361`, `Cursors.cs:83` |
| Structure sell action or modal sell mode | `sell` | Sell cursor for targeting the building | Immediate `OrderType.Sell` with no cursor, `SCCSell.ani` unmapped | `CommandButtonCallback.cs:61-64` |
| Set rally point | `rally` | Rally cursor over ground, `no-action` or pointer over objects | `SetRallyPoint` over ground, `Arrow` over objects | `RallyPointOrderGenerator.cs:67-76`, `CommandButtonCallback.cs:79-81`, `OrderGeneratorSystem.cs:177-180` |
| Queued waypoint (`Shift` held) | `waypoint` | Waypoint cursor when `Shift` is tracked | Dead path: `Alt` is not tracked and `AddWaypoint` is unimplemented | `UnitOrderGenerator.cs:63-66`, `OrderGeneratorInputHandler.cs:148-166` |
| Structure placement: valid location | `place-valid` | Valid placement cursor over the preview | No cursor (`GetCursor()` returns `null`) | `ConstructBuildingOrderGenerator.cs:159-165`, `OrderGeneratorSystem.cs:106-109` |
| Structure placement: invalid location | `place-invalid` | Invalid placement cursor over the preview | No cursor (`GetCursor()` returns `null`) | `ConstructBuildingOrderGenerator.cs:159-165`, `OrderGeneratorSystem.cs:106-109` |
| Special-power or ability targeting: valid target | `ability-valid` | Ability cursor for valid targets | `CursorName` when `AllowedTargets` is true | `SpecialPowerOrderGenerator.cs:70-78,151-155` |
| Special-power or ability targeting: invalid target | `ability-invalid` | Invalid ability cursor, with a non-empty fallback for area powers | `InvalidCursorName`, or a stuck previous cursor when empty | `SpecialPowerOrderGenerator.cs:70-78,151-155`, `CursorManager.cs:46-50` |
| Edge scroll in 8 directions (plus RMB scroll) | `scroll0..7` | Eight single-headed compass scroll cursors (`scroll0..7`) during edge scrolling, with RMB drag scroll | Edge scrolling off by default, no scroll cursor shown, RMB pans the camera | `LookAtTranslator.cs:26,64-85,311-338,438-515`, `CursorManager.cs:40-80`, `MouseCursor.cs:19,25` |
| Hover over minimap or radar | `minimap` | Minimap cursor that reflects the click action (move or pan), with no lock to `Arrow` | `Arrow` lock; left click moves units, right click pans | `WndInputMessageHandler.cs:46-55`, `CursorManager.cs:42`, `ControlBarCallbacks.cs:53-86` |

### Default-shipped art licensing re-evaluation

Panopticon license: `LICENSE.md` is GPL-3.0. `LICENSE-EA.md` is GPL-3.0 with EA Section 7 Additional Terms on EA-ported code. `LICENSE.md` identifies `LICENSE-EA.md` as the most restrictive license. Default-shipped cursor art must be GPL-3.0 compatible, must be supplied as Corresponding Source when GPL-licensed, and must not impose EA Section 7 terms on third-party GPL-3.0 works.

| Source | Version and pin | License | GPL-3.0 and `LICENSE-EA.md` fit | RTS and scroll coverage | Default-shipped verdict |
|---|---|---|---|---|---|
| game-icons.net SVGs | Commit `82d948812bfe3f269ef8f731dcdb07b08160edc4` | CC BY 3.0 | Not GPL-3.0 compatible (FSF) | Action icons only | Excluded. Not shipped or scripted (`X3-6` dropped) |
| Bibata Cursor SVG sources | `v2.0.7`, commit `35ccfe209a808e40d6c2ca60a46cbe4faf68b690`, 372 SVGs (638,260 B in `svg/groups/`) | GPL-3.0 | Compatible under `LICENSE.md` when sources and build script ship as GPL-3.0 Corresponding Source in a separate directory. Not under `LICENSE-EA.md` Section 7. | Pointer, busy, double-headed resize, 4-way move. No 4 diagonal single-headed scroll arrows. No RTS action cursors. | Reference only. Not the default. Mixed styles and third-party notice upkeep |
| Kenney Cursor Pack | `v1.1` (`https://kenney.nl/assets/cursor-pack`, OpenGameArt `cursor-pack-1`), 180+ SVG and PNG cursors, 729 KB | CC0-1.0 | Compatible with GPL-3.0 and `LICENSE-EA.md`. No attribution obligation. | Pointers and directional arrows (rotatable to 8 scroll directions). Sparse on attack-move, capture, harvest, rally, garrison, waypoint. | Candidate source for pointer and scroll shapes. Not sufficient alone |
| Tabler Icons | `v3.58.0` (`https://github.com/tabler/tabler-icons`) | MIT | Compatible. Requires the upstream copyright and MIT notice. | Single-headed arrows and RTS concepts. Authored as thin 24x24 UI stroke glyphs that need heavy silhouette restyling. | Candidate concept source. Requires restyling |
| Lucide | `v1.91.0` (`https://github.com/lucide-icons/lucide`) | ISC, with MIT for Feather derivatives | Compatible. Requires ISC and MIT notices. | Same as Tabler. Thin 24x24 strokes. | Candidate concept source. Requires restyling |
| Phosphor Core | `https://github.com/phosphor-icons/core` | MIT | Compatible. Requires the MIT notice. | Concept coverage similar to Tabler. Thin strokes. | Candidate concept source. Requires restyling |
| Bootstrap Icons | `https://github.com/twbs/icons` | MIT | Compatible. Requires the MIT notice. | Concept coverage similar to Tabler. Thin strokes. | Candidate concept source. Requires restyling |
| Original in-repo Panopticon SVG art | Authored for this repository, built by a committed deterministic script | `LICENSE.md` GPL-3.0 (operator decision) | Compatible. No third-party boundary. Source is in-repo Corresponding Source. | Covers all 21 convention rows, including 8 single-headed compass scroll arrows from one arrow rotated in 45-degree steps. One consistent high-contrast style. About 20-25 SVGs (under 50 KB total) plus the build script. | Selected |

Recommendation: original in-repo Panopticon SVG art, authored for this repository under `LICENSE.md` (GPL-3.0). The art is built deterministically into multi-size 32, 48, and 64 px `.ani` files by a committed script. It ships as the default under `Enhanced`. `Legacy` keeps the Generals originals, and optional user-installed packs remain supported through `CursorPackPath`. Operator decisions (2026-12-12): GPL-3.0 license, fully original geometry (no Kenney bootstrap), generated `.ani` outputs committed alongside SVG sources and the build script.

## Loader architecture diagrams

Current flow from `CursorManager.SetCursor` to the SDL cursor. Types are the current declarations.

```mermaid
classDiagram
    class GameWindow {
        +float CursorScale
    }
    class GraphicsSettings {
        +Legacy() GraphicsSettings
        +Enhanced() GraphicsSettings
    }
    class AssetStore {
        +ScopedAssetCollection MouseCursors
    }
    class MouseCursor {
        +string Image
        +int Directions
    }
    class CursorManager {
        +SetCursor(string cursorName, TimeInterval time)
    }
    class Cursor {
        +string Name
        +Cursor(string name, FileSystemEntry entry, float windowScale)
    }
    class CursorFile {
        +FromFileSystemEntry(FileSystemEntry entry) CursorFile
        +CursorImage[] Images
        +CursorAnimationFrame[] AnimationFrames
    }
    class AniFile {
        +FromFileSystemEntry(FileSystemEntry entry) AniFile
        +CursorImage[] Images
        +SequenceChunkContent Sequence
    }
    class CurFile {
        +FromFileSystemEntry(FileSystemEntry entry) CurFile
        +CursorImage Image
    }
    class IconChunkContent {
        +ushort NumImages
        +IconImage[] Images
        +GetImage(int index) CursorImage
    }
    class IconImage {
        +BmpInfoHeader Header
        +GetBgraPixels() byte[]
    }
    class CursorImage {
        +uint Width
        +uint Height
        +uint HotspotX
        +uint HotspotY
        +byte[] PixelsBgra
    }
    class CursorAnimationFrame {
        +uint FrameIndex
        +TimeSpan Duration
    }
    class Sdl2Interop {
        +SDL_CreateColorCursor(SDL_Surface Sdl2Surface, int hotX, int hotY) SDL_Cursor
    }
    CursorManager --> GameWindow : reads CursorScale
    CursorManager --> AssetStore : MouseCursors.GetByName
    AssetStore --> MouseCursor
    CursorManager --> Cursor : creates
    Cursor --> CursorFile : FromFileSystemEntry
    CursorFile --> AniFile : .ani
    CursorFile --> CurFile : .cur
    AniFile --> IconChunkContent : icon chunk
    CurFile --> IconChunkContent : icon chunk
    IconChunkContent --> IconImage : Images
    CursorFile --> CursorImage
    CursorFile --> CursorAnimationFrame
    Cursor --> Sdl2Interop : SDL_CreateColorCursor
```

```mermaid
sequenceDiagram
    participant Caller
    participant CM as CursorManager
    participant AS as AssetStore
    participant GW as GameWindow
    participant C as Cursor
    participant CF as CursorFile
    participant AF as AniFile
    participant ICC as IconChunkContent
    participant II as IconImage
    participant SDL as Sdl2Interop
    Caller->>CM: SetCursor(cursorName, time)
    CM->>AS: MouseCursors.GetByName(cursorName)
    AS-->>CM: MouseCursor with Image
    CM->>CM: Data/Cursors/Image, lowercase retry
    CM->>GW: CursorScale
    CM->>C: new Cursor(name, entry, windowScale)
    C->>CF: FromFileSystemEntry(entry)
    CF->>AF: FromFileSystemEntry (.ani)
    AF->>ICC: Parse icon chunk
    ICC->>II: Parse BMP DIB sub-image
    II-->>ICC: uncompressed only
    ICC-->>AF: GetImage(0)
    AF-->>CF: Images, Sequence, Rates
    CF-->>C: Images, AnimationFrames
    C->>C: resize with ImageSharp when windowScale is not 1.0
    C->>SDL: SDL_CreateColorCursor(surface, hotX, hotY)
```

The seam is implemented. X3-2 (multi-size, PNG-frame, and sequential-frame parsing in `Data/Ani`) and X3-3 (native-size selection, the `Enhanced`/`Legacy` source policy, optional `CursorPackPath`, and 8-way scroll lookup) are implemented. X3-4 (the in-repo `Enhanced` art set, embedded as 28 `.ani` files and resolved through `EnhancedCursorFileSystem`) is implemented. X3-5 (policy-aware hover-context mapping in `Cursors`, canonical `Enhanced` lookup in `CursorManager`, and the `Shift`/`Alt` and minimap input seams) is implemented without new diagram members. Dashed relations and members marked proposed are the X3-2 and X3-3 additions. `Enhanced` is the default and loads the in-repo modernized art. `Legacy` keeps the original Generals art and mapping, and never loads user packs.

```mermaid
classDiagram
    class GraphicsSettings {
        +Legacy() GraphicsSettings
        +Enhanced() GraphicsSettings
        +CursorMappingPolicy CursorPolicy proposed
        +string CursorPackPath proposed
    }
    class CursorMappingPolicy {
        <<enumeration>>
        Enhanced
        Legacy
    }
    class CursorManager {
        +SetCursor(string cursorName, TimeInterval time)
        +int ScrollDirections proposed
        +string CursorPackPath proposed
    }
    class Cursor {
        +Cursor(string name, FileSystemEntry entry, float windowScale, int targetPx) proposed
    }
    class CursorFile {
        +FromFileSystemEntry(FileSystemEntry entry, int targetPixelSize) proposed
        +CursorAnimationFrame[] AnimationFrames
    }
    class AniFile {
        +FromFileSystemEntry(FileSystemEntry entry, int targetPixelSize) proposed
    }
    class IconChunkContent {
        +GetBestImage(int targetSize) CursorImage proposed
    }
    class IconImage {
        +DecodePng() CursorImage proposed
    }
    GraphicsSettings ..> CursorManager : policy and pack path proposed
    CursorManager ..> CursorMappingPolicy : selects proposed
    CursorManager ..> Cursor : targetPx proposed
    Cursor ..> CursorFile : targetPixelSize proposed
    CursorFile ..> AniFile : targetPixelSize proposed
    AniFile ..> IconChunkContent : GetBestImage proposed
    IconChunkContent ..> IconImage : PNG frames proposed
```

```mermaid
sequenceDiagram
    participant Caller
    participant GS as GraphicsSettings
    participant CM as CursorManager
    participant C as Cursor
    participant CF as CursorFile
    participant ICC as IconChunkContent
    participant II as IconImage
    participant SDL as Sdl2Interop
    Caller->>CM: SetCursor(cursorName, time)
    CM->>GS: CursorPolicy and CursorPackPath
    alt Legacy policy
        CM->>CM: Data/Cursors/Image with original mapping, no pack
    else Enhanced policy
        CM->>CM: in-repo Enhanced art (default)
        opt CursorPackPath set
            CM->>CM: check packDir/name.ani, then name.cur
            CM->>CM: fall back per cursor to in-repo Enhanced art
        end
        opt scroll cursor with ScrollDirections 8
            CM->>CM: select scroll0..7 by direction index
        end
    end
    CM->>C: new Cursor(name, entry, windowScale, targetPx)
    C->>CF: FromFileSystemEntry(entry, targetPx)
    CF->>ICC: GetBestImage(targetPx)
    ICC->>II: decode BMP DIB or PNG frame
    II-->>ICC: CursorImage
    ICC-->>CF: best-size image
    CF->>CF: sequential frames when seq is absent
    CF-->>C: Images, AnimationFrames
    C->>C: resize residual scale only when width differs from targetPx
    C->>SDL: SDL_CreateColorCursor(surface, hotX, hotY)
```

## Proposed follow-up work packages

Scope revision (2026-12-12). The chain is `WI-X3-01` (OP #951), then `X3-2` (OP #1157), `X3-3` (OP #1158), `X3-4` (OP #1159), and `X3-5` (OP #1164).

`X3-2`, `X3-3`, `X3-4`, and `X3-5` are `Developed`. `X3-3` and `X3-4` are existing OpenProject tickets under WP #217, revised to the scope revision. `X3-5` is a new ticket under WP #217. `X3-6` was dropped by the operator. `Legacy` keeps the original cursor set. `Enhanced` is the default.

| ID | Status | Scope | Prerequisites |
|---|---|---|---|
| [X3-2](https://projects.reid-corp.com/work_packages/1157) | Developed | Multi-size, PNG-frame, and sequential-frame support in the `Data/Ani` cursor parser | `WI-X3-01` |
| [X3-3](https://projects.reid-corp.com/work_packages/1158) | Developed | DPI-aware cursor selection, `Enhanced`/`Legacy` cursor source seam, optional `CursorPackPath`, and `Directions = 8` scroll lookup | X3-2 |
| [X3-4](https://projects.reid-corp.com/work_packages/1159) | Developed | In-repo `Enhanced` RTS cursor SVG art set and deterministic multi-size `.ani` builder | X3-3 |
| [X3-5](https://projects.reid-corp.com/work_packages/1164) | Developed | `Enhanced` preset RTS hover-context cursor mapping and input seams (select, gather, force-attack, attack-move passability, placement valid/invalid, special-power fallback, `Shift`/`Alt` modifier tracking, repair-dock check, 8-way scroll cursor, minimap hover) | X3-4 |
| X3-6 | Dropped (operator, 2026-12-12) | Optional user-installed third-party cursor pack builder (Bibata and game-icons.net with attribution manifest) | X3-3 |

`X3-5` does not implement the unimplemented order generators. `GuardOrderGenerator`, modal `Sell`, and `AddWaypoint` order execution stay out of scope or hook-ready (operator confirmed 2026-12-12).
