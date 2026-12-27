// Licensed under the MIT license.
using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace MouseWithoutBorders.Core;

// The wire record contains no endpoint, interface ID, alias or wireless
// network details. Read only the adapter owning this socket's local address.
internal sealed record TransferAdapter
{
    public string Kind = "Unknown", Model = "";
    public bool Up;
    public long TxBps, RxBps, SpeedBps;
    private const long MaxRate = 10_000_000_000_000;
    private const int MaxModel = 64;

    // Keep common driver hardware terms, not arbitrary text from custom
    // adapters. Missing words are preferable to leaking a network name.
    private static readonly Regex Hardware = new(
        @"\A(?:Intel|Realtek|Qualcomm|Atheros|Killer|Broadcom|Marvell|Aquantia|MediaTek|Ralink|ASIX|TP-Link|D-Link|Netgear|ASUS|Dell|Lenovo|Samsung|Microsoft|Mellanox|NVIDIA|AMD|Apple|Cisco|Linksys|Belkin|Edimax|Gigabyte|Ugreen|Anker|VMware|Hyper-V|VirtualBox|WireGuard|OpenVPN|" +
        @"Ethernet|Network|Adapter|Family|Controller|Connection|Card|PCIe?|PCI-E|USB|Wireless|Wi-Fi|WiFi|Dual|Band|Tri-Band|LAN|WLAN|Virtual|Tunnel|Fast|Gigabit|GbE?|Gbps|[0-9]{1,2}(?:\.5)?G(?:bE|bps)?|802\.11[abcegnx/]{1,9}|[567]E?|[0-9]{2,3}MHz|" +
        @"(?:AX|BE|AC|RTL|AQC|I|X|E|QCA|BCM|MT|WCN|AR|AXE|N|USB)[0-9]{3,5}[A-Z]{0,3}(?:-[A-Z]{1,3}[0-9]?)?|[0-9]{3,4}(?:NGW)?)\z",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    internal static string HardwareModel(string description)
    {
        if (description is not { Length: > 0 and <= 256 }) return "";
        string model = "";
        description = description.Replace("(R)", "").Replace("(TM)", "").Replace("®", "").Replace("™", "");
        foreach (string word in description.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.Length > 24 || !word.All(char.IsAscii) || !Hardware.IsMatch(word)) continue;
            string next = model.Length == 0 ? word : model + " " + word;
            if (next.Length > MaxModel) break;
            model = next;
        }
        return model;
    }

    internal bool Valid() =>
        Kind is "Unknown" or "Wi-Fi" or "Ethernet" or "Tunnel" or "Loopback" or "Other" &&
        Model is { Length: <= MaxModel } && Model == HardwareModel(Model) &&
        TxBps is >= 0 and <= MaxRate && RxBps is >= 0 and <= MaxRate && SpeedBps is >= 0 and <= MaxRate &&
        (SpeedBps == 0 || (TxBps == 0 && RxBps == 0)) &&
        (Kind != "Unknown" || (!Up && Model.Length == 0 && TxBps == 0 && RxBps == 0 && SpeedBps == 0));

    internal string Summary()
    {
        if (!Valid() || Kind == "Unknown") return "Adapter unknown";
        static string Rate(long bps) => bps == 0 ? "?" : bps < 1000 ? "<0.001" :
            (bps / 1_000_000d).ToString("0.###", CultureInfo.InvariantCulture);
        string rates = TxBps > 0 || RxBps > 0 ? $"TX {Rate(TxBps)} / RX {Rate(RxBps)} Mbps" :
            SpeedBps > 0 ? $"Link {Rate(SpeedBps)} Mbps" : "Link rate unknown";
        string model = Model == "" ? "" : " · " + Model;
        return $"{Kind}{model} · {(Up ? "up" : "down")} · {rates}";
    }

    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    internal static bool Matches(IPAddress address, IPAddress local) => Normalize(address).Equals(Normalize(local));

    internal static TransferAdapter Capture(EndPoint local)
    {
        if (local is not IPEndPoint endpoint) return new();
        try
        {
            IPAddress address = Normalize(endpoint.Address);
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                try
                {
                    var properties = nic.GetIPProperties();
                    if (!properties.UnicastAddresses.Any(a => Matches(a.Address, address))) continue;
                    string kind = nic.NetworkInterfaceType switch
                    {
                        NetworkInterfaceType.Wireless80211 => "Wi-Fi",
                        NetworkInterfaceType.Ethernet or NetworkInterfaceType.Ethernet3Megabit or NetworkInterfaceType.FastEthernetFx
                            or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.GigabitEthernet => "Ethernet",
                        NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp => "Tunnel",
                        NetworkInterfaceType.Loopback => "Loopback",
                        _ => "Other",
                    };
                    var result = new TransferAdapter { Kind = kind, Up = nic.OperationalStatus == OperationalStatus.Up,
                        Model = HardwareModel(nic.Description) };
                    try
                    {
                        int index = (address.AddressFamily == AddressFamily.InterNetwork
                            ? properties.GetIPv4Properties()?.Index : properties.GetIPv6Properties()?.Index) ?? 0;
                        if (index > 0 && OperatingSystem.IsWindows())
                        {
                            var row = new IfRow { Index = (uint)index };
                            if (GetIfEntry2(ref row) == 0)
                            {
                                result.TxBps = row.Transmit <= (ulong)MaxRate ? (long)row.Transmit : 0;
                                result.RxBps = row.Receive <= (ulong)MaxRate ? (long)row.Receive : 0;
                            }
                        }
                    }
                    catch (Exception e) when (Unavailable(e)) { }
                    if (result.TxBps == 0 && result.RxBps == 0)
                    {
                        try { long speed = nic.Speed; if (speed is > 0 and <= MaxRate) result.SpeedBps = speed; }
                        catch (Exception e) when (Unavailable(e)) { }
                    }
                    return result;
                }
                catch (Exception e) when (Unavailable(e)) { } // Adapter disappeared during enumeration.
            }
        }
        catch (Exception e) when (Unavailable(e)) { }
        return new();
    }

    private static bool Unavailable(Exception e) => e is NetworkInformationException or SocketException or
        NotSupportedException or InvalidOperationException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException;

    // MIB_IF_ROW2 from netioapi.h. Blittable buffers for the unused parts
    // of the native row keep identifying data out of managed strings.
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct IfRow
    {
        internal ulong Luid;
        internal uint Index;
        internal Guid InterfaceGuid;
        internal fixed ushort AliasAndDescription[257 * 2];
        internal uint AddressLength;
        internal fixed byte Addresses[32 * 2];
        internal uint Mtu, Type, TunnelType, MediaType, PhysicalMedium, AccessType, DirectionType;
        internal byte Flags;
        internal uint OperStatus, AdminStatus, ConnectState;
        internal Guid NetworkGuid;
        internal uint ConnectionType;
        internal ulong Transmit, Receive;
        internal fixed ulong Counters[18];
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetIfEntry2(ref IfRow row);
}
