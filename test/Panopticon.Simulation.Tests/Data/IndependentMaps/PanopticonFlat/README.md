# PanopticonFlat independent map fixture

Synthetic flat map with terrain, one road segment, one lake, lighting, two waypoints and one placed marker. All names and pixels are original; no installed game is referenced.

- `Source/`: provider content for source `a6flat` (INI definitions and TGA images).
- `Package/`: map package with the `A6Marker` placement from source `a6flat`.
- `PackageGltf/`: the same map plus the glTF fixture unit `TexturedSoldier` from source `gltfproof`.

Regenerate: run `SyntheticFlatMapFixtureTests.CommittedPackages_AreByteIdenticalToFreshGeneration` with `PANOPTICON_WRITE_MAP_FIXTURES=1`.
