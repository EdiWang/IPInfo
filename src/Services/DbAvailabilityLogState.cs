using System.Net.Sockets;

namespace IPInfo.Services;

public sealed class DbAvailabilityLogState
{
    private int _ipv4;
    private int _ipv6;

    public bool TryMarkUnavailable(AddressFamily family) => Interlocked.Exchange(ref Flag(family), 1) == 0;

    public bool TryMarkRecovered(AddressFamily family) => Interlocked.Exchange(ref Flag(family), 0) == 1;

    private ref int Flag(AddressFamily family) =>
        ref (family == AddressFamily.InterNetwork ? ref _ipv4 : ref _ipv6);
}
