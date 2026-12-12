using System.Buffers.Binary;

namespace UavTrainer.Cigi;

public enum CigiEntityState : byte { Standby = 0, Active = 1, Remove = 2 }

/// <summary>Weather layer ids this host uses (CIGI 3.3 reserves them by number).</summary>
public enum CigiLayer : byte { CloudLayer1 = 1, Rain = 4 }

/// <summary>What the payload view shows, in our payload state packet.</summary>
public enum CigiSensor : byte { Daylight = 0, IrWhiteHot = 1, IrBlackHot = 2 }

/// <summary>
/// One host-to-IG datagram of our CIGI 3.3 subset (ADR 0002, docs/cigi.md): IG Control first, then any packets.
/// Layouts follow the CIGI Class Library's Pack functions; everything is written little-endian, which the
/// receiver detects from the byte swap magic number in IG Control.
/// </summary>
public sealed class CigiMessage
{
    public const byte IgControlId = 1, EntityControlId = 2, CelestialControlId = 9, AtmosphereControlId = 10,
                      WeatherControlId = 12, ViewControlId = 16, ViewDefinitionId = 21, PayloadStateId = 201; // 201..255 are user-defined

    public const ushort ByteSwapMagic = 0x8000;

    readonly MemoryStream _bytes = new(512);

    public CigiMessage(uint frame)
    {
        var p = Packet(IgControlId, 24);
        p[2] = 3;                        // CIGI major version
        p[4] = (3 << 4) | 1;             // minor version 3, IG mode Operate
        U16(p, 6, ByteSwapMagic);
        U32(p, 8, frame);
        _bytes.Write(p);
    }

    public byte[] ToArray() => _bytes.ToArray();

    /// <summary>A free (not attached) entity: geodetic degrees, metres above mean sea level, attitude in degrees.</summary>
    public void Entity(ushort id, ushort type, CigiEntityState state, double latDeg, double lonDeg, double altMslM,
                       double headingDeg, double pitchDeg, double rollDeg)
    {
        var p = Packet(EntityControlId, 48);
        U16(p, 2, id);
        p[4] = (byte)state;
        p[6] = 255;                      // opaque
        U16(p, 8, type);
        F32(p, 12, rollDeg);
        F32(p, 16, pitchDeg);
        F32(p, 20, Compass(headingDeg));
        F64(p, 24, latDeg);
        F64(p, 32, lonDeg);
        F64(p, 40, altMslM);
        _bytes.Write(p);
    }

    /// <summary>Points a view from its entity: offsets in body metres (forward, right, down), angles relative to the body.</summary>
    public void View(ushort viewId, ushort entityId, double rollDeg, double pitchDeg, double yawDeg,
                     double forwardM = 0, double rightM = 0, double downM = 0)
    {
        var p = Packet(ViewControlId, 32);
        U16(p, 2, viewId);
        p[5] = 0b0011_1111;              // all six offsets and angles are valid
        U16(p, 6, entityId);
        F32(p, 8, forwardM);
        F32(p, 12, rightM);
        F32(p, 16, downM);
        F32(p, 20, rollDeg);
        F32(p, 24, pitchDeg);
        F32(p, 28, yawDeg);
        _bytes.Write(p);
    }

    /// <summary>A view's field of view, the same to both sides of its axis. <paramref name="aspect"/> is width over height.</summary>
    public void ViewFov(ushort viewId, double hfovDeg, double aspect)
    {
        const double Rad = Math.PI / 180;
        double right = hfovDeg / 2, top = Math.Atan(Math.Tan(right * Rad) / aspect) / Rad;
        var p = Packet(ViewDefinitionId, 32);
        U16(p, 2, viewId);
        p[5] = 0b0011_1100;              // left, right, top and bottom are valid; near and far are the IG's own
        F32(p, 16, -right);
        F32(p, 20, right);
        F32(p, 24, top);
        F32(p, 28, -top);
        _bytes.Write(p);
    }

    /// <summary>Time of day and date (UTC), with sun, moon and stars on.</summary>
    public void Celestial(DateTime utc)
    {
        var p = Packet(CelestialControlId, 16);
        p[2] = (byte)utc.Hour;
        p[3] = (byte)utc.Minute;
        p[4] = 0b0001_1111;              // continuous time, sun, moon, stars, date valid
        U32(p, 8, (uint)(utc.Month * 1_000_000 + utc.Day * 10_000 + utc.Year));
        F32(p, 12, 100);                 // star intensity, percent
        _bytes.Write(p);
    }

    public void Atmosphere(double visibilityM, double windSpeedMps, double windFromDeg,
                           double airTempC = 25, int humidityPct = 30, double pressureHpa = 1013.25)
    {
        var p = Packet(AtmosphereControlId, 32);
        p[2] = 1;                        // atmospheric model on
        p[3] = (byte)humidityPct;
        F32(p, 4, airTempC);
        F32(p, 8, visibilityM);
        F32(p, 12, windSpeedMps);
        F32(p, 20, Compass(windFromDeg));
        F32(p, 24, pressureHpa);
        _bytes.Write(p);
    }

    /// <summary>A global cloud or precipitation layer. <paramref name="cloudType"/> 7 is cumulus, 0 none.</summary>
    public void Layer(CigiLayer layer, bool enabled, int cloudType, double coveragePct, double baseM, double thicknessM, double visibilityM)
    {
        var p = Packet(WeatherControlId, 56);
        p[4] = (byte)layer;
        p[6] = (byte)((enabled ? 1 : 0) | (cloudType << 4));
        p[7] = 0;                        // global scope, severity 0
        F32(p, 12, visibilityM);
        F32(p, 20, coveragePct);
        F32(p, 24, baseM);
        F32(p, 28, thicknessM);
        _bytes.Write(p);
    }

    /// <summary>Our user-defined packet: payload camera failure, class pause and the sensor in use.</summary>
    public void PayloadState(bool cameraFailed, bool paused, CigiSensor sensor = CigiSensor.Daylight)
    {
        var p = Packet(PayloadStateId, 8);
        p[2] = (byte)((cameraFailed ? 1 : 0) | (paused ? 2 : 0));
        p[3] = (byte)sensor;
        _bytes.Write(p);
    }

    static byte[] Packet(byte id, int size)
    {
        var p = new byte[size];
        p[0] = id;
        p[1] = (byte)size;
        return p;
    }

    static double Compass(double deg) => (deg % 360 + 360) % 360;

    static void U16(byte[] p, int at, ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(p.AsSpan(at), v);
    static void U32(byte[] p, int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(at), v);
    static void F32(byte[] p, int at, double v) => BinaryPrimitives.WriteSingleLittleEndian(p.AsSpan(at), (float)v);
    static void F64(byte[] p, int at, double v) => BinaryPrimitives.WriteDoubleLittleEndian(p.AsSpan(at), v);
}
