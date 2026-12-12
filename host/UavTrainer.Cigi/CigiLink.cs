using System.Net;
using System.Net.Sockets;

namespace UavTrainer.Cigi;

/// <summary>Where each GCS's IG is, and the way to send to it.</summary>
public interface ICigiLink
{
    bool Has(int gcsNumber);
    void Send(int gcsNumber, byte[] datagram);
}

/// <summary>CIGI over UDP. A GCS without an address has no IG and nothing is sent for it.</summary>
public sealed class UdpCigiLink(Func<int, IPEndPoint?> igFor) : ICigiLink, IDisposable
{
    readonly UdpClient _udp = new(AddressFamily.InterNetwork);

    public bool Has(int gcsNumber) => igFor(gcsNumber) is not null;

    public void Send(int gcsNumber, byte[] datagram)
    {
        if (igFor(gcsNumber) is { } ig) _udp.Send(datagram, datagram.Length, ig);
    }

    public void Dispose() => _udp.Dispose();
}
