using System.Net.NetworkInformation;
using System.Text;
using LogMonitor.Core.Data;
using LogMonitor.Core.Models;
using LogMonitor.Core.Services;

namespace LogMonitor.Probe;

/// <summary>
/// 画面を開かずに ①端末スキャン ②速度測定・経路 ③SQL Server 診断 を実行する検証用ツール。
/// 画面からの実行と同じサービスを呼ぶため、ロジックの動作確認になる。
///
///   LogMonitor.Probe.exe [--subnet 192.168.1.0/24] [--ports 445,3389] [--trace www.example.com]
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        var config = AppConfig.Load();
        await using var services = new AppServices(config);

        if (!services.Database.TryConnect(out var message))
        {
            Console.Error.WriteLine("DB 接続に失敗: " + message);
            return 2;
        }

        Console.WriteLine("接続先: " + services.Database.DescribeTarget());

        var failed = 0;
        failed += await RunScanAsync(services, args) ? 0 : 1;
        failed += await RunSpeedAsync(services) ? 0 : 1;
        failed += await RunTraceAsync(services, args) ? 0 : 1;
        failed += RunSqlHealth(services) ? 0 : 1;

        return failed == 0 ? 0 : 1;
    }

    /* ---------------- ① 端末スキャン ---------------- */

    private static async Task<bool> RunScanAsync(AppServices services, string[] args)
    {
        try
        {
            var subnets = services.Scanner.GetLocalSubnets();
            var cidr = GetArgument(args, "--subnet") ?? subnets.FirstOrDefault()?.Cidr;

            if (string.IsNullOrWhiteSpace(cidr))
            {
                Console.WriteLine("① 端末スキャン: 対象サブネットが見つかりませんでした。");
                return false;
            }

            var options = services.BuildScanOptions(cidr);
            options.Ports = NetworkScanOptions.ParsePorts(GetArgument(args, "--ports") ?? "445,3389");
            options.ExecutedBy = "probe";

            var scan = await services.Scanner.ScanAsync(options);
            Console.WriteLine($"① 端末スキャン: {scan.SubnetCidr} → {scan.AliveCount} 台（未登録 {scan.NewHostCount} 台 / {scan.DurationMs} ms）");

            foreach (var host in scan.Hosts.Take(8))
            {
                Console.WriteLine($"    {host.IpAddress,-16} {host.MacAddress ?? "-",-18} {host.HostName ?? "-"}"
                                  + $" {(host.IsSelf ? "[自端末]" : host.IsKnown ? "[登録済]" : "[未登録]")}"
                                  + (string.IsNullOrEmpty(host.OpenPorts) ? string.Empty : $" ports={host.OpenPorts}"));
            }

            return scan.AliveCount > 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("① 端末スキャン: 失敗 － " + ex.Message);
            return false;
        }
    }

    /* ---------------- ② 速度測定 ---------------- */

    private static async Task<bool> RunSpeedAsync(AppServices services)
    {
        var ok = true;

        try
        {
            var nic = await services.SpeedTest.RunNicTestAsync(null, 1500);
            Console.WriteLine($"② NIC 実測: {nic.NicName} 受信 {nic.NicRxMbps:N3} Mbps / 送信 {nic.NicTxMbps:N3} Mbps（リンク {nic.LinkSpeedMbps:N0} Mbps）");
            ok &= nic.Status != "failed";
        }
        catch (Exception ex)
        {
            Console.WriteLine("② NIC 実測: 失敗 － " + ex.Message);
            ok = false;
        }

        try
        {
            var loopback = await services.SpeedTest.RunLoopbackTestAsync(32);
            Console.WriteLine($"② ループバック: {loopback.DownloadMbps:N1} Mbps（{loopback.Message}）");
            ok &= loopback.Status != "failed";
        }
        catch (Exception ex)
        {
            Console.WriteLine("② ループバック: 失敗 － " + ex.Message);
            ok = false;
        }

        try
        {
            var latency = await services.SpeedTest.RunLatencyTestAsync("127.0.0.1", 5, 500);
            Console.WriteLine($"② 遅延測定: 平均 {latency.LatencyAvgMs:N2} ms / ジッタ {latency.JitterMs:N2} ms / 損失 {latency.PacketLossPct:N0}%");
            ok &= latency.Status != "failed";
        }
        catch (Exception ex)
        {
            Console.WriteLine("② 遅延測定: 失敗 － " + ex.Message);
            ok = false;
        }

        // 受信スタブが動いていれば HTTP スループットも測る（動いていなければ省略）
        try
        {
            var download = services.Settings.GetString(SettingKeys.SpeedHttpDownloadUrl);
            var upload = services.Settings.GetString(SettingKeys.SpeedHttpUploadUrl);
            var http = await services.SpeedTest.RunHttpTestAsync(download, upload, 4);
            Console.WriteLine($"② HTTP スループット: 下り {http.DownloadMbps?.ToString("N1") ?? "-"} Mbps / 上り {http.UploadMbps?.ToString("N1") ?? "-"} Mbps（{http.Message}）");
        }
        catch (Exception ex)
        {
            Console.WriteLine("② HTTP スループット: 省略 － " + ex.Message);
        }

        return ok;
    }

    /* ---------------- ② 経路 ---------------- */

    private static async Task<bool> RunTraceAsync(AppServices services, string[] args)
    {
        // 既定ゲートウェイは必ず応答するため、外部が塞がれている環境でも経路表示を確認できる
        var target = GetArgument(args, "--trace") ?? FindGateway() ?? "127.0.0.1";

        try
        {
            var trace = await services.TraceRoute.TraceAsync(target, 15, 1500);
            Console.WriteLine($"② 経路表示: {trace.TargetHost}（{trace.ResolvedIp}）→ {trace.HopCount} ホップ / 到達={trace.Reached}");
            Console.WriteLine("    " + TraceRouteService.DescribePath(trace));

            foreach (var hop in trace.Hops)
            {
                Console.WriteLine($"    {hop.HopNo,2}: {hop.IpAddress ?? "*",-16} {NetworkUtil.ZoneDisplayName(hop.NetworkZone),-14} {hop.RttMs?.ToString() ?? "-"} ms  {hop.HostName ?? string.Empty}");
            }

            // 外部が遮断されていても、ホップが 1 つ以上取れていれば経路表示としては成立している
            return trace.Hops.Count > 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("② 経路表示: 失敗 － " + ex.Message);
            return false;
        }
    }

    private static string? FindGateway()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            foreach (var gateway in nic.GetIPProperties().GatewayAddresses)
            {
                if (gateway.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                    && !gateway.Address.Equals(System.Net.IPAddress.Any))
                {
                    return gateway.Address.ToString();
                }
            }
        }

        return null;
    }

    /* ---------------- ③ SQL Server 診断 ---------------- */

    private static bool RunSqlHealth(AppServices services)
    {
        try
        {
            var snapshot = services.SqlHealth.Check(services.SqlTargetConnectionString, services.BuildThresholds());

            Console.WriteLine($"③ SQL Server 診断: {snapshot.InstanceName} / {snapshot.Edition}");
            Console.WriteLine($"    健全性 {snapshot.HealthScore} 点（{SqlHealthService.HealthLevelDisplay(snapshot.HealthLevel)}）"
                              + $" 稼働 {snapshot.UptimeDisplay} / CPU {snapshot.CpuUsagePct?.ToString("N0") ?? "-"}%"
                              + $" / PLE {snapshot.PageLifeExpectancy?.ToString("N0") ?? "-"} 秒"
                              + $" / 接続 {snapshot.UserConnections?.ToString() ?? "-"}");
            Console.WriteLine($"    データベース {snapshot.Databases.Count} 件 / 待ち事象 {snapshot.Waits.Count} 件 / 高負荷クエリ {snapshot.TopQueries.Count} 件");

            foreach (var finding in snapshot.Findings)
            {
                Console.WriteLine("    所見: " + finding);
            }

            return snapshot.IsOnline;
        }
        catch (Exception ex)
        {
            Console.WriteLine("③ SQL Server 診断: 失敗 － " + ex.Message);
            return false;
        }
    }

    private static string? GetArgument(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }
}
