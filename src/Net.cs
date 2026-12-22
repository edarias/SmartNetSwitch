using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace SmartNetSwitch;

public enum Link { None, Wifi, Cable, Other }

public sealed record Adapter(
    int Index, string Name, string Description, Link Kind, bool HasGateway,
    string[] IPv4, long Speed, uint Metric, bool AutoMetric);

/// <summary>What the network says right now, not what it was asked to do.</summary>
public sealed record NetState(Link Egress, Adapter? EgressAdapter, string? SourceIp, Adapter? Wifi, List<Adapter> Cables, List<Adapter> All)
{
    public string Describe()
    {
        var lines = new List<string> { $"Egress: {Egress}  adapter=\"{EgressAdapter?.Name}\"  source={SourceIp}" };
        foreach (var a in All)
            lines.Add($"  [{a.Index}] {a.Name,-14} {a.Kind,-5} gw={a.HasGateway,-5} metric={a.Metric,-3} auto={a.AutoMetric,-5} {Net.FormatSpeed(a.Speed),-9} {string.Join(",", a.IPv4)}  ({a.Description})");
        return string.Join(Environment.NewLine, lines);
    }
}

public static unsafe class Net
{
    public const ushort AF_UNSPEC = 0, AF_INET = 2, AF_INET6 = 23;

    // A public destination, used only to ask Windows which route it would pick.
    // With UDP, Connect() sends nothing: it only fixes the route and the source address.
    static readonly IPAddress Probe = IPAddress.Parse("1.1.1.1");

    public static NetState Read()
    {
        var all = new List<Adapter>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

            IPInterfaceProperties props; int index;
            try { props = ni.GetIPProperties(); index = props.GetIPv4Properties().Index; }
            catch { continue; }   // no IPv4 on this adapter

            var ips = props.UnicastAddresses.Select(u => u.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToArray();
            bool gateway = props.GatewayAddresses.Any(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));

            Link kind = ni.NetworkInterfaceType switch
            {
                NetworkInterfaceType.Wireless80211 => Link.Wifi,
                NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
                    or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit
                    => IsHardware(index) ? Link.Cable : Link.Other,   // vEthernet, VPN TAP... are not "the cable"
                _ => Link.Other,
            };

            TryGetMetric(index, AF_INET, out uint metric, out bool auto);
            all.Add(new Adapter(index, ni.Name, ni.Description, kind, gateway, ips, ni.Speed, metric, auto));
        }

        var wifi = all.Where(a => a.Kind == Link.Wifi).OrderByDescending(a => a.HasGateway).FirstOrDefault();
        var cables = all.Where(a => a.Kind == Link.Cable && a.HasGateway).ToList();

        string? source = SourceAddress();
        Adapter? egressAdapter = source is null ? null : all.FirstOrDefault(a => a.IPv4.Contains(source));
        Link egress = source is null ? Link.None : egressAdapter?.Kind ?? Link.Other;
        return new NetState(egress, egressAdapter, source, wifi, cables, all);
    }

    /// <summary>The source address Windows would use today to reach the internet; null when there is no route.</summary>
    static string? SourceAddress()
    {
        try
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect(Probe, 53);
            var ip = ((IPEndPoint)s.LocalEndPoint!).Address;
            return ip.Equals(IPAddress.Any) || IPAddress.IsLoopback(ip) ? null : ip.ToString();
        }
        catch (SocketException) { return null; }
    }

    public static string FormatSpeed(long bps) =>
        bps <= 0 ? "" : bps >= 1_000_000_000 ? $"{bps / 1e9:0.#} Gbps" : $"{bps / 1e6:0} Mbps";

    // ---- MIB_IPINTERFACE_ROW (168 bytes), handled as bytes at fixed offsets ----
    const int RowSize = 168, OffFamily = 0, OffIndex = 16, OffAutoMetric = 44, OffSitePrefix = 144, OffMetric = 148;

    [DllImport("iphlpapi.dll")] static extern uint GetIpInterfaceEntry(byte* row);
    [DllImport("iphlpapi.dll")] static extern uint SetIpInterfaceEntry(byte* row);
    [DllImport("iphlpapi.dll")] static extern uint GetIfEntry2(byte* row);

    static uint GetRow(int index, ushort family, byte* row)
    {
        new Span<byte>(row, RowSize).Clear();
        *(ushort*)(row + OffFamily) = family;
        *(int*)(row + OffIndex) = index;
        return GetIpInterfaceEntry(row);
    }

    public static bool TryGetMetric(int index, ushort family, out uint metric, out bool auto)
    {
        byte* row = stackalloc byte[RowSize];
        metric = 0; auto = false;
        if (GetRow(index, family, row) != 0) return false;
        metric = *(uint*)(row + OffMetric);
        auto = row[OffAutoMetric] != 0;
        return true;
    }

    /// <summary>Sets the interface metric (or leaves it automatic). Needs administrator.</summary>
    public static uint SetMetric(int index, ushort family, bool auto, uint metric)
    {
        byte* row = stackalloc byte[RowSize];
        uint rc = GetRow(index, family, row);
        if (rc != 0) return rc;
        row[OffAutoMetric] = (byte)(auto ? 1 : 0);
        if (!auto) *(uint*)(row + OffMetric) = metric;
        if (family == AF_INET) *(uint*)(row + OffSitePrefix) = 0;   // SetIpInterfaceEntry requires it for IPv4
        return SetIpInterfaceEntry(row);
    }

    public static void SetMetricBoth(int index, bool auto, uint metric)
    {
        uint rc = SetMetric(index, AF_INET, auto, metric);
        if (rc != 0) throw new Win32Exception((int)rc);
        SetMetric(index, AF_INET6, auto, metric);   // there may be no IPv6; that is not an error
    }

    // MIB_IF_ROW2 (1352 bytes): InterfaceIndex at 8, InterfaceAndOperStatusFlags at 1152.
    // bit0 = HardwareInterface, bit2 = ConnectorPresent (what Get-NetAdapter -Physical looks at).
    static bool IsHardware(int index)
    {
        const int size = 1352;
        byte* row = stackalloc byte[size];
        new Span<byte>(row, size).Clear();
        *(int*)(row + 8) = index;
        if (GetIfEntry2(row) != 0) return true;
        return (row[1152] & 0b101) != 0;
    }

    // ---- change notifications: routes, interfaces (metric, link) and addresses ----
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate void ChangeCallback(IntPtr context, IntPtr row, int type);

    [DllImport("iphlpapi.dll")] static extern uint NotifyRouteChange2(ushort family, ChangeCallback cb, IntPtr ctx, byte initial, out IntPtr handle);
    [DllImport("iphlpapi.dll")] static extern uint NotifyIpInterfaceChange(ushort family, ChangeCallback cb, IntPtr ctx, byte initial, out IntPtr handle);
    [DllImport("iphlpapi.dll")] static extern uint NotifyUnicastIpAddressChange(ushort family, ChangeCallback cb, IntPtr ctx, byte initial, out IntPtr handle);

    static ChangeCallback? _callback;   // kept alive: the GC must not collect it
    static Action? _onChange;

    /// <summary>Calls onChange (from a system thread) every time something in the network changes.</summary>
    public static void Watch(Action onChange)
    {
        _onChange = onChange;
        _callback = (_, _, _) => _onChange?.Invoke();
        NotifyRouteChange2(AF_UNSPEC, _callback, IntPtr.Zero, 0, out _);
        NotifyIpInterfaceChange(AF_UNSPEC, _callback, IntPtr.Zero, 0, out _);
        NotifyUnicastIpAddressChange(AF_UNSPEC, _callback, IntPtr.Zero, 0, out _);
        NetworkChange.NetworkAvailabilityChanged += (_, _) => _onChange?.Invoke();
    }

    // ---- close open IPv4 TCP connections (needs administrator) ----
    [StructLayout(LayoutKind.Sequential)]
    struct MIB_TCPROW { public uint State, LocalAddr, LocalPort, RemoteAddr, RemotePort; }

    [DllImport("iphlpapi.dll")] static extern uint SetTcpEntry(ref MIB_TCPROW row);

    static uint Addr(IPAddress a) => BitConverter.ToUInt32(a.GetAddressBytes(), 0);
    static uint Port(int p) => (uint)(((p & 0xFF) << 8) | ((p >> 8) & 0xFF));

    /// <summary>Drops the established connections that leave through those adapters, so they are rebuilt over the other one.</summary>
    public static (int closed, int failed) CloseConnections(IEnumerable<Adapter> adapters)
    {
        var ips = adapters.SelectMany(a => a.IPv4).ToHashSet();
        int closed = 0, failed = 0;
        if (ips.Count == 0) return (0, 0);
        foreach (var c in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections())
        {
            if (c.State != TcpState.Established) continue;
            if (c.LocalEndPoint.AddressFamily != AddressFamily.InterNetwork) continue;
            if (!ips.Contains(c.LocalEndPoint.Address.ToString())) continue;
            var row = new MIB_TCPROW
            {
                State = 12,   // MIB_TCP_STATE_DELETE_TCB
                LocalAddr = Addr(c.LocalEndPoint.Address), LocalPort = Port(c.LocalEndPoint.Port),
                RemoteAddr = Addr(c.RemoteEndPoint.Address), RemotePort = Port(c.RemoteEndPoint.Port),
            };
            if (SetTcpEntry(ref row) == 0) closed++; else failed++;
        }
        return (closed, failed);
    }
}
