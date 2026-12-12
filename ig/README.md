# IG (Unreal)

Renders the **Payload** view of one GCS: Marana from the host's tiles, with the camera, UAVs and CGF entities placed by the host's [CIGI messages](../docs/cigi.md).

**Not yet compiled or run.** It was written on a PC without Unreal. The CIGI decoder is tested (below); everything that uses the engine was only checked against the Cesium for Unreal 2.32 source. The first job on a GPU PC is the checklist at the end.

## Needs

- Unreal Engine 5.8 and [Cesium for Unreal](https://cesium.com/platform/cesium-for-unreal/) 2.32 installed into it
- Visual Studio with the *Game development with C++* workload
- [FFmpeg](https://ffmpeg.org/) with NVENC on the PATH, for the video to QGC
- A host with tiles (`terrain/out`) reachable on TCP 5080

## Build and run

Right-click `UavTrainerIg.uproject` → *Generate Visual Studio project files*, build `Development Editor`, open the project and press Play. The level is empty on purpose: `AIgGameMode` builds the scene in C++.

IR, clouds and rain need materials that are not in git yet. Make them once, then commit `Content/Ig/*.uasset`:

```powershell
& "C:\Program Files\Epic Games\UE_5.8\Engine\Binaries\Win64\UnrealEditor-Cmd.exe" "$PWD\ig\UavTrainerIg.uproject" -run=pythonscript -script="$PWD\ig\Scripts\make_infrared_material.py"
```

```powershell
& "C:\Program Files\Epic Games\UE_5.8\Engine\Binaries\Win64\UnrealEditor-Cmd.exe" "$PWD\ig\UavTrainerIg.uproject" -run=pythonscript -script="$PWD\ig\Scripts\make_weather_materials.py"
```

Settings are in `Config/DefaultGame.ini`. `-TilesUrl=http://<PC A>:5080/tiles` and `-CigiPort=8004` (also `-VideoUrl=`, `-VideoEncoder="…"` and `-FfmpegPath=`) override them on the command line; `demo/start-gcs-pc.ps1` passes the first one.

On the host, set `Gcs:Ig:1` (or `IG_IP` for Docker) to this PC's address, and start a class.

## Layout

| Path | What |
|---|---|
| `Source/UavTrainerIg/Cigi/CigiDecoder.*` | Datagram → `Cigi::Message`. No Unreal types |
| `Source/UavTrainerIg/Cigi/CigiReceiver.*` | UDP socket; keeps the newest message |
| `Source/UavTrainerIg/IgGameMode.*` | Builds the scene, moves entities, camera (with zoom, IR and failure), sun and weather |
| `Source/UavTrainerIg/VideoStreamer.*` | Finished frames → FFmpeg → RTP to QGC |
| `Source/UavTrainerIg/IgWeather.h` | CIGI weather → fog density, cloud layer, rain. No Unreal types |
| `Source/UavTrainerIg/IgEntity.*` | A UAV, vehicle or person: a box until T5 brings models |
| `Scripts/make_infrared_material.py` | Makes the IR post-process material |
| `Scripts/make_weather_materials.py` | Makes the cloud and rain materials |
| `tests/` | Decoder tests |

## Video to QGC

The IG reads back each finished frame, 30 times a second, and pipes it to an FFmpeg process that encodes H.264 with NVENC and sends it as RTP to QGC on the same PC (UDP 5600). It is the IG's own picture and not a recording of the screen, so QGC may cover the IG's window. Do not minimize it: Unreal stops drawing. In the editor, turn off *Editor Preferences → Use Less CPU when in Background*.

QGC picks this video by itself (see [sitl/README.md](../sitl/README.md)). Turn on **Low Latency Mode** in QGC's video settings: by its own description that saves about 200 ms.

To try QGC and FFmpeg without Unreal, send a test picture with a running clock:

```powershell
ffmpeg -re -f lavfi -i testsrc2=size=1280x720:rate=30 -pix_fmt yuv420p -c:v libx264 -preset ultrafast -tune zerolatency -g 15 -bsf:v dump_extra=freq=keyframe -payload_type 96 -f rtp "rtp://127.0.0.1:5600?pkt_size=1200"
```

The FFmpeg half is tested with FFmpeg 9.1: the IG's own command, with libx264 in place of NVENC, gives a steady 30 fps from 12, 30 or 55 fps input, its delay does not build up, and a frame has left FFmpeg about 20 ms after going in. Capturing in Unreal, NVENC and QGC are not tested.

**Latency:** put the IG's window and QGC side by side, film both at 120 fps or more while something moves quickly, and count the frames between them. Write the result here and in [tasks.md](../docs/tasks.md).

## Weather

Visibility drives the height fog, the cloud layer drives a volumetric cloud (coverage and base above mean sea level), and rain is streaks drawn over the picture: a post-process material rather than the Niagara system the spec names, so that no hand-made asset is needed. Time of day moves the sun.

## Decoder tests

Without Unreal, but with Visual Studio's C++ tools and the Windows SDK:

```powershell
ig\tests\run.ps1
```

Or with g++ on Linux, from the repository root:

```bash
g++ -std=c++20 -Wall -Wextra -Werror -fsanitize=address,undefined ig/tests/CigiDecoderTests.cpp ig/Source/UavTrainerIg/Cigi/CigiDecoder.cpp -o /tmp/cigi-tests && /tmp/cigi-tests ig/tests/class-frame.bin
```

`tests/class-frame.bin` comes from the host's encoder, and the host's own tests fail if the encoder stops producing it.

## First run on a GPU PC

1. It compiles, and the log says `Listening for CIGI on UDP 8004`.
2. Marana's terrain and imagery appear with no class running (G0). The imagery is right way up and lines up with the terrain.
3. Start "Find the truck": the view jumps to the UAV at the runway, at ground height and not under it.
4. Heading, pitch and bank go the right way; so does the gimbal from QGC.
5. QGC shows a zoom control, and zooming (also from the gamepad) narrows the view.
6. The truck stands on the road.
7. QGC's stream picker switches between EO and IR. In IR the truck is bright (dark in black hot), but not through a hill.
8. Ending the class removes the entities, and starting another works without restarting the IG.
9. Positions arrive 20 times a second and are not smoothed. If the video judders, interpolate between the last two messages.
10. It also works as a packaged build, not just in the editor.
11. Fog added live is grey or white, not black, and at 2000 m visibility things 2 km away are barely visible.
12. Clouds appear at the lesson's base, and more cover means more cloud. Rain falls down the picture, in IR too.
13. Injecting "Camera failure" turns the picture fully black, in EO, IR and rain, while the video keeps running. Clearing it brings back the same sensor and weather. QGC shows the black too.
14. QGC shows the video, also when it covers the IG's window, and again after QGC is restarted. Measure the latency (above) and the IG's frame rate with and without `-VideoUrl=`.
