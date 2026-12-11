namespace UavTrainer.Dis;

/// <summary>WGS84 conversions needed for DIS geocentric (ECEF) coordinates.</summary>
public static class Geodesy
{
    const double A = 6378137.0;
    const double F = 1 / 298.257223563;
    static readonly double E2 = F * (2 - F);

    public static (double X, double Y, double Z) ToEcef(double latDeg, double lonDeg, double altM)
    {
        double lat = latDeg * Math.PI / 180, lon = lonDeg * Math.PI / 180;
        double sl = Math.Sin(lat), cl = Math.Cos(lat);
        double n = A / Math.Sqrt(1 - E2 * sl * sl);
        return ((n + altM) * cl * Math.Cos(lon),
                (n + altM) * cl * Math.Sin(lon),
                (n * (1 - E2) + altM) * sl);
    }

    /// <summary>Rotates a local NED vector into ECEF at the given position.</summary>
    public static (double X, double Y, double Z) NedToEcef(double latDeg, double lonDeg, double n, double e, double d)
    {
        double lat = latDeg * Math.PI / 180, lon = lonDeg * Math.PI / 180;
        double sl = Math.Sin(lat), cl = Math.Cos(lat), so = Math.Sin(lon), co = Math.Cos(lon);
        return (-sl * co * n - so * e - cl * co * d,
                -sl * so * n + co * e - cl * so * d,
                 cl * n - sl * d);
    }

    /// <summary>
    /// DIS entity orientation (psi, theta, phi) is relative to the local-to-ECEF frame:
    /// psi/theta/phi are Euler angles about the body axes in the ECEF-aligned frame (IEEE 1278.1 annex).
    /// </summary>
    public static (float Psi, float Theta, float Phi) ToDisEuler(double latDeg, double lonDeg, double headingDeg, double pitchDeg, double rollDeg)
    {
        double lat = latDeg * Math.PI / 180, lon = lonDeg * Math.PI / 180;
        double h = headingDeg * Math.PI / 180, p = pitchDeg * Math.PI / 180, r = rollDeg * Math.PI / 180;

        // body -> NED
        var rBodyToNed = Mul(Mul(Rz(h), Ry(p)), Rx(r));
        // NED -> ECEF
        double sl = Math.Sin(lat), cl = Math.Cos(lat), so = Math.Sin(lon), co = Math.Cos(lon);
        double[,] nedToEcef =
        {
            { -sl * co, -so, -cl * co },
            { -sl * so,  co, -cl * so },
            {  cl,       0,  -sl      },
        };
        var m = Mul(nedToEcef, rBodyToNed); // body -> ECEF

        // Extract ZYX Euler (psi, theta, phi) from body->ECEF.
        double theta = -Math.Asin(Math.Clamp(m[2, 0], -1, 1));
        double psi = Math.Atan2(m[1, 0], m[0, 0]);
        double phi = Math.Atan2(m[2, 1], m[2, 2]);
        return ((float)psi, (float)theta, (float)phi);
    }

    static double[,] Rz(double a) => new[,] { { Math.Cos(a), -Math.Sin(a), 0 }, { Math.Sin(a), Math.Cos(a), 0 }, { 0, 0, 1.0 } };
    static double[,] Ry(double a) => new[,] { { Math.Cos(a), 0, Math.Sin(a) }, { 0, 1.0, 0 }, { -Math.Sin(a), 0, Math.Cos(a) } };
    static double[,] Rx(double a) => new[,] { { 1.0, 0, 0 }, { 0, Math.Cos(a), -Math.Sin(a) }, { 0, Math.Sin(a), Math.Cos(a) } };
    static double[,] Mul(double[,] a, double[,] b)
    {
        var c = new double[3, 3];
        for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) for (int k = 0; k < 3; k++) c[i, j] += a[i, k] * b[k, j];
        return c;
    }
}
