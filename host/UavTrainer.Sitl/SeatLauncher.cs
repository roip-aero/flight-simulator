using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;

namespace UavTrainer.Sitl;

/// <summary>Starts and stops SITL seats and holds each seat's SERIAL0 connection open.</summary>
public sealed class SeatLauncher : IAsyncDisposable
{
    readonly string _sitlRoot;
    readonly ConcurrentDictionary<int, SeatProcess> _seats = new();

    readonly string? _executable;

    /// <param name="sitlRoot">The <c>sitl/</c> folder (params, run dirs, default binary).</param>
    /// <param name="executable">SITL binary; null uses <c>UAVTRAINER_SITL_EXE</c>, then the pinned Windows build.</param>
    public SeatLauncher(string sitlRoot, string? executable = null)
    {
        _sitlRoot = Path.GetFullPath(sitlRoot);
        _executable = executable;
    }

    public IReadOnlyCollection<SeatProcess> Running => _seats.Values.ToArray();

    public async Task<SeatProcess> StartAsync(SeatConfig seat, bool wipe = false, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        if (_seats.ContainsKey(seat.Instance))
            throw new InvalidOperationException($"Seat instance {seat.Instance} is already running.");

        var plan = SeatLaunchPlan.Create(seat, _sitlRoot, wipe, _executable);
        Directory.CreateDirectory(plan.WorkingDirectory);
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
            var client = await ConnectAsync(seat.HostPort, process, timeout ?? TimeSpan.FromSeconds(20), ct);
            var running = new SeatProcess(seat, process, client);
            _seats[seat.Instance] = running;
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
        if (_seats.TryRemove(instance, out var seat)) await seat.DisposeAsync();
    }

    public async Task StopAllAsync()
    {
        foreach (var instance in _seats.Keys.ToArray()) await StopAsync(instance);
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
