using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;

namespace UavTrainer.Sitl;

/// <summary>Starts and stops SITL GCS and holds each GCS's SERIAL0 connection open.</summary>
public sealed class GcsLauncher : IAsyncDisposable
{
    readonly string _sitlRoot;
    readonly ConcurrentDictionary<int, GcsProcess> _gcs = new();

    readonly string? _executable;
    readonly string? _terrainFiles;

    /// <param name="sitlRoot">The <c>sitl/</c> folder (params, run dirs, default binary).</param>
    /// <param name="executable">SITL binary; null uses <c>UAVTRAINER_SITL_EXE</c>, then the pinned Windows build.</param>
    /// <param name="terrainFiles">Folder of SITL terrain files to fly over; null or empty means flat ground.</param>
    public GcsLauncher(string sitlRoot, string? executable = null, string? terrainFiles = null)
    {
        _terrainFiles = terrainFiles;
        _sitlRoot = Path.GetFullPath(sitlRoot);
        _executable = executable;
    }

    public IReadOnlyCollection<GcsProcess> Running => _gcs.Values.ToArray();

    public async Task<GcsProcess> StartAsync(GcsConfig gcs, bool wipe = false, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        if (_gcs.ContainsKey(gcs.Instance))
            throw new InvalidOperationException($"GCS instance {gcs.Instance} is already running.");

        var plan = GcsLaunchPlan.Create(gcs, _sitlRoot, wipe, _executable);
        Directory.CreateDirectory(plan.WorkingDirectory);
        GcsLaunchPlan.CopyTerrain(_terrainFiles, plan.WorkingDirectory);
        await File.WriteAllTextAsync(Path.Combine(plan.WorkingDirectory, plan.DefaultsFileName), plan.DefaultsContent, ct);

        var info = new ProcessStartInfo(plan.Executable)
        {
            WorkingDirectory = plan.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in plan.Arguments) info.ArgumentList.Add(a);

        var process = Process.Start(info) ?? throw new InvalidOperationException("SITL did not start.");
        // Drain output to files so the pipes never fill and block SITL.
        _ = PumpAsync(process.StandardOutput, Path.Combine(plan.WorkingDirectory, "stdout.txt"));
        _ = PumpAsync(process.StandardError, Path.Combine(plan.WorkingDirectory, "stderr.txt"));

        try
        {
            var client = await ConnectAsync(gcs.HostPort, process, timeout ?? TimeSpan.FromSeconds(20), ct);
            var running = new GcsProcess(gcs, process, client);
            _gcs[gcs.Instance] = running;
            return running;
        }
        catch
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            process.Dispose();
            throw;
        }
    }

    public async Task StopAsync(int instance)
    {
        if (_gcs.TryRemove(instance, out var gcs)) await gcs.DisposeAsync();
    }

    public async Task StopAllAsync()
    {
        foreach (var instance in _gcs.Keys.ToArray()) await StopAsync(instance);
    }

    public async ValueTask DisposeAsync() => await StopAllAsync();

    static async Task<TcpClient> ConnectAsync(int port, Process process, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (process.HasExited)
                throw new InvalidOperationException($"SITL exited with code {process.ExitCode} before accepting a connection on port {port}.");
            var client = new TcpClient();
            try
            {
                await client.ConnectAsync("127.0.0.1", port, ct);
                return client;
            }
            catch (SocketException) when (DateTime.UtcNow < deadline)
            {
                client.Dispose();
                await Task.Delay(250, ct);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
    }

    static async Task PumpAsync(StreamReader reader, string path)
    {
        try
        {
            await using var file = new StreamWriter(path, append: false) { AutoFlush = true };
            string? line;
            while ((line = await reader.ReadLineAsync()) is not null) await file.WriteLineAsync(line);
        }
        catch (IOException) { }
    }
}
