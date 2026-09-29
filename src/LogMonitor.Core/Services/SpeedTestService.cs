using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using LogMonitor.Core.Models;
using LogMonitor.Core.Repositories;

namespace LogMonitor.Core.Services;

/// <summary>
/// (2) ネットワーク送受信速度の測定。
/// 外部へ出られない環境でも検証できるよう、次の 4 方式を用意している。
///   nic      … NIC のバイトカウンタ差分から実効の送受信量を出す（外部通信不要）
///   loopback … 自端末内の TCP で装置としての上限スループットを測る（外部通信不要）
///   http     … 指定 URL への下り／上りスループット（社内の検証用サーバーでも可）
///   latency  … ICMP による遅延・ジッタ・パケット損失
/// </summary>
public sealed class SpeedTestService
{
    private readonly DiagnosticsRepository _repository;

    public SpeedTestService(DiagnosticsRepository repository) => _repository = repository;

    /* ---------------- NIC 実測 ---------------- */

    /// <summary>NIC のカウンタを 2 回読み、差分から送受信速度を求める。</summary>
    public static async Task<NicThroughput?> MeasureNicAsync(string? interfaceName, int sampleMs, CancellationToken cancellationToken = default)
    {
        var nic = FindInterface(interfaceName);
        if (nic is null)
        {
            return null;
        }

        var before = nic.GetIPv4Statistics();
        var stopwatch = Stopwatch.StartNew();
        await Task.Delay(Math.Max(200, sampleMs), cancellationToken).ConfigureAwait(false);
        var after = nic.GetIPv4Statistics();
        stopwatch.Stop();

        var seconds = Math.Max(0.001, stopwatch.Elapsed.TotalSeconds);
        var rx = BytesToMbps(after.BytesReceived - before.BytesReceived, seconds);
        var tx = BytesToMbps(after.BytesSent - before.BytesSent, seconds);
        var linkSpeed = nic.Speed > 0 ? nic.Speed / 1_000_000 : 0;

        return new NicThroughput(nic.Name, rx, tx, linkSpeed, after.BytesReceived, after.BytesSent);
    }

    public async Task<SpeedTestResult> RunNicTestAsync(string? interfaceName, int sampleMs, CancellationToken cancellationToken = default)
    {
        var result = new SpeedTestResult
        {
            TestMode = SpeedTestMode.Nic,
            TargetLabel = "NIC 実効スループット",
        };

        var throughput = await MeasureNicAsync(interfaceName, sampleMs, cancellationToken).ConfigureAwait(false);
        if (throughput is null)
        {
            result.Status = "failed";
            result.Message = "有効なネットワークアダプターが見つかりませんでした。";
        }
        else
        {
            result.NicName = throughput.InterfaceName;
            result.NicRxMbps = throughput.RxMbps;
            result.NicTxMbps = throughput.TxMbps;
            result.DownloadMbps = throughput.RxMbps;
            result.UploadMbps = throughput.TxMbps;
            result.LinkSpeedMbps = throughput.LinkSpeedMbps;
            result.TargetHost = throughput.InterfaceName;
            result.Message = throughput.UtilizationPct is { } pct
                ? $"リンク速度 {throughput.LinkSpeedMbps:N0} Mbps に対する使用率 {pct:N2}%"
                : "リンク速度が取得できませんでした。";
        }

        _repository.SaveSpeedTest(result);
        return result;
    }

    private static NetworkInterface? FindInterface(string? interfaceName)
    {
        var candidates = NetworkInterface.GetAllNetworkInterfaces()
            .Where(x => x.OperationalStatus == OperationalStatus.Up
                        && x.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .ToList();

        if (!string.IsNullOrWhiteSpace(interfaceName))
        {
            var named = candidates.FirstOrDefault(x => string.Equals(x.Name, interfaceName, StringComparison.OrdinalIgnoreCase));
            if (named is not null)
            {
                return named;
            }
        }

        // 既定ゲートウェイを持つアダプターを優先する
        return candidates.FirstOrDefault(x => x.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
               ?? candidates.FirstOrDefault();
    }

    /* ---------------- ループバック ---------------- */

    /// <summary>
    /// 自端末内で TCP サーバーを立てて一定量を転送し、スループットを測る。
    /// 外部通信なしで「測定処理そのもの」を検証できるようにするための方式。
    /// </summary>
    public async Task<SpeedTestResult> RunLoopbackTestAsync(int megabytes = 64, CancellationToken cancellationToken = default)
    {
        var result = new SpeedTestResult
        {
            TestMode = SpeedTestMode.Loopback,
            TargetLabel = "ループバック スループット",
            TargetHost = "127.0.0.1",
        };

        try
        {
            var bytes = Math.Max(1, megabytes) * 1024L * 1024L;
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;

            var serverTask = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                using var stream = client.GetStream();
                var buffer = new byte[64 * 1024];
                long sent = 0;
                while (sent < bytes)
                {
                    var chunk = (int)Math.Min(buffer.Length, bytes - sent);
                    await stream.WriteAsync(buffer.AsMemory(0, chunk), cancellationToken).ConfigureAwait(false);
                    sent += chunk;
                }

                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }, cancellationToken);

            var stopwatch = Stopwatch.StartNew();
            using (var client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Loopback, port, cancellationToken).ConfigureAwait(false);
                using var stream = client.GetStream();
                var buffer = new byte[64 * 1024];
                long received = 0;
                while (received < bytes)
                {
                    var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        break;
                    }

                    received += read;
                }

                stopwatch.Stop();
                result.TransferredMb = Math.Round(received / 1024m / 1024m, 3);
                result.DownloadMbps = BytesToMbps(received, stopwatch.Elapsed.TotalSeconds);
                result.UploadMbps = result.DownloadMbps;
            }

            await serverTask.ConfigureAwait(false);
            listener.Stop();

            result.Message = $"{result.TransferredMb:N0} MB を {stopwatch.Elapsed.TotalSeconds:N2} 秒で転送";
        }
        catch (Exception ex)
        {
            result.Status = "failed";
            result.Message = ex.Message;
        }

        _repository.SaveSpeedTest(result);
        return result;
    }

    /* ---------------- HTTP ---------------- */

    /// <summary>指定 URL からのダウンロード／アップロードでスループットを測る。</summary>
    public async Task<SpeedTestResult> RunHttpTestAsync(string? downloadUrl, string? uploadUrl, int uploadMegabytes = 8, CancellationToken cancellationToken = default)
    {
        var result = new SpeedTestResult
        {
            TestMode = SpeedTestMode.Http,
            TargetLabel = "HTTP スループット",
            TargetHost = downloadUrl ?? uploadUrl,
        };

        var messages = new List<string>();
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };

        if (!string.IsNullOrWhiteSpace(downloadUrl))
        {
            try
            {
                var stopwatch = Stopwatch.StartNew();
                using var response = await http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                var buffer = new byte[64 * 1024];
                long total = 0;
                int read;
                while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    total += read;
                }

                stopwatch.Stop();
                result.DownloadMbps = BytesToMbps(total, stopwatch.Elapsed.TotalSeconds);
                result.TransferredMb = Math.Round(total / 1024m / 1024m, 3);
                messages.Add($"下り {total / 1024 / 1024:N0} MB");
            }
            catch (Exception ex)
            {
                result.Status = "partial";
                messages.Add("下り測定に失敗: " + ex.Message);
            }
        }

        if (!string.IsNullOrWhiteSpace(uploadUrl))
        {
            try
            {
                var payload = new byte[Math.Max(1, uploadMegabytes) * 1024 * 1024];
                Random.Shared.NextBytes(payload);
                var stopwatch = Stopwatch.StartNew();
                using var content = new ByteArrayContent(payload);
                using var response = await http.PostAsync(uploadUrl, content, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                stopwatch.Stop();
                result.UploadMbps = BytesToMbps(payload.LongLength, stopwatch.Elapsed.TotalSeconds);
                messages.Add($"上り {payload.LongLength / 1024 / 1024:N0} MB");
            }
            catch (Exception ex)
            {
                result.Status = "partial";
                messages.Add("上り測定に失敗: " + ex.Message);
            }
        }

        if (result.DownloadMbps is null && result.UploadMbps is null)
        {
            result.Status = "failed";
        }

        result.Message = string.Join(" / ", messages);
        _repository.SaveSpeedTest(result);
        return result;
    }

    /* ---------------- 遅延 ---------------- */

    /// <summary>ICMP を連続送信して遅延・ジッタ・損失率を求める。</summary>
    public async Task<SpeedTestResult> RunLatencyTestAsync(string target, int count = 10, int timeoutMs = 1000, CancellationToken cancellationToken = default)
    {
        var result = new SpeedTestResult
        {
            TestMode = SpeedTestMode.Latency,
            TargetLabel = "遅延・ジッタ・損失",
            TargetHost = target,
        };

        var measurement = await MeasureLatencyAsync(target, count, timeoutMs, cancellationToken).ConfigureAwait(false);
        result.LatencyAvgMs = measurement.AverageMs;
        result.LatencyMinMs = measurement.MinMs;
        result.LatencyMaxMs = measurement.MaxMs;
        result.JitterMs = measurement.JitterMs;
        result.PacketLossPct = measurement.LossPct;
        result.Status = measurement.SuccessCount == 0 ? "failed" : "ok";
        result.Message = measurement.SuccessCount == 0
            ? "応答がありませんでした（ICMP が遮断されている可能性があります）。"
            : $"{measurement.SuccessCount}/{count} 応答";

        _repository.SaveSpeedTest(result);
        return result;
    }

    public sealed record LatencyMeasurement(int SuccessCount, int TotalCount, decimal? AverageMs, decimal? MinMs, decimal? MaxMs, decimal? JitterMs, decimal LossPct);

    public static async Task<LatencyMeasurement> MeasureLatencyAsync(string target, int count, int timeoutMs, CancellationToken cancellationToken = default)
    {
        var samples = new List<long>();
        using var ping = new Ping();

        for (var i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var reply = await ping.SendPingAsync(target, timeoutMs).ConfigureAwait(false);
                if (reply.Status == IPStatus.Success)
                {
                    samples.Add(reply.RoundtripTime);
                }
            }
            catch (PingException)
            {
                // 名前解決できない／到達不能は損失として扱う
            }

            if (i < count - 1)
            {
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
        }

        return Summarize(samples, count);
    }

    /// <summary>測定値の集計（単体試験できるよう分離）。</summary>
    internal static LatencyMeasurement Summarize(IReadOnlyList<long> samples, int totalCount)
    {
        var loss = totalCount <= 0 ? 0m : Math.Round((totalCount - samples.Count) * 100m / totalCount, 2);
        if (samples.Count == 0)
        {
            return new LatencyMeasurement(0, totalCount, null, null, null, null, loss);
        }

        var average = Math.Round((decimal)samples.Average(), 3);
        var min = (decimal)samples.Min();
        var max = (decimal)samples.Max();

        // ジッタは連続する測定値の差の平均（RFC 3550 の考え方を簡略化）
        decimal jitter = 0m;
        if (samples.Count > 1)
        {
            long sum = 0;
            for (var i = 1; i < samples.Count; i++)
            {
                sum += Math.Abs(samples[i] - samples[i - 1]);
            }

            jitter = Math.Round((decimal)sum / (samples.Count - 1), 3);
        }

        return new LatencyMeasurement(samples.Count, totalCount, average, min, max, jitter, loss);
    }

    /* ---------------- 共通 ---------------- */

    /// <summary>バイト数と所要秒数から Mbps を求める。</summary>
    internal static decimal BytesToMbps(long bytes, double seconds)
    {
        if (seconds <= 0 || bytes <= 0)
        {
            return 0m;
        }

        return Math.Round((decimal)(bytes * 8d / seconds / 1_000_000d), 3);
    }

    public List<SpeedTestResult> RecentResults(int maxRows = 100) => _repository.RecentSpeedTests(maxRows);
}
