namespace LogMonitor.Core.Models;

/// <summary>速度測定の種類。</summary>
public static class SpeedTestMode
{
    /// <summary>NIC のカウンタ差分から実効送受信量を測る（外部通信不要）。</summary>
    public const string Nic = "nic";

    /// <summary>ループバックの TCP でスループット上限を測る（外部通信不要）。</summary>
    public const string Loopback = "loopback";

    /// <summary>HTTP でダウンロード／アップロードのスループットを測る。</summary>
    public const string Http = "http";

    /// <summary>Ping による遅延・ジッタ・損失のみ。</summary>
    public const string Latency = "latency";
}

/// <summary>速度測定の結果1件。</summary>
public sealed class SpeedTestResult
{
    public int TestId { get; set; }
    public DateTime MeasuredAt { get; set; } = DateTime.Now;
    public string TestMode { get; set; } = SpeedTestMode.Nic;
    public string TargetLabel { get; set; } = string.Empty;
    public string? TargetHost { get; set; }
    public decimal? DownloadMbps { get; set; }
    public decimal? UploadMbps { get; set; }
    public decimal? TransferredMb { get; set; }
    public decimal? LatencyAvgMs { get; set; }
    public decimal? LatencyMinMs { get; set; }
    public decimal? LatencyMaxMs { get; set; }
    public decimal? JitterMs { get; set; }
    public decimal? PacketLossPct { get; set; }
    public string? NicName { get; set; }
    public decimal? NicRxMbps { get; set; }
    public decimal? NicTxMbps { get; set; }
    public long? LinkSpeedMbps { get; set; }
    public string Status { get; set; } = "ok";
    public string? Message { get; set; }
}

/// <summary>経路上の 1 ホップ。</summary>
public sealed class TraceHop
{
    public int HopId { get; set; }
    public int TraceId { get; set; }
    public int HopNo { get; set; }
    public string? IpAddress { get; set; }
    public string? HostName { get; set; }
    public int? RttMs { get; set; }
    public string Status { get; set; } = "ok";

    /// <summary>local / private / cgnat / public のいずれか。社内か外かの判断に使う。</summary>
    public string NetworkZone { get; set; } = "unknown";

    public string Display => string.IsNullOrWhiteSpace(HostName) ? (IpAddress ?? "*") : $"{HostName} [{IpAddress}]";
}

/// <summary>外部通信経路の測定結果。</summary>
public sealed class TraceRouteResult
{
    public int TraceId { get; set; }
    public DateTime MeasuredAt { get; set; } = DateTime.Now;
    public string TargetHost { get; set; } = string.Empty;
    public string? ResolvedIp { get; set; }
    public int HopCount { get; set; }
    public bool Reached { get; set; }
    public int TotalMs { get; set; }
    public string Status { get; set; } = "ok";
    public string? Message { get; set; }
    public List<TraceHop> Hops { get; set; } = [];

    /// <summary>社内→インターネットの境界（最初の public ホップ）の番号。見つからなければ 0。</summary>
    public int EgressHopNo
    {
        get
        {
            foreach (var hop in Hops)
            {
                if (hop.NetworkZone is "public" or "cgnat")
                {
                    return hop.HopNo;
                }
            }

            return 0;
        }
    }
}

/// <summary>NIC 1 枚の瞬間的な送受信量。</summary>
public sealed record NicThroughput(string InterfaceName, decimal RxMbps, decimal TxMbps, long LinkSpeedMbps, long TotalBytesReceived, long TotalBytesSent)
{
    /// <summary>リンク速度に対する使用率（%）。リンク速度不明なら null。</summary>
    public decimal? UtilizationPct => LinkSpeedMbps > 0
        ? Math.Round((RxMbps + TxMbps) / LinkSpeedMbps * 100m, 2)
        : null;
}
