using System.Diagnostics;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Windows.Win32;
using Netch.Interops;
using Netch.Models;

namespace Netch.Utils;

public static class NetworkInterfaceUtils
{
    public static NetworkInterface GetBest(AddressFamily addressFamily = AddressFamily.InterNetwork)
    {
        string ipAddress;
        switch (addressFamily)
        {
            case AddressFamily.InterNetwork:
                ipAddress = "114.114.114.114";
                break;
            case AddressFamily.InterNetworkV6:
                var gateway = new StringBuilder(46);
                if (!RouteHelper.GetBestRouteTemplate(addressFamily, "2001:4860:4860::8888", gateway, (uint)gateway.Capacity, out var index))
                    throw new MessageException("GetBestRoute IPv6 搜索失败");

                return Get((int)index, addressFamily);
            default:
                throw new InvalidOperationException();
        }

        if (PInvoke.GetBestRoute(BitConverter.ToUInt32(IPAddress.Parse(ipAddress).GetAddressBytes(), 0), 0, out var route) != 0)
            throw new MessageException("GetBestRoute 搜索失败");

        return Get((int)route.dwForwardIfIndex);
    }

    public static NetworkInterface Get(int interfaceIndex, AddressFamily addressFamily = AddressFamily.InterNetwork)
    {
        var component = addressFamily switch
        {
            AddressFamily.InterNetwork => NetworkInterfaceComponent.IPv4,
            AddressFamily.InterNetworkV6 => NetworkInterfaceComponent.IPv6,
            _ => throw new ArgumentOutOfRangeException(nameof(addressFamily))
        };

        return NetworkInterface.GetAllNetworkInterfaces()
            .First(n => n.Supports(component) && n.GetIndex(addressFamily) == interfaceIndex);
    }

    public static NetworkInterface Get(Func<NetworkInterface, bool> expression)
    {
        return NetworkInterface.GetAllNetworkInterfaces().First(expression);
    }

    public static void SetInterfaceMetric(int interfaceIndex, int? metric = null, AddressFamily addressFamily = AddressFamily.InterNetwork)
    {
        var family = addressFamily == AddressFamily.InterNetworkV6 ? "ipv6" : "ip";
        var arguments = $"interface {family} set interface {interfaceIndex} ";
        if (metric != null)
            arguments += $"metric={metric} ";

        using var process = Process.Start(new ProcessStartInfo("netsh.exe", arguments)
        {
            UseShellExecute = false,
            Verb = "runas"
        }) ?? throw new InvalidOperationException("Failed to start netsh.exe.");

        if (process.WaitForExit(10_000))
        {
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"netsh.exe failed with exit code {process.ExitCode}.");

            return;
        }

        try
        {
            process.Kill();
        }
        finally
        {
            process.WaitForExit(5_000);
        }

        throw new TimeoutException("netsh.exe did not finish within 10 seconds.");
    }
}

public static class NetworkInterfaceExtension
{
    public static int GetIndex(this NetworkInterface ni, AddressFamily addressFamily = AddressFamily.Unspecified)
    {
        if (addressFamily == AddressFamily.InterNetwork)
        {
            if (ni.Supports(NetworkInterfaceComponent.IPv4))
                return ni.GetIPProperties().GetIPv4Properties().Index;

            throw new InvalidOperationException("Network interface does not support IPv4.");
        }

        if (addressFamily == AddressFamily.InterNetworkV6)
        {
            if (ni.Supports(NetworkInterfaceComponent.IPv6))
                return ni.GetIPProperties().GetIPv6Properties().Index;

            throw new InvalidOperationException("Network interface does not support IPv6.");
        }

        if (addressFamily != AddressFamily.Unspecified)
            throw new ArgumentOutOfRangeException(nameof(addressFamily));

        var ipProperties = ni.GetIPProperties();
        if (ni.Supports(NetworkInterfaceComponent.IPv4))
            return ipProperties.GetIPv4Properties().Index;

        if (ni.Supports(NetworkInterfaceComponent.IPv6))
            return ipProperties.GetIPv6Properties().Index;

        throw new Exception();
    }

    public static void SetDns(this NetworkInterface ni, string primaryDns, string? secondDns = null)
    {
        string VerifyDns(string s)
        {
            s = s.Trim();
            if (s.IsNullOrEmpty())
                throw new ArgumentException("DNS format invalid", nameof(primaryDns));

            return s;
        }

        primaryDns = VerifyDns(primaryDns);
        if (secondDns != null)
            secondDns = VerifyDns(secondDns);

        var wmi = new ManagementClass("Win32_NetworkAdapterConfiguration");
        var mos = wmi.GetInstances().Cast<ManagementObject>();

        var mo = mos.First(m => m["Description"].ToString() == ni.Description);

        var dns = new[] { primaryDns };
        if (secondDns != null)
            dns = dns.Append(secondDns).ToArray();

        var inPar = mo.GetMethodParameters("SetDNSServerSearchOrder");
        inPar["DNSServerSearchOrder"] = dns;

        mo.InvokeMethod("SetDNSServerSearchOrder", inPar, null);
    }
}
