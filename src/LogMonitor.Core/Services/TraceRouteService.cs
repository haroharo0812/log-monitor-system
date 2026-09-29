using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using LogMonitor.Core.Models;
using LogMonitor.Core.Repositories;

namespace LogMonitor.Core.Services;

/// <summary>
/// (2) 外部通信経路の表示。
/// ICMP の TTL を 1 ずつ増やして応答元を集める、いわゆる traceroute。
/// 経路上の各ホップを「社内 / ISP / インターネット」に分類して、
/// どこから外に出ているかを画面で示せるようにする。
/// </summary>
public sealed class TraceRouteService
{
    private readonly DiagnosticsRepository _repository;

    public TraceRouteService(DiagnosticsRepository repository) => _repository = repository;

    public async Task<TraceRouteResult> TraceAsync(
        string target,
        int maxHops = 30,
        int timeoutMs = 2000,
        bool resolveNames = true,
        IProgress<TraceHop>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var result = new TraceRouteResult
        {
            TargetHost = target,
            MeasuredAt = DateTime.Now,
        };

        var stopwatch = Stopwatch.StartNew();

        try
        {
            var destination = await ResolveAsync(target, cancellationToken).ConfigureAwait(false);
            if (destination is null)
            {
                result.Status = "failed";
                result.Message = $"宛先 {target} の名前解決に失敗しました。";
                result.TotalMs = (int)stopwatch.ElapsedMilliseconds;
                _repository.SaveTrace(result);
                return result;
            }

            result.ResolvedIp = destination.ToString();

            using var ping = new Ping();
            var buffer = new byte[32];

            for (var ttl = 1; ttl <= maxHops; ttl++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var hop = new TraceHop { HopNo = ttl };
                try
                {
                    var options = new PingOptions(ttl, true);
                    var reply = await ping.SendPingAsync(destination, timeoutMs, buffer, options).ConfigureAwait(false);

                    switch (reply.Status)
                    {
                        case IPStatus.Success:
                        case IPStatus.TtlExpired:
                            hop.IpAddress = reply.Address?.ToString();
                            hop.RttMs = (int)reply.RoundtripTime;
                            hop.Status = reply.Status == IPStatus.Success ? "reached" : "ok";
                            break;
                        case IPStatus.TimedOut:
                            hop.Status = "timeout";
                            break;
                        default:
                            hop.IpAddress = reply.Address?.ToString();
                            hop.Status = reply.Status.ToString();
                            break;
                    }

                    hop.NetworkZone = NetworkUtil.ClassifyZone(hop.IpAddress);

                    if (resolveNames && !string.IsNullOrWhiteSpace(hop.IpAddress))
                    {
                        hop.HostName = await ResolveNameAsync(hop.IpAddress!).ConfigureAwait(false);
                    }

                    result.Hops.Add(hop);
                    progress?.Report(hop);

                    if (reply.Status == IPStatus.Success)
                    {
                        result.Reached = true;
                        break;
                    }
                }
                catch (PingException ex)
                {
                    hop.Status = "error";
                    hop.NetworkZone = "unknown";
                    result.Hops.Add(hop);
                    progress?.Report(hop);
                    result.Message = ex.Message;
                    break;
                }
            }

            stopwatch.Stop();
            result.HopCount = result.Hops.Count;
            result.TotalMs = (int)stopwatch.ElapsedMilliseconds;
            result.Status = result.Reached ? "ok" : "incomplete";
            result.Message ??= result.Reached
                ? $"{result.HopCount} ホップで到達"
                : $"{maxHops} ホップ以内に到達しませんでした。";
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            result.HopCount = result.Hops.Count;
            result.TotalMs = (int)stopwatch.ElapsedMilliseconds;
            result.Status = "canceled";
            result.Message = "利用者の操作により中断しました。";
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            result.HopCount = result.Hops.Count;
            result.TotalMs = (int)stopwatch.ElapsedMilliseconds;
            result.Status = "failed";
            result.Message = ex.Message;
        }

        _repository.SaveTrace(result);
        return result;
    }

    private static async Task<IPAddress?> ResolveAsync(string target, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(target, out var parsed))
        {
            return parsed;
        }

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(target, cancellationToken).ConfigureAwait(false);
            return addresses.FirstOrDefault(x => x.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                   ?? addresses.FirstOrDefault();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<string?> ResolveNameAsync(string ip)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var entry = await Dns.GetHostEntryAsync(ip, cts.Token).ConfigureAwait(false);
            return string.Equals(entry.HostName, ip, StringComparison.Ordinal) ? null : entry.HostName;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>経路を「社内 → 境界 → インターネット」の 1 行説明にまとめる。</summary>
    public static string DescribePath(TraceRouteResult trace)
    {
        if (trace.Hops.Count == 0)
        {
            return "経路情報がありません。";
        }

        var privateHops = trace.Hops.Count(x => x.NetworkZone is "private" or "local");
        var publicHops = trace.Hops.Count(x => x.NetworkZone == "public");
        var egress = trace.EgressHopNo;

        var egressText = egress > 0
            ? $"{egress} ホップ目でインターネットへ出ています"
            : "インターネットへ出る地点は特定できませんでした";

        return $"社内側 {privateHops} ホップ／外部側 {publicHops} ホップ。{egressText}。";
    }

    public List<TraceRouteResult> RecentTraces(int maxRows = 50) => _repository.RecentTraces(maxRows);

    public List<TraceHop> GetHops(int traceId) => _repository.GetHops(traceId);
}
