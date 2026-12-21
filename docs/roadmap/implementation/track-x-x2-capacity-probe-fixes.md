# X2: Capacity-probe graphics resource fixes

> Audience: human + agent.
> Phase and dependencies: [Track X](../track-x-fixes-tweaks.md). Depends on M1; independent of X1.

Architecture: [upload lifecycle](https://projects.reid-corp.com/work_packages/949) and the X2-02 owner and lifecycle diagrams below.

| Card | Status | Scope | Prerequisites |
|---|---|---|---|
| [WI-X2-01](https://projects.reid-corp.com/work_packages/949) | Done | Bound temporary graphics-upload resource lifetimes | none |
| [WI-X2-02](https://projects.reid-corp.com/work_packages/950) | Done | Reduce combat FX/model resource recreation | WI-X2-01 |

## Capacity-probe evidence

Source: `perf/Report-54283f5a5797494a.diagsession`, captured on Windows with D3D11. The report is a local diagnostic artifact, not a required checked-in test fixture.

- Recorded process working set reaches 13.49 GB. The managed snapshot contains approximately 330 MB and 3.41 million objects. Native heap profiling was disabled.
- The snapshot contains 3,479 `D3D11CommandList`, 35,577 `D3D11Buffer`, 929 `ParticleSystem`, 2,567 `ModelInstance`, and 12,969 `ModelMeshPartInstance` objects. Counts alone do not establish root paths, disposal state, or native retained bytes.
- `CreateStaticBuffer` queues a temporary command list and staging buffer through `DisposeWhenIdle`. The vendored graphics device drains that queue through `WaitForIdle`, not automatically on submission or presentation. Particle-system construction invokes this upload path for its index buffer.
- The ETL shows increased particle-system and graphics-resource allocation activity late in the capture. Named model buffers include `AIRNGR_SKN.MUZZLEFX01.RenderItemConstantsPS`. Repeated naming events do not establish one new instance per event or per shot.

Working diagnosis: undrained upload temporaries retain native graphics resources during combat. Separate optimization candidate: repeated combat model/FX resource construction. Neither the exact native-byte attribution nor the model recreation owner was established by the initial analysis. The cards require independent reproduction and measurement before declaring either issue resolved.


## X2-01 results

Code, regression tests, and the Linux/Vulkan probe comparison are recorded in the [card Result](https://projects.reid-corp.com/work_packages/949). Summary: upload helpers drain per upload; queue-drain tests fail on the pre-fix build; the 900-frame probe shows identical battles and no measurable tick-time cost. Outstanding: Windows D3D11 native-memory measurement (operator command recorded in the card).

## X2-02 reconciliation

Card status is set by the coordinator; this section does not set it.

Operator decisions:

1. The Linux, backend-independent owner evidence below satisfies the owner identification required by the Draft gate. The Windows D3D11 run is now native-memory evidence plus confirmation only, not a gate.
2. The Windows run will be done later by an agent on Windows. Results go to `\\duchessa\share\Network Storage\Transfer\panopticon\x2-windows-probe\<yyyyMMdd-HHmmss>-<shortsha>\` (Linux: `/mnt/pit2/Network Storage/Transfer/panopticon/x2-windows-probe/<yyyyMMdd-HHmmss>-<shortsha>/`). See the `.NOTES` section of `scripts/x2-windows-probe.ps1`.
3. Projectile drawable resource reuse is fixed in WI-X2-02 ([OP #950](https://projects.reid-corp.com/work_packages/950)) and is not split into a separate card.

Windows follow-up command: `pwsh -File scripts/x2-windows-probe.ps1 -GamePath <install directory>` (defaults to `$env:CNC_GENERALS_PATH`). It produces the X2-01 native memory samples and the X2-02 allocation stacks in one session, with a 9000-frame budget. Screenshots are taken only after the measured interval.

Linux orientation (post-X2-01 main 43821f2c3, Vulkan, Debug, 900 measured frames, deepdivide, 2000 units; temporary local counters, not committed). Managed allocation churn is approximately 11.1 MB per median tick (17.5 GB over 900 frames).

- Measured-interval construction counts: ModelInstance 868, ModelMeshInstance 1782, ModelMeshPartInstance 1795, ResourceSet 1866, ConstantBuffer<RenderItemConstantsPS> 2663, ParticleSystem 5322.
- Setup and spawn: ModelInstance 2483, ResourceSet 13005, ParticleSystem 0.
- Rates rise with combat. Once engagement starts, about 170 to 220 ModelInstance and 340 to 460 ModelMeshInstance are created per 100 frames. ParticleSystem rises to 1100 to 1370 per 100 frames.

Top owners:

- Projectile construction. ProjectileNugget.Execute, then GameLogic.CreateObject, the Drawable constructor, W3dModelDraw, and Model.CreateInstance account for 739 of 868 ModelInstances, 1470 of 1782 ModelMeshInstances, and about 1500 of 1866 ResourceSets. There is one set per mesh part. The run fired 731 Tomahawk missiles, one per shot.
- Condition-state instances created lazily through Drawable.get_DrawModules (UpdateConditionState) for muzzle and launch bone lookups. Destroy accounts for about 16 per interval in total. Debris (SlowDeathBehavior CreateDebrisOCNugget) accounts for 54.
- Particle spawning, not model recreation. BezierProjectileBehavior.FireWarhead FX 1854, DamageFX 998, CraterEjectaBurst 810, missile exhaust (MissileAIUpdate.StartExhaust) 731, and MissileAIUpdate FX 731.

Interpretation:

- All owners are logic-driven (GameLogic, Weapon, Projectile, and FX nuggets) and independent of the graphics backend. Vulkan and D3D11 differ only at the native allocation under ResourceSet and ConstantBuffer.
- Muzzle visibility changes and model-condition swaps on persistent drawables were minor in this scenario, tens per run.
- The dominant recreation is per-projectile drawable construction. A reuse fix would target projectile drawables and their model instances, including per-part constant buffers and resource sets. Particle systems are a separate candidate.
- The Linux owner evidence is sufficient for owner identification (Decision 1). D3D11 stack and native-memory evidence is confirmation only.

Probe profile: the committed capacity-probe profile used legacy feet coordinates and deployed no units after the H2b metric cutover. It was converted to meters under OP #1238. The Linux orientation run used a locally scaled copy of the old profile (factor 0.3048). The operator script uses the committed profile directly and takes the install path as `-GamePath`.

The 900-frame run on current main is not comparable to the X2-01 run. It destroyed 174 units on side B and 17 on side A. The X2-01 run destroyed 36.

Artifacts: ~/log/x2-02/ (x2-counts.json, linux-alloc.nettrace, instrumentation.patch, probe-report.json). The nettrace has not been post-processed.

## X2-02 design

`GameClient` owns the projectile-only pool because `Model` and draw-module data have no disposal lifecycle. The client is disposed with the game, and `Reset()` clears the pool after destroying drawables on map unload. The pool is keyed by `Model`, retains at most 128 instances per model, and is only used for projectile drawables.

```mermaid
classDiagram
    class GameClient {
        +ProjectileModelInstances
        +Reset()
    }
    class ProjectileModelInstancePool {
        +MaxRetainedPerModel = 128
        +Acquire(Model, AssetLoadContext) ModelInstance
        +TryRelease(ModelInstance) bool
        +Clear()
    }
    class W3dModelDraw {
        +CreateModelDrawConditionStateInstance()
    }
    class W3dModelDrawConditionState {
        +Model
        +Deactivate()
    }
    class ModelInstance {
        +ResetForReuse()
    }
    class Model
    class ParticleSystem

    GameClient *-- ProjectileModelInstancePool : owns
    ProjectileModelInstancePool o--> Model : dictionary key
    ProjectileModelInstancePool o--> ModelInstance : retained stack or lease
    W3dModelDraw --> GameClient : projectile pool access
    W3dModelDraw *--> W3dModelDrawConditionState : active state
    W3dModelDrawConditionState --> ProjectileModelInstancePool : acquire and release
    W3dModelDrawConditionState --> ModelInstance : one live lease
    W3dModelDrawConditionState --> ParticleSystem : finish and freeze delegates
```

```mermaid
sequenceDiagram
    participant Weapon
    participant Nugget as ProjectileNugget.Execute
    participant Logic as GameLogic.CreateObject
    participant Client as GameClient.CreateDrawable
    participant Draw as W3dModelDraw
    participant Pool as ProjectileModelInstancePool
    participant State as W3dModelDrawConditionState
    participant Model as Model
    participant Instance as ModelInstance
    participant Particles as ParticleSystem

    Weapon->>Nugget: fire
    Nugget->>Logic: create projectile object
    Logic->>Client: create client drawable
    Client->>Draw: construct drawable draw module
    Draw->>Draw: UpdateConditionState / SetActiveConditionState
    Draw->>Pool: Acquire(model)
    alt retained instance available
        Pool->>Instance: ResetForReuse()
    else pool empty for model
        Pool->>Model: CreateInstance(context)
        Model-->>Pool: new instance
    end
    Pool-->>Draw: leased instance
    Draw->>State: hold instance and particle delegates
    Note over Draw,State: On drawable destruction or condition-state swap
    State->>Particles: Finish()
    State->>State: clone final bone transforms and anchor
    State->>Pool: TryRelease(instance)
    alt retained count below 128 for model
        Pool->>Pool: push onto model stack
    else capacity reached or pool disposed
        Pool->>Instance: Dispose()
    end
```

On reacquire, `ModelInstance.ResetForReuse()` clears animations and property-animation state; clears unknown booleans; restores bone and per-frame visibilities; resets every bone's animated offset to identity and visibility to true; restores house color and pixel render constants; resets the world matrix and recalculates bind-pose relative and absolute bone transforms; resets each mesh UV offset and morph weights to their defaults. Skinning data is rewritten by the next update. Cached mesh-part constant buffers remain attached to their existing instances.

Files changed for X2-02, from `git diff --stat 901e9711d..HEAD`: `src/Panopticon.Simulation/Client/GameClient.cs`, `src/Panopticon.Simulation/Graphics/ModelBoneInstance.cs`, `src/Panopticon.Simulation/Graphics/ModelInstance.cs`, `src/Panopticon.Simulation/Graphics/ModelMeshInstance.cs`, `src/Panopticon.Simulation/Graphics/ProjectileModelInstancePool.cs`, `src/Panopticon.Simulation/Logic/Object/Draw/W3dModelDraw.cs`, `src/Panopticon.Simulation/Transform.cs`, and `test/Panopticon.Simulation.Tests/Graphics/ProjectileModelInstancePoolTests.cs`.

Pool tests: `RepeatedActivationDeactivation_ConstructsOnlyPeakInFlight`, `ReacquiredInstance_IsResetToFreshState`, `OwnerDispose_DisposesRetainedInstances_AndLateReleaseDisposesLease`, `Capacity_IsBoundedPerModel`, `InstanceIsNeverLeasedTwice_AndDoubleReleaseIsRejected`, `DisposeThenDrawableStyleRelease_DisposesWithoutThrowing`, `Clear_DisposesRetainedInstances`, and `MeshInstanceReuse_ResetsUvAndMorphDefaults`.

## X2-02 results

The before and after runs used the same battle and 900 measured frames. Destroyed counts were identical: side A 17, side B 174.

| Type / interval | Before | After |
|---|---|---|
| ModelInstance, frames 0-99 | 10 | 10 |
| ModelInstance, frames 100-199 | 2 | 2 |
| ModelInstance, frames 200-299 | 1 | 1 |
| ModelInstance, frames 300-399 | 4 | 4 |
| ModelInstance, frames 400-499 | 58 | 44 |
| ModelInstance, frames 500-599 | 222 | 142 |
| ModelInstance, frames 600-699 | 189 | 30 |
| ModelInstance, frames 700-799 | 171 | 10 |
| ModelInstance, frames 800-899 | 211 | 25 |
| ModelInstance total | 868 | 268 |
| ModelMeshInstance, frames 0-99 | 10 | 10 |
| ModelMeshInstance, frames 100-199 | 2 | 2 |
| ModelMeshInstance, frames 200-299 | 1 | 1 |
| ModelMeshInstance, frames 300-399 | 8 | 8 |
| ModelMeshInstance, frames 400-499 | 120 | 92 |
| ModelMeshInstance, frames 500-599 | 462 | 302 |
| ModelMeshInstance, frames 600-699 | 398 | 83 |
| ModelMeshInstance, frames 700-799 | 341 | 21 |
| ModelMeshInstance, frames 800-899 | 440 | 68 |
| ModelMeshInstance total | 1,782 | 587 |
| ResourceSet, frames 0-99 | 11 | 11 |
| ResourceSet, frames 100-199 | 2 | 2 |
| ResourceSet, frames 200-299 | 1 | 1 |
| ResourceSet, frames 300-399 | 9 | 9 |
| ResourceSet, frames 400-499 | 132 | 104 |
| ResourceSet, frames 500-599 | 480 | 320 |
| ResourceSet, frames 600-699 | 403 | 88 |
| ResourceSet, frames 700-799 | 346 | 26 |
| ResourceSet, frames 800-899 | 482 | 110 |
| ResourceSet total | 1,866 | 671 |
| ConstantBuffer<RenderItemConstantsPS>, frames 0-99 | 20 | 20 |
| ConstantBuffer<RenderItemConstantsPS>, frames 100-199 | 4 | 4 |
| ConstantBuffer<RenderItemConstantsPS>, frames 200-299 | 2 | 2 |
| ConstantBuffer<RenderItemConstantsPS>, frames 300-399 | 12 | 12 |
| ConstantBuffer<RenderItemConstantsPS>, frames 400-499 | 178 | 136 |
| ConstantBuffer<RenderItemConstantsPS>, frames 500-599 | 684 | 444 |
| ConstantBuffer<RenderItemConstantsPS>, frames 600-699 | 587 | 113 |
| ConstantBuffer<RenderItemConstantsPS>, frames 700-799 | 512 | 31 |
| ConstantBuffer<RenderItemConstantsPS>, frames 800-899 | 664 | 106 |
| ConstantBuffer<RenderItemConstantsPS> total | 2,663 | 868 |

Managed allocated bytes were 20,448,635,544 before and 20,341,495,712 after, about 0.5 percent lower. Allocation churn is dominated by the first tick and non-model churn, so it was not materially reduced by this owner. End working set was 1,352,634,368 versus 1,344,643,072 bytes; process peak RSS was 1,321,332 versus 1,313,248 kB. Median tick wall time was 67.9 ms (95% CI 65.0-69.9) before and 60.7 ms (58.5-65.8) after; the before repeat measured 59.4 ms (57.5-62.7). No thresholds were applied. The tick-time difference is within run-to-run variation.

Remaining construction includes the capacity-limited first projectile in flight per model and non-projectile owners: debris, condition-state bone lookups, and particle systems remain separate candidates. The retained cap is 128 per model and should be confirmed against peak in-flight count; the busiest interval measured 142 new constructions.

Visual evidence in `/mnt/pit2/Network Storage/temp/`: `x2-g3-missile-reuse-before-v1.gif` and `x2-g3-missile-reuse-after-v1.gif`, 1360 frames each, showing the Tomahawk launcher firing six missiles at a durable Overlord via EngagementCapture. Capture procedures are in `~/log/x2-03/capture/`; frames are under `frames/x2-g3-missile-reuse-before-v1/` and `frames/x2-g3-missile-reuse-after-v1/`. Both runs show projectile models on every flight, including reused instances, no stale muzzle flash, completing effects, and no cross-unit state.

Frame-exact equality is not available run to run: a second pre-fix run differs from the first pre-fix run as much as the post-fix run does, with mean absolute difference about 1 to 4 of 255. Before-r2 versus after differs by 0.06 to 0.9. Windows D3D11 follow-up is confirmation only under Decision 1; results handoff is recorded in the capture script notes.
