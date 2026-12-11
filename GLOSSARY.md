# UAV Trainer

A training simulator for UAV pilots: an instructor prepares lessons and runs them for trainees who fly simulated hybrid-VTOL UAVs from ground control stations.

## Training

**Lesson**:
A reusable definition of a training exercise: home location, time of day, **Weather**, **CGF Entities** and **Malfunctions**.
_Avoid_: Exercise, mission (mission means the UAV's waypoint plan)

**Instructor**:
The person who builds **Lessons**, runs **Classes** and intervenes in them live.
_Avoid_: Operator, trainer

**Class**:
A running instance of one **Lesson**, made of one or more **GCS** sharing the same world. An **Instructor** can run several Classes at once.
_Avoid_: Session, scenario, room

**Trainee**:
The person flying from a **GCS**.
_Avoid_: Student, pilot (when meaning the person in training)

**Debrief**:
Replay of a finished **Class** — tracks and event timeline — for review with **Trainees**.
_Avoid_: After-action review, AAR

## World

**Weather**:
The environmental conditions of a **Class** — wind, clouds, visibility, precipitation — shared by all its **GCS**.

**Malfunction**:
A failure applied to one **GCS**'s **UAV** or link, either scheduled in the **Lesson** or injected live by the **Instructor**.
_Avoid_: Failure, fault, emergency

**CGF Entity**:
A computer-controlled object in a **Class**'s world (vehicle, person) that follows a scripted path and triggers.
_Avoid_: Target, bot, NPC

## Aircraft and stations

**UAV**:
The simulated hybrid-VTOL aircraft flown from a **GCS**.
_Avoid_: Drone, vehicle

**GCS**:
One trainee position within a **Class**: a PC running QGroundControl and an **IG**, used by one **Trainee** to command one **UAV** and view its **Payload** video. Each GCS has its own **UAV** and **Malfunctions**.
_Avoid_: Seat, station, console, cockpit, student slot

**Payload**:
The **UAV**'s gimballed EO/IR camera.
_Avoid_: Sensor, camera (alone)

**IG**:
The image generator that renders the **Payload** view of a **GCS**.
_Avoid_: Renderer, visual system

**Host**:
The central process that runs **Classes**, connects **GCS**, autopilot and **IG**, and applies **Weather** and **Malfunctions**.
_Avoid_: Server, backend, sim manager
