using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using LogMonitor.Core.Models;

namespace LogMonitor.Core.Services;

/// <summary>
/// IPv4 のアドレス計算・ARP テーブル解析・ゾーン判定など、
/// 画面や通信処理から切り離して単体試験できるようにした補助処理。
/// </summary>
public static partial class NetworkUtil
{
    /// <summary>1 回のスキャンで扱うアドレス数の上限（誤って /8 を指定した場合の保険）。</summary>
    public const int MaxScanAddresses = 8192;

    [GeneratedRegex(@"^\s*(?<ip>\d{1,3}(?:\.\d{1,3}){3})\s+(?<mac>[0-9a-fA-F]{2}(?:[-:][0-9a-fA-F]{2}){5})\s+(?<type>\S+)",
        RegexOptions.Compiled)]
    private static partial Regex ArpLineRegex();

    /* ---------------- CIDR ---------------- */

    /// <summary>"192.168.1.0/24" を解析する。</summary>
    public static bool TryParseCidr(string? cidr, out IPAddress network, out int prefixLength)
    {
        network = IPAddress.None;
        prefixLength = 0;

        if (string.IsNullOrWhiteSpace(cidr))
        {
            return false;
        }

        var parts = cidr.Trim().Split('/');
        if (parts.Length != 2
            || !IPAddress.TryParse(parts[0], out var address)
            || address.AddressFamily != AddressFamily.InterNetwork
            || !int.TryParse(parts[1], out var prefix)
            || prefix is < 0 or > 32)
        {
            return false;
        }

        network = GetNetworkAddress(address, prefix);
        prefixLength = prefix;
        return true;
    }

    /// <summary>サブネットマスク（255.255.255.0 など）をプレフィックス長へ変換する。</summary>
    public static int MaskToPrefixLength(IPAddress mask)
    {
        var bytes = mask.GetAddressBytes();
        var bits = 0;
        foreach (var b in bytes)
        {
            var value = b;
            for (var i = 7; i >= 0; i--)
            {
                if ((value & (1 << i)) != 0)
                {
                    bits++;
                }
                else
                {
                    return bits;
                }
            }
        }

        return bits;
    }

    public static IPAddress GetNetworkAddress(IPAddress address, int prefixLength)
    {
        var bytes = address.GetAddressBytes();
        var value = ToUInt32(bytes);
        var mask = prefixLength == 0 ? 0u : uint.MaxValue << (32 - prefixLength);
        return new IPAddress(ToBytes(value & mask));
    }

    public static string ToCidr(IPAddress address, int prefixLength)
        => $"{GetNetworkAddress(address, prefixLength)}/{prefixLength}";

    /// <summary>CIDR に含まれるホストアドレスを列挙する（ネットワーク／ブロードキャストは除く）。</summary>
    public static List<IPAddress> ExpandHosts(string cidr, int maxAddresses = MaxScanAddresses)
    {
        if (!TryParseCidr(cidr, out var network, out var prefix))
        {
            throw new ArgumentException($"CIDR の書式が不正です: {cidr}", nameof(cidr));
        }

        var total = prefix >= 31 ? 1L << (32 - prefix) : (1L << (32 - prefix)) - 2;
        if (total <= 0)
        {
            return [];
        }

        if (total > maxAddresses)
        {
            throw new ArgumentException(
                $"対象アドレスが {total:N0} 件あり上限 {maxAddresses:N0} 件を超えます。プレフィックス長を長く（範囲を狭く）してください。",
                nameof(cidr));
        }

        var start = ToUInt32(network.GetAddressBytes());
        var first = prefix >= 31 ? start : start + 1;
        var list = new List<IPAddress>((int)total);
        for (var i = 0L; i < total; i++)
        {
            list.Add(new IPAddress(ToBytes((uint)(first + i))));
        }

        return list;
    }

    private static uint ToUInt32(byte[] bytes)
        => ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];

    private static byte[] ToBytes(uint value)
        => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    /* ---------------- ゾーン判定 ---------------- */

    /// <summary>アドレスが社内（プライベート）か外部かを判定する。経路表示で使う。</summary>
    public static string ClassifyZone(string? ipText)
    {
        if (!IPAddress.TryParse(ipText, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
        {
            return "unknown";
        }

        var b = ip.GetAddressBytes();
        return b[0] switch
        {
            127 => "local",
            10 => "private",
            172 when b[1] >= 16 && b[1] <= 31 => "private",
            192 when b[1] == 168 => "private",
            169 when b[1] == 254 => "linklocal",
            100 when b[1] >= 64 && b[1] <= 127 => "cgnat",
            _ => "public",
        };
    }

    public static string ZoneDisplayName(string zone) => zone switch
    {
        "local" => "自端末",
        "private" => "社内",
        "linklocal" => "リンクローカル",
        "cgnat" => "ISP内(CGNAT)",
        "public" => "インターネット",
        _ => "不明",
    };

    /* ---------------- ARP ---------------- */

    /// <summary>arp -a の出力を解析して IP → MAC の対応表を作る（表示言語に依存しない）。</summary>
    public static Dictionary<string, string> ParseArpTable(string arpOutput)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(arpOutput))
        {
            return map;
        }

        foreach (var line in arpOutput.Split('\n'))
        {
            var match = ArpLineRegex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            var ip = match.Groups["ip"].Value;
            var mac = match.Groups["mac"].Value.Replace(':', '-').ToUpperInvariant();

            // 224.0.0.x などのマルチキャスト／ブロードキャストは端末ではないので除く
            if (IPAddress.TryParse(ip, out var address))
            {
                var first = address.GetAddressBytes()[0];
                if (first >= 224 || ip.EndsWith(".255", StringComparison.Ordinal))
                {
                    continue;
                }
            }

            map[ip] = mac;
        }

        return map;
    }

    /// <summary>MAC の先頭 3 バイト（OUI）を取り出す。</summary>
    public static string? GetOui(string? mac)
    {
        var normalized = Repositories.NetworkRepository.NormalizeMac(mac);
        if (normalized is null || normalized.Length < 8)
        {
            return null;
        }

        return normalized[..8];
    }

    /* ---------------- ローカル NIC ---------------- */

    /// <summary>この端末が接続しているサブネットを列挙する。</summary>
    public static List<LocalSubnet> GetLocalSubnets()
    {
        var list = new List<LocalSubnet>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up
                || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                continue;
            }

            var properties = nic.GetIPProperties();
            foreach (var unicast in properties.UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork
                    || IPAddress.IsLoopback(unicast.Address))
                {
                    continue;
                }

                var mask = unicast.IPv4Mask;
                if (mask is null || Equals(mask, IPAddress.Any))
                {
                    continue;
                }

                var prefix = MaskToPrefixLength(mask);
                if (prefix is < 8 or > 32)
                {
                    continue;
                }

                var mac = FormatMac(nic.GetPhysicalAddress());
                var speed = nic.Speed > 0 ? nic.Speed / 1_000_000 : 0;
                list.Add(new LocalSubnet(
                    nic.Name,
                    unicast.Address.ToString(),
                    mask.ToString(),
                    prefix,
                    ToCidr(unicast.Address, prefix),
                    mac,
                    speed));
            }
        }

        return list;
    }

    public static string? FormatMac(PhysicalAddress? address)
    {
        if (address is null)
        {
            return null;
        }

        var bytes = address.GetAddressBytes();
        return bytes.Length == 0 ? null : string.Join('-', bytes.Select(b => b.ToString("X2")));
    }

    /// <summary>この端末が持つ IPv4 アドレス一覧（自分自身の判定に使う）。</summary>
    public static HashSet<string> GetLocalAddresses()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var subnet in GetLocalSubnets())
        {
            set.Add(subnet.IpAddress);
        }

        set.Add("127.0.0.1");
        return set;
    }
}
