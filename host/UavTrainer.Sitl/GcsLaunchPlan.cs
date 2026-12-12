using System.Text;

namespace UavTrainer.Sitl;

/// <summary>Everything needed to start one SITL process. Pure, so it can be tested without launching anything.</summary>
public sealed record GcsLaunchPlan(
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

    /// <summary>
    /// Gives a SITL its own copy of the terrain files (ArduPilot opens them read-write, and reads them from
    /// <c>terrain/</c> in its working directory). Nothing happens without files: SITL's ground is then flat.
    /// </summary>
    public static void CopyTerrain(string? terrainFiles, string workingDirectory)
    {
        var to = Path.Combine(workingDirectory, "terrain");
        if (Directory.Exists(to)) Directory.Delete(to, recursive: true); // never fly on an older build's data
        if (!HasTerrain(terrainFiles)) return;
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(terrainFiles!, "*.DAT"))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
    }

    /// <summary>True if the folder holds SITL terrain files (made by terrain/build_sitl_terrain.sh).</summary>
    public static bool HasTerrain(string? terrainFiles) =>
        Directory.Exists(terrainFiles) && Directory.EnumerateFiles(terrainFiles, "*.DAT").Any();

    public static GcsLaunchPlan Create(GcsConfig gcs, string sitlRoot, bool wipe = false, string? executable = null)
    {
        string Read(string name) => File.ReadAllText(Path.Combine(sitlRoot, "params", name));

        // Vendor defaults, then our GCS params, then the per-GCS identity last so nothing overrides it.
        var defaults = new StringBuilder()
            .AppendLine(Read("quadplane.parm").TrimEnd())
            .AppendLine(Read("gcs.parm").TrimEnd())
            .AppendLine($"MAV_SYSID {gcs.SysId}")
            .ToString();

        var args = new List<string>
        {
            "--model", "quadplane",
            "--defaults", "defaults.parm",
            "--home", gcs.Home.ToString(),
            $"-I{gcs.Instance}",
            $"--serial5=sim:{GimbalDevice}:",
        };
        if (wipe) args.Add("-w");

        return new GcsLaunchPlan(
            ResolveExecutable(sitlRoot, executable),
            args,
            Path.Combine(sitlRoot, "run", $"gcs{gcs.Instance}"),
            "defaults.parm",
            defaults);
    }
}
