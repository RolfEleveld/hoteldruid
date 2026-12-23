using System.Net;
using System.Net.Sockets;

namespace HotelDruid.Manager;

public static class Ports
{
    public static int ChooseSidePort(ManagerDocument document, ManagerHouse house)
    {
        var start = (house.HttpsPort > 0 ? house.HttpsPort : house.HttpPort) + 10000;
        if (start > 65535)
            start = 10000 + house.HttpPort;

        var taken = new HashSet<int>();
        foreach (var other in document.Houses)
        {
            if (other.HttpPort > 0) taken.Add(other.HttpPort);
            if (other.HttpsPort > 0) taken.Add(other.HttpsPort);
            if (!ReferenceEquals(other, house) && other.SidePort > 0)
                taken.Add(other.SidePort);
        }

        for (var port = start; port <= 65535; port++)
        {
            if (taken.Contains(port))
                continue;
            if (IsFree(port))
                return port;
        }

        throw new InvalidOperationException("No free side port was found.");
    }

    public static bool IsFree(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}
