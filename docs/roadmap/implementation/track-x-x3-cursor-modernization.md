# X3: Cursor modernization

> Audience: human + agent.
> Phase and dependencies: [Track X](../track-x-fixes-tweaks.md). No dependencies. Sharp cursors at non-unity scale interact with Track G G1; opt-in presets follow the G2 `Faithful`/`Enhanced` convention.

Architecture: [loader architecture diagrams](#loader-architecture-diagrams). Current flow and the proposed opt-in seam are grounded in `WI-X3-01`.

| Card | Status | Scope | Prerequisites |
|---|---|---|---|
| [WI-X3-01](https://projects.reid-corp.com/work_packages/951) | Developed | Evaluate Bibata and game-icons.net cursors, produce comparison examples, assess the loader | none |

Proposed follow-ups are listed in [proposed follow-up work packages](#proposed-follow-up-work-packages). They are OpenProject tickets in status `New`, not yet ready.

## Starting point

- The original set is 52 `.ani` files in the install's loose `Data/Cursors/` tree, mapped from `MouseCursor` INI blocks.
- Loose disk files override archive entries, so same-named `.ani`/`.cur` replacements load without code changes.
- `Cursor` builds SDL hardware cursors from one image per frame. At non-unity `CursorScale`, it resizes that image with ImageSharp, which blurs 32 px originals.
- Desktop cursor themes cover only pointer, busy, and scroll roles. RTS action cursors need a separate source.

## Recommended path

| Role | Source | License |
|---|---|---|
| Pointer, scroll, animated busy | Bibata Cursor, Windows build | GPL-3.0 |
| Action and invalid-action | game-icons.net SVGs, rasterized | CC BY 3.0 |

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
- Single-headed directional scroll arrows are not pinned. `delapouite/plain-arrow.svg` rotated in 45-degree increments is a clean fill for a full pack, pending a pin in X3-4.
- `SCCGuard.ani` combines a geometric pointer primitive with `lorc/checked-shield.svg`. This keeps the original `(4,4)` pointer and shield semantic without mixing GPL-3.0 and CC BY 3.0 assets in one file.

### Pinned sources and licensing

Bibata Cursor:

- Repository: `ful1e5/Bibata_Cursor`. Author: Abdulkaiz Khatri (`ful1e5`).
- Release: `v2.0.7`, published `2024-06-18`. Tag commit `35ccfe209a808e40d6c2ca60a46cbe4faf68b690`.
- Archive: `https://github.com/ful1e5/Bibata_Cursor/releases/download/v2.0.7/Bibata-Modern-Classic-Windows.zip`, SHA-256 `b98eca4077d6e7796ff7e710e4d220ca13439f1118160d1e7b3db9e91fdec2be`.
- License file: `https://raw.githubusercontent.com/ful1e5/Bibata_Cursor/v2.0.7/LICENSE`, GPL-3.0, SHA-256 `fe92c7ac268ce17193b98298336d3793a843a94eba9efc7ad112f9f48ad9b214`.
- Attribution and obligations: retain the copyright notice, GPL-3.0 license text, and modification notices. Provide GPL-3.0 Section 6 Corresponding Source (SVGs and build configuration) for any conveyed binary `.cur` or `.ani` file.
- Verdict: `User-installed optional pack` (recommended). GPL-3.0 matches `LICENSE.md`, and Bibata is standalone non-EA asset data separable from the EA-ported code governed by `LICENSE-EA.md`. Shipping compiled `.cur` and `.ani` files alone fails GPL-3.0 Section 6. Committing the multi-megabyte sources conflicts with repository hygiene and the operator-built pack convention in Track G G12.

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
- Verdict: `User-installed optional pack` (required). CC BY 3.0 is not GPL-3.0 compatible and cannot be relicensed under `LICENSE.md` or `LICENSE-EA.md`. An opt-in pack with a generated `ATTRIBUTIONS.md` keeps CC BY 3.0 assets out of the GPL-3.0 codebase.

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

Smallest working change. Standard multi-size `.ani` and `.cur` files carry PNG frames that `SixLabors.ImageSharp` already references, so no new sprite-sheet format is needed:

- `src/Panopticon.Simulation/Data/Ani/IconChunkContent.cs`: accept `numImages >= 1`, store all entries (mapping 0 to 256), and add `GetBestImage(int targetSize)`.
- `src/Panopticon.Simulation/Data/Ani/IconImage.cs`: detect the PNG signature (`89 50 4E 47 0D 0A 1A 0A`) and decode PNG frames with `SixLabors.ImageSharp`.
- `src/Panopticon.Simulation/Data/Ani/AniFile.cs`, `CurFile.cs`, `CursorFile.cs`: accept an optional `targetPixelSize` (default 32) for best-size selection. Synthesize sequential frames `0..Images.Length-1` using `Rates` or `DefaultFrameDisplayRate` when `Sequence` is null and `Images.Length > 1`.
- `src/Panopticon.Simulation/Input/Cursors/Cursor.cs`: request `targetPx = (int)MathF.Round(32f * windowScale)`. Resize only when `image.Width != targetPx`, applying `targetPx / (float)image.Width` to size and hotspot. Keep the pixel pin alive through `SDL_CreateColorCursor`.
- `src/Panopticon.Simulation/Input/Cursors/CursorManager.cs` and `src/Panopticon.Simulation/Graphics/GraphicsSettings.cs`: add an opt-in user cursor pack path. It defaults to `Original` (`null`) in `GraphicsSettings.Legacy()` and `GraphicsSettings.Enhanced()`. `Legacy` never loads user packs. When a pack path is set outside `Legacy`, `CursorManager` checks `<packDir>/<name>.ani` then `.cur`, with per-cursor fallback to `Data/Cursors/`.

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

Proposed opt-in seam, not implemented. Dashed relations and members marked proposed are the X3-2 and X3-3 additions. The original set remains the default.

```mermaid
classDiagram
    class GraphicsSettings {
        +Legacy() GraphicsSettings
        +Enhanced() GraphicsSettings
        +string CursorPackPath proposed
    }
    class CursorManager {
        +SetCursor(string cursorName, TimeInterval time)
        +string CursorPackPath proposed
    }
    class Cursor {
        +Cursor(string name, FileSystemEntry entry, float windowScale, int targetPx) proposed
    }
    class CursorFile {
        +FromFileSystemEntry(FileSystemEntry entry, int targetPixelSize) proposed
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
    GraphicsSettings ..> CursorManager : pack path proposed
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
    alt Legacy preset or pack path unset
        CM->>CM: Data/Cursors/Image (current path)
    else pack path set outside Legacy
        CM->>CM: check packDir/name.ani, then name.cur
        CM->>CM: fall back per cursor to Data/Cursors/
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

Each is an OpenProject ticket in status `New`, under WP #217. Each keeps the original cursor set as the default.

| ID | Status | Scope | Prerequisites |
|---|---|---|---|
| [X3-2](https://projects.reid-corp.com/work_packages/1157) | New | Multi-size, PNG-frame, and sequential-frame support in the `Data/Ani` cursor parser | `WI-X3-01` |
| [X3-3](https://projects.reid-corp.com/work_packages/1158) | New | DPI-aware native-size cursor selection in `Cursor`, and the opt-in cursor pack seam in `CursorManager` and `GraphicsSettings` | X3-2 |
| [X3-4](https://projects.reid-corp.com/work_packages/1159) | New | Reproducible user-installed cursor pack builder script and attribution manifest | X3-3 |
