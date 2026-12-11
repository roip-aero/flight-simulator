using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Net.Sockets;

namespace UavTrainer.Sitl;

/// <summary>A running SITL seat plus the SERIAL0 connection that keeps it alive.</summary>
public sealed class SeatProcess : IAsyncDisposable
{
    readonly Process _process;
    readonly TcpClient _serial0;

    internal SeatProcess(SeatConfig seat, Process process, TcpClient serial0)
    {
        Seat = seat;
        _process = process;
        _serial0 = serial0;
    }

    public SeatConfig Seat { get; }
    bool _disposed;
    [DllImport("ntdll.dll")] static extern int NtSuspendProcess(nint handle);
    [DllImport("ntdll.dll")] static extern int NtResumeProcess(nint handle);

    public int ProcessId => _process.Id;
    public bool IsSuspended { get; private set; }

    /// <summary>Freezes SITL completely (no physics, no MAVLink). SIM_SPEEDUP=0 was tried and does not pause it.</summary>
    public void Suspend() => Signal(suspend: true);

    public void Resume() => Signal(suspend: false);

    void Signal(bool suspend)
    {
        if (_disposed || _process.HasExited || IsSuspended == suspend) return;
        if (OperatingSystem.IsWindows())
        {
            var rc = suspend ? NtSuspendProcess(_process.Handle) : NtResumeProcess(_process.Handle);
            if (rc != 0) throw new InvalidOperationException($"Could not {(suspend ? "suspend" : "resume")} SITL (status {rc:X}).");
        }
        else
        {
            using var kill = Process.Start("kill", $"-{(suspend ? "STOP" : "CONT")} {_process.Id}")
                             ?? throw new InvalidOperationException("kill did not start.");
            kill.WaitForExit();
            if (kill.ExitCode != 0) throw new InvalidOperationException($"kill failed for SITL pid {_process.Id}.");
        }
        IsSuspended = suspend;
    }

    public bool HasExited => _disposed || _process.HasExited;

    /// <summary>The raw MAVLink stream from SERIAL0. The router reads and writes this.</summary>
    public NetworkStream Stream => _serial0.GetStream();

    public async ValueTask DisposeAsync()
    {
        // Closing SERIAL0 makes SITL exit by itself; kill covers a hung or PANICked process.
        if (IsSuspended) Resume(); // a stopped process can't act on its closed connection
        _serial0.Dispose();
        if (!_process.HasExited)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await _process.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { _process.Kill(entireProcessTree: true); await _process.WaitForExitAsync(); }
        }
        _process.Dispose();
        _disposed = true;
    }
}
