# Custom minimal CIGI 3.3 subset between host and IG

The host drives the Unreal IG over CIGI so the IG stays swappable, as VegaPrime was. No maintained C# CIGI library exists and the only Unreal CIGI plugin (SimBlocks) was months old with no track record, so we write our own small subset: a C# encoder and an Unreal C++ receiver for IG Control, Entity Control, View Control, Celestial, Atmosphere and Weather Control, plus user-defined packets for payload/IR mode and camera failure. SimBlocks gets a one-day trial first and is adopted only if it works at once.

## Considered Options

- Custom UDP/JSON protocol: faster to write, but drops the swappable-IG story the demo exists to make.
