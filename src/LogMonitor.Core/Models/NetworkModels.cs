namespace LogMonitor.Core.Models;

/// <summary>端末スキャンの実行条件。</summary>
public sealed class NetworkScanOptions
{
    /// <summary>スキャン対象の CIDR（例: 192.168.1.0/24）。</summary>
    public string SubnetCidr { get; set; } = string.Empty;

    /// <summary>Ping のタイムアウト（ミリ秒）。</summary>
    public int PingTimeoutMs { get; set; } = 500;

    /// <summary>同時実行数。</summary>
    public int Parallelism { get; set; } = 64;

    /// <summary>TCP ポート確認のタイムアウト（ミリ秒）。</summary>
    public int PortTimeoutMs { get; set; } = 300;

    /// <summary>開放確認を行うポート。空ならポート確認を行わない。</summary>
    public List<int> Ports { get; set; } = [];

    /// <summary>逆引き DNS を行うか。</summary>
    public bool ResolveHostNames { get; set; } = true;

    /// <summary>ARP テーブルから MAC を補完するか。</summary>
    public bool UseArpTable { get; set; } = true;

    public string ExecutedBy { get; set; } = Environment.UserName;

    public static List<int> ParsePorts(string? text)
    {
        var list = new List<int>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return list;
        }

        foreach (var token in text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(token.Trim(), out var port) && port is > 0 and <= 65535 && !list.Contains(port))
            {
                list.Add(port);
            }
        }

        return list;
    }
}

/// <summary>スキャン1回分のヘッダ。</summary>
public sealed class NetworkScan
{
    public int ScanId { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public string SubnetCidr { get; set; } = string.Empty;
    public string ScanMode { get; set; } = "ping+arp";
    public int TotalAddresses { get; set; }
    public int AliveCount { get; set; }
    public int NewHostCount { get; set; }
    public int DurationMs { get; set; }
    public string? ExecutedBy { get; set; }
    public string Status { get; set; } = "running";
    public string? Message { get; set; }
    public List<NetworkHost> Hosts { get; set; } = [];
}

/// <summary>検出した端末1台。</summary>
public sealed class NetworkHost
{
    public int HostId { get; set; }
    public int ScanId { get; set; }
    public string IpAddress { get; set; } = string.Empty;
    public string? MacAddress { get; set; }
    public string? HostName { get; set; }
    public string? VendorName { get; set; }
    public int? RttMs { get; set; }
    public bool IsAlive { get; set; } = true;
    public string? OpenPorts { get; set; }
    public string DiscoveryMethod { get; set; } = "ping";
    public bool IsKnown { get; set; }
    public int? KnownHostId { get; set; }
    public bool IsSelf { get; set; }
    public DateTime DetectedAt { get; set; } = DateTime.Now;

    /// <summary>棚卸し表に載っていない端末。画面で強調表示する。</summary>
    public bool IsUnregistered => !IsKnown && !IsSelf;

    public string DisplayName => !string.IsNullOrWhiteSpace(HostName) ? HostName! : IpAddress;
}

/// <summary>棚卸し済みの既知端末。</summary>
public sealed class KnownHost
{
    public int KnownHostId { get; set; }
    public string? MacAddress { get; set; }
    public string? IpAddress { get; set; }
    public string HostLabel { get; set; } = string.Empty;
    public string? OwnerName { get; set; }
    public string DeviceType { get; set; } = "PC";
    public bool IsApproved { get; set; } = true;
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>ローカル端末が属するサブネットの情報。</summary>
public sealed record LocalSubnet(string InterfaceName, string IpAddress, string SubnetMask, int PrefixLength, string Cidr, string? MacAddress, long LinkSpeedMbps)
{
    public string Display => $"{Cidr}  （{InterfaceName} / {IpAddress}）";
}
