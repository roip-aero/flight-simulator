using System.Text.Json.Serialization;

namespace UavTrainer.Lessons;

public sealed record GeoPoint(double Lat, double Lon);

public sealed record Waypoint(double Lat, double Lon, double AltAglM);

/// <summary>Where every GCS's UAV starts: a runway or VTOL pad. Altitude is metres AMSL, heading degrees true.</summary>
public sealed record HomePosition(string Name, double Lat, double Lon, double AltMslM, double HeadingDeg);

public enum Precipitation { None, Rain }

/// <summary>Environment shared by every GCS of a class. Visibility is the fog setting.</summary>
public sealed record Weather(
    double WindSpeedMps = 0,
    double WindDirFromDeg = 0,
    double WindTurbulence = 0,
    int CloudCoverPct = 0,
    double CloudBaseM = 3000,
    double VisibilityM = 20000,
    Precipitation Precipitation = Precipitation.None);

public enum MalfunctionKind { PusherFailure, VtolMotorFailure, GpsLoss, LowBattery, DatalinkLoss, CameraFailure }

/// <summary>A failure on one GCS. <see cref="AtSeconds"/> null means manual-only: the instructor injects it live.</summary>
public sealed record Malfunction(
    Guid Id,
    int GcsNumber,
    MalfunctionKind Kind,
    double? AtSeconds = null,
    double? DurationSeconds = null,
    int? MotorIndex = null);

public enum CgfModel { Truck, Car, Person }

public enum CgfTriggerKind { AtTime, UavWithinRange }

public sealed record CgfTrigger(CgfTriggerKind Kind = CgfTriggerKind.AtTime, double AtSeconds = 0, double RangeKm = 0, int? GcsNumber = null);

public sealed record CgfEntity(
    Guid Id,
    string Name,
    CgfModel Model,
    IReadOnlyList<GeoPoint> Path,
    double SpeedMps,
    CgfTrigger Trigger);

public sealed record Lesson(
    Guid Id,
    string Name,
    HomePosition Home,
    DateTime SimTimeUtc,
    Weather Weather,
    IReadOnlyList<CgfEntity> CgfEntities,
    IReadOnlyList<Malfunction> Malfunctions,
    IReadOnlyList<Waypoint> Waypoints);

public enum ClassState { Created, Running, Paused, Ended }

public sealed record ClassGcs(int Number, int SitlInstance, int SysId);

/// <summary>A running instance of a lesson. Keeps a snapshot of the lesson so later edits don't change a class in progress.</summary>
public sealed record TrainingClass(
    Guid Id,
    Guid LessonId,
    Lesson Lesson,
    IReadOnlyList<ClassGcs> Gcs,
    ClassState State,
    DateTime CreatedUtc,
    DateTime? StartedUtc,
    DateTime? EndedUtc);

/// <summary>JSON import/export envelope.</summary>
public sealed record LessonExport(int SchemaVersion, Lesson Lesson)
{
    public const int Current = 2;
}
