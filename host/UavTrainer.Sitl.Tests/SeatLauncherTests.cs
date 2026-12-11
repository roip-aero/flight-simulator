using UavTrainer.Sitl;

namespace UavTrainer.Sitl.Tests;

public class SeatLaunchPlanTests
{
    static string SitlRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "sitl", "params", "seat.parm"))) dir = dir.Parent;
            return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("sitl/ not found"), "sitl");
        }
    }

    static bool CanRunPinnedSitl =>
        OperatingSystem.IsWindows() && File.Exists(SeatLaunchPlan.ResolveExecutable(SitlRoot));

    [Fact]
    public void Ports_follow_instance_number()
    {
        var seat = SeatConfig.ForInstance(2);
        Assert.Equal(5780, seat.HostPort);
        Assert.Equal(5782, seat.SparePort);
    }

    [Fact]
    public void Each_seat_gets_a_distinct_sysid()
    {
        Assert.NotEqual(SeatConfig.ForInstance(0).SysId, SeatConfig.ForInstance(1).SysId);
    }

    [Fact]
    public void Defaults_end_with_the_seat_sysid_after_vendor_and_seat_params()
    {
        var plan = SeatLaunchPlan.Create(SeatConfig.ForInstance(1), SitlRoot);
        var lines = plan.DefaultsContent.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("SYSID_THISMAV 2", lines[^1]);
        Assert.Contains(lines, l => l.StartsWith("FS_GCS_ENABL"));
    }

    [Fact]
    public void Arguments_include_instance_home_and_gimbal()
    {
        var plan = SeatLaunchPlan.Create(SeatConfig.ForInstance(3), SitlRoot, wipe: true);
        Assert.Contains("-I3", plan.Arguments);
        Assert.Contains("--serial5=sim:avt_cm62_gimbal:", plan.Arguments);
        Assert.Contains("-w", plan.Arguments);
        Assert.Contains("32.4113,-111.2183,619,120", plan.Arguments);
        Assert.EndsWith(Path.Combine("run", "seat3"), plan.WorkingDirectory);
    }

    [Fact]
    public void Executable_defaults_to_pinned_windows_build()
    {
        var old = Environment.GetEnvironmentVariable(SeatLaunchPlan.ExecutableEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(SeatLaunchPlan.ExecutableEnvVar, null);
            var exe = SeatLaunchPlan.ResolveExecutable(SitlRoot);
            Assert.Equal(Path.Combine(SitlRoot, "bin", "ArduPlane.elf"), exe);
        }
        finally { Environment.SetEnvironmentVariable(SeatLaunchPlan.ExecutableEnvVar, old); }
    }

    [Fact]
    public void Explicit_executable_beats_env_var_and_relative_paths_use_sitl_root()
    {
        var old = Environment.GetEnvironmentVariable(SeatLaunchPlan.ExecutableEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(SeatLaunchPlan.ExecutableEnvVar, "from-env");
            Assert.Equal(Path.Combine(SitlRoot, "from-env"), SeatLaunchPlan.ResolveExecutable(SitlRoot));
            Assert.Equal(Path.Combine(SitlRoot, "linux", "arduplane"), SeatLaunchPlan.ResolveExecutable(SitlRoot, Path.Combine("linux", "arduplane")));
            var abs = Path.GetFullPath(Path.Combine(SitlRoot, "..", "elsewhere", "arduplane"));
            Assert.Equal(abs, SeatLaunchPlan.ResolveExecutable(SitlRoot, abs));
        }
        finally { Environment.SetEnvironmentVariable(SeatLaunchPlan.ExecutableEnvVar, old); }
    }

    [Fact]
    public void Plan_uses_the_configured_executable()
    {
        var plan = SeatLaunchPlan.Create(SeatConfig.ForInstance(0), SitlRoot, executable: Path.Combine("linux", "arduplane"));
        Assert.Equal(Path.Combine(SitlRoot, "linux", "arduplane"), plan.Executable);
    }

    [Fact]
    public async Task Real_sitl_starts_stays_up_streams_mavlink_and_stops()
    {
        if (!CanRunPinnedSitl) return; // Windows-only binary, Git LFS; skip when not fetched or not on Windows

        await using var launcher = new SeatLauncher(SitlRoot);
        var seat = await launcher.StartAsync(SeatConfig.ForInstance(7), wipe: true);

        // SITL prints a text banner on SERIAL0 first, then streams MAVLink. Frames start with 0xFE (v1) or 0xFD (v2).
        var buf = new byte[512];
        var seen = new List<byte>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!seen.Skip(100).Any(b => b == 0xFE || b == 0xFD))
        {
            int n = await seat.Stream.ReadAsync(buf, cts.Token);
            Assert.True(n > 0, "SERIAL0 closed");
            seen.AddRange(buf.Take(n));
        }
        Assert.False(seat.HasExited);

        await launcher.StopAsync(7);
        Assert.True(seat.HasExited);
        Assert.Empty(launcher.Running);
    }

    [Fact]
    public async Task Starting_the_same_instance_twice_is_rejected()
    {
        if (!CanRunPinnedSitl) return; // Windows-only binary, Git LFS; skip when not fetched or not on Windows

        await using var launcher = new SeatLauncher(SitlRoot);
        await launcher.StartAsync(SeatConfig.ForInstance(8), wipe: true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => launcher.StartAsync(SeatConfig.ForInstance(8)));
    }
}
