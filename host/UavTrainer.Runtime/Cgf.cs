using UavTrainer.Lessons;

namespace UavTrainer.Runtime;

public enum CgfStatus { Waiting, Moving, Arrived }

/// <summary>Where one scripted entity is now.</summary>
public sealed record CgfState(
    Guid Id,
    string Name,
    CgfModel Model,
    double LatitudeDeg,
    double LongitudeDeg,
    double AltitudeMslM,
    double HeadingDeg,
    double SpeedMps,
    CgfStatus Status);

/// <summary>
/// Moves a lesson's scripted entities along their routes. An entity stands at the first point until its trigger
/// fires, drives the route at its speed, then stays at the last point. Position depends only on class time since
/// it started, so a pause stops it and an irregular tick rate does not matter.
/// </summary>
public sealed class CgfRunner
{
    const double MetresPerDegree = 111_320;

    sealed class Mover(CgfEntity entity)
    {
        public readonly CgfEntity Entity = entity;
        public double? StartedAt;
        public CgfStatus Status = CgfStatus.Waiting;
        // Length of each route segment in metres, and the heading along it.
        public readonly (double Length, double Heading)[] Segments =
            entity.Path.Zip(entity.Path.Skip(1), (a, b) =>
            {
                var (north, east) = Offset(a, b);
                return (Math.Sqrt(north * north + east * east), (Math.Atan2(east, north) * 180 / Math.PI + 360) % 360);
            }).ToArray();
    }

    readonly Mover[] _movers;
    readonly ITerrainHeight? _terrain;
    readonly double _fallbackAltitude;
    volatile CgfState[] _states = [];

    /// <param name="fallbackAltitudeMslM">Used where there is no terrain data.</param>
    public CgfRunner(IReadOnlyList<CgfEntity> entities, ITerrainHeight? terrain, double fallbackAltitudeMslM)
    {
        _movers = entities.Where(e => e.Path is { Count: > 0 }).Select(e => new Mover(e)).ToArray();
        _terrain = terrain;
        _fallbackAltitude = fallbackAltitudeMslM;
    }

    public IReadOnlyList<CgfState> States => _states;

    /// <summary>Advances to <paramref name="elapsedSeconds"/> of class time. Returns the entities whose status changed.</summary>
    public IReadOnlyList<CgfState> Update(double elapsedSeconds, IReadOnlyList<GcsLive> uavs)
    {
        var states = new CgfState[_movers.Length];
        var changed = new List<CgfState>();
        for (int i = 0; i < _movers.Length; i++)
        {
            var m = _movers[i];
            m.StartedAt ??= StartTime(m.Entity, elapsedSeconds, uavs);
            states[i] = At(m, elapsedSeconds);
            if (states[i].Status == m.Status) continue;
            m.Status = states[i].Status;
            changed.Add(states[i]);
        }
        _states = states;
        return changed;
    }

    static double? StartTime(CgfEntity e, double elapsed, IReadOnlyList<GcsLive> uavs)
    {
        if (e.Trigger.Kind == CgfTriggerKind.AtTime)
            return elapsed >= e.Trigger.AtSeconds ? e.Trigger.AtSeconds : null;

        bool near = uavs.Any(u =>
        {
            if (e.Trigger.GcsNumber is { } n && u.GcsNumber != n) return false;
            var t = u.Telemetry;
            // No position yet: SITL's estimator is still starting.
            if (Math.Abs(t.LatitudeDeg) < 0.01 && Math.Abs(t.LongitudeDeg) < 0.01) return false;
            var (north, east) = Offset(e.Path[0], new GeoPoint(t.LatitudeDeg, t.LongitudeDeg));
            return north * north + east * east <= e.Trigger.RangeKm * e.Trigger.RangeKm * 1e6;
        });
        return near ? elapsed : null;
    }

    CgfState At(Mover m, double elapsed)
    {
        var path = m.Entity.Path;
        var point = path[0];
        double heading = m.Segments.Length > 0 ? m.Segments[0].Heading : 0, speed = 0;
        var status = CgfStatus.Waiting;

        if (m.StartedAt is { } started)
        {
            double left = Math.Max(0, elapsed - started) * m.Entity.SpeedMps;
            status = CgfStatus.Arrived;
            point = path[^1];
            if (m.Segments.Length > 0) heading = m.Segments[^1].Heading;
            for (int s = 0; s < m.Segments.Length; s++)
            {
                var (length, along) = m.Segments[s];
                if (left < length)
                {
                    double f = left / length;
                    point = new GeoPoint(path[s].Lat + (path[s + 1].Lat - path[s].Lat) * f,
                                         path[s].Lon + (path[s + 1].Lon - path[s].Lon) * f);
                    heading = along;
                    speed = m.Entity.SpeedMps;
                    status = CgfStatus.Moving;
                    break;
                }
                left -= length;
            }
        }

        var altitude = _terrain?.HeightAt(point.Lat, point.Lon) ?? _fallbackAltitude;
        return new CgfState(m.Entity.Id, m.Entity.Name, m.Entity.Model, point.Lat, point.Lon, altitude, heading, speed, status);
    }

    // Flat-earth offset in metres; routes and trigger ranges are a few kilometres.
    static (double North, double East) Offset(GeoPoint from, GeoPoint to) =>
        ((to.Lat - from.Lat) * MetresPerDegree,
         (to.Lon - from.Lon) * MetresPerDegree * Math.Cos((from.Lat + to.Lat) / 2 * Math.PI / 180));
}
