# X2: Capacity-probe graphics resource fixes

> Audience: human + agent.
> Phase and dependencies: [Track X](../track-x-fixes-tweaks.md). Depends on M1; independent of X1.

Architecture: [upload lifecycle](https://projects.reid-corp.com/work_packages/949). Model/FX reuse diagrams remain gated on post-cleanup allocation evidence.

| Card | Status | Scope | Prerequisites |
|---|---|---|---|
| [WI-X2-01](https://projects.reid-corp.com/work_packages/949) | Done | Bound temporary graphics-upload resource lifetimes | none |
| [WI-X2-02](https://projects.reid-corp.com/work_packages/950) | Draft | Reduce combat FX/model resource recreation | WI-X2-01 |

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
