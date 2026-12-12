namespace UavTrainer.Cigi;

/// <summary>
/// SITL reports the gimbal's roll and pitch against the horizon and its yaw against the aircraft. A CIGI view
/// attached to the aircraft needs all three against the aircraft's body.
/// </summary>
public static class GimbalAngles
{
    const double Rad = Math.PI / 180;

    public static (double RollDeg, double PitchDeg, double YawDeg) ToBody(
        double vehicleRollDeg, double vehiclePitchDeg, double gimbalRollDeg, double gimbalPitchDeg, double gimbalYawDeg)
    {
        // Both attitudes in a level frame heading the same way as the aircraft; then body = vehicle⁻¹ · gimbal.
        var vehicle = Rotation(vehicleRollDeg, vehiclePitchDeg, 0);
        var gimbal = Rotation(gimbalRollDeg, gimbalPitchDeg, gimbalYawDeg);
        var m = new double[3, 3];
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 3; c++)
                for (int k = 0; k < 3; k++)
                    m[r, c] += vehicle[k, r] * gimbal[k, c];
        return (Math.Atan2(m[2, 1], m[2, 2]) / Rad,
                -Math.Asin(Math.Clamp(m[2, 0], -1, 1)) / Rad,
                Math.Atan2(m[1, 0], m[0, 0]) / Rad);
    }

    // Yaw, then pitch, then roll (x forward, y right, z down).
    static double[,] Rotation(double rollDeg, double pitchDeg, double yawDeg)
    {
        double cr = Math.Cos(rollDeg * Rad), sr = Math.Sin(rollDeg * Rad),
               cp = Math.Cos(pitchDeg * Rad), sp = Math.Sin(pitchDeg * Rad),
               cy = Math.Cos(yawDeg * Rad), sy = Math.Sin(yawDeg * Rad);
        return new[,]
        {
            { cy * cp, cy * sp * sr - sy * cr, cy * sp * cr + sy * sr },
            { sy * cp, sy * sp * sr + cy * cr, sy * sp * cr - cy * sr },
            { -sp, cp * sr, cp * cr },
        };
    }
}
