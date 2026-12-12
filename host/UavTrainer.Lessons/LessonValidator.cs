namespace UavTrainer.Lessons;

public static class LessonValidator
{
    public const int MaxSeats = 3;

    public static IReadOnlyList<string> ValidateWeather(Weather w)
    {
        var e = new List<string>();
        if (w.WindSpeedMps is < 0 or > 40) e.Add("Wind speed must be between 0 and 40 m/s.");
        if (w.WindDirFromDeg is < 0 or >= 360) e.Add("Wind direction must be in [0, 360).");
        if (w.WindTurbulence is < 0 or > 10) e.Add("Wind turbulence must be between 0 and 10.");
        if (w.CloudCoverPct is < 0 or > 100) e.Add("Cloud cover must be between 0 and 100 %.");
        if (w.VisibilityM is < 50 or > 100_000) e.Add("Visibility must be between 50 m and 100 km.");
        return e;
    }

    /// <summary>Returns problems with the lesson; empty means valid.</summary>
    public static IReadOnlyList<string> Validate(Lesson l)
    {
        var e = new List<string>();
        if (string.IsNullOrWhiteSpace(l.Name)) e.Add("Name is required.");
        if (l.Home is null) { e.Add("Home is required."); return e; }
        if (l.Home.Lat is < -90 or > 90) e.Add("Home latitude must be between -90 and 90.");
        if (l.Home.Lon is < -180 or > 180) e.Add("Home longitude must be between -180 and 180.");
        if (l.Home.HeadingDeg is < 0 or >= 360) e.Add("Home heading must be in [0, 360).");

        e.AddRange(ValidateWeather(l.Weather ?? new Weather()));

        foreach (var m in l.Malfunctions ?? [])
        {
            if (m.Seat is < 1 or > MaxSeats) e.Add($"Malfunction {m.Kind}: seat must be 1..{MaxSeats}.");
            if (m.AtSeconds is < 0) e.Add($"Malfunction {m.Kind}: start time can't be negative.");
            if (m.DurationSeconds is <= 0) e.Add($"Malfunction {m.Kind}: duration must be positive.");
            if (m.Kind == MalfunctionKind.VtolMotorFailure && m.MotorIndex is not (>= 1 and <= 4))
                e.Add("VTOL motor failure needs a motor index 1..4.");
            if (m.Kind != MalfunctionKind.VtolMotorFailure && m.MotorIndex is not null)
                e.Add($"Malfunction {m.Kind}: motor index only applies to VTOL motor failure.");
        }

        foreach (var c in l.CgfEntities ?? [])
        {
            if (string.IsNullOrWhiteSpace(c.Name)) e.Add("CGF entity name is required.");
            if ((c.Path?.Count ?? 0) < 1) e.Add($"CGF entity '{c.Name}': path needs at least one point.");
            if (c.SpeedMps < 0 || c.SpeedMps > 60) e.Add($"CGF entity '{c.Name}': speed must be between 0 and 60 m/s.");
            if (c.Trigger is null) { e.Add($"CGF entity '{c.Name}': trigger is required."); continue; }
            if (c.Trigger.Kind == CgfTriggerKind.UavWithinRange && c.Trigger.RangeKm <= 0)
                e.Add($"CGF entity '{c.Name}': range trigger needs a positive range.");
        }
        return e;
    }
}
