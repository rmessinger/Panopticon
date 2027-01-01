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

These rows predate the later result sections. After OP #1293 the 160,000-soldier stationary mean is 157.9727 ms, 11.85 days per seed, within the budget; see OP #1293 results.

## Remaining bottlenecks and follow-ups

- `HordeUpdate` pass: answered from a value grid since OP #1293, about 23 ms per frame at 160k against 560 ms before; see OP #1293 results.
- Update loop body: about 96.5 ms per frame at 160k for the `AIUpdate` wakes after OP #1293 slept the two idle modules that woke every frame. Longer sleeps for `AIUpdate` or merging helper modules change update timing and need a decision.
- Attack-move acquisition: answered from a per-owner grid since OP #1235, see OP #1235 results. `AcquireAttackMoveTarget` falls from 26% to 1% of profiled thread time at 10k. Weapon logic is now the larger attack-move cost.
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

## OP #1232 results

Target: 40,000 soldiers, Release mean below 100 ms per logic frame. Status: not met at `05dc4430d`.
Measured with the Method conditions (seed 1, 5 warm-up frames, 30 measured frames).
Raw JSON and logs: `~/log/wp1232`.

Final build `05dc4430d`, 40,000 soldiers, three repeats:

| Run | Mean ms | Median ms | Max frame ms |
|---|---|---|---|
| r1 | 177.8005967 | 153.7463 | 840.2061 |
| r2 | 173.3398733 | 149.5661 | 835.9077 |
| r3 | 166.4681100 | 143.4502 | 802.9555 |
| Repeat mean | 172.5361933 | | |
| Mean of medians | | 148.9208667 | |

Peak RSS 7.77 GiB. Allocation 0.5636 MB per frame (0.5375 MiB). Measured GC per run: 1 gen0, 1 gen1, 0 gen2.

Final build, 10,000 soldiers, three repeats: mean 39.6130011 ms, mean of medians 37.2577167 ms.

Projection (extrapolated, not measured): 172.5361933 ms x 6.48 million frames = 12.94 days per seed.
This is below the 14-day budget (186.67 ms per frame) and above the 100 ms target. No 160,000-soldier run was made for OP #1232.

### Per-pass comparison

Repeat mean and mean of medians, in ms. Each row adds one pass to the row above. The 40k defect baseline is the three-repeat set `defects-40000-r1..r3`.

| Build | Commit | 10k mean | 10k mean of medians | 40k mean | 40k mean of medians |
|---|---|---|---|---|---|
| Defect baseline | 6846eddde | 42.4955878 | 37.5694333 | 194.0494044 | 170.3621833 |
| Quadtree | 3334ee018 | 41.5852544 | 37.9702167 | 184.6288878 | 162.0433500 |
| Weapon | 5761409e8 | 41.5626844 | 36.6528667 | 196.3479700 | 170.0796500 |
| Helpers | 9822c423c | 40.0283278 | 36.0366667 | 186.0441444 | 159.6344000 |
| Infantry elision | 05dc4430d | 39.6130011 | 37.2577167 | 172.5361933 | 148.9208667 |

The intermediate runs overlapped background hash and test work and are non-monotonic. The 40k weapon row is above the defect baseline. No clean per-pass delta is claimed. Only the final three-repeat comparison is the acceptance measurement.

The single preliminary 40k defect baseline run (`defects-40000-prelim`) measured 183.118 ms mean and 159.089 ms median.

### State-hash gates

Probe: seed 7, 10,000 soldiers, 300 measured frames, attack-move at frame 150. Canonical comparison excludes `skirmishSettings`.

| Step | Lines | Canonical differences | Raw differences |
|---|---|---|---|
| True baseline `b9ad1e6d5` to defect fix `6846eddde` | 300/300 | 0 | 291 (`skirmishSettings` only) |
| Defect fix to quadtree `3334ee018` | 300/300 | 0 | 0 |
| Quadtree to weapon `5761409e8` | 300/300 | 0 | 0 |
| Weapon to helpers `9822c423c` | 300/300 | 0 | 0 |
| Helpers to infantry `05dc4430d` | 300/300 | 0 | 0 |

The true baseline has two `skirmishSettings` digests (9 frames, then 291 frames). Builds from `6846eddde` onward have one digest across all 300 frames. The probe still excludes `skirmishSettings` from canonical comparison for compatibility. It can be included now that OP #1230 is fixed on this branch.

### Defect evidence

- OP #1228, `79ecb8266`: stale quadtree entries. The regression test failed before the fix with 2 entries per object and passes with 1. Probe entries and objects at 40k: 40,553 and 40,553. At 10k: 10,553 and 10,553. The true baseline at 10k had 21,086 entries for 10,553 objects.
- OP #1229, `bc7b7523d`: order-dependent rule-based AI selection. Six exact-order regressions failed before the fix and pass after it, with `Player.Id` and `ObjectId` order canonicalized.
- OP #1230, `6846eddde`: enum read past storage in checkpoint writes, fixed with width-aware conversion. 18 wire tests pass and 300-frame settings evidence is stable. The unit tests did not reproduce the stack residue on this JIT.

### Validation

- `Panopticon.Tools.ReplaySketch.Tests`, Release, `Category!=Interactive`: 540 passed, 0 failed (`final-replaysketch-tests.log`).
- `Panopticon.Simulation.Tests`, Release, targeted infantry and scheduler tests: 26 passed, 0 failed (`review-infantry-tests.log`).
- `Panopticon.Simulation.Tests`, combined quadtree, weapon and scheduler filter: 58 passed, 0 failed (`review-perf1-tests.log`).
- `Panopticon.Simulation.Tests`, Release, `Category!=Interactive`, full suite: 4734 passed, 9 failed, 11 skipped (`helpers-simulation-tests-full.log`, helpers stage). All nine failing tests are listed in `test/known-failures.json`. The full-suite run for `05dc4430d` is not in the log set.

### Final 40k profile

Sampled CPU profile of `05dc4430d` at 40k (`infantry-profile40k.analysis.txt`). Shares are of `GameLogic.Update` inclusive time:

| Component | Share |
|---|---|
| `GameLogic.Update` self | 58.2% |
| `HordeUpdate.Update` | 16.8% |
| `SleepyUpdateList.RebalanceChild` | 16.7% |

The per-frame figures from the brief (about 128 ms, 37 ms and 37 ms) imply about 70 profiled frames. The analysis file does not record the frame count. These are profile-share estimates, not independent timings.

### Remaining options

No option below is authorized.

1. Horde pass staggering or timing changes. Profile upper bound about 37 ms per frame mean at 40k. Changes behavior timing.
2. Module sleep, merge or timing changes, or a scheduler redesign for the loop and requeue cost. Profile components about 128 ms and 37 ms per frame. These are not additive, and the saving is not guaranteed.

State-identical micro-optimizations were tried and did not reach the target. A root-requeue and `Peek` cleanup (`cddd6bfbc`) was removed after back-to-back runs showed no speedup.

## OP #1232 approved timing follow-up

Head: `1c2e18df5`. Commits in this follow-up: `3a4ab7101` (Horde stagger), `e8e249ded` (permanent sleep),
`9509e1487` (slow-death sleep), `b71154f2f` (reverts the Horde stagger), `5fa6d782e` (outcome report),
`1c2e18df5` (attack-move banding). Raw JSON, logs and hash files: `~/log/wp1232`.

### Final measurement at 1c2e18df5

Target: 40,000 soldiers, mean below 100 ms per logic frame. Status: met. Conditions as in Method.

| Scale | Repeat means (ms) | Repeat mean (ms) | Repeat SD (ms) | Mean of medians (ms) | Mean frame SD (ms) | Mean of per-run max (ms) |
|---|---|---|---|---|---|---|
| 40,000 | 75.977510, 76.727187, 75.110373 | 75.938357 | 0.809 | 52.617 | 121.185 | 716.923 |
| 10,000 | 18.164953, 18.099790, 17.259093 | 17.841 | 0.505 | 12.064 | 32.295 | 188.685 |

Projection (extrapolated, not measured): 75.938 ms x 6.48 million frames = 5.70 days per seed, against the
14-day budget (186.67 ms per frame). No 160,000-soldier run was made.

### Timing passes

Each row adds one change to the row above, except the no-Horde row, which removes the Horde stagger from the
slow-death build. Intermediate rows were measured with background hash and test work running and are labelled
contended. The final row is the acceptance measurement.

| Build | Commit | 40k mean (ms) | 40k mean of medians (ms) | 40k repeat SD (ms) | 40k mean of per-run max (ms) | 10k mean (ms) |
|---|---|---|---|---|---|---|
| Pre-timing | `05dc4430d` | 172.536 | 148.921 | 5.709 | 826.356 | 39.613 |
| Horde stagger | `3a4ab7101` | 188.353 | 185.742 | 3.676 | 216.792 | 39.346 |
| Permanent sleep | `e8e249ded` | 153.411 | 146.441 | 14.760 | 235.032 | 27.897 |
| Slow-death sleep | `9509e1487` | 94.074 | 90.562 | 1.496 | 117.305 | 20.919 |
| No-Horde comparison | `9509e1487` without stagger | 77.381 | 52.608 | 4.942 | 718.931 | 19.031 |
| Final | `1c2e18df5` | 75.938 | 52.617 | 0.809 | 716.923 | 17.841 |

The pre-timing per-run maxima are 840.206, 835.908 and 802.956 ms.

### Horde stagger finding

Staggering removed the largest frame spikes at 40k (mean of per-run max from 826.356 ms to 216.792 ms), but raised
the 40k mean from 172.536 ms to 188.353 ms. Measured profiles (70 measured frames, 40k):

| Profile | `HordeUpdate.Update` inclusive | Self |
|---|---|---|
| `infantry-profile40k` (`05dc4430d`) | 2.59 s | 1.12 s |
| `horde-profile40k` (`3a4ab7101`) | 6.41 s | 3.06 s |

Other measurements:

- Allocation rose from 0.5375 MiB to 2.8129 MiB per frame. Measured GC per run rose from 1 gen0 and 1 gen1 to
  6 gen0 and 5 gen1.
- Matched interleaved runs, block size 31: mean 181.997 ms. Modulo comparison arm: mean 209.143 ms. The block
  arm is about 13% lower. This supports a spatial or cache locality explanation. No hardware counters were
  collected, so it is not proof.
- Supplied, not measured: no query-result sharing exists between Horde passes, and total quadtree heap visits are
  unchanged.
- The stagger was combined with slow-death sleep. The combined build measured 94.074 ms at 40k. The same build
  without the stagger measured 77.381 ms. `b71154f2f` reverted the stagger. The spike-removal result above is
  kept as evidence for any future staggering design. The final build does not include it. OP #1237 results corrects the measurement part of this finding and implements a position-tile stagger.

### Acquisition A

Attack-move from spawn, 10,000 soldiers, 30 measured frames. Baseline is the build before banding (`5fa6d782e`,
inferred from build gate order; the log does not record the commit). New is `1c2e18df5`.

| Metric | Baseline (ms) | New (ms) | Change |
|---|---|---|---|
| Mean | 1265.504 | 769.423 | -39.2% |
| Median | 18.684 | 583.118 | median rose |
| Max | 20557.116 | 4402.085 | -78.6% |

The median rose because units that keep a target scan locally in more frames. Forced full-range scan microbenchmark
(one search per sampled unit, 64 units): mean 1.054 ms to 0.964 ms; visited 10198 to 10199; returned 4294 to 4224.
The microbenchmark still scans full range by design. Stationary 40k with the same build measures 75.938 ms.

Supplied rule, not in JSON: an attack-move command near scan runs immediately on the normal command update. Near
scans repeat every 10 frames. The full weapon-range scan runs at `frame % 60 == ObjectId % 60`, so each unit waits
0 to 59 frames and then repeats every 60 frames. A full scan replaces a near scan and never runs twice in one frame.
Equal-distance ties go to the lower ObjectId.

### Divergence and outcome evidence

Each build has two 300-line runs for self-determinism. Canonical comparison excludes `skirmishSettings`.

| Comparison | Result |
|---|---|
| Horde, permanent, slow-death, baseline A and new A (each vs its own second run) | 0 raw and 0 canonical differences |
| Horde vs permanent, permanent vs slow-death, Horde vs slow-death | First difference frame 6, `CHUNK_GameLogic`, from wake schedules; all 300 lines differ |
| Baseline A vs new A | First difference frame 156, `CHUNK_GameLogic` and `random`; 150 of 300 lines differ |

Outcome at the end of the 300 measured frames (logic frame 305), 10,000 units:

- Unit set: identical across both builds.
- Target choices: 5617 differ. 39 acquired a target, 558 lost one, 5020 retargeted.
- Casualties 210 to 600 (+390). Survivors 9790 to 9400 (-390). Engaged survivors 9721 to 9202 (-519).
- Each build's two runs produce identical target maps and counts.

The changed acquisition timing alters downstream targeting and random draws. This is measured divergence, not a
determinism failure.

### Latency bounds

Supplied, not in JSON:

- Permanently empty static modules sleep `Forever`. They have zero observable latency and persist their wake. An
  external wake runs the module, which then parks again.
- Functional equal-key pop order changed at pop 37 (ref 62, candidate 17). No pops were lost or duplicated, and
  same-build hashes are stable.
- Slow-death `Initial` effects run synchronously. A parked `OnDie` wake occurs at exactly N+1 ticks, adding at most
  one logic tick (33.3 ms at 30 Hz). Nonzero wake times show no drift. Active death remains per-frame.
- The active slow-death save and load mismatch that predates this work remains. It is not fixed here.

### Validation at 1c2e18df5

| Command or log | Result |
|---|---|
| `Panopticon.Simulation.Tests`, Release, `Category!=Interactive` (`final2-simulation-tests.log`) | 4768 passed, 9 failed, 11 skipped |
| Failing tests | Exactly TF-01 to TF-09 in `test/known-failures.json` |
| `Panopticon.Tools.ReplaySketch.Tests`, Release, `Category!=Interactive` (`final2-replaysketch-tests.log`) | 540 passed, 0 failed |
| Targeted: DistanceBanded and AIUpdate filter | 4 passed, 0 failed |
| Targeted: PermanentIdleSleep, SlowDeathScheduling, InfantryIdleElision filter | 17 passed, 0 failed |
| `dotnet format --verify-no-changes` on the three touched projects | Exit 0 for each |

Verification of the numbers in this section:

```sh
python3 -I ~/log/wp1232/final-doc/verify-final.py
```

### Proposal B: event-driven acquisition (not implemented)

No implementation is authorized here. A ticket for this work requires operator approval.

Design: replace periodic acquisition scans with awareness events.

- Keep the immediate near scan on an attack-move command.
- Emit enemy-enter awareness events in stable ObjectId order.
- Bound the reaction to the next AI tick.
- Keep a deterministic 60-frame fallback scan.
- Handle spawn, move, teleport, death, ownership change and range change events completely.
- Add save and load tests.

Expected gain: removes many periodic scans. Additional acquisition cost reduction estimated at 50 to 80%. Not
measured. Attack-move mean at 10k remains 769 ms under Acquisition A.

Risks: missed events and stale awareness; event-order nondeterminism; target-timing divergence; realism of the
awareness sources; checkpoint compatibility.

## OP #1237 results

Target: remove the 40,000-soldier `HordeUpdate` pass spike without raising the mean. Status: met at `acbda46cd`.
Base: `ea4395760`. Commits: `acbda46cd` (tile phasing and tests) and the commit that adds this section (results).
Raw JSON, logs, hash files and profiles: `~/log/wp1237`.

### Change

`HordeUpdate.Update` returns the delay in [1, UpdateRate] to the next frame congruent to the unit's tile phase.
The phase is the XOR of two odd-prime tile products modulo UpdateRate. A tile is a square of side 8 x Radius,
at least 128 world units, that holds the unit's position; the Red Guard tile is 240 wide. Units in one tile pass
on the same frame, so passes spread over the update period. The first wake stays on the creation frame. A unit
that moves into another tile gets one shortened interval at its next check, then the exact cadence resumes.
The horde logic per update and the persisted state are unchanged.

### Phase strategy comparison

40,000 soldiers, Method conditions, one run per row, with unmodified-build runs interleaved (`s40-*.json`). Rows
from object id modulo to tile side 1024 share one build with a temporary switch (`PANOPTICON_HORDE_PHASE`,
removed before commit). Every switched row keeps the first wake on the creation frame.

| Phasing | Mean ms | Median ms | Max frame ms |
|---|---|---|---|
| unmodified build, four runs | 74.8, 72.9, 78.4, 73.8 | 51.2, 50.7, 54.0, 51.1 | 720.7, 681.6, 756.2, 683.9 |
| unmodified behaviour in the switch build | 73.2 | 50.8 | 684.8 |
| object id modulo UpdateRate | 90.7 | 89.6 | 117.7 |
| creation block of 31 ids | 75.9 | 74.0 | 100.2 |
| tile side 64, two runs | 69.7, 74.8 | 70.0, 74.7 | 93.5, 99.8 |
| tile side 128 | 69.0 | 67.8 | 110.2 |
| tile side 240 (Red Guard), two runs | 71.4, 70.9 | 67.9, 67.4 | 104.8, 107.2 |
| tile side 256 | 66.9 | 57.4 | 98.6 |
| tile side 320 | 76.8 | 61.0 | 157.1 |
| tile side 512 | 68.6 | 51.9 | 201.1 |
| tile side 1024 | 71.1 | 52.2 | 319.7 |

Allocation is 0.53 to 0.56 MiB per frame with 1 gen0 and 1 gen1 collection in every row.

Object id modulo removes the spike but raises the mean by 17 ms. Its updaters on one frame are 31 ids apart, so
no two of them share a candidate or a quadtree leaf and each candidate touch is a cold memory access. The
profile of the reverted `3a4ab7101` build shows the same effect: `HordeUpdate.Update` inclusive time rose from
2.59 s to 6.41 s and self time from 1.12 s to 3.06 s over 70 frames (`~/log/wp1232`). A creation block keeps 15
neighbours of one row on one frame and recovers most of the mean. A position tile keeps a two-dimensional
neighbourhood on one frame, and its mean is below the unmodified pass. Larger tiles give a lower mean and a
higher maximum, because fewer tiles fall on each phase. No hardware counters were collected.

Correction to the Horde stagger finding under OP #1232: `3a4ab7101` also moved the first wake to creation plus
the id phase, which spread the first pass of every unit (list growth, first decal and bonus writes) into the
measured window. That produced its 2.81 MiB per frame of allocation against 0.54 MiB and part of its mean
increase. With the first wake unchanged, allocation is the same for every phasing.

### Final measurement

Method conditions, three repeats, baseline and new builds alternating in one session, both pinned to the
P-cores 2 to 7 of the host (`taskset`), so neither build lands on an E-core. `pinned-*.json`.

| Scale | Build | Per-run mean ms | Repeat mean ms | Repeat SD ms | Mean of medians ms | Mean frame SD ms | Per-run max ms | Mean of per-run max ms |
|---|---|---|---|---|---|---|---|---|
| 40,000 stationary | baseline | 74.5532, 74.8691, 75.9219 | 75.1147 | 0.717 | 52.3773 | 119.058 | 704.1326, 701.8419, 708.0647 | 704.6797 |
| 40,000 stationary | `acbda46cd` | 67.6814, 69.3241, 68.9046 | 68.6367 | 0.853 | 63.1033 | 18.924 | 112.2679, 114.6610, 114.1466 | 113.6918 |
| 10,000 stationary | baseline | 17.7497, 17.3028, 13.9268 | 16.3264 | 2.090 | 12.0046 | 23.069 | 184.3043, 183.4993, 46.1402 | 137.9813 |
| 10,000 stationary | `acbda46cd` | 13.5357, 13.9694, 13.5209 | 13.6753 | 0.255 | 12.1157 | 3.989 | 24.9836, 20.4335, 23.7202 | 23.0458 |
| 10,000 attack-move | baseline | 685.5618, 902.2346, 808.9054 | 798.9006 | 108.682 | 558.8775 | 947.456 | 4006.7893, 4834.1517, 5285.0790 | 4708.6733 |
| 10,000 attack-move | `acbda46cd` | 686.3442, 776.5395, 859.4577 | 774.1138 | 86.582 | 577.0123 | 801.054 | 4007.1757, 4049.4811, 4627.6598 | 4228.1055 |

The 40k mean is 8.6% below the baseline in the same session and the maximum frame is 84% lower. The third 10k
baseline run had a 46 ms pass frame instead of 183 to 184 ms; the pass cost at 10k varies between runs. The
attack-move scenario has a run-to-run SD near 100 ms. Across this session and an earlier unpinned session
(`final-*`, nine runs per build) its means are 772 ms for the baseline and 825 ms for the new build, which is
within the noise; the profiled pair below shows less Horde time in the new build. An earlier unpinned 40k
session that overlapped other host work also gave a lower mean for the new build in every pair:
94.9751 against 72.6821, 71.3346 against 66.8885, 71.6458 against 67.8109 (`final-40k-*.json`).

Projection (extrapolated, not measured): 68.6367 ms x 6.48 million frames = 5.15 days per seed for the new build,
against 5.63 days for the baseline and the 14-day budget of 186.67 ms per frame.

### Profile

Sampled CPU profiles of the baseline and `acbda46cd`, 70 measured frames at 40k, pinned, same session
(`prof-40k-*.speedscope.json`, `analyze.py`).

| Profile | `HordeUpdate.Update` inclusive | Self | `FindInto` inclusive | `AddToHorde` inclusive |
|---|---|---|---|---|
| baseline `ea4395760` | 2.51 s | 1.07 s | 0.31 s | 0.10 s |
| `acbda46cd` | 2.30 s | 1.02 s | 0.16 s | 0.08 s |
| object id stagger `3a4ab7101` (OP #1232) | 6.41 s | 3.06 s | not recorded | not recorded |

Tile phasing keeps the Horde time at the level of the unmodified pass and removes the cache penalty of object id
phasing. In the attack-move scenario at 10k (30 frames, `prof-am10k-*`) `HordeUpdate.Update` takes 0.47 s in the
baseline and 0.37 s in the new build, against 4.62 s and 3.98 s in target acquisition.

### Divergence and outcome evidence

Probe: seed 7, 10,000 soldiers, 300 measured frames, attack-move at frame 150. Canonical comparison excludes
`skirmishSettings`. Two new-build runs and one baseline run.

| Comparison | Result |
|---|---|
| new run 1 against new run 2 | 0 raw and 0 canonical differences over 300 lines |
| baseline against new | all 300 lines differ in `CHUNK_GameLogic` only, first at frame 6, from the persisted wake frames; the other logic sections, `random` and `host` are identical on every frame |

Outcome at the end of the 300 measured frames (logic frame 305):

- Unit set: identical across builds.
- Target map: identical (0 acquired, 0 lost, 0 retargeted); distinct targets 723 in each run.
- Casualties 600 in each run. Survivors 9400. Engaged survivors 9202.

In this scenario the staggering changes no outcome. The horde membership timing has not been measured in a
scenario where units leave or join hordes during combat.

### Latency bounds

- First check: the creation frame, as before.
- Stationary unit: the first delay is in [1, UpdateRate], then one check every UpdateRate frames exactly.
- Unit that moves into another tile: the next check comes 1 to UpdateRate frames after the previous one, then
  the exact cadence resumes. The interval between two checks never exceeds UpdateRate, as before. A unit that
  keeps crossing tile boundaries gets at most one extra check per crossing.
- Horde status granted by a neighbour's pass is still immediate. A unit's own check that may revoke it is never
  more than UpdateRate frames away.
- The sleepy update heap is unchanged.

Tests: `HordeUpdateSchedulingTests` covers the creation-frame wake, the exact cadence, the re-phase bound after
a move to another tile, the tile phase values, independence from object id and from the random state, horde
membership after a pass, and the persisted wake across save and load.

### Validation at `acbda46cd`

| Command or log | Result |
|---|---|
| `Panopticon.Simulation.Tests`, Release, `Category!=Interactive` (`final-simulation-tests.log`) | 4775 passed, 9 failed, 11 skipped |
| Failing tests | Exactly TF-01 to TF-09 in `test/known-failures.json` |
| `Panopticon.Tools.ReplaySketch.Tests`, Release, `Category!=Interactive` (`final-replaysketch-tests.log`) | 540 passed, 0 failed |
| Targeted `HordeUpdateSchedulingTests` | 7 passed, 0 failed |
| `dotnet format --verify-no-changes` on the two touched projects | Exit 0 for each |
| `python3 scripts/check_brace_newline.py .` | Exit 0 |
| MCP run `20261221T205011Z-acbda46c` on `acbda46cd` | 7199 passed, 9 failed (TF-01 to TF-09), 13 skipped, no new failures, no suspected deviation |

### 160,000 soldiers

One run per build, Method conditions, pinned to P-cores 2 to 7, scans off (`k160-*.json`, `k160-load.txt`).
Host load average before and after each run: 5.3 and 9.5 for the new build, 9.5 and 8.5 for the baseline, so
the baseline ran under more background work. The baseline frames outside its pass cost 213 to 262 ms and the
lowest new-build frames 208 to 227 ms, which bounds the effect of that difference.

| Build | Mean ms | Median ms | Max frame ms | Min frame ms | Peak RSS GiB | Alloc MiB per frame | GC gen0/gen1/gen2 |
|---|---|---|---|---|---|---|---|
| baseline `ea4395760` | 984.1783 | 224.9461 | 22993.0878 | 213.1064 | 29.67 | 1.387 | 3/1/0 |
| `acbda46cd` | 753.1035 | 582.7606 | 1906.2827 | 208.0556 | 29.67 | 1.379 | 3/1/0 |

The baseline spends 23.0 s on its single pass frame in the window. The new build spreads the passes over the
window with frames of 208 to 1906 ms: mean 23% lower, maximum frame 92% lower. Retained heap is about 56,670
bytes per soldier in both builds.

Projection at 6.48 million frames, extrapolated from the 30-frame stationary mean; combat cost is not included.
Budget: 14 days per seed, 186.67 ms per frame.

| Soldiers | Build | Mean ms per frame | Days per seed | Against budget |
|---|---|---|---|---|
| 40,000 | baseline | 75.1147 | 5.63 | within |
| 40,000 | `acbda46cd` | 68.6367 | 5.15 | within |
| 160,000 | baseline | 984.1783 | 73.81 | 5.3 times over |
| 160,000 | `acbda46cd` | 753.1035 | 56.48 | 4.0 times over |

Remaining gap for #883: at 160,000 soldiers the mean must fall by another 566 ms per frame. The baseline
frames outside its pass already cost about 225 ms, above the budget, and the amortized horde pass cost of the
new build is about 530 ms per frame. Closing the gap needs a lower per-frame cost outside `HordeUpdate` and a
several-fold reduction of the horde pass cost, which grows with crowd density: one check costs about 285
microseconds at this density against 33 microseconds at 40,000 soldiers.

## OP #1242 results

Target: lower attack-move target acquisition cost without changing stationary behaviour. Status: measured at branch HEAD. The outcome diverges from the baseline; realism judgement is pending operator review.
Base: `3f6eb788f` (A). New: branch `perf-wp1242-squad-spotter` HEAD. Raw JSON, logs, profiles and hash files: `~/log/wp1242`.

### Change

Proposal C. Soldiers given an attack-move order are split into squads. The squad type is `AttackMoveSquad`, tracked in the registry `AttackMoveSquads` on `GameLogic`, independent of `SquadHierarchy`.

- Spotter: the lowest living ObjectId in the squad. It is reassigned immediately on death, leave or arrival. The spotter runs the Proposal A scans unchanged: a 300 m near scan on command and every 10 frames, and a full `AttackRange` scan every 60 frames phased by ObjectId.
- Other members scan only 100 m every 10 frames.
- When the spotter acquires a target, each other member without a valid target reacts after `ObjectId % 10` frames by targeting the nearest enemy within 100 m of the spotted enemy.
- Squads are formed by one helper at the `ConfigureAttackMove(true)` call sites: `OrderProcessor`, `SoldierCostProbe` and its scenario. `TestHarness` runners stay solo, as in A.
- A soldier that receives a new order leaves its squad.
- No RNG draws.
- `AIUpdate` persist version 4 to 5 appends the squad id (Int64 = formation frame << 32 | lowest member index), the pending reaction flag, the due frame and the enemy id. Registry membership is rebuilt after `GameLogic` load. `_nextAttackMoveSearchFrame` stays non-persisted, as in A.

### Parameters

| Parameter | Value | Notes |
|---|---|---|
| `SquadSize` | 10 | Soldiers per squad |
| `SquadCellSize` | 100 m | Ground X/Y cells. Squads are chunked per cell, in lexicographic cell order, then ObjectId |
| `MemberNearRange` | 100 m | Member scan range, every 10 frames |
| `ContactSearchRadius` | 100 m | Radius around the spotted enemy for member reactions |
| Reaction delay | `ObjectId % 10` frames | Per member |

Defaults, not tuned. No tuning sweep was run; the values are those given in the brief.

### Final measurement

Method conditions, Release, pinned to P-cores 2 to 7 (`taskset`), three repeats with build order alternating between runs (`p1-*.json`). The attack-move run covers the first 30 measured frames after the command (attack-move from frame 1). The 300-frame outcome run is separate (see below).

| Scale | Build | Per-run mean ms | Repeat mean ms | Repeat SD ms | Mean of medians ms | Mean frame SD ms | Per-run max ms | Mean of per-run max ms |
|---|---|---|---|---|---|---|---|---|
| 40,000 stationary | A `3f6eb788f` | 69.464, 66.762, 67.375 | 67.867 | 1.417 | 63.630 | 18.599 | 115.321, 111.434, 112.352 | 113.036 |
| 40,000 stationary | new | 68.764, 66.844, 66.947 | 67.519 | 1.080 | 62.643 | 18.562 | 113.119, 110.965, 110.678 | 111.587 |
| 10,000 stationary | A `3f6eb788f` | 13.554, 13.675, 14.368 | 13.865 | 0.439 | 12.149 | 4.324 | 23.796, 24.133, 22.563 | 23.497 |
| 10,000 stationary | new | 13.400, 13.353, 13.379 | 13.377 | 0.023 | 11.274 | 4.465 | 22.200, 24.330, 22.485 | 23.005 |
| 10,000 attack-move | A `3f6eb788f` | 679.551, 679.207, 675.224 | 677.994 | 2.405 | 510.193 | 755.358 | 3935.409, 3972.132, 3972.503 | 3960.015 |
| 10,000 attack-move | new | 481.969, 437.794, 435.429 | 451.731 | 26.214 | 326.930 | 638.113 | 3391.330, 3078.106, 3039.463 | 3169.633 |

- 40,000 stationary: the repeat mean change is -0.5%, within noise.
- 10,000 attack-move: the repeat mean is 33% lower and the median 36% lower.
- Allocation: 29.20 MiB to 16.28 MiB per frame.
- Collections (gen0/gen1): 58/26 to 33/12.
- Peak RSS: 2.71 GiB to 2.65 GiB.

### Profile

Sampled thread time (`dotnet-trace`), 10,000 attack-move, 30 frames, pinned, same session (`prof-am10k-*`).

| Measure | A | New | Change |
|---|---|---|---|
| Thread span | 37.5 s | 26.0 s | -31% |
| `AIUpdate.AcquireAttackMoveTarget` inclusive | 3.59 s (9.57%) | 2.09 s (8.04%) | -42% absolute |
| `WeaponSet.LogicTickFilledSlots` inclusive | 24.28 s (64.68%) | 14.50 s (55.70%) | |
| `FiringWeaponState.OnEnterStateImpl` | 21.41 s (57.04%) | 12.66 s (48.61%) | |

Acquisition is a smaller share of the profile and its absolute cost fell 42%. Most of the gain comes from the fall in weapon-state time. That fall follows from the different engagement pattern in the outcome run below, not from acquisition alone.

### Outcome and divergence evidence

Probe: seed 7, 10,000 soldiers, 300 measured frames, attack-move at frame 150, logic frame 305 at the end (`c2-hash-*`). Canonical comparison excludes `skirmishSettings`.

| Comparison | Result |
|---|---|
| New run 1 against new run 2 | 0 raw and 0 canonical differences over 300 lines; identical target maps |
| A against new | All 300 lines differ. First differing frame per section: `CHUNK_GameLogic` 6, `random` 157. All other sections are identical before frame 157. 156 lines differ only in `CHUNK_GameLogic`, 144 elsewhere |

The `CHUNK_GameLogic` difference from frame 6 comes from the persisted version 5 `AIUpdate` fields, which differ from the start of the run.

Outcome at the end of the run (logic frame 305):

| Metric | A | New | Delta |
|---|---|---|---|
| Casualties | 600 | 749 | +149 |
| Survivors | 9400 | 9251 | -149 |
| Engaged survivors | 9202 | 8922 | -280 |
| Distinct targets | 723 | 789 | +66 |
| Units with a target | 9202 | 8922 | -280 |

Target map changes between A and new: 157 acquired, 437 lost, 5181 retargeted, 5775 total.

This is measured divergence, not a determinism failure. The realism of the new casualty and survivor pattern is pending operator review.

### Validation

MCP run `20261221T231751Z-5cf24690` at `5cf24690b`:

- Totals: 7236 total, 7213 passed, 10 failed, 13 skipped.
- Known failures: 9, the TF-01 to TF-09 set.
- New failure: `WorldBuilderGeospatialImportTests.Import_ReturnsDirtyUnsavedPackageDocument_MatchingOpenPackageOfSamePackage`. It compares temp-directory paths, in code this branch does not touch. The same test failed in runs `20261221T202309Z-e574da0e` and `20261221T200204Z-636896f2` on other branches.
- `suspected_deviation`: 0. Test host crash: none.

| Command or log | Result |
|---|---|
| `Panopticon.Tools.ReplaySketch.Tests`, Release | 540 passed, 0 failed |
| `SquadSpotterAttackMoveTests` | 15 passed, 0 failed |
| `DistanceBandedAttackMoveTests` | 9 passed, 0 failed |
| `dotnet format src/Panopticon.sln --verify-no-changes` | Clean |
| `check_brace_newline` | Clean |

Known gaps:

- No test loads a version 4 `AIUpdate` checkpoint.
- The checkpoint test covers squad state and reaction clearing, not target traces. A restored game does not reproduce a live soldier's targets even for solo soldiers, because `Weapon.Persist` omits `CurrentTarget` and restored quadtree and weapon state differ in the test fixture. This predates #1242.

## OP #1241 results

Target: remove the weapon-fire cost from the 10,000-soldier attack-move path (render list insertion, per-system GPU index buffer creation, per-transition log formatting) without changing simulation outcomes. Status: measured at branch HEAD `670b18344`. Outcome divergence against the base: none.
Base: `6ef6e9c27` (squad spotter, rebased). New: branch `perf-wp1241-weapon-cost`, commits `080f293be`, `b20279868` and `670b18344`.

The first profile and outcome runs used the pre-rebase base `26c06777f`. Its `CHUNK_GameLogic` digests differ from frame 157 onward against builds that contain main's later changes (#489 and others), so every comparison in this section uses `6ef6e9c27`.

### Change

1. `RenderList.AddObject` (`src/Panopticon.Rendering/RenderScene.cs`) appended to the list and re-sorted all entries on every added render object. It now inserts with a stable binary search (`RenderListOrdering.InsertStable`). `RemoveObject` finds its entry by reference equality (`RenderListOrdering.IndexOfReferencePair`). Entries with equal render keys keep insertion order.
2. The `ParticleSystem` constructor created a GPU index buffer per system through `CreateStaticBuffer` (staging buffer, command list, submit and wait). `ParticleShaderResources.GetSharedIndexBuffer` now returns one buffer per `maxParticles` value, owned and disposed by the shader set. The index data is unchanged (`BuildIndices`).
3. `WeaponStateMachine.TransitionToState` logged one Info line per transition with an eagerly formatted string. It now logs at Debug inside an `IsDebugEnabled` guard, with the same message text.

### Parameters

| Parameter | Value |
|---|---|
| Harness | `Panopticon.Benchmarks.Simulation --soldier-cost`, Release |
| CPU affinity | cores 2 to 7 (`taskset`) |
| Profile and outcome runs | 10,000 soldiers, seed 7, 300 measured frames, attack-move at frame 150 (`--seed 7 --attack-move-at 150`) |
| Outcome runs | `--outcomes --state-hash` |
| Attack-move timing | 10,000 soldiers, 30 measured frames (`--attack-move`) |
| Stationary timing | 40,000 soldiers, 30 measured frames |
| Allocation | 10,000 soldiers, attack-move, 30 frames |
| Host load | average about 4.8 from other sessions during the timing runs |

Timing runs were interleaved, with three repeats per build.

### Final measurement

Per-run means in ms. Base is `6ef6e9c27`, branch is `670b18344`.

| Scenario | Base | Branch |
|---|---|---|
| 10,000 attack-move, 30 frames, repeat means | 597.4, 510.8, 514.4 (mean 540.9) | 72.1, 164.5, 68.9 (mean 101.9); two extra repeats 84.4, 86.8 |
| 10,000 attack-move, 30 frames, mean of medians | 380.2 | 94.5 (extra repeats 83.3, 85.8) |
| 10,000 attack-move, 30 frames, mean of per-run max | 3961.5 | 208.1 (extra repeats 113.0, 113.9) |
| 10,000, 300 frames, whole-run frame mean | 2096.3, 1897.0, 2180.8 | 42.2, 52.5, 46.4 |
| 10,000, 300 frames, max frame | 24.2 s, 21.4 s, 26.7 s | 571, 575, 580 ms |
| 10,000, 300 frames, median | 56.0, 66.6, 58.2 | 28.0, 30.2, 27.9 |
| 40,000 stationary, 30 frames | 68.9, 69.0, 72.8 (mean 70.2, SD 2.2) | 70.6, 73.4, 70.9 (mean 71.6, SD 1.6) |

- The branch repeat at 164.5 ms ran under host load and is kept in its set. The two extra branch repeats were run afterwards.
- At 40,000 stationary, the means show no regression beyond noise. Allocation is 0.54 MiB per frame in both builds.
- After the attack-move order, base frames climb to 5 to 10 s each. Branch frames settle between 30 and 120 ms. The remaining first-cycle frame of about 575 ms after the order is a first-use cost and does not recur.

Allocation per frame:

| Scenario | Base | Branch |
|---|---|---|
| 10,000 attack-move, 30 frames | 16.28 MiB | 14.20 MiB |
| 10,000, 300 frames | 8.84 MiB | 6.85 MiB |

### Profile

Sampled with the dotnet-trace sample profiler, evented speedscope output.

| Stage | Key figures |
|---|---|
| Base, 10,000, 300 frames, attack-move at 150 | Profiled mean frame 1869 ms, max 23.3 s. `WeaponStateMachine.Update` 96.5% of the simulation thread; `FiringWeaponState.OnEnterStateImpl` 94.1%; `FXList.Execute` 93.9%. Within `FXList.Execute`: `List.Sort` 81% (render list re-sort) and the `ParticleSystem` constructor 12.8% (`CreateStaticBuffer`). `DamageNugget` 3.4%. |
| After change 1 only | Weapon logic 51% of the logic tick. `ParticleSystem` constructor 33.8% (`CreateStaticBuffer` 32.4%). `W3dModelDraw.UpdateConditionState` 2.5%. NLog 2.0%. |
| After change 2 only (before change 3) | Logic tick 14.05 s total. `GameLogic.Update` 72% (attack-move target search in `AIUpdate`; quadtree `Find` 32%). `Scene3D.LogicTick` 25%: `WeaponStateMachine.Update` 21.5%, `FXList.Execute` 7.8%, `ParticleSystem` constructor 2.7%, `UpdateConditionState` 3.3%. NLog console write 3.3%. Profiled mean frame 45 ms. |
| Base, 40,000, 90 frames, attack-move at 60 | `WeaponStateMachine.Update` 64.4% of the logic tick. `FXList.Execute` 56.4%, of which `List.Sort` 46.8% and the `ParticleSystem` constructor 9.6%. `DamageNugget` 3.9%. `AcquireSquadAttackMoveTarget` 31.8%. |

The weapon logic share of the simulation thread was 55.7% before this work. In the profiled logic tick after change 2 it is about 22% (`WeaponStateMachine.Update` 21.5%).

No profile was taken after change 3. The pre-change log volume was about 27 MB per 10,000-soldier attack-move run; no post-change log volume was recorded. Allocation per shot was not measured because the probe has no shot counter.

### Outcome and divergence evidence

Probe: seed 7, 10,000 soldiers, 300 measured frames, attack-move at frame 150, `--outcomes --state-hash`. Base `6ef6e9c27` against the branch build, with two runs of the branch build.

| Comparison | Result |
|---|---|
| Base against branch run 1 | 0 raw and 0 canonical differing lines of 300; first differing frame none; 0 sections differ |
| Base against branch run 2 | 0 raw and 0 canonical differing lines of 300; first differing frame none; 0 sections differ |
| Branch run 1 against run 2 | 0 differences |

| Outcome metric | Base | Branch |
|---|---|---|
| Casualties | 749 | 749 |
| Survivors | 9251 | 9251 |
| Engaged survivors | 8922 | 8922 |
| Distinct targets | 789 | 789 |
| Units with a target | 8922 | 8922 |
| Target map changes | 0 | 0 |

Combat fidelity, RNG use and the projectile model are unchanged. Only the render list ordering of equal-key entries (stable insertion order in place of an unstable sort) and the log level changed.

### Validation

| Command or log | Result |
|---|---|
| `RenderListOrderingTests` | 10 passed, 0 failed |
| `ParticleIndexBufferCacheTests` | 6 passed, 0 failed; 16 existing `ParticleSystem` tests passed |
| `WeaponStateMachineLoggingTests` | 2 passed, 0 failed |
| `Weapon` filter, `Panopticon.Simulation.Tests` | 52 passed, 0 failed, 5 skipped (`Shogun2WeaponTests`) |
| `Panopticon.Tools.ReplaySketch.Tests`, Release | 541 passed, 0 failed |
| `dotnet format src/Panopticon.sln --verify-no-changes` | Clean |
| `check_brace_newline` | Clean |

MCP run `20261224T151400Z-8a410786` at `8a4107862` (the branch HEAD, which also validates the stack below it):

- Totals: 7721 total, 7692 passed, 9 failed, 20 skipped.
- Known failures: 9, the TF-01 to TF-09 set. New failures: none. Inherited from main: none.
- suspected_deviation: 0. Test host crash: none.

### Follow-ups

- `AcquireSquadAttackMoveTarget` quadtree search is now the largest attack-move cost (OP #1242 scope).
- `RenderBucket._renderObjects.Remove` and `RenderList.RemoveAt` remain O(n).
- First-use cost frame of about 575 ms after a mass attack-move order.
- Allocation per shot needs a shot counter in the probe.
- Headless runs still create GPU vertex buffers per particle system.
- A profile and log-volume measurement after change 3 are not recorded.

## OP #1273 results

Target: index repeated object-kind and object-definition queries without changing simulation outcomes. Status: implementation, equivalence checks and performance evidence recorded. No regression was detected at this noise level. The MCP run for this branch is cited in the pull request. Base: `origin/main` at `d560d3652`. Object-kind buckets are lazy and ordered by object slot index; definition buckets are lazy and use the same ordering. Entries remain indexed while destroyed and are removed on world deletion. The index is not persisted.

Player-owned buckets are updated by the owned-object add and remove methods. An O(1) count guard detects membership-count mismatch, but cannot detect direct replacement with an equal-count set. `GameObject.Definition` is a readonly reference (`GameObject.cs:153`), but the shared `ObjectDefinition` is mutable: `KindOf` has an internal setter and `CommandSetUpgrade` changes its `CommandSet`. No runtime `KindOf` write was found in production code; the production writes are in generated-definition construction and unit materialization.

Six object-index tests pass. A seed 7, 10,000-soldier, 300-frame attack-move-at-frame-150 comparison produced identical base and branch hash files, SHA-256 `23d05e479a00b84907f6933f5582e145cc550afe3ca260ce8e872bdfe3b8af11`.

### AI decision evidence

The natural installed-list fixture remains invalid for this map: both base and branch fail while processing frame 61 with `Panopticon.InvalidStateException: object built outside of map bounds`. The error occurs in `OrderProcessor.Process` on both revisions.

The active synthetic probe uses the installed America build list with its 13 locations deterministically rebased to a 5-column grid, 140 world units apart, beginning at `(150,150)`. The setup sets the AI bank to 100,000 and seeds completed USA command center and barracks, a GLA enemy command center, and three Rangers. Seed 7, rule-based policy and decision cadence are unchanged. No game rules are modified.

Over 600 frames, each revision produced 10 AI decisions. Each returned one `CreateUnit` and nine `ForceAttackObject` orders, with nine `SetSelection` orders; build and gather orders were zero. Base and branch hash files are identical, SHA-256 `e3418dcba9f91c2402a406beb99ef3a36b59561946d6c7cbe3009b067b29f802`. The selected build list, buildable structure query, attack force and offensive target were non-empty. The list's only buildable entry was the already-owned command center, so no `BuildObject` order was expected. Gathering had no harvester or supply point.

The state-buildout order site is covered by `SkirmishAIEconomyBuildoutTests.DecisionTick_WithMatchingBuildList_EmitsBuildObjectOrder`. Gathering is covered by `RuleBasedAIDeterminismTests.IssueGatherOrders_WithPreferredSupplyCenters_AssignsLowestIndexHarvestersToLowestIndexCenter` and `IssueGatherOrders_WithFallbackGatheringCenters_ChoosesLowestIndexCenter`.

### Performance measurements

All timings are milliseconds. Raw files and logs are under `~/log/wp1273`. The stationary probe used seed 7, 40,000 soldiers, 5 warm-up frames and 30 measured frames. AI was disabled and the run had no object creation or death after setup. Runs 1 to 3 had one-minute host load from 5.48 to 18.03. Runs 4 to 8 had load from 2.86 to 7.94; revision launch order alternated.

| Pair | Base mean | Base median | Base max | Branch mean | Branch median | Branch max | Mean delta |
|---|---:|---:|---:|---:|---:|---:|---:|
| 1 | 73.493 | 65.771 | 121.265 | 74.124 | 67.862 | 125.277 | +0.630 |
| 2 | 74.274 | 71.514 | 120.773 | 73.720 | 67.924 | 122.775 | -0.554 |
| 3 | 72.118 | 66.253 | 119.983 | 86.077 | 72.830 | 186.522 | +13.960 |
| 4 | 71.273 | 66.928 | 119.317 | 73.957 | 67.235 | 126.637 | +2.684 |
| 5 | 69.263 | 64.248 | 116.620 | 71.362 | 66.464 | 119.811 | +2.100 |
| 6 | 70.125 | 64.817 | 116.241 | 69.544 | 65.268 | 117.004 | -0.580 |
| 7 | 69.497 | 64.263 | 116.657 | 69.742 | 64.509 | 116.457 | +0.246 |
| 8 | 71.153 | 66.843 | 115.410 | 71.464 | 65.852 | 121.085 | +0.312 |

Across eight runs, the median of run means is 71.21 ms for base and 72.59 ms for branch. The median of frame medians is 66.012 ms for base and 66.850 ms for branch. The median paired mean difference, branch minus base, is +0.47 ms. The 86.077 ms branch result in pair 3 is retained; its cause is not established. The five later pairs did not repeat that outlier. No regression was detected at this noise level. These measurements do not establish zero cost or an improvement.

The AI scale probe uses seed 7 and a synthetic setup loaded from the installed America build list. Each size has two fresh owners with exactly the listed number of objects: America has a command center, barracks and `N-2` Rangers; China has a GLA command center and `N-1` dozers. A throwaway game warms the actual policy code. Separate fresh fixtures record first production and attack activation, then 200 direct policy calls on a fixed object/world snapshot. Calls are not host-stepped, host frames and AI decision ticks remain zero, and returned orders are not dispatched. The context tick advances per call; object counts, indexes and world state do not churn. No game rules or policy cadence are changed. The setup returns `CreateUnit` and `ForceAttackObject` orders, but does not emit a structure-build order.

Measured policy-call timings are microseconds. Each row reports the 200 measured calls from one CSV. `Allocated bytes/call` is the CSV allocated-byte total divided by 200. P95 is the probe's logged percentile.

| Objects per owner | Pair | Revision | Mean | Median | P95 | Max | Max tick | Allocated bytes/call | Calls with GC |
|---:|---:|---|---:|---:|---:|---:|---:|---:|---:|
| 400 | 1 | Base | 160.244 | 157.150 | 173.900 | 863.800 | 5 | 45,664 | 0 |
| 400 | 1 | Branch | 64.493 | 63.300 | 71.600 | 190.400 | 5 | 39,032 | 0 |
| 400 | 2 | Base | 163.394 | 158.750 | 178.800 | 642.400 | 5 | 45,664 | 0 |
| 400 | 2 | Branch | 50.854 | 49.100 | 60.200 | 71.700 | 30 | 39,032 | 0 |
| 400 | 3 | Base | 124.079 | 118.900 | 138.700 | 624.300 | 5 | 45,664 | 0 |
| 400 | 3 | Branch | 70.120 | 68.950 | 76.300 | 199.100 | 33 | 39,032 | 0 |
| 2,000 | 1 | Base | 637.126 | 551.250 | 732.000 | 10,658.900 | 54 | 204,688 | 2 |
| 2,000 | 1 | Branch | 288.628 | 177.750 | 317.600 | 11,194.500 | 63 | 172,456 | 2 |
| 2,000 | 2 | Base | 677.956 | 611.000 | 688.600 | 5,108.100 | 50 | 204,688 | 2 |
| 2,000 | 2 | Branch | 280.134 | 179.900 | 325.200 | 12,895.300 | 52 | 172,456 | 2 |
| 2,000 | 3 | Base | 674.383 | 581.000 | 775.400 | 11,604.000 | 51 | 204,688 | 2 |
| 2,000 | 3 | Branch | 261.478 | 176.900 | 270.800 | 8,148.400 | 63 | 172,456 | 2 |

At 2,000 objects, each run's maximum measured sample coincides with a gen0/gen1 collection row in the CSV. This was verified in all six CSVs. The second-largest sample does not consistently coincide with a collection. Maxima are retained rather than averaged away. At 400 objects, no measured calls recorded a GC. Direct fixed-snapshot calls measure query behavior, not index maintenance under creation, destruction or ownership churn.

At 2,000 objects, branch means and medians are lower in these fixed-snapshot runs, while branch maxima remain 8.148 to 12.895 ms versus 5.108 to 11.604 ms on base. Every one of those maxima coincides with a gen0/gen1 collection. The isolated query measurements do not characterize GC tails or active-index churn in a live changing game.

First activation is measured separately after code warm-up and on fresh fixtures. Times are microseconds. Base does not contain the derived object index; branch index state changes from uninitialized to activated on the first relevant query.

| Objects per owner | Revision | First production, pairs 1/2/3 | First attack, pairs 1/2/3 |
|---:|---|---|---|
| 400 | Base | 476.8, 505.3, 506.5 | 470.6, 487.6, 416.8 |
| 400 | Branch | 467.2, 347.5, 487.7 | 530.7, 481.5, 510.1 |
| 2,000 | Base | 1,382.3, 1,438.4, 1,405.0 | 1,330.6, 1,389.3, 1,551.9 |
| 2,000 | Branch | 691.8, 837.9, 705.9 | 2,838.5, 2,876.5, 2,803.9 |

At 2,000 objects, first attack activation is about 1.4 ms higher on branch in this fixture, once per fresh player/game activation. The owner and enemy indexes activate on that branch call, consistent with first-use bucket construction. Wall time does not isolate bucket construction as the exclusive cause.

The earlier 600-frame host timing probe recorded attack decision tick 2 at 2.1384, 1.9398 and 1.9882 ms on base, and 2.9654, 3.0053 and 2.9930 ms on branch. Its setup ran a production-query preflight before host stepping, so those samples are not clean first-use measurements and do not isolate the cause of the delta. The host/hash fixture adds three Rangers at host frame 60, after the first policy decision activated index buckets. No object deaths are documented in that fixture. The 40,000-soldier probe has AI disabled and no measured object churn. In the scale probe, all objects are seeded before index activation and the measured snapshot is unchanged.

Index maintenance is not covered by these query timings. `ObjectKindIndex.Add` and `Remove` check each active kind bucket, then update an applicable definition bucket. A matching bucket uses binary search followed by list insertion or removal, which can shift O(n) entries. Removal can fall back to an O(n) reference search. Object creation or removal therefore checks O(B) active kind buckets plus affected bucket shifts and the definition bucket. An ownership change performs removal and addition, with the corresponding old-owner and new-owner work. The 40,000-soldier timing does not exercise active player-index churn.

### Validation

| Command or log | Result |
|---|---|
| Object index tests | 6 passed, 0 failed |
| Targeted simulation tests | 18 passed, 0 failed |
| `Panopticon.Simulation.Tests`, Release | 5681 passed, 11 failed, 18 skipped; 9 known failures |
| `Panopticon.Tools.ReplaySketch.Tests`, Release | 546 passed, 0 failed |
| P7 targeted tests | 2 passed, 0 failed |
| P6b targeted tests | 5 passed, 0 failed |
| Source builds, base and branch | Passed with 0 errors and 34 warnings each |
| `dotnet format --verify-no-changes` | Passed |
| `check_brace_newline` | Passed |

The road-package test fails because package output contains `GEO-PKG-046`, which the test's list of informational codes does not include; the same failure occurs on base and is tracked by OP #1269. The projectile pool test expected 8 model constructions and observed 9 in the full-suite run. `ModelInstance.ConstructionCount` is a static process-wide counter updated with `Interlocked`. The isolated projectile test passes on both revisions. The same one-over failure occurred without this change in MCP runs `20261225T071231Z-6bc993fc` (expected 8, actual 9) and `20261225T095221Z-485487e0` (expected 1000, actual 1001), so it is an existing intermittent failure, tracked by OP #1290. MCP runs skip the road-package test, so they neither confirm nor rule out this failure. It is unrelated to this change. The simulation suite took 14 minutes 43 seconds.

### Scan survey

Classification describes the scan's disposition in this change. Converted means the query now uses an index. Cold means the scan remains and is not treated as a suitable indexed query.

| Location | Classification | Reason |
|---|---|---|
| `Game.cs:177` | Cold | First-match world query; not a repeated narrow lookup. |
| `Game.cs:221,258` | Cold | Rendering and set synchronization paths. |
| `RuleBasedAIDecisionPolicy.cs:265` | Converted | World supply-source kind query. |
| `AutoHealBehavior.cs:63`, `CleanupAreaPower.cs:26` | Cold | Broad ownership and kind masks do not map to one suitable bucket. |
| `GameObject.cs:873` | Cold | Definition name, ownership and world-membership checks have different predicates. |
| `BattlePlanUpdate.cs:190` | Cold | Multi-kind mask and destroyed world-membership check. |
| `FireWeaponUpdate.cs:68` | Cold | Damage and death ordering is significant. |
| `SpecialPowerOrderGenerator.cs:90` | Cold | Reverse last-built ordering is observable. |
| `Player.cs:391` | Cold | Mutating upgrade scan. |
| `Player.cs:418` | Cold | World prerequisite existence differs from owned membership. |
| `Player.cs:106` | Cold | Legacy `GetEnergy` world scan is not a narrow kind query. |
| `LocalOccupancyWindow.cs:28` | Cold | Negative kind filters do not select one narrow bucket. |
| `RtsSimulationDomainModel.cs:52` | Cold | Capture is order-sensitive. |
| `Player.cs:127` | Cold | Energy balance sums heterogeneous owned objects. |
| `VictoryConditionRule.cs:21,57,96`, `VictorySystem.cs:356` | Cold | Existential and minimum selection remain cold. |
| `SquadHierarchy.cs:222,232` | Cold | Squad assignment order is significant. |
| `RuleBasedAirCommanderDecisionPolicy.cs:58,90,91` | Cold | Tie-breaking and first-match behavior. |
| `NeuralGeneralPolicy.cs:57,61`, `NeuralNetworkAIDecisionPolicy.cs:72-108` | Cold | Existential and count queries remain cold. |
| `RuleBasedAIDecisionPolicy.cs:176,231,286,295,326,346,416,444,454,464,472,488` | Converted | Owned kind and definition queries now use indexed buckets. `TrySelectAttackForce` is converted because both callers sort the force in `CreateAttackOrders`. |
| `RuleBasedAIDecisionPolicy.cs:418` | Cold | Queued production still scans queues across all producers. |
| `SquadHierarchy.cs:118` | Cold | `ToDictionary` enumerates owned objects to build a lookup. |
| `GameObject.cs:327` | Not a scan | `Owner.OwnedObjects.Contains(this)` is a membership check. |

`CanAttack` is fixed from kind at construction, so the indexed kind bucket is retained as the candidate source and the live predicate remains. No cold scan above is claimed as converted.

## OP #1293 results

Target: mean frame time at 160,000 stationary soldiers at or below 186.67 ms (14 days per seed at 6.48 million frames) without changing battle outcomes. Status: frame budget met at `f46522015`. Change 1 is state-identical. Change 2 is a wake-schedule change that alters combat outcomes in the probe scenario and was approved by the operator on 2026-12-26. Base: `4e8ee04f9` (origin/main). Commits: `7230b08c3` (horde neighbour index) and `f46522015` (idle module sleep). Raw JSON, logs, hash files and profiles: `~/log/wp1293/final`.

### Change

Change 1 (`7230b08c3`). `HordeUpdate` reads both of its queries (Radius and RubOffRadius) from `HordeNeighbourIndex` instead of the quadtree. The index is a derived grid over the objects that own a HordeUpdate: cells of 8 world units, a per-cell maximum radius, one overflow list for radii above 32. Each entry is a copy of the collider values the quadtree predicate reads (world sphere, AABB, world box for box and cylinder colliders) plus owner, definition and module references, so a query tests cell entries as values and touches no GameObject per candidate. Objects with several colliders or a non-standard rough collider are tested through their live colliders. `HordeNeighbourQuadtree`, a decorator over the scene quadtree, maintains the index at every quadtree insert, remove and update, so AddObject, DestroyObject, UpdateColliders, ShowCollider, HideCollider, RebuildColliders and the AIUpdate quadtree update all keep it in step without call-site changes; an owner change updates the stored owner. The query reproduces the quadtree predicate (query circle against the candidate AABB, then the 3D and the 2D rough test) with the same float operations: `SphereCollider.RoughCirclesTouch` and `SphereCollider.QueryBounds` are shared with the collider code, and a differential test compares the index with the quadtree over random spawn, move, teleport, death, owner, alliance and collider-shape changes. Alliance and type filters use a per-query owner table. `AddToHorde` on a neighbour is skipped while the horde flag, the weapon-bonus bit and the terrain decal are current; each writer invalidates explicitly: `GameObject.RemoveWeaponBonusType`, `GameObject.Owner`, `Drawable.SetTerrainDecal`, `ArmorUpgrade.OnUpgrade`, `Player.AddUpgrade` and `HordeUpdate.Load`. A ChemSuit decal is still overwritten by the horde decal on the next matching pass. The index is not persisted and is rebuilt on load. Tile phasing and `NextDelay` are unchanged.

Change 2 (`f46522015`). An idle `ProductionUpdate` (empty queue, closed door, no ActivelyConstructing flag) sleeps Forever. It is woken for the frame its turn falls on by the queue additions (`QueueProduction`, `Spawn`, `SpawnPayload`, `QueueUpgrade`), by `CloseDoor(int)` from outside its own update, and by the ActivelyConstructing writes in `DozerAndWorkerState` and the inspector toggle. `AutoFindHealingUpdate` sleeps until its countdown's next reset and derives the persisted countdown, also across disabled periods and load. The allowed difference is the persisted wake frames in `CHUNK_GameLogic`; the measured consequence is below.

A per-module horde query cache keyed on quadtree and owner revisions was rejected: it helps only when nothing nearby moves, so it gives nothing to marching or fighting crowds.

### Final measurement

Method conditions (Release, seed 1, 5 warm-up frames, 30 measured frames), pinned to cores 2 to 7 of the host (`taskset`), interleaved in one session. Three builds: base `4e8ee04f9`, change 1 only `7230b08c3`, both changes `f46522015`. The 160,000-soldier rows interleave base against both changes in two pairs; the change-1-only runs at 160,000 followed in the same session and were not interleaved. The other rows cycle base, change 1, both changes three times.

160,000 soldiers, stationary (two runs per build):

| Build | Per-run mean ms | Mean ms | Mean of medians ms | Mean frame SD ms | Per-run max ms | Mean of per-run max ms |
|---|---|---|---|---|---|---|
| base | 649.7081, 712.4774 | 681.0927 | 537.7038 | 508.609 | 1734.2, 2353.2 | 2043.6602 |
| change 1 only | 242.8809, 259.3081 | 251.0945 | 249.7401 | 32.6498 | 325.7, 323.8 | 324.7484 |
| both changes | 156.4347, 159.5108 | 157.9727 | 150.0098 | 30.8220 | 236.3, 243.8 | 240.0662 |

40,000 soldiers, stationary (three runs per build):

| Build | Per-run mean ms | Mean ms | Mean of medians ms | Mean frame SD ms | Per-run max ms | Mean of per-run max ms |
|---|---|---|---|---|---|---|
| base | 68.8542, 68.3455, 68.4336 | 68.5445 | 63.7948 | 18.7228 | 115.4, 115.6, 110.5 | 113.8311 |
| change 1 only | 55.4402, 55.0770, 57.9989 | 56.1720 | 54.1861 | 8.2726 | 84.6, 84.8, 109.7 | 93.0541 |
| both changes | 35.9817, 35.6266, 35.0843 | 35.5642 | 33.9180 | 7.7734 | 74.2, 72.5, 71.7 | 72.7886 |

10,000 soldiers, attack-move, 30 measured frames (three runs per build):

| Build | Per-run mean ms | Mean ms | Mean of medians ms | Mean frame SD ms | Per-run max ms | Mean of per-run max ms |
|---|---|---|---|---|---|---|
| base | 61.7393, 62.3671, 61.8581 | 61.9882 | 61.4607 | 9.8544 | 79.5, 81.9, 92.4 | 84.5960 |
| change 1 only | 72.2181, 61.3336, 63.4524 | 65.6680 | 64.8101 | 10.2281 | 102.0, 78.0, 86.3 | 88.7893 |
| both changes | 59.6174, 58.0848, 57.8585 | 58.5202 | 58.4261 | 9.8058 | 74.4, 84.1, 91.5 | 83.3423 |

10,000 soldiers, attack-move, 300 measured frames (one run per build, direction only):

| Build | Mean ms | Median ms | Max frame ms |
|---|---|---|---|
| base | 43.9033 | 34.7211 | 172.8838 |
| change 1 only | 43.5574 | 34.6863 | 136.9640 |
| both changes | 41.2559 | 30.7279 | 128.8501 |

- The 160,000-soldier mean falls 76.8% against base (681.0927 to 157.9727 ms) and is 15.4% below the 186.67 ms budget. Change 1 alone removes 430.0 ms and stays 34.5% over budget; change 2 removes a further 93.1 ms.
- Lowest frames at 160,000: 206.5 and 208.1 ms on base, 207.5 and 207.6 ms with change 1 only, 124.9 and 126.2 ms with both changes. Peak RSS is 29.32 GiB on base and 29.04 GiB with both changes. Allocation is 1411.7 KiB per frame on base and 612.5 KiB with either change; measured GC is 1 gen0 and 1 gen1 collection with both changes and 3 gen0 on base.
- 40,000 stationary: the mean is 48.1% below base with both changes. 10,000 attack-move: change 1 alone is neutral within about 2% (its 72.2181 ms run was uniformly slow, median 68.6629 ms, which points to host contention; without it the mean is 62.39 ms), so index upkeep for moving units costs about what the query saves there; both changes are 5.6% below base.
- Host load average before the runs was at most 4 (1-minute) except as noted for the contended run.

### Profile

Sampled thread-time profiles of `GameLogic.Update`, ms per frame over the last 30 measured calls. Caveat: the before profile was taken on `7ecec6c1e` (the base before the rebase of this branch) and the after profile on `f46522015` on a quiet host, with profiling overhead (profiled mean 164.8 ms against 157.9727 ms unprofiled). The two are indicative, not a controlled pair.

| Component | Before | After |
|---|---|---|
| `HordeUpdate.Update` | 560.0 | 23.0 |
| of which `AddToHorde` | 32.8 | 0.0 |
| update loop body (scheduler cost of the remaining wakes) | 199.3 | 96.5 |
| `SleepyUpdateList.RebalanceChild` | 23.1 | 9.1 |
| `AIUpdate.Update` | 17.0 | 12.0 |
| `GameLogic.Update` total | 799.4 | 140.6 |

The largest remaining item is the loop body of the 160,000 `AIUpdate` wakes.

### Divergence and outcome evidence

Probe: seed 7, 10,000 soldiers, 300 measured frames, attack-move at frame 150, logic frame 305 at the end. Canonical comparison excludes `skirmishSettings`.

| Comparison | Result |
|---|---|
| base against change 1 | 0 raw and 0 canonical differences over 300 lines; identical outcomes; same hash file, SHA-256 `23d05e479a00b84907f6933f5582e145cc550afe3ca260ce8e872bdfe3b8af11` |
| both changes, run 1 against run 2 | 0 differences over 300 lines; identical target map; SHA-256 `1e915fd53e2cb1745b814950b56f52e7f91a2a60603c77dd00edbf39c3eb8d16` |
| base against both changes | `CHUNK_GameLogic` differs on all 300 lines, first at frame 6 (persisted wake frames). `random` differs on 113 lines, first at frame 157. Every other section is identical on all 300 lines |

Outcome at frame 305:

| Metric | Base | Both changes |
|---|---|---|
| Casualties | 749 | 755 |
| Survivors | 9251 | 9245 |
| Engaged survivors | 8922 | 8919 |
| Distinct targets | 789 | 792 |
| Units with a target | 8922 | 8919 |
| Target map changes | 0 | 2257 (219 acquired, 222 lost, 1816 retargeted) |

A temporary uncommitted build kept all of change 2 but made both modules re-arm for the next frame as the base code does (`IdleWakeDelay` None, `UpdateSleepTime.None`). Its hash run is identical to base in every section on all 300 lines, with identical outcomes and the same hash file. Restoring per-frame wakes restores base-identical results, so the module code of change 2 is outcome-neutral frame for frame, and the divergence comes from the wake schedule changing the heap contents and the pop order of the remaining equal-key modules. The first differing section is `random` at frame 157; the order change itself leaves no trace in the artifacts and was not instrumented.

### Operator approval

The operator approved change 2 with this measured combat divergence on 2026-12-26; determinism across wake-schedule changes is not a hard requirement. Same-build determinism holds (run 1 equals run 2).

### Projection

Extrapolated, not measured: 6.48 million frames at the 160,000-soldier stationary mean. Budget: 14 days per seed, 186.67 ms per frame. Combat cost is not included.

| Build | 160,000 ms per frame | Days per seed | Against budget |
|---|---|---|---|
| base `4e8ee04f9` | 681.0927 | 51.08 | 3.6 times over |
| change 1 only | 251.0945 | 18.83 | 1.3 times over |
| both changes `f46522015` | 157.9727 | 11.85 | within |

At 40,000 soldiers the stationary mean projects to 5.14 days per seed on base and 2.67 days with both changes.

### Remaining cost and limits

- The loop body of the 160,000 `AIUpdate` wakes costs about 96.5 ms per frame at 160,000. `AIUpdate` does not sleep, and the sleepy heap is unchanged.
- The change-1-only 160,000-soldier runs were not interleaved with the base pairs.
- The 300-frame attack-move rows are single runs.
- The persisted `AutoFindHealingUpdate` countdown can be off by one when an object is disabled in a frame after the old module's turn had passed. It has no gameplay effect.
- The dozer wake is tested at module level, not through a real dozer. `ArmorUpgrade.OnUpgrade` is not driven by a test; the ChemSuit test drives the decal call it makes.
- Two limits of the base quadtree were found and not fixed: `Quadtree.Update` removes by current bounds, so `ShowCollider`, `HideCollider` and `RebuildColliders` can leave a duplicate entry (only generated buildings reach this today), and the save format rejects objects with more than one geometry shape.

### Validation at `f46522015`

| Command or log | Result |
|---|---|
| `Panopticon.Simulation.Tests`, Release, `Category!=Interactive` | 5793 passed, 9 failed, 20 skipped |
| Failing tests | Exactly TF-01 to TF-09 in `test/known-failures.json`, none new |
| Horde, Quadtree, idle sleep, squad spotter and GameObject quadtree tests (change 1) | 93 passed, 0 failed |
| Idle sleep, healing countdown, idle elision, slow-death and no-op scheduling tests (change 2) | 109 passed, 0 failed |
| `dotnet format --verify-no-changes` on `Panopticon.Simulation` and `Panopticon.Simulation.Tests` | Exit 0 for each |
| `python3 scripts/check_brace_newline.py .` | 7 findings, the same 7 as at `4e8ee04f9`, none new |

The MCP run for this branch is cited in the pull request.

## OP #1235 results

Goal: fewer brute-force target searches in attack-move without changing outcomes. Status: met for target searches. Attack-move searches no longer query the quadtree, and state hashes and outcomes are identical to the base. Event-driven reaction is not part of this change. Raw JSON, logs, hash files, profiles and patches: `~/log/wp1235-v2`.

### Change

`AttackAwarenessGrid` is a derived grid per owning player, kept by `HordeNeighbourQuadtree` at every quadtree insert, remove, update and owner change. Spotter, solo, member and contact searches scan only the layers of enemy players, so friendly units are not visited. Cadence, ranges, target rule and tie-break are unchanged. A candidate is accepted by the same filter, weapon range test and quadtree predicate (`QuadtreeNode.IsMatch`) as before.

- Cell size 128. Radii above 32 go to one overflow list per layer.
- No player id limit.
- Objects the quadtree refuses (outside its bounds) are kept apart. A search that could reach one falls back to the quadtree, which may still return it through a stale entry (OP #1228).
- Not persisted. Load rebuilds the grid through the quadtree inserts.
- The `HordeNeighbourIndex` cell code is not shared: that index holds only `HordeUpdate` owners in 8-unit cells.

### Limits of the attack-move numbers

- OP #1319: a soldier with no route calls `Stop()` after turning to face its target, which ends attack-move. In a traced base run (seed 7, 10k), 8814 of the 8815 soldiers still holding a dead target at frame 299 had attack-move off and searched no further. Attack-move runs on the shipped code therefore measure a mostly idle army after the first engagement.
- Sustained-combat rows below come from throwaway builds with that cancellation disabled (`stop-cancel-counterfactual.patch`). The patch is not part of this change.
- OP #1320: `--state-hash` changes outcomes. The base and the grid build both report 755 casualties with it and 757 without.
- Seeds 7, 1 and 13 give identical outcomes on the base, so the scenario does not vary by seed.

### Measurement

Release, `taskset` cores 2 to 7, base and grid build interleaved. Base `c479bb8e4`; the grid build is the same grid code before its rebase onto `8d505ced8`. Runs that overlapped other host load were repeated and the originals excluded. 1-minute load average at the start and end of the reported runs: at most 2.9, including the load of the runs themselves. Unless noted: 10k runs use `--count 10000`, stationary runs seed 1 with 30 measured frames.

| Case | Build | Per-run mean ms | Mean ms | Mean of medians ms | Per-run max ms |
|---|---|---|---|---|---|
| 10k attack-move, 30 frames | base | 61.3670, 61.8735, 57.8593 | 60.3666 | 59.5676 | 87.8, 80.1, 84.1 |
| 10k attack-move, 30 frames | grid | 25.6301, 26.1430, 26.2363 | 26.0031 | 22.1695 | 61.3, 56.7, 55.7 |
| 10k, 300 frames, attack-move at 150 | base | 32.2568, 35.2185 | 33.7377 | 22.8055 | 568.4, 601.2 |
| 10k, 300 frames, attack-move at 150 | grid | 18.2819, 21.3555 | 19.8187 | 18.3353 | 157.6, 161.4 |
| Sustained combat, 10k, 300 frames | base, throwaway | 28.1805, 28.3926, 28.3100 | 28.2944 | 31.1304 | 426.9, 454.4, 431.9 |
| Sustained combat, 10k, 300 frames | grid, throwaway | 12.9590, 13.0926, 13.5857 | 13.2124 | 11.0443 | 163.4, 151.1, 168.9 |
| 40k attack-move, 30 frames | base | 2002.4816 | 2002.4816 | 1905.2058 | 2901.7 |
| 40k attack-move, 30 frames | grid | 129.3304 | 129.3304 | 119.7944 | 246.6 |
| 40k stationary | base | 35.3263, 35.4231, 36.4054 | 35.7183 | 34.3379 | 71.9, 72.8, 72.3 |
| 40k stationary | grid | 35.6420, 35.7173, 35.4578 | 35.6057 | 34.0703 | 71.8, 72.3, 74.4 |
| 160k stationary | base | 156.3062 | 156.3062 | 148.8974 | 236.8 |
| 160k stationary | grid | 156.8915 | 156.8915 | 155.4255 | 206.5 |

The 10k attack-move mean falls 57% over 30 frames, 41% over 300 frames and 53% in sustained combat. Stationary cost is unchanged and 160k stays within the 186.67 ms budget.

### Searches and grid cost

Searches per measured frame. The base runs the same searches as quadtree queries: cadence and targets are identical, so the counts are inferred from the instrumented grid build.

| Case | Spotter | Solo | Member | Contact | Quadtree queries, base | Quadtree queries, grid | Grid search ms | Grid upkeep calls | Grid upkeep ms |
|---|---|---|---|---|---|---|---|---|---|
| 10k attack-move, 30 frames | 101.4 | 0 | 425.6 | 18.7 | 545.7 | 0 | 1.88 | 1910.5 | 0.096 |
| 10k, 300 frames | 39.1 | 0 | 110.7 | 5.5 | 155.2 | 0 | 0.91 | 720.4 | 0.048 |
| Sustained combat | 55.3 | 0 | 384.5 | 47.7 | 487.6 | 0 | 0.90 | 308.8 | 0.020 |
| 40k stationary | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 254.6 | 0.014 |

Grid timings come from separate `--awareness-timing` runs.

Cell size sweep (10k, 300 frames, two runs each, pre-commit build), grid search ms per frame: 32: 1.28, 1.23; 64: 1.38, 1.01; 128: 0.96, 1.03; 256: 1.05, 0.89. Upkeep ms per frame: 32: 0.055, 0.058; 64: 0.055, 0.055; 128: 0.049, 0.049; 256: 0.042, 0.044. Differences are near noise; 128 was chosen.

### Profile

Sampled profiles of the busiest thread, 10k attack-move from frame 0, 300 frames, including spawn.

| Component | Base | Grid |
|---|---|---|
| Thread span | 26.0 s | 19.0 s |
| `AIUpdate.AcquireAttackMoveTarget` | 6.80 s | 0.21 s |
| `WeaponStateMachine.Update` | 5.49 s | 5.52 s |
| `GameLogic.CreateObject` (spawn) | 4.40 s | 4.32 s |

### Equivalence evidence

Seed 7, 10k, 300 measured frames, attack-move at frame 150. Comparison excludes `skirmishSettings`.

| Comparison | Result |
|---|---|
| `c479bb8e4` against the grid build | 0 differing hash lines of 300; identical outcomes and target map |
| `8d505ced8` against this branch at `3a97518e5` | 0 differing hash lines of 300; identical outcomes and target map |
| Sustained combat, throwaway base against throwaway grid | 0 differing hash lines of 300; identical outcomes and target map, with and without `--state-hash` |

`AttackAwarenessGridTests` compares the grid search with the quadtree search over random spawns, moves, stale colliders, teleports, deaths, destroys after death, owner changes and out-of-bounds positions, and covers a player id of 64 and save/load.

One case can differ and is not tested: an object destroyed without dying (a sale or a cancelled build) can stay in the quadtree as a stale entry (OP #1228). The base search could still target that removed object. The grid drops it.

### Validation at `3a97518e5`

| Command | Result |
|---|---|
| `Panopticon.Simulation.Tests`, Release, `Category!=Interactive` | 6541 passed, 9 failed, 47 skipped |
| Failing tests | Exactly TF-01 to TF-09 in `test/known-failures.json` |
| `Panopticon.Tools.ReplaySketch.Tests`, Release, `Category!=Interactive` | 578 passed, 0 failed |
| `dotnet format src/Panopticon.sln --verify-no-changes` | Exit 0 |
| `python3 scripts/check_brace_newline.py .` | Exit 0 |

## OP #1319 results

Base is `cdf858f25`, which includes the OP #1235 attack grid; the fix is `b64aad272`. Release builds, cores 2 to 7, base and fix runs interleaved.

### Change

`AIUpdate` called `Stop()` when a soldier with no route finished turning. `Stop()` also ends attack-move and removes the soldier from its attack-move squad. The soldier now keeps both and only clears its movement state. Units that are not on attack-move still call `Stop()`.

The probe orders attack-move without routes, so almost every soldier reached this code. In a normal game only an attack-move order with no route, or with a route that holds only its start point, reaches it. That comes from reading the code and was not measured.

### Outcome

Probe: seed 7, 10,000 soldiers, 300 measured frames, attack-move at frame 150. Repeat runs of each build give the same counts.

| Metric | Base | Fix |
|---|---|---|
| Casualties | 757 | 1,493 |
| Survivors | 9,243 | 8,507 |
| Survivors holding a target | 8,928 | 370 |

In a separate run of the base code at `c479bb8e4`, 8,815 of 8,928 held targets were already dead.

### Frame time

10,000 soldiers, mean ms per frame.

| Case | Base runs | Base mean | Fix runs | Fix mean |
|---|---|---|---|---|
| Attack-move, 30 frames | 26.9, 26.2, 27.1 | 26.7 | 26.3, 26.8, 26.3 | 26.5 |
| 300 frames, attack-move at 150 | 19.0, 18.6, 18.9 | 18.8 | 13.5, 13.1, 13.2 | 13.3 |
| The same runs, frames after the order | 30.1, 28.9, 29.9 | 29.6 | 18.4, 18.3, 18.2 | 18.3 |

The same comparison on the older base `8d505ced8`, without the attack grid, gave the same outcomes and 55.2 to 46.9 ms for the frames after the order.

### Effect on earlier results

Attack-move timings and outcomes recorded above for #1237, #1241, #1242, #1293 and #1235 come from builds where most soldiers stopped fighting after their first target. The exception is the #1235 set that was run with this defect disabled. Compare new attack-move results only with a base that includes this fix. Stationary results are not affected.

## OP #883 combat results

Measured 2026-12-28 at `20d98f4f8`, which includes OP #1293, OP #1235 and OP #1319. Release build, cores 2 to 7, quiet host, two runs per case.

### Setup

The soldier-cost probe with seed 1 on the 1.37 km square map, weapon range 1,200 m, 900 measured frames. Both sides get an attack-move order at measured frame 30. Repeat runs give the same casualties. The probe can now also write a save after the last frame (`--save`) and report its size and write time.

The map is far denser than the Sedan battlefield, so the combat figures are a demanding case and not a forecast.

### Frame time

The budget is 186.67 ms per frame, which is 14 days for a battle of 6.48 million frames.

| Soldiers | Case | Mean ms, run 1 | Mean ms, run 2 | Days per seed | Peak memory |
|---|---|---|---|---|---|
| 40,000 | Combat, frames after the order | 92.6 | 92.8 | 7 | 10.83 GiB |
| 160,000 | Stationary, 30 frames | 158.7 | 158.9 | 12 | 29.04 GiB |
| 160,000 | Combat, frames after the order | 1,169.0 | 1,199.2 | 89 | 39.40 GiB |

At 160,000 soldiers the 95th percentile is 2,044 and 2,111 ms and the slowest frame 3,300 and 3,837 ms. 42,209 soldiers died and 117,791 survived. At 40,000 soldiers 14,438 died and 25,562 survived.

Stationary frames leave about 28 ms of the budget. At these figures about 2.7% of a battle could be combat of this intensity within 14 days, or about 1.6 hours of a 60-hour battle.

### Save size

| Soldiers | Survivors | Save size | Write time |
|---|---|---|---|
| 40,000 | 25,562 | 1.39 GB | 4.4 s |
| 160,000 | 117,791 | 4.55 GB | 13.6 s |

The 2026-12-19 stationary save at 160,000 soldiers was 0.38 GB.

### Largest costs

Share of simulation time in sampled profiles of 160,000-soldier combat. The first profile covers a whole 250-frame run. The other two are 45-second windows from a 900-frame run.

| Cost | First 250 frames | Middle window | Later window |
|---|---|---|---|
| Nearest-enemy search in the attack grid | 45% | 33% | 25% |
| Copying list entries while effects are created | 19% | 24% | 45% |

Two causes were found.

- Visual effects are created but never removed when the simulation runs without a display. Each new one is inserted into a sorted render list that only grows. The 40,000-soldier save holds more than 700,000 particle systems. OP #1331 covers the fix.
- The attack grid search visits every cell in weapon range instead of stopping at the nearest enemy. OP #1332 covers the fix.

320,000 soldiers were not run.

## OP #1331 results

Measured 2026-12-28 with the setup of the OP #883 combat results: seed 1, 900 measured frames, attack-move at measured frame 30, Release build, cores 2 to 7, quiet host. Means cover the frames after the order.

A game run by `SimulationHost` now creates no particle systems, tracers or projectile streams unless the caller asks for them. Before, nothing removed them in such a run, so they piled up for as long as the battle lasted.

| Soldiers | Measure | Before | After |
|---|---|---|---|
| 40,000 | Mean ms per frame, each run | 95.7, 98.4, 92.6 | 67.9, 112.5, 59.4 |
| 160,000 | Mean ms per frame, each run | 1,169.0, 1,199.2 | 872.2, 774.3, 761.3 |
| 40,000 | Peak memory | 10.85 GiB | 8.00 GiB |
| 160,000 | Peak memory | 39.40 GiB | 29.91 GiB |
| 40,000 | Save size | 1.39 GB | 0.07 GB |
| 160,000 | Save size | 4.55 GB | 0.30 GB |

- Casualties are identical before and after: 14,438 at 40,000 soldiers and 42,209 at 160,000.
- The second 40,000-soldier run and the first 160,000-soldier run after the change contain slow stretches that the repeats do not show. The cause is unknown.
- In a 10,000-soldier save every chunk is byte-identical except the particle system chunk.
- The two 160,000-soldier runs before the change were made in the morning, the others in the afternoon.

## OP #1332 results

Measured 2026-12-28 with the same setup as the OP #1331 results. The attack grid search now visits the nearest cells first and stops when no unvisited cell can hold a nearer enemy. It returns the same target as before.

Mean ms per frame for the frames after the order, each run:

| Soldiers | Neither change | OP #1332 only | OP #1331 only | Both |
|---|---|---|---|---|
| 40,000 | 95.7, 98.4, 92.6 | 89.4, 86.2 | 67.9, 112.5, 59.4 | 55.4, 53.4 |
| 160,000 | 1,169.0, 1,199.2 | 896.8, 908.1 | 872.2, 774.3, 761.3 | 414.6, 410.5 |

Cases without sustained combat, 30 measured frames:

| Case | Neither change | Both |
|---|---|---|
| 10,000 soldiers, attack-move | 27.7, 25.7, 26.2 | 23.2, 21.8, 23.0 |
| 160,000 soldiers, stationary | 158.6 | 160.7 |

- Casualties are identical in every build: 14,438 at 40,000 soldiers and 42,209 at 160,000.
- In a 300-frame battle with 40,000 soldiers, each search reads about 34 entries instead of 383. At 160,000 soldiers over 900 frames it reads 81.

With both changes, 160,000-soldier combat takes about 412 ms per frame, or 31 days per 6.48M frames. The budget is 186.67 ms. About a tenth of a 60-hour battle, roughly 6 hours, could be combat of this intensity within 14 days. 40,000-soldier combat takes about 54 ms, or 4 days.

### Largest remaining costs

Share of simulation time at 160,000 soldiers with both changes, in two 45-second windows of one 900-frame battle:

| Cost | First window | Second window |
|---|---|---|
| Attack grid search | 22% | 9% |
| Update loop itself, outside the modules it calls | 31% | 24% |
| Waking the slow-death module when a soldier dies | 10% | 4% |
| Destroying and deleting dead soldiers | Not in the listed costs | 38% |

The costs of dying and deletion come largely from scans of whole object lists for each soldier. OP #1341 covers them.

## OP #1341 results

Measured 2026-12-28 and 2026-12-29. The before build is OP #1331 and OP #1332 at commit `4bd22b05d`, which has the same `src` as the base of this change. The after build is this change, with the same `src` as `f2b58a93e`. Release build, cores 2 to 7, soldier-cost probe.

### Change

The change replaces four scans of whole lists on the death path with lookups by reference or by object id.

- `GameLogic` owns a `DisposableRegistry<GameObject>` with every live object. `DeleteDestroyed` unregisters each dying object from it, which is amortized constant time. The registry is the only entry in the base disposal list, so disposal order is unchanged.
- `GameClient` owns a `DisposableRegistry<Drawable>`. `DestroyDrawable` and the bulk removal path unregister drawables from it by reference.
- `RadarItemCollection` is no longer a `KeyedCollection`. It keeps a dictionary from object id to slot, and enumeration still follows insertion order. Removal previously searched the list and shifted the entries after the removed item.
- `PartitionCellManager` drops its `_objects` list, together with the calls that added to and removed from it.

Scan by scan:

| Scan | Before | After |
|---|---|---|
| `GameLogic.AwakenUpdateModule`, `_objects.Contains` | Linear scan of `_objects` | `IsRegisteredObject` compares the slot named by the object id, which is constant time. A null owner still calls `_objects.Contains(null)`, to keep the legacy answer. |
| `DeleteDestroyed`, `RemoveToDispose` over all disposables | Linear scan of the disposable list | Registry removal, amortized constant time. |
| `GameClient.DestroyDrawable` and the bulk removal path | Linear scan of the disposable list | Registry removal by reference, amortized constant time. |
| `Radar.RemoveGameObject` | Linear search and shift of the item list | Dictionary lookup and hole, amortized constant time. |

`DeleteDestroyed` still makes one `List.RemoveAll` pass over `_objectsForLogicTick` per call that removes a logic-tick object. The pass stays so that creation order is kept.

### Setup

The soldier-cost probe with seed 1 and 900 measured frames for combat. Attack-move is ordered at measured frame 30. Figures are frames after the order. The host was shared with other test jobs, and the load is recorded per run below.

### Combat frame time

| Soldiers | Build | Mean ms | p95 ms | Max ms | Other load |
|---|---|---|---|---|---|
| 40,000 | Before | 54.6 | 81.0 | 513 | Tests running at end |
| 40,000 | After | 48.6 | 67.5 | 403 | Tests running at end |
| 40,000 | Before | 54.6 | 80.1 | 449 | None seen at end |
| 40,000 | After | 51.6 | 73.0 | 493 | None seen at end |
| 160,000 | Before | 420.0 | 755.2 | 2,670 | Tests running at end |
| 160,000 | Before | 420.2 | 777.9 | 3,074 | Overlap in 66 of 66 samples |
| 160,000 | Before | 423.4 | 780.2 | 6,773 | Overlap in 40 of 66 samples |
| 160,000 | After | 276.5 | 391.3 | 1,502 | None seen at end |
| 160,000 | After | 285.4 | 402.1 | 1,532 | Overlap in 35 of 35 samples |
| 160,000 | After | 375.0 | 640.0 | 2,104 | Tests running at end |

- Overlap means a sample with another test process, a test run directory in progress, or more than 15% CPU used by other processes.
- The first runs checked for other tests only at the end of a run. Later runs sampled every 10 s, but the sample reason (test process, run directory or CPU) was not recorded.
- Peak memory over the runs is 8.00 to 8.08 GiB at 40,000 soldiers and 29.91 to 30.23 GiB at 160,000 soldiers.
- Casualties are identical in every run: 14,438 at 40,000 soldiers and 42,209 at 160,000.

The 160,000-soldier combat figures are preliminary. No clean before and after pair exists, because every before run overlapped other load.

### Budget gap

The budget is 186.67 ms per frame. The two lowest 160,000-soldier combat runs after the change, at 276.5 and 285.4 ms, are about 90 to 99 ms over the budget, which is about 1.5 times the budget. This is preliminary.

### Cases without sustained combat

30 measured frames.

| Case | Before | After |
|---|---|---|
| 160,000 soldiers, stationary, mean ms | 156.6 (one pair) | 158.1, +1.0% (one pair) |

Neither run of the stationary pair flagged contention. The max was 236.3 and 236.9 ms across the pair.

| Case | Before, runs | After, runs |
|---|---|---|
| 10,000 soldiers, attack-move, mean ms | 21.6, 21.7, 21.7 | 23.0, 21.1, 21.0 |

- Median of runs: 21.7 ms before and 21.1 ms after.
- Inconclusive. Each run lasts about 10 s, which gives one contention sample against the three required, so all six runs are flagged. The 23.0 ms run also had about 1.2 cores of other load on cores 2 to 7.
- Max was 45.7 to 50.1 ms.

### Outcomes and saves

- 10,000 soldiers, seed 7, 300 measured frames, `--attack-move-at 150`: the before and after saves are byte-identical at 26,504,617 bytes, so every save chunk is identical. Both builds give 1,493 casualties and 370 engaged survivors.
- 10,000 soldiers, `--attack-move-at 30`: the before and after saves are also byte-identical. Both builds give 2,189 casualties and 672 engaged survivors.

### Profile after the change

One 900-frame run at 160,000 soldiers, with two 45-second windows of about 13,000 to 21,000 and 30,000 to 37,000 casualties. Shares of `LogicStepper.LogicTick`, first window / second window:

| Cost | First window | Second window |
|---|---|---|
| `GameLogic.Update` self time, not attributed further | 34.0% | 38.9% |
| Squad attack-move target acquisition | 26.6% | 17.6% |
| `Scene3D.LogicTick` | 12.5% | 12.9% |
| `HordeUpdate` | 7.1% | 7.9% |
| `DestroyObject` from slow death | 4.8% | 6.7% |
| `SleepyUpdateList.RebalanceChild` | 3.6% | 4.5% |
| `DeleteDestroyed` | 1.6% | 2.3% |

- Of the `DestroyObject` time, 68% to 81% is disposal of Vulkan resource sets and buffers.
- `AwakenUpdateModule` and `RemoveToDispose` have no samples in this profile. Both appeared in the OP #883 follow-up profile.
- `DestroyDrawable` and radar removal have no samples before or after this change.
- These shares use a different denominator from the OP #1332 table and are not comparable with it.

Follow-up candidates are the GPU resource disposal in runs without a display, and target acquisition.

## OP #1351 results

Measured 2026-12-29 with the soldier-cost probe, seed 1 for combat and scale cases and seed 7 for the 300-frame case. The before build is PR #555 head `44f35602c`, and the after build is this change at commit `8f59768d6`. Release build, .NET 10.0.109, cores 2 to 7. The operator accepted the scale validation on 2026-12-29; the budget remains missed.

### Change

Profiling in this work package isolated the `GameLogic.Update` self and cache cost that the OP #1341 profile left unattributed (34.0% and 38.9% of `LogicStepper.LogicTick`). Before each dispatch the sleepy heap predicts its next two successors and issues `Sse.Prefetch0` hints: the module scheduling-state lines two dispatches ahead, and the owner disabled-state line one dispatch ahead. Hint addresses come from immediate field byrefs and are never stored, behind an `Sse.IsSupported` guard. Scheduling and outcomes are unchanged.

### Rejected bypass

A prototype patch, kept at `~/log/wp1351/pf/prefetch.patch`, converted object references to raw addresses and hinted fixed `+0x40` and `+0x90` offsets into the module and game-object layouts. It was not production-safe and was rejected. Production has no object-header addresses, hardcoded offsets, stored GC pointers or layout assumptions. Prototype numbers are diagnostic only and are not comparable with the production rows.

### Prototype measurement

Four 40,000-soldier pairs on the shared Intel Core Ultra 7 265K host, instrumented diagnostic build: post-order means 49.88 to 36.74 ms with identical saves in every pair, other load 3.6 to 9.1%. This experiment is not acceptance evidence.

### Production setup

The baseline binary was built from clean `44f35602c`; Simulation DLL SHA-256 `210645b43187a51b93ab6a7d126883882260b25932ea7f69e7b40e7b8d0bfeb6`. The production source was committed unchanged as `8f59768d6`, and its pre-commit binary was verified byte-for-byte against the then-current validation Release artifacts; Simulation DLL SHA-256 `dab354bea6c8aa8ecfd58a417fc0b14be579572f01bebd8fee71abef51fb90d9`. Both binaries carry `44f35602c` metadata because the production binary predates the commit. Production runs were uninstrumented except the explicitly separate state-hash pair. Combat runs used `nice -n 10`; stationary and 10,000-soldier attack-move settings match `wp1341/timing.sh`. Raw evidence: `~/log/wp1351/prod`.

### Combat frame time

Post-order means cover the frames after the attack-move order; `gameLogic` means cover all measured frames.

10,000 soldiers, 300 measured frames, attack-move ordered at frame 150, one pair. The post-order mean covers the 149 frames after the order lands:

| Build | Post-order mean ms | gameLogic mean ms |
|---|---|---|
| Before | 13.190 | 7.309 |
| After | 10.874 | 5.115 |

40,000 soldiers, three pairs, 870 post-order frames:

| Build | Post-order mean ms, each run | Repeat mean | gameLogic mean ms |
|---|---|---|---|
| Before | 48.598, 48.117, 47.944 | 48.220 | 37.437 |
| After | 36.614, 37.049, 37.020 | 36.894 | 26.244 |

The repeat means are 23.49% lower, the gameLogic means 29.90% lower.

160,000 soldiers, two counterbalanced pairs, 870 post-order frames:

| Build | Post-order mean ms, each run | Repeat mean |
|---|---|---|
| Before | 265.567, 267.716 | 266.642 |
| After | 216.102, 216.988 | 216.545 |

The repeat means are 18.79% lower.

### Cases without sustained combat

30 measured frames.

160,000 soldiers, stationary:

| Build | Mean ms | gameLogic mean ms |
|---|---|---|
| Before | 157.264 | 134.268 |
| After | 114.030 | 90.518 |

27.49% lower.

10,000 soldiers, attack-move from the start, three pairs:

| Build | Mean ms, each run | Repeat mean |
|---|---|---|
| Before | 20.867, 21.361, 21.960 | 21.396 |
| After | 19.314, 20.308, 20.330 | 19.984 |

6.60% lower.

### Budget gap

The budget is 186.67 ms per frame. The before pairs at 160,000 soldiers sit 78.897 and 81.046 ms above it, the after pairs 29.432 and 30.318 ms. The budget remains missed.

### Projection

The budget equals 14 days per 6.48M frames. The 160,000-soldier dense-combat post-order mean of 216.545 ms extrapolates to 16.24 days over 6.48M frames, 29.875 ms above the budget. This dense Twilight Flame sustained-combat case is an extrapolation, not a forecast for Sedan or for full-battle runtime. The stationary mean of 114.030 ms extrapolates to 8.55 days and is a separate 30-frame stationary projection, not a combat figure.

### Outcomes and saves

- 10,000 soldiers: 1,493 casualties and 370 engaged survivors in both runs; saves byte-identical at 26,504,617 bytes, SHA-256 `3a32a0f4c214a127354f3772a2ae66a0b6f4394a91c288606f9d0373e3c13257`.
- 40,000 soldiers: 14,438 casualties and 1,030 engaged survivors in every run; paired saves byte-identical at 71,061,070 bytes, SHA-256 `03764ffdc93a5d97e5aa022cf44b55d30231ce8f32eb3c342356992aa91317ca`.
- 160,000 soldiers: 42,209 casualties and 5,095 engaged survivors in every run; paired saves byte-identical at 304,983,184 bytes, SHA-256 `b6aec1cfda629a044d1bf08a83a9e4c001edfa1de7c366e12b9afdd2f0518485`.
- Outcome arrays matched where captured.

### State-hash pair

A dedicated 10,000-soldier pair ran with `--state-hash`: 300 of 300 per-frame lines identical, hash-file SHA-256 `878b5ca64c81b172292628118ad33dcec2f8f088752e34e1386ee2652c34b655`, saves byte-identical at 26,512,426 bytes, SHA-256 `dc338d9e50979af573d1853e0f62bf39cad642be0f6766e63dafc7e55a8c2423`. Hash-mode outcomes were 1,482 casualties and 517 engaged survivors and match only like-for-like. `--state-hash` perturbs outcomes, so hash-mode counts are not comparable with the uninstrumented 1,493 and 370, and hash-mode timings are not performance evidence; the run log records that frame timings are invalid in this mode.

### Contention

The host was quiet before each run: 1 to 4% total CPU before the 10,000 and 40,000-soldier runs and 1 to 2% before the scale runs. All 12 scale runs have pidstat logs at a 5-second interval. At 160,000 soldiers the other-process means were 2.01 to 2.14% with maxima of 5.22 to 6.02%. The six short 10,000-soldier attack-move runs captured one pidstat sample each. The runs were not contention-free.

## OP #1352 results

Measured 2026-12-29 and 2026-12-30, Release build on .NET 10.0.109, cores 2 to 7. The before build is PR #560 head `db73d8046`, and the after build is code commit `6c3014417`. The guard uses the null-conditional only on the speculative two-ahead scheduling prefetch; scheduling, fallback, disabled behavior, and the default grid width of 128 are unchanged.

### JIT

The optimized Tier1 baseline emits `cmp byte ptr [rax], al` before the scheduling hints; the candidate emits `test rax, rax` plus a null branch instead. Both scheduling `prefetcht0` instructions and the disabled-state hint remain. Evidence: `~/log/wp1352/jit-10k-base.txt` and `~/log/wp1352/jit-10k-candidate.txt`.

### Default combat frame time

Default grid width 128, 900 measured frames and 870 post-order frames per run, counterbalanced pairs.

40,000 soldiers:

| Build | Post-order mean ms, each run | Repeat mean |
|---|---|---|
| Before | 38.530593, 38.389047 | 38.459820 |
| After | 37.523725, 37.231082 | 37.377404 |

The repeat mean is 2.8144% lower.

160,000 soldiers:

| Build | Post-order mean ms, each run | Repeat mean |
|---|---|---|
| Before | 223.784731, 222.802074 | 223.293402 |
| After | 216.774995, 214.381259 | 215.578127 |

The repeat mean is 3.4552% lower.

### Tuned combat frame time

Separate opt-in runs with `--awareness-cell 32`; the global default remains 128. 160,000 soldiers, 900 measured frames and 870 post-order frames per run, two counterbalanced pairs:

| Build | Post-order mean ms, each run | Repeat mean |
|---|---|---|
| Before | 195.398793, 194.453543 | 194.926168 |
| After | 188.385706, 186.391813 | 187.388759 |

The repeat mean is 3.8668% lower.

### Budget gap

The budget is 186.67 ms per frame and is not passed. The default 128 candidate repeat mean sits 28.908127 ms above it; the tuned `--awareness-cell 32` candidate repeat mean sits 0.718759 ms above it.

### Cases without sustained combat

Default grid width 128, 30 measured frames.

160,000 soldiers, stationary:

| Build | Mean ms | gameLogic mean ms |
|---|---|---|
| Before | 116.574657 | 92.641237 |
| After | 111.478780 | 87.850017 |

4.3713% lower. This is a 30-frame projection, not sustained-combat evidence.

10,000 soldiers, attack-move from the start, three alternating pairs:

| Build | Mean ms, each run | Repeat mean |
|---|---|---|
| Before | 19.143037, 18.694623, 20.360713 | 19.399458 |
| After | 18.984510, 18.960487, 20.147663 | 19.364220 |

0.1816% lower. The directions are mixed and this small difference is inconclusive. Each short 10,000-soldier run captured one pidstat sample.

### Outcomes and saves

- 40,000 soldiers: 14,438 casualties and 1,030 engaged survivors in every run; accepted and paired saves byte-identical at 71,061,070 bytes, SHA-256 `03764ffdc93a5d97e5aa022cf44b55d30231ce8f32eb3c342356992aa91317ca`.
- 160,000 soldiers, default and tuned: 42,209 casualties and 5,095 engaged survivors in every run; accepted and paired saves byte-identical at 304,983,184 bytes, SHA-256 `b6aec1cfda629a044d1bf08a83a9e4c001edfa1de7c366e12b9afdd2f0518485`.
- 10,000 soldiers, separate uninstrumented seed-7 300-frame pair: 1,493 casualties and 370 engaged survivors; saves byte-identical at 26,504,617 bytes, SHA-256 `3a32a0f4c214a127354f3772a2ae66a0b6f4394a91c288606f9d0373e3c13257`.

### State-hash pair

A dedicated like-for-like 10,000-soldier seed-7 pair ran with `--state-hash`: 1,482 casualties and 517 engaged survivors, 300 of 300 hash lines identical, hash-file SHA-256 `878b5ca64c81b172292628118ad33dcec2f8f088752e34e1386ee2652c34b655`, saves byte-identical at 26,512,426 bytes, SHA-256 `dc338d9e50979af573d1853e0f62bf39cad642be0f6766e63dafc7e55a8c2423`. State hash perturbs outcomes, so these counts are not comparable with the uninstrumented 1,493 and 370, and hash timings are not performance evidence.

### Targeted tests

Both the normal run and a `DOTNET_EnableHWIntrinsic=0` run passed 58 of 58 tests with 0 failed and 0 skipped, covering all 11 previously install-gated tests. No full local suite was run.

### Quiet protocol and exclusions

Accepted tuned fresh-v4 runs used 24 consecutive 5-second quiet samples; other host means 2.063 to 2.290%, maxima 5.530 to 5.980%. Accepted final default quiet-window runs used rolling 60-second windows (12 by 5 seconds) with host and per-core means of at most 10%, no sample above 30%, and no competing build, test, transcode or benchmark in-window; total gate wait 519 seconds. In-run other host means 3.390 to 4.434%, maxima 3.540 to 13.480%, competing events 0. Earlier clean 10,000-soldier pairs used the consecutive-sample gate.

Contaminated or interrupted attempts are excluded and are not evidence: the first tuned candidate, with other host mean 24.932% and maximum 85.060%, and default attempts affected by Plex, severe contention, or gates that never qualified. All accepted combat saves passed accepted-reference and paired `cmp` checks. Raw evidence: `~/log/wp1352/fresh-v4`, `~/log/wp1352/short-default128`, `~/log/wp1352/quiet-window-60s`, `~/log/wp1352/hash-correctness`, and `~/log/wp1352/default128/test-content-*.log`.

## OP #1368 results

Measured 2026-12-30, Release build on .NET 10.0.109, cores 2 to 7. The before build is PR #562 head `1a0fb24b6`, and the after build is code commit `3fd5e33b2`. Each entry now retains a live `Transform` reference: the distance reads `entry.Transform.Translation`, the `GameObject` load waits until after the distance rejection, no position is cached, and the global default grid width stays 128.

### JIT and correctness

The optimized Tier1 baseline loads `entry.Object` and then `GameObject.Transform` before the distance rejection; the candidate loads `entry.Transform` directly and loads `entry.Object` only after the distance branch. The filtered Release Generals `AttackAwarenessGridTests` passed 12 of 12 in both runs with 0 failed and 0 skipped. Coverage adds a direct `Translation` mutation without a movement notification to the existing randomized differential, pruning and full-scan, overflow and unbounded, owner, ObjectId tie, counter and allocation, reset, and save/load tests. No full local suite was run. Evidence: `~/log/wp1368/jit-base-scanentry.txt`, `~/log/wp1368/jit-candidate-scanentry.txt`, and `~/log/wp1368/test-grid-integrated.log`.

### Tuned combat frame time

Separate opt-in runs with `--awareness-cell 32`; the global default remains 128. 160,000 soldiers, seed 1, 900 measured frames and 870 post-order frames per run, attack order at frame 30, two counterbalanced pairs. Pair noise is half the absolute difference between the pair deltas.

| Build | Post-order mean ms, each run | Repeat mean |
|---|---|---|
| Before | 187.411071, 189.614928 | 188.513000 |
| After | 184.966218, 184.013016 | 184.489617 |

Pair improvements are 2.444853 and 5.601913 ms; the combined improvement is 4.023383 ms, 2.1343%. Pair noise is 1.578530 ms. The candidate repeat mean is 2.180383 ms below the 186.67 ms budget.

### Default combat frame time

No override runs; width 128 in every run's JSON. 160,000 soldiers, seed 1, 900 measured frames and 870 post-order frames per run, attack order at frame 30, two counterbalanced pairs:

| Build | Post-order mean ms, each run | Repeat mean |
|---|---|---|
| Before | 210.850784, 212.306499 | 211.578642 |
| After | 205.575191, 206.197421 | 205.886306 |

Pair improvements are 5.275594 and 6.109079 ms; the combined improvement is 5.692336 ms, 2.6904%. Pair noise is 0.416743 ms. The candidate repeat mean remains 19.216306 ms above budget.

40,000 soldiers, same frames and pairs:

| Build | Post-order mean ms, each run | Repeat mean |
|---|---|---|
| Before | 36.113545, 36.004541 | 36.059043 |
| After | 35.819075, 36.049578 | 35.934326 |

Pair deltas are +0.294470 and -0.045037 ms; the combined difference is +0.124717 ms, +0.3459%. Pair noise is 0.169754 ms. The directions are mixed and the combined mean sits below pair noise, so the 40,000-soldier result is inconclusive.

### Memory tradeoff

The entry grows from 24 to 32 bytes, +8 bytes or 33% larger, which risks scan bandwidth. Process-level `RetainedPerSoldierBytes` was about 10.76 bytes higher in the candidate at both default scales, but this telemetry does not isolate the grid cost. Spawn and save peak GiB ranges overlap:

| Case | Before spawn | After spawn | Before save | After save |
|---|---|---|---|---|
| 160,000 | 26.564 to 26.625 | 26.560 to 26.633 | 30.844 to 30.906 | 30.854 to 30.946 |
| 40,000 | 7.153 to 7.157 | 7.152 to 7.157 | 8.295 to 8.306 | 8.291 to 8.310 |

No separate memory run was made.

### Projection

At the dense Twilight Flame sustained-combat horizon of 6.48M frames, the default candidate mean extrapolates to 15.44 days and the tuned candidate mean to 13.84 days. This dense probe projection is not a forecast for Sedan or full-battle runtime.

### Outcomes, saves, and conditions

- Tuned and default 160,000-soldier runs: 42,209 casualties and 5,095 engaged survivors in every run; saves 304,983,184 bytes, SHA-256 `b6aec1cfda629a044d1bf08a83a9e4c001edfa1de7c366e12b9afdd2f0518485`.
- Default 40,000-soldier runs: 14,438 casualties and 1,030 engaged survivors in every run; saves 71,061,070 bytes, SHA-256 `03764ffdc93a5d97e5aa022cf44b55d30231ce8f32eb3c342356992aa91317ca`.
- Separate uninstrumented seed-7 10,000-soldier 300-frame pair: 1,493 casualties and 370 engaged survivors; saves 26,504,617 bytes, SHA-256 `3a32a0f4c214a127354f3772a2ae66a0b6f4394a91c288606f9d0373e3c13257`.

Full outcome arrays matched, and accepted-reference plus paired `cmp` checks passed. All combat pairs used rolling 60-second quiet gates (12 by 5 seconds, host and pinned-core means at most 10%, no pinned sample above 30%, no competing workload), pidstat sampling at 5 seconds, and zero competing events. Total gate waits: 850 seconds for tuned including smoke, 240 seconds for default. In-run other host means: 2.072 to 2.170% tuned, 2.094 to 2.347% default 160,000, and 2.112 to 2.258% default 40,000. Raw evidence: `~/log/wp1368` and `~/log/wp1368/default-validation`.

## OP #1370 results

Measured 2026-12-31, Release build on .NET SDK 10.0.109, cores 2 to 7. The before build is main `0403c4444` (Simulation DLL SHA-256 `16ca7d8874e297cac40ac4cdc66189efc784ebbaaba0aa4b897d510ffd90b4be`) and the after build is code commit `db23a6bea` (Simulation DLL SHA-256 `5c1a8bd7fba3572d359843a12a66f009ce3fb6ec1a3f2db04ed279a433cc84a1`); both hashes were verified before and after the fourth pair. The rough AABB check in `HordeNeighbourIndex.IsNearby` now calls a new internal `BoundsIntersectsCircle` helper, which mirrors `RectangleF.Intersects(Vector2, float)` through both axis early-outs and evaluates the corner branch with multiplication instead of three `MathF.Pow` calls; outside a 1e-6 rounding band the comparison is decided directly, inside the band and for negative radius or dimensions or non-finite values the original implementation decides, so every result is unchanged and saves are byte-identical.

### JIT and correctness

Saves are byte-identical in every pair by paired `cmp` and SHA-256. `HordeNeighbourIndexTests` adds five tests: a 20,000-case randomized differential against `RectangleF.Intersects` with corner-path coverage counters, a 5,000-case raw bit-pattern differential, a tangency sweep over Pythagorean triples with floats nudged by ULP steps, 460 targeted exceptional-value cases, and an allocation check. On the committed head (`db23a6bea`), the filtered Release `Panopticon.Tests.DataStructures` tests passed 55 of 55 with 0 failed and 0 skipped, and a `DataStructures`, `Collider` and `Baseline` filter passed 126 of 126 with 3 pre-existing Zero Hour skips. No full local suite was run. Evidence: `~/log/wp1370/integration/focused-datastructures.log` and `~/log/wp1370/integration/focused-104.log`.

### Attribution

A 500 microsecond perf profile of the before build at 40,000 soldiers (`~/log/wp1370/integrated40-v1`, 103,808 samples) placed 2,497 direct-leaf samples in `HordeUpdate.UpdateFromIndex` (2,373 in combat), 5.45% of the 45,846 samples with `GameLogic.Update` on the stack; the corner-branch call-site block holds 132 samples, 5.56% of the combat direct-leaf samples, and 919 further samples (2.00%) fall inside the libm `pow` body, which perf labelled `fsubl@@GLIBC_2.28` because glibc's IFUNC-resolved `pow` lies beyond the last exported code symbol. 919 samples at 500 microseconds are 0.46 seconds, about 0.51 ms per measured frame.

### Combat frame time

The harness records 900 measured frames; the attack-move order is armed in `TickStarting` at measured index 31 (host frame 36 = measured base 5 + 30 + 1), so the 869 frames from index 31 are the frames executed with the order and are the primary window below. The earlier sections of this document count 870 post-order frames from index 30 (900 minus the attack-move argument), which includes the last pre-order frame, and the 900-frame means are the harness `FrameMeanMs`.

869-frame window from measured index 31, before and after means per run:

| Soldiers, grid width | Pair, run order | Before ms | After ms | Difference ms |
|---|---|---|---|---|
| 40,000, tuned 32 | pair40-32-v4, before then after | 34.898794 | 34.415909 | 0.482885, 1.3837% |
| 40,000, tuned 32 | repeat-review-2, after then before | 34.509554 | 34.201162 | 0.308392, 0.8936% |
| 40,000, default 128 | pair40-128-v5, after then before | 36.161808 | 35.694964 | 0.466845, 1.2910% |
| 160,000, tuned 32 | scale160-32-v2, before then after | 185.950351 | 178.449959 | 7.500392, 4.0335% |

Between the two 40,000-soldier tuned sessions the same binaries ran 0.389240 ms, 1.115%, faster for the before build and 0.214747 ms, 0.624%, faster for the after build on this window, so the two pair differences bracket the between-session variation.

Same runs under the document's earlier 870-frame convention (from measured index 30) and over all 900 measured frames:

| Pair | 870 before | 870 after | 870 difference | 900 before | 900 after | 900 difference |
|---|---|---|---|---|---|---|
| pair40-32-v4 | 35.142536 | 34.660922 | 0.481614, 1.3705% | 34.774132 | 34.299925 | 0.474206, 1.3637% |
| repeat-review-2 | 34.755438 | 34.436678 | 0.318761, 0.9172% | 34.398836 | 34.075499 | 0.323337, 0.9400% |
| pair40-128-v5 | 36.427416 | 35.959013 | 0.468403, 1.2859% | 36.026820 | 35.553057 | 0.473763, 1.3150% |
| scale160-32-v2 | 187.105879 | 179.653916 | 7.451963, 3.9828% | 184.554823 | 177.132470 | 7.422353, 4.0218% |

Mean gameLogic time over the 900 measured frames moved from 23.961827 to 23.744791 ms, 23.988938 to 23.586977 ms, 25.320468 to 24.972862 ms and 135.475510 to 128.410088 ms in table order. Process-wide allocation counters over the measured frames differed by -0.1274%, +0.0049%, +0.0845% and +0.5845% between before and after runs in table order; two before-build runs of the same binary in different sessions differed by 0.110%.

### Sample limits

One pair per configuration except two pairs at 40,000 soldiers with grid width 32. Pair order was counterbalanced: before then after, after then before, before then after, after then before. No 320,000-soldier run was made, the largest run is 160,000 soldiers, so the ticket's 320,000-soldier attribution was not re-measured. No pidstat or mpstat sampling was recorded. The results are single-host and are reported as observed pair differences.

### Outcomes, saves, and conditions

- 40,000-soldier runs, both grid widths: 25,562 survivors, 14,438 casualties and 1,030 engaged survivors in every run, identical unit and target ID arrays; saves 71,061,070 bytes, SHA-256 `03764ffdc93a5d97e5aa022cf44b55d30231ce8f32eb3c342356992aa91317ca`.
- 160,000-soldier runs: 117,791 survivors, 42,209 casualties and 5,095 engaged survivors in every run, identical unit and target ID arrays; saves 304,983,184 bytes, SHA-256 `b6aec1cfda629a044d1bf08a83a9e4c001edfa1de7c366e12b9afdd2f0518485`.
- Conditions: every pair ran after a quiet gate of 12 consecutive 5-second samples (host and pinned-core means at most 10%, no pinned sample above 30%, no competing workload) and a safety pass of at least 40 GiB available memory; gate waits were 552, 658, 678 and 1470 seconds, the last bounded to 60 minutes while another session's test run finished; guard samples every 6 seconds during the runs recorded zero competing workloads, zero swap-out and at least 68.0 GiB available memory.
- Excluded: the first repeat attempt (`~/log/wp1370/repeat-review`) was terminated by its own guard 42 seconds into the after run when another session's build started, produced no JSON or save, and is not evidence.
- Raw evidence: `~/log/wp1370/pair40-32-v4`, `~/log/wp1370/pair40-128-v5`, `~/log/wp1370/scale160-32-v2`, `~/log/wp1370/repeat-review-2` and `~/log/wp1370/integrated40-v1`.
