using System.Diagnostics;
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
    public bool HasExited => _disposed || _process.HasExited;

    /// <summary>The raw MAVLink stream from SERIAL0. The router reads and writes this.</summary>
    public NetworkStream Stream => _serial0.GetStream();

    public async ValueTask DisposeAsync()
    {
        // Closing SERIAL0 makes SITL exit by itself; kill covers a hung or PANICked process.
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
