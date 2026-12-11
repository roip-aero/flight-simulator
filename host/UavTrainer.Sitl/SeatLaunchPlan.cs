using System.Text;

namespace UavTrainer.Sitl;

/// <summary>Everything needed to start one SITL process. Pure, so it can be tested without launching anything.</summary>
public sealed record SeatLaunchPlan(
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    string DefaultsFileName,
    string DefaultsContent)
{
    public const string GimbalDevice = "avt_cm62_gimbal";

    /// <summary>Env var that overrides the SITL binary, e.g. a native Linux build.</summary>
    public const string ExecutableEnvVar = "UAVTRAINER_SITL_EXE";

    /// <summary>The pinned Windows (Cygwin) build, relative to the sitl root.</summary>
    public static readonly string DefaultExecutable = Path.Combine("bin", "ArduPlane.elf");

    /// <summary>
    /// Picks the SITL binary: explicit argument, then <see cref="ExecutableEnvVar"/>, then the pinned Windows build.
    /// A relative path is resolved against the sitl root.
    /// </summary>
    public static string ResolveExecutable(string sitlRoot, string? executable = null)
    {
        var path = executable;
        if (string.IsNullOrWhiteSpace(path)) path = Environment.GetEnvironmentVariable(ExecutableEnvVar);
        if (string.IsNullOrWhiteSpace(path)) path = DefaultExecutable;
        return Path.GetFullPath(path, sitlRoot);
    }

    public static SeatLaunchPlan Create(SeatConfig seat, string sitlRoot, bool wipe = false, string? executable = null)
    {
        string Read(string name) => File.ReadAllText(Path.Combine(sitlRoot, "params", name));

        // Vendor defaults, then our seat params, then the per-seat identity last so nothing overrides it.
        var defaults = new StringBuilder()
            .AppendLine(Read("quadplane.parm").TrimEnd())
            .AppendLine(Read("seat.parm").TrimEnd())
            .AppendLine($"SYSID_THISMAV {seat.SysId}")
            .ToString();

        var args = new List<string>
        {
            "--model", "quadplane",
            "--defaults", "defaults.parm",
            "--home", seat.Home.ToString(),
            $"-I{seat.Instance}",
            $"--serial5=sim:{GimbalDevice}:",
        };
        if (wipe) args.Add("-w");

        return new SeatLaunchPlan(
            ResolveExecutable(sitlRoot, executable),
            args,
            Path.Combine(sitlRoot, "run", $"seat{seat.Instance}"),
            "defaults.parm",
            defaults);
    }
}
