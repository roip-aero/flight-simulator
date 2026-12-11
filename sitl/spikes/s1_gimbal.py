"""Spike S1: command SITL's simulated gimbal the way QGC does and read back its attitude.

QGC's gimbal controller sends MAV_CMD_DO_GIMBAL_MANAGER_PITCHYAW and reads
GIMBAL_DEVICE_ATTITUDE_STATUS, so that is exactly what we exercise here.

SITL must be launched with a simulated gimbal: sitl/run-seat.ps1 uses the MAVLink v2
gimbal (MNT1_TYPE=6, SERIAL5_PROTOCOL=2, `--serial5=sim:avt_cm62_gimbal:`).
Defaults to SERIAL1 so it can run alongside another client; pass tcp:...:5760 if alone.

Usage: python s1_gimbal.py [tcp:127.0.0.1:5762]
"""
import math
import os
import sys
import time

os.environ.setdefault("MAVLINK20", "1")  # gimbal v2 messages are MAVLink 2 only
from pymavlink import mavutil  # noqa: E402

URL = sys.argv[1] if len(sys.argv) > 1 else "tcp:127.0.0.1:5762"
C = mavutil.mavlink


def quat_to_euler_deg(q):
    w, x, y, z = q
    roll = math.atan2(2 * (w * x + y * z), 1 - 2 * (x * x + y * y))
    pitch = math.asin(max(-1.0, min(1.0, 2 * (w * y - z * x))))
    yaw = math.atan2(2 * (w * z + x * y), 1 - 2 * (y * y + z * z))
    return tuple(math.degrees(a) for a in (roll, pitch, yaw))


def main():
    m = mavutil.mavlink_connection(URL, source_system=255, source_component=191,
                                   dialect="ardupilotmega")
    # Wait for the autopilot's heartbeat (other GCS heartbeats are forwarded on this port too).
    while True:
        hb = m.recv_match(type="HEARTBEAT", blocking=True, timeout=15)
        if hb is None:
            sys.exit("no autopilot heartbeat")
        if hb.autopilot != C.MAV_AUTOPILOT_INVALID:
            m.target_system, m.target_component = hb.get_srcSystem(), hb.get_srcComponent()
            break
    print(f"connected to sys {m.target_system}")
    m.mav.command_long_send(m.target_system, m.target_component, C.MAV_CMD_SET_MESSAGE_INTERVAL,
                            0, C.MAVLINK_MSG_ID_GIMBAL_DEVICE_ATTITUDE_STATUS, 100000, 0, 0, 0, 0, 0)

    def attitude(timeout=3.0):
        end = time.time() + timeout
        last = None
        while time.time() < end:
            msg = m.recv_match(type=["GIMBAL_DEVICE_ATTITUDE_STATUS", "STATUSTEXT"],
                               blocking=True, timeout=0.5)
            if msg is None:
                continue
            if msg.get_type() == "STATUSTEXT":
                print(f"  AP: {msg.text}")
                continue
            last = msg
        return last

    def vehicle_yaw():
        a = m.recv_match(type="ATTITUDE", blocking=True, timeout=3)
        return math.degrees(a.yaw) if a else 0.0

    def settled_attitude(limit=20.0):
        # Poll until the reported angles stop changing (gimbal slew finished).
        start = time.time()
        prev = attitude(1)
        while time.time() - start < limit:
            cur = attitude(1)
            if cur and prev and max(abs(a - b) for a, b in zip(quat_to_euler_deg(cur.q),
                                                              quat_to_euler_deg(prev.q))) < 0.2:
                return cur, time.time() - start
            prev = cur or prev
        return prev, time.time() - start

    first = attitude(5)
    if first is None:
        sys.exit("S1 FAIL: no GIMBAL_DEVICE_ATTITUDE_STATUS (gimbal not detected)")
    time.sleep(20)  # let AHRS settle after boot
    first = attitude(2) or first
    print(f"gimbal present, flags={first.flags:#x}, attitude r/p/y = "
          f"{tuple(round(a, 1) for a in quat_to_euler_deg(first.q))}")

    failures = 0
    for pitch, yaw in [(-45, 30), (-90, 0), (0, -60), (-20, 0)]:
        m.mav.command_long_send(m.target_system, m.target_component,
                                C.MAV_CMD_DO_GIMBAL_MANAGER_PITCHYAW, 0,
                                pitch, yaw, math.nan, math.nan, 0, 0, 0)
        ack = m.recv_match(type="COMMAND_ACK", blocking=True, timeout=3)
        att, settle = settled_attitude()
        r, p, y = quat_to_euler_deg(att.q)
        if att.flags & C.GIMBAL_DEVICE_FLAGS_YAW_IN_EARTH_FRAME:
            y -= vehicle_yaw()  # compare in vehicle frame, as commanded
        y = (y + 180) % 360 - 180
        ok = abs(p - pitch) < 3 and abs(((y - yaw) + 180) % 360 - 180) < 5
        failures += not ok
        print(f"cmd pitch {pitch:4d} yaw {yaw:4d} -> ack {ack.result if ack else '?'}  "
              f"reported pitch {p:6.1f} yaw {y:6.1f} (settled in {settle:.1f}s)  "
              f"{'OK' if ok else 'MISMATCH'}")
    print("S1 PASS" if failures == 0 else f"S1 PARTIAL: {failures} mismatches")


if __name__ == "__main__":
    main()
