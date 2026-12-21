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
  kept as evidence for any future staggering design. The final build does not include it.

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

### Proposal B: event-driven acquisition

Implemented under OP #1235; see the OP #1235 section below.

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

## OP #1235 event-driven acquisition

Code head: `041b255f1`. Commits: `52eb36cd9` (awareness core), `c16d64bef` (probe counters), `306fae4a1` (acquisition tests), `b998a37b5` (save and load tests), `48306e2b9` (reaction time), `041b255f1` (reaction time tests). Raw JSON, logs, sample traces and hash files: `~/log/wp1235`.

### Design as implemented

- An attack-moving unit without a valid target asks `AttackAwarenessGrid` on each AI tick whether an attackable enemy
  is within weapon range: 2D center distance minus the target's bounding radius, then the unchanged
  `IsAttackMoveCandidate` and `IsObjectInRange`. On a hit it runs the unchanged full-range scan, so the target rule
  stays nearest with ties to the lower ObjectId.
- The order's near scan (300) runs on the command tick and arms nothing.
- Reaction time (operator decision after the first divergence report): the first sight of an attackable enemy, or the
  loss of a target, arms a scan due `ObjectId % 10` frames later. A unit holding a target has no pending reaction. A
  stimulus that leaves before the reaction is due drops it. A scan that finds nothing waits another reaction time.
  Ten frames is 0.33 s at 30 Hz, the widest spread in the approved 6 to 10 range, and the modulus of Acquisition A's
  near scans.
- The 10-frame near cadence is gone. The 60-frame phased full scan stays as the fallback and runs only when nothing
  is in awareness.
- Spawn, move, teleport, death, ownership change and range change need no event queue. The grid holds current
  positions and owners: objects register on creation, move in `OnEntityMoved`, drop out when effectively dead or
  destroyed, and change player bit on an owner change. The poll reads the current weapon range and enemy set every
  tick, and each unit reacts in its own AI tick.
- Persisted state: `AIUpdate` save version 5 adds the pending reaction frame (four bytes). Version 4 checkpoints load
  with none pending. The grid is derived state and is rebuilt on load.

### Timing passes

Release, interleaved A then B, three repeats, load average 0.8 to 5.3 during the runs. A is `ea4395760`.

| Build | Soldiers | Mode | Repeat means (ms) | Repeat mean (ms) | Mean of medians (ms) | Per-run max (ms) |
|---|---|---|---|---|---|---|
| A | 10,000 | attack-move | 686.648, 788.753, 760.515 | 745.305 | 566.709 | 3909.216, 4468.368, 4352.666 |
| B | 10,000 | attack-move | 1404.525, 1243.802, 1392.391 | 1346.906 | 549.034 | 8487.523, 7569.421, 8512.929 |
| A | 40,000 | stationary | 73.117, 71.537, 73.801 | 72.818 | 51.143 | 660.038, 665.306, 678.490 |
| B | 40,000 | stationary | 72.214, 78.290, 74.296 | 74.933 | 51.927 | 677.833, 693.529, 701.709 |

Stationary 40k: B's repeat mean is 74.933 ms, below the 77 ms limit and level with A's 75.938 ms in OP #1232.

Attack-move scans in the 30 measured frames: A runs 1,000 near and 167 full scans per frame by design. B runs 5,204
awareness scans and no fallback scan (the same count in all three repeats). The 10k mean and max rise because B
engages every unit with an enemy in range within ten frames of the order, so its first aim, fire and impact cycle
lands inside the first 17 measured frames, while A spreads far acquisition over sixty frames. That cycle is weapon
logic, not acquisition (next section). After it B's frames fall to the stationary cost, 16 to 24 ms. Over 120 frames
(one interleaved pair): A mean 4852.838 ms, median 3559.800 ms, max 49931.846 ms; B mean 5388.293 ms, median
2579.965 ms, max 47793.391 ms.

### Where the time goes

Share of thread time in a sample profile of the 10k attack-move run:

| Frame | A | B without reaction time | B |
|---|---|---|---|
| `WeaponStateMachine.Update` | 61.15% | 67.54% | 70.01% |
| `AIUpdate.AcquireAttackMoveTarget` | 13.83% | 15.39% | 11.80% |
| `GameLogic.CreateObject` | 10.85% | 7.79% | 7.89% |

Weapon logic bounds the attack-move frame in both builds. Acquisition was already a minor share under A. B pays one
full-range scan per unit, once.

### Awareness bookkeeping

`--awareness-timing` adds two clock reads per timed call, so each figure is an upper bound. 10k attack-move: 714.8
polls per frame, 0.2579 ms per frame, 360.8 ns per poll. 40k stationary: no polls and no scans. Move hook at the
`--move-probe` stage: 107.1 ns per move at 10k and 134.3 ns at 40k, against the quadtree remove and insert in the same
call.

### Divergence and outcome evidence

10,000 soldiers, seed 7, 300 measured frames, attack-move fired at frame 156. Canonical comparison drops
`skirmishSettings`.

| Comparison | Result |
|---|---|
| B against its own second run | 0 raw and 0 canonical differences over 300 frames |
| A against B | `CHUNK_GameLogic` differs from frame 6 because of the save layout; `random` first differs at frame 158; 148 of 300 lines differ outside `CHUNK_GameLogic` |

Outcome at logic frame 305:

| Build | Casualties | Survivors | Engaged survivors | Distinct targets | Target differences against A |
|---|---|---|---|---|---|
| A | 600 | 9400 | 9202 | 723 | |
| B without reaction time | 223 | 9777 | 9777 | 207 | 5635: 575 acquired, 0 lost, 5060 retargeted |
| B | 498 | 9502 | 9364 | 500 | 3932: 278 acquired, 116 lost, 3538 retargeted |

Each build's two runs produce identical target maps and counts. The unit set is identical in all three. Without a reaction time every unit picks the nearest living
enemy on the same tick, so fire concentrates on 207 targets and overkill leaves casualties at 223. The reaction time
spreads first sight and reacquisition over ten frames. It closes 73% of the casualties gap and 57% of the distinct
target gap between the no-reaction build and A; casualties end 17% below A, distinct targets 31% below, and engaged
survivors 1.8% above.

### Latency bounds

Panopticon.Simulation.Tests, `AttackMoveAwarenessTests` and `AttackMoveAwarenessSaveLoadTests`:

- Order tick: a near target is acquired on the command frame.
- Reaction time: a far target present at the order is acquired five passes after the command tick for offset 4, on
  the next tick for offset 0, and after nine frames for offset 9.
- Enemy spawn, enemy move, unit move, ownership change and range increase: acquired `ObjectId % 10` frames after the
  first sight.
- Lost target: the nearest living enemy replaces it after the reaction time; with no replacement no scan runs.
- A stimulus that leaves before the reaction is due is dropped, and its return starts a new reaction time.
- Fallback: an enemy removed from the index is recovered on the 60-frame phase frame, 1 to 60 frames after the order.
  A reaction pending on the phase frame suppresses the fallback scan. A scan that finds nothing repeats once per
  reaction time: 5 scans in 30 frames at offset 5.
- Without enemies a unit runs the command scan and then one fallback scan per 60 frames.
- Save and load: the index is rebuilt (entries equal live objects, per-object bytes equal at restore), the schedule
  is kept (one fallback per 60 frames in both runs), an engaged unit reacquires after its reaction time, a pending
  reaction survives a checkpoint (both runs acquire on the same pass), and the fallback still recovers a missed event.
- Same-seed fixtures produce identical target sequences.

### Validation at `041b255f1`

| Command or log | Result |
|---|---|
| `Panopticon.Simulation.Tests`, Release, `Category!=Interactive` (`final-simulation-tests.log`) | 4784 passed, 9 failed, 11 skipped |
| Failing tests | Exactly TF-01 to TF-09 in `test/known-failures.json` |
| `Panopticon.Tools.ReplaySketch.Tests`, Release, `Category!=Interactive` (`final-replaysketch-tests.log`) | 540 passed, 0 failed |
| Targeted: AttackMoveAwareness, AttackMoveAwarenessSaveLoad, CheckpointCoverage, PermanentIdleSleep filter | 35 passed, 0 failed |
| Targeted: Interactive `AttackMove_AcquiresAfterItsReactionTime_AndReacquiresWithoutNewOrders` | 1 passed, 0 failed |
| `dotnet format --verify-no-changes` on the three touched projects, and `scripts/check_brace_newline.py .` | Exit 0 for each |
| MCP `start_test_run` | `20261221T193443Z-041b255f` at `041b255f1`: 7208 passed, 9 failed, 13 skipped, no new failures |

Verification of the numbers in this section:

```sh
python3 -I ~/log/wp1235/verify-doc.py
```

### Findings and remaining options

- Fire spread is closer to A but not within it: casualties 17% and distinct targets 31% below A at frame 305. The
  modulus is capped at 10 by the decision; a longer first acquisition after an order would need a new decision.
- The first engagement cycle after a mass order is still tighter than under A (per-run max 8.2 s against 4.2 s at
  10k) because every unit with an enemy in range reacts within ten frames instead of sixty. Phasing the first
  acquisition over the 60-frame phase would restore A's spread at the cost of up to 59 frames of latency.
- Weapon logic is 61% to 70% of thread time in both builds. Per-shot cost, not acquisition, now bounds the
  attack-move frame.
