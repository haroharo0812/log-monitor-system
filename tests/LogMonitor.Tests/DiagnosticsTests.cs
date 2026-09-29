using LogMonitor.Core.Models;
using LogMonitor.Core.Services;

namespace LogMonitor.Tests;

public class SpeedTestCalculationTests
{
    [Theory]
    [InlineData(1_000_000, 1.0, 8.0)]
    [InlineData(12_500_000, 1.0, 100.0)]
    [InlineData(1_000_000, 2.0, 4.0)]
    public void BytesToMbps_バイト数と秒数からMbpsを求める(long bytes, double seconds, double expected)
        => Assert.Equal((decimal)expected, SpeedTestService.BytesToMbps(bytes, seconds), 3);

    [Theory]
    [InlineData(0, 1.0)]
    [InlineData(1000, 0.0)]
    [InlineData(-1, 1.0)]
    public void BytesToMbps_異常値は0を返す(long bytes, double seconds)
        => Assert.Equal(0m, SpeedTestService.BytesToMbps(bytes, seconds));

    [Fact]
    public void Summarize_平均と最小最大を求める()
    {
        var result = SpeedTestService.Summarize([10, 20, 30], 3);

        Assert.Equal(3, result.SuccessCount);
        Assert.Equal(20m, result.AverageMs);
        Assert.Equal(10m, result.MinMs);
        Assert.Equal(30m, result.MaxMs);
        Assert.Equal(0m, result.LossPct);
    }

    [Fact]
    public void Summarize_ジッタは連続する差の平均()
    {
        // 差は 10, 5 → 平均 7.5
        var result = SpeedTestService.Summarize([10, 20, 15], 3);
        Assert.Equal(7.5m, result.JitterMs);
    }

    [Fact]
    public void Summarize_損失率を求める()
    {
        var result = SpeedTestService.Summarize([10, 20], 10);
        Assert.Equal(80m, result.LossPct);
    }

    [Fact]
    public void Summarize_全滅なら平均は空で損失100パーセント()
    {
        var result = SpeedTestService.Summarize([], 5);

        Assert.Equal(0, result.SuccessCount);
        Assert.Null(result.AverageMs);
        Assert.Null(result.JitterMs);
        Assert.Equal(100m, result.LossPct);
    }

    [Fact]
    public void Summarize_1件だけならジッタは0()
        => Assert.Equal(0m, SpeedTestService.Summarize([15], 1).JitterMs);

    [Fact]
    public void NicThroughput_リンク速度から使用率を求める()
    {
        var throughput = new NicThroughput("イーサネット", 100m, 50m, 1000, 0, 0);
        Assert.Equal(15m, throughput.UtilizationPct);
    }

    [Fact]
    public void NicThroughput_リンク速度不明なら使用率は空()
        => Assert.Null(new NicThroughput("x", 10m, 5m, 0, 0, 0).UtilizationPct);
}

public class TraceRouteTests
{
    private static TraceRouteResult Trace(params (int Hop, string Ip, string Zone)[] hops)
    {
        var result = new TraceRouteResult { TargetHost = "example.com", Reached = true };
        foreach (var (hop, ip, zone) in hops)
        {
            result.Hops.Add(new TraceHop { HopNo = hop, IpAddress = ip, NetworkZone = zone });
        }

        result.HopCount = result.Hops.Count;
        return result;
    }

    [Fact]
    public void EgressHopNo_最初の外部ホップ番号を返す()
    {
        var trace = Trace((1, "192.168.1.1", "private"), (2, "10.0.0.1", "private"), (3, "203.0.113.1", "public"));
        Assert.Equal(3, trace.EgressHopNo);
    }

    [Fact]
    public void EgressHopNo_外部ホップが無ければ0()
    {
        var trace = Trace((1, "192.168.1.1", "private"));
        Assert.Equal(0, trace.EgressHopNo);
    }

    [Fact]
    public void EgressHopNo_CGNATも外部として扱う()
    {
        var trace = Trace((1, "192.168.1.1", "private"), (2, "100.64.0.1", "cgnat"));
        Assert.Equal(2, trace.EgressHopNo);
    }

    [Fact]
    public void DescribePath_社内と外部のホップ数を説明する()
    {
        var trace = Trace((1, "192.168.1.1", "private"), (2, "203.0.113.1", "public"), (3, "93.184.216.34", "public"));

        var text = TraceRouteService.DescribePath(trace);

        Assert.Contains("社内側 1 ホップ", text);
        Assert.Contains("外部側 2 ホップ", text);
        Assert.Contains("2 ホップ目でインターネットへ出ています", text);
    }

    [Fact]
    public void DescribePath_ホップが無ければその旨を返す()
        => Assert.Contains("経路情報がありません", TraceRouteService.DescribePath(new TraceRouteResult()));

    [Fact]
    public void TraceHop_表示名はホスト名優先()
    {
        Assert.Equal("gw.example.com [192.168.1.1]",
            new TraceHop { IpAddress = "192.168.1.1", HostName = "gw.example.com" }.Display);
        Assert.Equal("192.168.1.1", new TraceHop { IpAddress = "192.168.1.1" }.Display);
        Assert.Equal("*", new TraceHop().Display);
    }
}

public class SqlHealthEvaluationTests
{
    private static SqlHealthThresholds Thresholds() => new()
    {
        CpuWarnPct = 80m,
        PleWarnSeconds = 300,
        BlockedWarnCount = 1,
        LogUsedWarnPct = 80m,
        BufferHitWarnPct = 90m,
        MemoryGrantsPendingWarn = 1,
    };

    private static SqlHealthSnapshot Healthy() => new()
    {
        InstanceName = "TEST\\SQLEXPRESS",
        IsOnline = true,
        CpuUsagePct = 12m,
        PageLifeExpectancy = 5000,
        BufferCacheHitRatio = 99.8m,
        BlockedSessions = 0,
        MemoryGrantsPending = 0,
        Databases =
        [
            new SqlDatabaseStat { DatabaseName = "LogMonitorDb", StateDesc = "ONLINE", LogUsedPct = 10m },
        ],
    };

    [Fact]
    public void Evaluate_問題が無ければ満点で良好()
    {
        var snapshot = Healthy();
        SqlHealthService.Evaluate(snapshot, Thresholds());

        Assert.Equal(100, snapshot.HealthScore);
        Assert.Equal("good", snapshot.HealthLevel);
        Assert.Empty(snapshot.Findings);
        Assert.Contains("しきい値超過はありません", snapshot.Message);
    }

    [Fact]
    public void Evaluate_接続できない場合はスコア0()
    {
        var snapshot = new SqlHealthSnapshot { IsOnline = false };
        SqlHealthService.Evaluate(snapshot, Thresholds());

        Assert.Equal(0, snapshot.HealthScore);
        Assert.Equal("down", snapshot.HealthLevel);
    }

    [Fact]
    public void Evaluate_CPU超過を検出して減点する()
    {
        var snapshot = Healthy();
        snapshot.CpuUsagePct = 95m;
        SqlHealthService.Evaluate(snapshot, Thresholds());

        Assert.Equal(75, snapshot.HealthScore);
        Assert.Contains(snapshot.Findings, x => x.Contains("CPU 使用率"));
    }

    [Fact]
    public void Evaluate_PLE不足を検出する()
    {
        var snapshot = Healthy();
        snapshot.PageLifeExpectancy = 100;
        SqlHealthService.Evaluate(snapshot, Thresholds());

        Assert.Contains(snapshot.Findings, x => x.Contains("Page Life Expectancy"));
        Assert.Equal(80, snapshot.HealthScore);
    }

    [Fact]
    public void Evaluate_ブロッキングを検出する()
    {
        var snapshot = Healthy();
        snapshot.BlockedSessions = 3;
        snapshot.LongestBlockingSec = 45;
        SqlHealthService.Evaluate(snapshot, Thresholds());

        Assert.Contains(snapshot.Findings, x => x.Contains("ブロック"));
        Assert.Equal(80, snapshot.HealthScore);
    }

    [Fact]
    public void Evaluate_オフラインのデータベースを検出する()
    {
        var snapshot = Healthy();
        snapshot.Databases[0].StateDesc = "OFFLINE";
        SqlHealthService.Evaluate(snapshot, Thresholds());

        Assert.Contains(snapshot.Findings, x => x.Contains("OFFLINE"));
    }

    [Fact]
    public void Evaluate_ログ使用率超過と自動圧縮を検出する()
    {
        var snapshot = Healthy();
        snapshot.Databases[0].LogUsedPct = 95m;
        snapshot.Databases[0].IsAutoShrink = true;
        SqlHealthService.Evaluate(snapshot, Thresholds());

        Assert.Contains(snapshot.Findings, x => x.Contains("ログ使用率"));
        Assert.Contains(snapshot.Findings, x => x.Contains("自動圧縮"));
        Assert.Equal(85, snapshot.HealthScore);
    }

    [Fact]
    public void Evaluate_複数の問題が重なると判定が下がる()
    {
        var snapshot = Healthy();
        snapshot.CpuUsagePct = 99m;
        snapshot.PageLifeExpectancy = 50;
        snapshot.BlockedSessions = 5;
        snapshot.MemoryGrantsPending = 3;
        SqlHealthService.Evaluate(snapshot, Thresholds());

        Assert.Equal(20, snapshot.HealthScore);
        Assert.Equal("critical", snapshot.HealthLevel);
        Assert.Equal(4, snapshot.Findings.Count);
    }

    [Fact]
    public void Evaluate_スコアは0未満にならない()
    {
        var snapshot = Healthy();
        snapshot.CpuUsagePct = 100m;
        snapshot.PageLifeExpectancy = 1;
        snapshot.BufferCacheHitRatio = 10m;
        snapshot.BlockedSessions = 10;
        snapshot.MemoryGrantsPending = 10;
        snapshot.Databases =
        [
            new SqlDatabaseStat { DatabaseName = "a", StateDesc = "OFFLINE", LogUsedPct = 99m, IsAutoShrink = true },
            new SqlDatabaseStat { DatabaseName = "b", StateDesc = "RECOVERING", LogUsedPct = 99m, IsAutoShrink = true },
        ];

        SqlHealthService.Evaluate(snapshot, Thresholds());

        Assert.Equal(0, snapshot.HealthScore);
        Assert.Equal("critical", snapshot.HealthLevel);
    }

    [Theory]
    [InlineData("good", "良好")]
    [InlineData("notice", "注意")]
    [InlineData("warn", "警告")]
    [InlineData("critical", "異常")]
    [InlineData("down", "接続不可")]
    public void HealthLevelDisplay_日本語表記を返す(string level, string expected)
        => Assert.Equal(expected, SqlHealthService.HealthLevelDisplay(level));

    [Fact]
    public void UptimeDisplay_日と時間で表示する()
    {
        Assert.Equal("-", new SqlHealthSnapshot().UptimeDisplay);
        Assert.Equal("2時間 30分", new SqlHealthSnapshot { UptimeMinutes = 150 }.UptimeDisplay);
        Assert.Equal("1日 1時間 1分", new SqlHealthSnapshot { UptimeMinutes = 1501 }.UptimeDisplay);
    }
}
