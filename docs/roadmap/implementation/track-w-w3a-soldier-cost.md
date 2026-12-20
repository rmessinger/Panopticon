# Track W · W3a: per-soldier simulation cost

> Audience: human overview above the divider; agent-context detail below it.

Profiles and reduces the headless cost of stationary soldiers for the Sedan reference run
([OP #1190](https://projects.reid-corp.com/work_packages/1190)). It continues the scale probe of
[WI-W3a-01](track-w-w3a-sedan-1870.md), whose 160,000-soldier baseline projected 176.7 days per
seed against the 14-day budget of 186.67 ms per frame for 6.48 million frames.

## Method

Probe: `dotnet run --project src/Panopticon.Benchmarks.Simulation -- --soldier-cost --count <n>`.
The probe boots Twilight Flame, places Rangers and Red Guards in the two map halves with the
WI-W3a-01 layout, sets vision and attack range to 1,200, and reports per-frame time, system spans,
GC counters split between startup and measured frames, retained heap per soldier, and one forced
attack-move search per sampled unit with its candidate counts. `--state-hash` writes one SHA-256
digest per logic chunk per frame for same-seed equivalence runs.

Conditions: Intel Core Ultra 7 265K, 20 cores, 125 GiB RAM, Linux, .NET SDK 10.0.109, Release
build, seed 1, 5 warm-up frames, 30 measured frames, three repeats at 10,000 and 40,000 soldiers
and one at 160,000. Baseline engine: `43821f2c3`. Profiles: dotnet-trace sampled thread time.
Figures are wall time per logic frame on the logic thread.

## Baseline and results

| Build | Soldiers | Mean ms (sd) | Median ms | Game logic ms | Peak RSS GiB | Alloc MB/frame | Retained B/soldier |
|---|---|---|---|---|---|---|---|
| baseline | 10,000 | 69.8 (4.1) | 67.6 | 68.0 | 2.48 | 16.0 | 56,612 |
| baseline | 40,000 | 327.2 (11.2) | 288.2 | 320.8 | 7.75 | 77.2 | 56,330 |
| baseline | 160,000 | 2,279 | 1,246 | 2,255 | 29.06 | 555 | 56,210 |
| sleepy heap | 10,000 | 37.8 (0.2) | 34.9 | 35.7 | 2.47 | 2.07 | 57,059 |
| sleepy heap | 40,000 | 194.9 (1.0) | 157.1 | 188.0 | 7.76 | 21.6 | 56,787 |
| sleepy heap | 160,000 | 1,604 | 642 | 1,579 | 29.11 | 336 | 56,668 |
| horde query | 10,000 | 38.6 (0.5) | 35.2 | 36.0 | 2.48 | 1.43 | 57,100 |
| horde query | 40,000 | 182.7 (0.4) | 156.9 | 175.4 | 7.80 | 16.0 | 56,827 |
| horde query | 160,000 | 1,265 | 644 | 1,240 | 29.70 | 255 | 56,717 |
| final | 10,000 | 40.0 (0.1), see note | 34.9 | 38.1 | 2.47 | 0.36 | 57,097 |
| final | 40,000 | 177.7 (0.1) | 155.8 | 170.6 | 7.79 | 0.56 | 56,827 |
| final | 160,000 | 1,200 | 645 | 1,175 | 29.68 | 1.45 | 56,717 |

Each 30-frame window holds one `HordeUpdate` pass frame, which is the maximum frame: 1.5 s at 40k
and 32.3 s at 160k on the baseline, 0.8 s and 17.4 s on the final build. GC pause time in measured
frames is at most 1.1 ms per frame on the baseline and 1.8 ms on the final build. The 10k mean of
the final build includes a one-time cost of its first pass frame (174 ms against 80 ms in later
passes); with 100 warm-up frames the final build measures 39.1 ms per frame against 39.3 ms on the
HordeUpdate build, and its pass frames stay below 80 ms.

## Where game-logic time goes

Share of `GameLogic.Update` inclusive time from the CPU profiles:

| Component | 10k baseline | 40k baseline | 160k baseline | 40k final | 160k final |
|---|---|---|---|---|---|
| `SleepyUpdateList.RebalanceChild` incl. array-store helpers | 76.8% | 66.3% | 43.7% | 18.2% | 12.4% |
| update loop body (per-module `Update()` calls) | 16.5% | 18.0% | 8.0% | 69.6% | 41.2% |
| `HordeUpdate.Update` | 4.5% | 13.4% | 46.6% | 10.2% | 45.1% |
| `AIUpdate.Update` | 1.0% | 1.1% | 0.6% | 1.8% | 1.0% |

Top methods by self time on the baseline at 40k, as share of logic-thread samples:
`SleepyUpdateList.RebalanceChild` 22.7%, `CastHelpers.StelemRef_Helper` 16.4%, `GameLogic.Update`
loop body 11.3%, iterator `MoveNext` 4.0%, `Thread.PollGC` 3.7%, `GameObject.Dispose` 3.7%,
`CastHelpers.StelemRef` 2.5%, `GameObject.LogicTick` 1.0%, `AIUpdate.IsAttackMoveCandidate` 0.8%,
`WeaponAntiFlagsExtensions.CanAttackObject` 0.6%. Inclusive: `GameLogic.Update` 62.6%,
`SleepyUpdateList.RebalanceChild` 41.5%.

## Target acquisition

Idle units never search. Attack-move searches run per unit every 10 frames until a target is
held, with no shroud gate. One forced search at 1,200 units:

| Soldiers | Extent | Search ms mean | Median | Max | Hits | Visited | Passed | Returned |
|---|---|---|---|---|---|---|---|---|
| 10,000 | 1.0 | 1.88 | 1.98 | 3.15 | 64/64 | 16,795 | 7,810 | 7,179 |
| 40,000 | 1.0 | 12.3 | 14.2 | 18.5 | 64/64 | 64,212 | 30,958 | 28,530 |
| 40,000 | 0.5 | 14.3 | 14.7 | 18.9 | 64/64 | 75,395 | 37,188 | 37,188 |
| 40,000 | 0.25 | 14.3 | 14.3 | 19.3 | 64/64 | 81,086 | 40,000 | 40,000 |
| 160,000 | 1.0 | 49.6 | 58.4 | 67.9 | 64/64 | 245,705 | 119,105 | 108,428 |

`--extent` compresses the layout about the map center, so 0.5 is four times the density and 0.25
sixteen times. Visited, passed and returned counts are inflated by the duplicate quadtree entries of
the stale-entry defect (OP #1228, tracked separately). The search code is unchanged by the commits;
the final build measures 12.5 ms at 40k and 51.2 ms at 160k. With attack-move from spawn at 10k, the
first 10 frames average 3.2 s each (about 1,000 searches per frame) and the next 30 average 2.7 s.
Search frequency and cost, not the stationary frame, bound combat at scale.

## Changes

1. Sleepy update heap (`7cad76ea3`). `GameLogic.Update` pops every due module from a binary heap and sifts it back down each frame; an idle infantry object has about 15 update modules that wake every frame. The `List`-based heap touched scattered module objects four to six times per level and stored references through the array-store helper. The heap is now two primitive arrays (wake key and slot) with a slot-indexed module table, the sift finds the end position first and shifts the chain once, and `Peek` builds its assert message lazily. The swap sequence is unchanged, so the order of `Update()` calls is identical.
2. Horde neighbor query (`839b44d81`). `HordeUpdate` runs for every Red Guard on the same frame every 31 frames. Its query enumerated the quadtree through recursive iterators and a LINQ chain into a new list. `Quadtree.FindNearbyInto` performs the same depth-first visit order with an explicit stack and appends to lists reused per module. Quadtree contents and split rules are unchanged.
3. Nationalism upgrade lookup (`596210a6d`). `AddToHorde` runs once per neighbor and resolved `Upgrade_Nationalism` through `GetLazyAssetReferenceByName`, allocating a reference, a closure, a delegate and a lower-cased name per call. The lookup now uses the id that `GetByName` computes for the same name, through the same scope chain, with the by-name call kept as a fallback. The asset is not cached, because asset scopes are popped at runtime.

## Projection (extrapolation)

6.48 million frames at the 30-frame mean above. Budget: 14 days per seed, 186.67 ms per frame.

| Build | 10,000 | 40,000 | 160,000 |
|---|---|---|---|
| baseline | 5.2 days | 24.5 days | 171 days |
| sleepy heap | 2.8 days | 14.6 days | 120 days |
| horde query | 2.9 days | 13.7 days | 95 days |
| final | 3.0 days | 13.3 days | 90 days |

The 160,000-soldier run stays 6.4 times over budget. Combat cost is not in these figures;
attack-move frames at 10k already cost 40 to 80 times the stationary frame.

## Remaining bottlenecks and follow-ups

- `HordeUpdate` pass: every Red Guard on one frame every 31 frames, about 45% of long-run frame time at 160k after the changes. The cost is per-candidate collider tests and `FindBehavior` lookups. Spreading the passes across frames changes behavior timing and needs a decision.
- Update loop body: about 15 no-op update modules per infantry object wake every frame, about 45% of long-run frame time at 160k. Longer sleeps or merging helper modules change update timing and need a decision.
- Attack-move acquisition: one search visits every object in the touched quadtree nodes, 1.9 ms at 10k and 50 ms at 160k, every 10 frames per searching unit. `FindNearbyInto` can replace the iterator path; a range-bounded index or early-exit nearest search needs a design.
- Quadtree stale entries: `GameLogic.CreateObject` inserts each object before it is positioned and `Quadtree.Update` removes by current bounds, so every object keeps a second entry near the map origin. Entries are exactly twice the object count (21,086 against 10,553 at 10k). A fix changes query results; tracked as OP #1228.
- Spawn and teardown at scale: 160,000 soldiers take about 185 s to spawn and two minutes to dispose. `GameLogic` calls `_objects.Contains` on every `SetWakeFrame`, a linear scan.
- `GameObject.LogicTick` boxes an enumerator per object per frame (`ActiveWeaponSet.Weapons.Any`).
- Weapon state transitions log one Info line each through NLog; a 10k combat run writes about 27 MB of log.
- Per-soldier memory: 56 KB managed per soldier plus about 180 KB of working set at spawn.

## Pre-existing defects

- Checkpoint bytes embed lobby state. The skirmish settings record inside `CHUNK_GameStateMap` changes once per run at a frame that varies (observed 15 at 10k; 42 to 51 at 1k): the `_state` field of all 8 slot records goes from 0 to an undefined value such as 113 or 115. It happens in an empty network namespace. Simulation chunks are unaffected. `SkirmishSlot.Deserialize` casts a raw packet byte to the enum without validation (SkirmishSlot.cs:152). Tracked as OP #1230.
- The rule-based skirmish AI iterates `Player.OwnedObjects` and `Player.Enemies`, reference-hashed sets, in an order-dependent way: `RuleBasedAIDecisionPolicy.cs:231`, `:286`, `:293`, `:343`, `:467` to `:481`. Two same-seed games can pick different units or buildings. Tracked as OP #1229.

---

## Agent context

Equivalence evidence: `--state-hash` with seed 7 at 10,000 soldiers, 300 measured frames,
attack-move enabled at measured frame 150. The baseline engine, the sleepy-heap build, the
HordeUpdate build and the final build produce identical digests on every frame for
`CHUNK_GameLogic`, `CHUNK_Partition`, the other eight logic chunks, the deterministic part of
`CHUNK_GameStateMap`, and the random and host sections. The lobby record is digested separately as
`skirmishSettings` and is the only part that differs between any two runs.

Tests: `SleepyUpdateListTests` compares the new heap with a copy of the original under random
operations; `QuadtreeFindIntoTests` compares `FindNearbyInto` with `FindNearby` over a random
churned tree.

Validation commands:

```sh
CNC_GENERALS_PATH="/home/rmessinger/dev/Command and Conquer Generals" dotnet test test/Panopticon.Simulation.Tests/Panopticon.Simulation.Tests.csproj --configuration Release --filter Category!=Interactive
dotnet src/Panopticon.Benchmarks.Simulation/bin/Release/net10.0/Panopticon.Benchmarks.Simulation.dll --soldier-cost --count 40000 --measured-frames 30 --json soldier-cost-40000.json
```
