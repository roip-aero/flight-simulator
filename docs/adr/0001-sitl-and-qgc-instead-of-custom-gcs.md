# ArduPilot SITL + QGroundControl instead of a custom GCS and flight model

The trainee flies an ArduPilot SITL QuadPlane through stock QGroundControl, not a replica of the Orbiter GCS and not a custom flight model. With a couple of weeks for the demo, SITL gives real VTOL modes, transitions, failsafes, gimbal and failure injection (`SIM_*` params) for free, and QGC works on day one. The cost is that the GCS looks generic and the aircraft does not fly exactly like an Orbiter.

## Considered Options

- Connecting the real Aeronautics GCS: needs a proprietary interface we may not have.
- A custom GCS replica: too much UI work for the timeline.

## Consequences

Physics stays behind the SITL boundary (JSON or JSBSim backend later) and the host speaks MAVLink, so a different GCS or physics can be swapped in without touching the instructor side.
