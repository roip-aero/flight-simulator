# Demo lesson

`find-the-truck.lesson.json` is the lesson in the [acceptance script](../docs/demo-spec.md#acceptance-script). Load it with **Import…** in the instructor app.

- **Home:** KAVQ. Wind 8 m/s from the west.
- **Truck:** drives the road south of the airfield, west to east, at 10 m/s from class start, for about 16 minutes.
- **GPS loss:** T+6:00, for 30 seconds. It has to end, or the later return-to-home has no position to fly by.
- **Datalink loss:** manual. Inject it from the live view.

## Briefing

Search area: about 3 km west-southwest of home, over the bend in the road (32.3985, -111.2455). The lesson doesn't store this; tell the trainee.

| Time | What happens |
|---|---|
| T+1:00 | Arm and VTOL takeoff |
| T+1:50 | Transition done |
| T+4:00 – T+5:30 | Truck within 700 m of the search area |
| T+5:00 | Instructor adds fog; trainee switches to IR |
| T+6:00 – T+6:30 | GPS loss |
| T+7:00 | Instructor injects datalink loss; UAV returns home |
| T+9:15 | Landed at home |

The times come from one scripted flight at 150 m in the Docker stack, arming at T+1:00. A trainee who arms later arrives after the truck has passed and has to follow it east.
