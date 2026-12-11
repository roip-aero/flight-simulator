# Custom minimal CIGI 3.3 subset between host and IG

The host drives the Unreal IG over CIGI so the IG stays swappable, as VegaPrime was. No maintained C# CIGI library exists and the only Unreal CIGI plugin (SimBlocks) was months old with no track record, so we write our own small subset: a C# encoder and an Unreal C++ receiver for IG Control, Entity Control, View Control, Celestial, Atmosphere and Weather Control, plus user-defined packets for payload/IR mode and camera failure. SimBlocks gets a one-day trial first and is adopted only if it works at once.

## Considered Options

- Custom UDP/JSON protocol: faster to write, but drops the swappable-IG story the demo exists to make.

## G1 desk check (2026-12-11, provisional; the hands-on trial still needs UE 5.8)

Source: the SimBlocks/CIGI-Unreal-Plugin repo and its Fab listing "CIGI SDK for Unreal". Nothing was built or run.

- **Fresher than assumed.** The repo has 10 commits between 2026-09-01 and 2026-09-24, MIT licence, 1 star, 0 issues. A SimBlocks CIGI SDK for UE4/UE5 existed earlier, so the project is not new, but the public repo is. The "months old" premise holds for the repo, not for the product.
- **Coverage is close to our subset.** The handlers cover Entity Control (create/destroy/transform/attach), View Control (camera attach/transform), View Definition (projection), Celestial Sphere (time/date), Atmosphere and Weather Control. The README claims CIGI 3.3 and 4.0 and WGS-84 positions, and the Fab listing shows Cesium use.
- **Gaps against our needs.** No IG Control handler beyond host connect/disconnect, so freeze is missing. No user-defined packets found, so IR mode and camera failure would need our own. Animation and maritime are unsupported, which we don't need.
- **Unknowns.** The supported UE version is not stated (the .uplugin has no EngineVersion), so UE 5.8 compatibility is unverified. It depends on CelestialVault, DaySequence and GeoReferencing, which may clash with Cesium for Unreal. Fab price and licence terms were not visible. Win64 only.

**Provisional verdict: keep the custom subset as the default; SimBlocks is a reference and a one-day trial, not the plan.** The public repo has little track record (1 star, 10 commits in three days, no issues, no stated UE version), and we would have to add IG Control freeze and the user-defined packets ourselves anyway. The MIT licence means we can read it, and copy parts if useful, such as the CIGI-to-Cesium geodetic mapping. The trial should answer three things: does it build on UE 5.8, does it coexist with Cesium for Unreal, and does an entity from the host emulator land at the right geodetic position. Adopt it only if all three are yes with no effort and we would extend rather than fight it. Otherwise this ADR stands as written.
