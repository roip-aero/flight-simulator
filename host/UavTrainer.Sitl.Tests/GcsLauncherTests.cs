using UavTrainer.Sitl;

namespace UavTrainer.Sitl.Tests;

public class GcsLaunchPlanTests
{
    static string SitlRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "sitl", "params", "gcs.parm"))) dir = dir.Parent;
            return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("sitl/ not found"), "sitl");
        }
    }

    static bool CanRunPinnedSitl =>
        OperatingSystem.IsWindows() && File.Exists(GcsLaunchPlan.ResolveExecutable(SitlRoot));

    [Fact]
    public void Ports_follow_instance_number()
    {
        var gcs = GcsConfig.ForInstance(2);
        Assert.Equal(5780, gcs.HostPort);
        Assert.Equal(5782, gcs.SparePort);
    }

    [Fact]
    public void Each_gcs_gets_a_distinct_sysid()
    {
        Assert.NotEqual(GcsConfig.ForInstance(0).SysId, GcsConfig.ForInstance(1).SysId);
    }

    [Fact]
    public void Defaults_end_with_the_gcs_sysid_after_vendor_and_gcs_params()
    {
        var plan = GcsLaunchPlan.Create(GcsConfig.ForInstance(1), SitlRoot);
        var lines = plan.DefaultsContent.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("MAV_SYSID 2", lines[^1]);
        Assert.Contains(lines, l => l.StartsWith("FS_GCS_ENABL"));
    }

    [Fact]
    public void Arguments_include_instance_home_and_gimbal()
    {
        var plan = GcsLaunchPlan.Create(GcsConfig.ForInstance(3), SitlRoot, wipe: true);
        Assert.Contains("-I3", plan.Arguments);
        Assert.Contains("--serial5=sim:avt_cm62_gimbal:", plan.Arguments);
        Assert.Contains("-w", plan.Arguments);
        Assert.Contains("32.4113,-111.2183,619,120", plan.Arguments);
        Assert.EndsWith(Path.Combine("run", "gcs3"), plan.WorkingDirectory);
    }

    [Fact]
    public void Executable_defaults_to_pinned_windows_build()
    {
        var old = Environment.GetEnvironmentVariable(GcsLaunchPlan.ExecutableEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(GcsLaunchPlan.ExecutableEnvVar, null);
            var exe = GcsLaunchPlan.ResolveExecutable(SitlRoot);
            Assert.Equal(Path.Combine(SitlRoot, "bin", "ArduPlane.elf"), exe);
        }
        finally { Environment.SetEnvironmentVariable(GcsLaunchPlan.ExecutableEnvVar, old); }
    }

    [Fact]
    public void Explicit_executable_beats_env_var_and_relative_paths_use_sitl_root()
    {
        var old = Environment.GetEnvironmentVariable(GcsLaunchPlan.ExecutableEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(GcsLaunchPlan.ExecutableEnvVar, "from-env");
            Assert.Equal(Path.Combine(SitlRoot, "from-env"), GcsLaunchPlan.ResolveExecutable(SitlRoot));
            Assert.Equal(Path.Combine(SitlRoot, "linux", "arduplane"), GcsLaunchPlan.ResolveExecutable(SitlRoot, Path.Combine("linux", "arduplane")));
            var abs = Path.GetFullPath(Path.Combine(SitlRoot, "..", "elsewhere", "arduplane"));
            Assert.Equal(abs, GcsLaunchPlan.ResolveExecutable(SitlRoot, abs));
        }
        finally { Environment.SetEnvironmentVariable(GcsLaunchPlan.ExecutableEnvVar, old); }
    }

    [Fact]
    public void Plan_uses_the_configured_executable()
    {
        var plan = GcsLaunchPlan.Create(GcsConfig.ForInstance(0), SitlRoot, executable: Path.Combine("linux", "arduplane"));
        Assert.Equal(Path.Combine(SitlRoot, "linux", "arduplane"), plan.Executable);
    }

    [Fact]
    public async Task Real_sitl_starts_stays_up_streams_mavlink_and_stops()
    {
        if (!CanRunPinnedSitl) return; // Windows-only binary, Git LFS; skip when not fetched or not on Windows

        await using var launcher = new GcsLauncher(SitlRoot);
        var gcs = await launcher.StartAsync(GcsConfig.ForInstance(7), wipe: true);

        // SITL prints a text banner on SERIAL0 first, then streams MAVLink. Frames start with 0xFE (v1) or 0xFD (v2).
        var buf = new byte[512];
        var seen = new List<byte>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!seen.Skip(100).Any(b => b == 0xFE || b == 0xFD))
        {
            int n = await gcs.Stream.ReadAsync(buf, cts.Token);
            Assert.True(n > 0, "SERIAL0 closed");
            seen.AddRange(buf.Take(n));
        }
        Assert.False(gcs.HasExited);

        await launcher.StopAsync(7);
        Assert.True(gcs.HasExited);
        Assert.Empty(launcher.Running);
    }

    [Fact]
    public async Task Starting_the_same_instance_twice_is_rejected()
    {
        if (!CanRunPinnedSitl) return; // Windows-only binary, Git LFS; skip when not fetched or not on Windows

        await using var launcher = new GcsLauncher(SitlRoot);
        await launcher.StartAsync(GcsConfig.ForInstance(8), wipe: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => launcher.StartAsync(GcsConfig.ForInstance(8)));
    }
}

public class SitlTerrainTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory().FullName;
    string Source => Path.Combine(_root, "out");
    string Run => Path.Combine(_root, "gcs0");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Each_start_gets_a_fresh_copy_of_the_terrain_files()
    {
        Directory.CreateDirectory(Source);
        Directory.CreateDirectory(Path.Combine(Run, "terrain"));
        File.WriteAllText(Path.Combine(Source, "N32W112.DAT"), "new");
        File.WriteAllText(Path.Combine(Run, "terrain", "N31W112.DAT"), "left over");

        GcsLaunchPlan.CopyTerrain(Source, Run);

        var copied = Assert.Single(Directory.GetFiles(Path.Combine(Run, "terrain")));
        Assert.Equal("new", File.ReadAllText(copied));
    }

    [Fact]
    public void Without_terrain_files_old_data_is_removed()
    {
        Directory.CreateDirectory(Path.Combine(Run, "terrain"));

        GcsLaunchPlan.CopyTerrain(Source, Run);

        Assert.False(Directory.Exists(Path.Combine(Run, "terrain")));
        Assert.False(GcsLaunchPlan.HasTerrain(null));
    }
}
