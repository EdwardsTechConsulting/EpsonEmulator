using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace EpsonEmulator.Core
{
    public sealed class LanAddress
    {
        public IPAddress Address { get; set; }
        public string AdapterName { get; set; }
        public bool HasGateway { get; set; }
        public override string ToString() => Address + " - " + AdapterName;
    }

    public static class LanAddressDiscovery
    {
        public static bool IsCandidate(IPAddress address)
        {
            if (address == null || address.AddressFamily != AddressFamily.InterNetwork) return false;
            var bytes = address.GetAddressBytes();
            return bytes[0] > 0 && bytes[0] < 224 && bytes[0] != 127 &&
                !(bytes[0] == 169 && bytes[1] == 254);
        }

        public static List<LanAddress> GetAddresses()
        {
            var result = new List<LanAddress>();
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up ||
                    adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    adapter.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                try
                {
                    var properties = adapter.GetIPProperties();
                    var hasGateway = properties.GatewayAddresses.Any(gateway => IsCandidate(gateway.Address));
                    foreach (var entry in properties.UnicastAddresses.Where(entry => IsCandidate(entry.Address)))
                        result.Add(new LanAddress { Address = entry.Address, AdapterName = adapter.Name, HasGateway = hasGateway });
                }
                catch (NetworkInformationException) { /* An adapter may disappear during refresh. */ }
            }
            return result.OrderByDescending(address => address.HasGateway).ThenBy(address => address.AdapterName)
                .ThenBy(address => address.Address.ToString()).ToList();
        }
    }
}
