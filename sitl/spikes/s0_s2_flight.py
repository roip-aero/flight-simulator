"""Spike S0 + S2: scripted QuadPlane lesson against a running SITL.

Flight: VTOL takeoff -> transition -> two waypoints -> GPS loss injected ->
datalink loss (we stop sending heartbeats) -> GCS failsafe RTL -> VTOL land.
Also dumps the SIM_/failsafe parameter names present in this build.

Usage: python s0_s2_flight.py [tcp:127.0.0.1:5760]
"""
import math
import sys
import time

from pymavlink import mavutil

URL = sys.argv[1] if len(sys.argv) > 1 else "tcp:127.0.0.1:5760"
T0 = time.time()

PARAMS_OF_INTEREST = [
    "SIM_GPS1_ENABLE", "SIM_GPS_DISABLE", "SIM_ENGINE_FAIL", "SIM_ENGINE_MUL",
    "SIM_BATT_VOLTAGE", "SIM_BATT_CAP_AH", "SIM_WIND_SPD", "SIM_WIND_DIR",
    "SIM_WIND_TURB", "SIM_RC_FAIL", "Q_RTL_MODE", "FS_GCS_ENABL",
    "FS_LONG_ACTN", "FS_LONG_TIMEOUT", "FS_SHORT_TIMEOUT", "SYSID_MYGCS",
] + [f"SERVO{i}_FUNCTION" for i in range(1, 9)]


def log(msg):
    print(f"[{time.time() - T0:7.1f}s] {msg}", flush=True)


def offset(lat, lon, north_m, east_m):
    dlat = north_m / 6378137.0
    dlon = east_m / (6378137.0 * math.cos(math.radians(lat)))
    return lat + math.degrees(dlat), lon + math.degrees(dlon)


class Gcs:
    def __init__(self, url):
        self.m = mavutil.mavlink_connection(url, source_system=255, source_component=190)
        self.heartbeats = True
        self.last_hb = 0.0
        self.m.wait_heartbeat()
        log(f"heartbeat from sys {self.m.target_system}")

    def tick(self):
        if self.heartbeats and time.time() - self.last_hb > 1.0:
            self.m.mav.heartbeat_send(mavutil.mavlink.MAV_TYPE_GCS,
                                      mavutil.mavlink.MAV_AUTOPILOT_INVALID, 0, 0, 0)
            self.last_hb = time.time()

    def recv(self, types=None, timeout=1.0):
        end = time.time() + timeout
        while time.time() < end:
            self.tick()
            msg = self.m.recv_match(type=types, blocking=True, timeout=0.2)
            if msg is not None:
                if msg.get_type() == "STATUSTEXT":
                    log(f"  AP: {msg.text}")
                if types is None or msg.get_type() in (types if isinstance(types, list) else [types]):
                    return msg
        return None

    def get_param(self, name, timeout=3.0):
        self.m.mav.param_request_read_send(self.m.target_system, self.m.target_component,
                                           name.encode(), -1)
        end = time.time() + timeout
        while time.time() < end:
            msg = self.recv("PARAM_VALUE", 0.5)
            if msg and msg.param_id == name:
                return msg.param_value
        return None

    def set_param(self, name, value):
        for _ in range(3):
            self.m.mav.param_set_send(self.m.target_system, self.m.target_component,
                                      name.encode(), float(value),
                                      mavutil.mavlink.MAV_PARAM_TYPE_REAL32)
            end = time.time() + 2
            while time.time() < end:
                msg = self.recv("PARAM_VALUE", 0.5)
                if msg and msg.param_id == name:
                    log(f"  set {name} = {msg.param_value:g}")
                    return True
        log(f"  FAILED to set {name}")
        return False

    def upload_mission(self, items):
        m = self.m
        m.mav.mission_count_send(m.target_system, m.target_component, len(items))
        while True:
            msg = self.recv(["MISSION_REQUEST_INT", "MISSION_REQUEST", "MISSION_ACK"], 5)
            if msg is None:
                raise RuntimeError("mission upload timed out")
            if msg.get_type() == "MISSION_ACK":
                log(f"mission ack type={msg.type}")
                return
            cmd, lat, lon, alt, p1 = items[msg.seq]
            m.mav.mission_item_int_send(
                m.target_system, m.target_component, msg.seq,
                mavutil.mavlink.MAV_FRAME_GLOBAL_RELATIVE_ALT_INT, cmd, 0, 1,
                p1, 0, 0, 0, int(lat * 1e7), int(lon * 1e7), alt)

    def set_mode(self, name):
        self.m.set_mode(self.m.mode_mapping()[name])

    def arm(self):
        self.m.mav.command_long_send(self.m.target_system, self.m.target_component,
                                     mavutil.mavlink.MAV_CMD_COMPONENT_ARM_DISARM,
                                     0, 1, 0, 0, 0, 0, 0, 0)


def main():
    g = Gcs(URL)
    g.m.mav.request_data_stream_send(g.m.target_system, g.m.target_component,
                                     mavutil.mavlink.MAV_DATA_STREAM_ALL, 4, 1)
    # Not in any default stream: ask for it explicitly (VTOL + landed state).
    g.m.mav.command_long_send(g.m.target_system, g.m.target_component,
                              mavutil.mavlink.MAV_CMD_SET_MESSAGE_INTERVAL, 0,
                              mavutil.mavlink.MAVLINK_MSG_ID_EXTENDED_SYS_STATE, 500000,
                              0, 0, 0, 0, 0)

    log("--- S2: parameter names in this build ---")
    for name in PARAMS_OF_INTEREST:
        v = g.get_param(name)
        log(f"  {name:18s} {'MISSING' if v is None else f'{v:g}'}")

    gps_param = "SIM_GPS1_ENABLE" if g.get_param("SIM_GPS1_ENABLE") is not None else "SIM_GPS_DISABLE"
    gps_off, gps_on = (0, 1) if gps_param == "SIM_GPS1_ENABLE" else (1, 0)

    log("--- setup: failsafe + wind ---")
    g.set_param("Q_RTL_MODE", 1)        # RTL ends in a VTOL landing
    g.set_param("FS_GCS_ENABL", 1)      # heartbeat loss -> failsafe
    g.set_param("FS_LONG_TIMEOUT", 5)
    g.set_param("FS_LONG_ACTN", 1)      # RTL
    g.set_param("SIM_WIND_SPD", 8)
    g.set_param("SIM_WIND_DIR", 270)

    home = g.recv("GLOBAL_POSITION_INT", 10)
    hlat, hlon = home.lat / 1e7, home.lon / 1e7
    wp1 = offset(hlat, hlon, 1500, 800)
    wp2 = offset(hlat, hlon, 1500, -800)
    C = mavutil.mavlink
    g.upload_mission([
        (C.MAV_CMD_NAV_WAYPOINT, hlat, hlon, 0, 0),          # seq 0 = home
        (C.MAV_CMD_NAV_VTOL_TAKEOFF, hlat, hlon, 60, 0),
        (C.MAV_CMD_NAV_WAYPOINT, wp1[0], wp1[1], 120, 0),
        (C.MAV_CMD_NAV_WAYPOINT, wp2[0], wp2[1], 120, 0),
        (C.MAV_CMD_NAV_LOITER_UNLIM, wp2[0], wp2[1], 120, 0),
    ])

    log("--- waiting to arm ---")
    deadline = time.time() + 180
    while time.time() < deadline:
        g.set_mode("AUTO")
        g.arm()
        hb = g.recv("HEARTBEAT", 3)
        if hb and hb.get_srcSystem() == g.m.target_system and hb.base_mode & C.MAV_MODE_FLAG_SAFETY_ARMED:
            log("ARMED in AUTO")
            break
    else:
        raise SystemExit("never armed")

    vtol_names = {0: "UNDEFINED", 1: "TRANSITION_TO_FW", 2: "TRANSITION_TO_MC", 3: "MC", 4: "FW"}
    landed_names = {0: "UNDEFINED", 1: "ON_GROUND", 2: "IN_AIR", 3: "TAKEOFF", 4: "LANDING"}
    last_vtol = last_landed = last_mode = None
    phase = "outbound"
    gps_restore_at = None
    link_cut_at = None
    was_airborne = False
    last_pos_log = 0.0
    deadline = time.time() + 900

    while time.time() < deadline:
        msg = g.recv(["EXTENDED_SYS_STATE", "HEARTBEAT", "MISSION_ITEM_REACHED",
                      "GPS_RAW_INT", "VFR_HUD", "GLOBAL_POSITION_INT"], 1)
        if msg is None:
            continue
        t = msg.get_type()
        if t == "HEARTBEAT" and msg.get_srcSystem() == g.m.target_system:
            mode = mavutil.mode_string_v10(msg)
            if mode != last_mode:
                log(f"MODE {mode}")
                last_mode = mode
            if was_airborne and not msg.base_mode & C.MAV_MODE_FLAG_SAFETY_ARMED:
                pos = g.recv("GLOBAL_POSITION_INT", 3)
                d = math.hypot((pos.lat / 1e7 - hlat) * 111320,
                               (pos.lon / 1e7 - hlon) * 111320 * math.cos(math.radians(hlat)))
                log(f"DISARMED after landing, {d:.0f} m from home -> S0 PASS")
                return
        elif t == "EXTENDED_SYS_STATE":
            if msg.vtol_state != last_vtol:
                log(f"VTOL state {vtol_names.get(msg.vtol_state)}")
                last_vtol = msg.vtol_state
            if msg.landed_state != last_landed:
                log(f"landed state {landed_names.get(msg.landed_state)}")
                last_landed = msg.landed_state
        elif t == "MISSION_ITEM_REACHED":
            log(f"reached seq {msg.seq}")
            if msg.seq == 2 and phase == "outbound":
                log(f"--- inject GPS loss ({gps_param}={gps_off}) ---")
                g.set_param(gps_param, gps_off)
                gps_restore_at = time.time() + 15
                phase = "gps_lost"
            if msg.seq == 3 and phase == "gps_restored":
                log("--- inject datalink loss (stop GCS heartbeats) ---")
                g.heartbeats = False
                link_cut_at = time.time()
                phase = "link_lost"
        elif t == "GLOBAL_POSITION_INT":
            if msg.relative_alt > 20000:
                was_airborne = True
            if time.time() - last_pos_log > 20:
                last_pos_log = time.time()
                d = math.hypot((msg.lat / 1e7 - hlat) * 111320,
                               (msg.lon / 1e7 - hlon) * 111320 * math.cos(math.radians(hlat)))
                log(f"  rel alt {msg.relative_alt / 1000:6.1f} m  {d:6.0f} m from home  "
                    f"gs {math.hypot(msg.vx, msg.vy) / 100:5.1f} m/s")

        if gps_restore_at and time.time() > gps_restore_at:
            gps = g.recv("GPS_RAW_INT", 2)
            log(f"GPS fix_type during loss: {gps.fix_type if gps else '?'}")
            g.set_param(gps_param, gps_on)
            gps_restore_at = None
            phase = "gps_restored"
        if link_cut_at and last_mode == "RTL" and not g.heartbeats:
            log(f"failsafe RTL after {time.time() - link_cut_at:.1f}s of link loss; restoring link")
            g.heartbeats = True
            link_cut_at = None
    raise SystemExit("timed out before landing")


if __name__ == "__main__":
    main()
