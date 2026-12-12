using System.Buffers.Binary;

namespace UavTrainer.Mavlink;

/// <summary>Latest known state of one GCS's aircraft, decoded from its MAVLink stream.</summary>
public sealed record GcsTelemetry
{
    // HEARTBEAT (autopilot component only)
    public uint CustomMode { get; init; }
    public byte BaseMode { get; init; }
    public bool Armed => (BaseMode & 0x80) != 0;

    // GLOBAL_POSITION_INT
    public double LatitudeDeg { get; init; }
    public double LongitudeDeg { get; init; }
    public double AltitudeMslM { get; init; }
    public double RelativeAltitudeM { get; init; }
    public double VelocityNorthMps { get; init; }
    public double VelocityEastMps { get; init; }
    public double VelocityDownMps { get; init; }
    public double HeadingDeg { get; init; }

    // ATTITUDE
    public double RollDeg { get; init; }
    public double PitchDeg { get; init; }
    public double YawDeg { get; init; }

    // EXTENDED_SYS_STATE
    public byte VtolState { get; init; }
    public byte LandedState { get; init; }

    // SYS_STATUS (null until a battery monitor reports)
    public double? BatteryVolts { get; init; }

    // GIMBAL_DEVICE_ATTITUDE_STATUS (gimbal component), degrees: roll and pitch against the horizon, yaw against the UAV
    public double? GimbalRollDeg { get; init; }
    public double? GimbalPitchDeg { get; init; }
    public double? GimbalYawDeg { get; init; }

    public const uint MsgHeartbeat = 0, MsgSysStatus = 1, MsgAttitude = 30, MsgGlobalPositionInt = 33,
                      MsgExtendedSysState = 245, MsgGimbalDeviceAttitudeStatus = 285;

    /// <summary>Returns the updated telemetry, or the same instance if the frame carries nothing we track.</summary>
    public GcsTelemetry Apply(MavlinkFrame f)
    {
        const double Rad = 180.0 / Math.PI;
        switch (f.MsgId)
        {
            case MsgHeartbeat when f.CompId == 1: // autopilot; the gimbal and QGC heartbeats are not the vehicle's mode
            {
                var p = f.PayloadPadded(9);
                return this with { CustomMode = BinaryPrimitives.ReadUInt32LittleEndian(p), BaseMode = p[6] };
            }
            case MsgSysStatus when f.CompId == 1:
            {
                // wire order: three u32 sensor masks, load u16, voltage_battery u16 (mV, 0xFFFF = unknown)
                var mv = BinaryPrimitives.ReadUInt16LittleEndian(f.PayloadPadded(16)[14..]);
                return this with { BatteryVolts = mv is 0 or ushort.MaxValue ? null : mv / 1000.0 };
            }
            case MsgAttitude:
            {
                var p = f.PayloadPadded(28);
                return this with
                {
                    RollDeg = BinaryPrimitives.ReadSingleLittleEndian(p[4..]) * Rad,
                    PitchDeg = BinaryPrimitives.ReadSingleLittleEndian(p[8..]) * Rad,
                    YawDeg = BinaryPrimitives.ReadSingleLittleEndian(p[12..]) * Rad,
                };
            }
            case MsgGlobalPositionInt:
            {
                var p = f.PayloadPadded(28);
                return this with
                {
                    LatitudeDeg = BinaryPrimitives.ReadInt32LittleEndian(p[4..]) / 1e7,
                    LongitudeDeg = BinaryPrimitives.ReadInt32LittleEndian(p[8..]) / 1e7,
                    AltitudeMslM = BinaryPrimitives.ReadInt32LittleEndian(p[12..]) / 1000.0,
                    RelativeAltitudeM = BinaryPrimitives.ReadInt32LittleEndian(p[16..]) / 1000.0,
                    VelocityNorthMps = BinaryPrimitives.ReadInt16LittleEndian(p[20..]) / 100.0,
                    VelocityEastMps = BinaryPrimitives.ReadInt16LittleEndian(p[22..]) / 100.0,
                    VelocityDownMps = BinaryPrimitives.ReadInt16LittleEndian(p[24..]) / 100.0,
                    HeadingDeg = BinaryPrimitives.ReadUInt16LittleEndian(p[26..]) / 100.0,
                };
            }
            case MsgExtendedSysState:
            {
                var p = f.PayloadPadded(2);
                return this with { VtolState = p[0], LandedState = p[1] };
            }
            case MsgGimbalDeviceAttitudeStatus:
            {
                // wire order: time_boot_ms u32, q[4] f32 (w,x,y,z), ...
                var p = f.PayloadPadded(32);
                double w = BinaryPrimitives.ReadSingleLittleEndian(p[4..]), x = BinaryPrimitives.ReadSingleLittleEndian(p[8..]),
                       y = BinaryPrimitives.ReadSingleLittleEndian(p[12..]), z = BinaryPrimitives.ReadSingleLittleEndian(p[16..]);
                var (roll, pitch, yaw) = QuaternionToEuler(w, x, y, z);
                return this with { GimbalRollDeg = roll * Rad, GimbalPitchDeg = pitch * Rad, GimbalYawDeg = yaw * Rad };
            }
            default:
                return this;
        }
    }

    public static (double Roll, double Pitch, double Yaw) QuaternionToEuler(double w, double x, double y, double z)
    {
        double roll = Math.Atan2(2 * (w * x + y * z), 1 - 2 * (x * x + y * y));
        double pitch = Math.Asin(Math.Clamp(2 * (w * y - z * x), -1, 1));
        double yaw = Math.Atan2(2 * (w * z + x * y), 1 - 2 * (y * y + z * z));
        return (roll, pitch, yaw);
    }
}
