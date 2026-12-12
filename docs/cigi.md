# CIGI between the host and the IG

The host sends a CIGI 3.3 subset ([ADR 0002](adr/0002-custom-minimal-cigi-subset.md)) over UDP, one datagram per IG, 20 times a second. This is what the Unreal receiver (G3) has to read. Layouts follow the `Pack` functions of the [CIGI Class Library](https://github.com/Hadron/cigi-ccl); they have not been checked against the ICD or against another CIGI implementation. Our receiver is in [ig/](../ig/README.md), and both ends are tested on the same datagram, `ig/tests/class-frame.bin`.

Set each IG's address with `Gcs:Ig:{n}` = `ip:port` (in Docker, `IG_IP` in `compose.yaml` sets GCS 1 to port 8004). A GCS without one gets nothing. The host does not wait for Start of Frame and ignores anything the IG sends.

Every number is **little-endian**. Each packet starts with its id (byte 0) and size (byte 1).

## Packets, in the order sent

| Id | Packet | Size | What it carries |
|---|---|---|---|
| 1 | IG Control | 24 | Always first. Version 3.3, mode Operate, byte swap magic `0x8000`, host frame counter at byte 8 |
| 2 | Entity Control | 48 | One per UAV and per scripted entity: state, type, roll, pitch, yaw, latitude, longitude, altitude |
| 16 | View Control | 32 | View 0, attached to this GCS's UAV: the payload camera's roll, pitch and yaw **relative to the aircraft body**, offsets 0 |
| 21 | View Definition | 32 | View 0's field of view in degrees: left and right, top and bottom (16:9). Changes with the trainee's zoom |
| 9 | Celestial Sphere Control | 16 | Lesson time of day plus class time (UTC), date as `MMDDYYYY` |
| 10 | Atmosphere Control | 32 | Visibility (the fog setting), wind speed and the direction it blows from |
| 12 | Weather Control | 56 | Twice: layer 1 = cloud (cumulus, coverage %, base), layer 4 = rain |
| 201 | Payload state (ours) | 8 | Byte 2: bit 0 camera failed, bit 1 class paused. Byte 3: sensor, 0 daylight, 1 IR white hot, 2 IR black hot |

## Conventions

- **Entity ids:** UAVs use their GCS number (1–3). Scripted entities are 101, 102, …, as in DIS.
- **Entity types:** 1 UAV, 10 truck, 11 car, 12 person.
- **Entity state:** 1 (active) while the class runs. The last message of a class sends 2 (remove) for every entity.
- **Altitude** is metres above mean sea level. The local terrain tiles carry the same heights unconverted, so use it against them as it is.
- **Own UAV:** every IG also receives its own UAV; the payload view should not render it.
- A UAV without a position yet (SITL still booting) is left out, and so is the view.

## Not sent

Wind turbulence.
