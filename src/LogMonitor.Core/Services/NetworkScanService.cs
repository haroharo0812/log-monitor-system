using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using LogMonitor.Core.Models;
using LogMonitor.Core.Repositories;

namespace LogMonitor.Core.Services;

/// <summary>スキャンの進捗。</summary>
public sealed record ScanProgress(int Done, int Total, string CurrentAddress, int FoundCount)
{
    public int Percent => Total <= 0 ? 0 : (int)(Done * 100L / Total);
}

/// <summary>
/// (1) 同一ネットワーク内の端末スキャン。
/// ICMP の一斉送信で生存確認し、ARP テーブルで MAC を補完する。
/// ICMP を止めている端末も ARP に載っていれば拾えるため、両方を突き合わせる。
/// </summary>
public sealed class NetworkScanService
{
    private readonly NetworkRepository _repository;

    public NetworkScanService(NetworkRepository repository) => _repository = repository;

    /// <summary>この端末が属するサブネット。</summary>
    public List<LocalSubnet> GetLocalSubnets() => NetworkUtil.GetLocalSubnets();

    public async Task<NetworkScan> ScanAsync(
        NetworkScanOptions options,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var addresses = NetworkUtil.ExpandHosts(options.SubnetCidr);
        var localAddresses = NetworkUtil.GetLocalAddresses();

        var scan = new NetworkScan
        {
            StartedAt = DateTime.Now,
            SubnetCidr = options.SubnetCidr,
            ScanMode = options.UseArpTable ? "ping+arp" : "ping",
            TotalAddresses = addresses.Count,
            ExecutedBy = options.ExecutedBy,
        };
        scan.ScanId = _repository.CreateScan(scan);

        try
        {
            var results = new System.Collections.Concurrent.ConcurrentDictionary<string, NetworkHost>();
            var done = 0;
            var semaphore = new SemaphoreSlim(Math.Max(1, options.Parallelism));

            var tasks = addresses.Select(async address =>
            {
                await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var host = await PingAsync(address, options.PingTimeoutMs, cancellationToken).ConfigureAwait(false);
                    if (host is not null)
                    {
                        results[host.IpAddress] = host;
                    }
                }
                finally
                {
                    semaphore.Release();
                    var current = Interlocked.Increment(ref done);
                    progress?.Report(new ScanProgress(current, addresses.Count, address.ToString(), results.Count));
                }
            });

            await Task.WhenAll(tasks).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            // ARP テーブルで MAC を補完し、ICMP に応答しない端末も拾う
            if (options.UseArpTable)
            {
                var arp = await ReadArpTableAsync(cancellationToken).ConfigureAwait(false);
                foreach (var (ip, mac) in arp)
                {
                    if (!IsInScope(ip, options.SubnetCidr))
                    {
                        continue;
                    }

                    if (results.TryGetValue(ip, out var existing))
                    {
                        existing.MacAddress = mac;
                    }
                    else
                    {
                        results[ip] = new NetworkHost
                        {
                            IpAddress = ip,
                            MacAddress = mac,
                            IsAlive = true,
                            DiscoveryMethod = "arp",
                        };
                    }
                }
            }

            var hosts = results.Values
                .OrderBy(x => IPAddress.TryParse(x.IpAddress, out var a) ? BitConverter.ToUInt32(a.GetAddressBytes().Reverse().ToArray(), 0) : 0u)
                .ToList();

            foreach (var host in hosts)
            {
                host.IsSelf = localAddresses.Contains(host.IpAddress);
            }

            await EnrichAsync(hosts, options, cancellationToken).ConfigureAwait(false);
            MatchKnownHosts(hosts);

            scan.Hosts = hosts;
            scan.AliveCount = hosts.Count;
            scan.NewHostCount = hosts.Count(x => x.IsUnregistered);
            scan.FinishedAt = DateTime.Now;
            scan.DurationMs = (int)stopwatch.ElapsedMilliseconds;
            scan.Status = "completed";
            scan.Message = $"{hosts.Count} 台を検出（未登録 {scan.NewHostCount} 台）";

            _repository.SaveHosts(scan.ScanId, hosts);
            _repository.CompleteScan(scan);
            return scan;
        }
        catch (OperationCanceledException)
        {
            scan.FinishedAt = DateTime.Now;
            scan.DurationMs = (int)stopwatch.ElapsedMilliseconds;
            scan.Status = "canceled";
            scan.Message = "利用者の操作により中断しました。";
            _repository.CompleteScan(scan);
            throw;
        }
        catch (Exception ex)
        {
            scan.FinishedAt = DateTime.Now;
            scan.DurationMs = (int)stopwatch.ElapsedMilliseconds;
            scan.Status = "failed";
            scan.Message = ex.Message;
            _repository.CompleteScan(scan);
            throw;
        }
    }

    private static bool IsInScope(string ip, string cidr)
    {
        if (!IPAddress.TryParse(ip, out var address)
            || !NetworkUtil.TryParseCidr(cidr, out var network, out var prefix))
        {
            return false;
        }

        return NetworkUtil.GetNetworkAddress(address, prefix).Equals(network);
    }

    private static async Task<NetworkHost?> PingAsync(IPAddress address, int timeoutMs, CancellationToken cancellationToken)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(address, timeoutMs).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            if (reply.Status != IPStatus.Success)
            {
                return null;
            }

            return new NetworkHost
            {
                IpAddress = address.ToString(),
                RttMs = (int)reply.RoundtripTime,
                IsAlive = true,
                DiscoveryMethod = "ping",
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (PingException)
        {
            return null;
        }
        catch (SocketException)
        {
            return null;
        }
    }

    /// <summary>逆引き DNS・ポート確認・ベンダ名の補完。</summary>
    private async Task EnrichAsync(List<NetworkHost> hosts, NetworkScanOptions options, CancellationToken cancellationToken)
    {
        var vendors = _repository.GetOuiVendors();

        foreach (var host in hosts)
        {
            var oui = NetworkUtil.GetOui(host.MacAddress);
            if (oui is not null && vendors.TryGetValue(oui, out var vendor))
            {
                host.VendorName = vendor;
            }
        }

        var semaphore = new SemaphoreSlim(Math.Max(1, options.Parallelism));
        var tasks = hosts.Select(async host =>
        {
            await semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (options.ResolveHostNames)
                {
                    host.HostName = await ResolveHostNameAsync(host.IpAddress).ConfigureAwait(false);
                }

                if (options.Ports.Count > 0)
                {
                    var open = await ScanPortsAsync(host.IpAddress, options.Ports, options.PortTimeoutMs, cancellationToken).ConfigureAwait(false);
                    host.OpenPorts = open.Count == 0 ? null : string.Join(',', open);
                }
            }
            finally
            {
                semaphore.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static async Task<string?> ResolveHostNameAsync(string ip)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            var entry = await Dns.GetHostEntryAsync(ip, cts.Token).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(entry.HostName) ? null : entry.HostName;
        }
        catch (Exception)
        {
            // 逆引きできない端末は珍しくないため、失敗は無視する
            return null;
        }
    }

    internal static async Task<List<int>> ScanPortsAsync(string ip, IEnumerable<int> ports, int timeoutMs, CancellationToken cancellationToken)
    {
        var open = new List<int>();
        foreach (var port in ports)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var client = new TcpClient();
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(timeoutMs);
                await client.ConnectAsync(ip, port, cts.Token).ConfigureAwait(false);
                if (client.Connected)
                {
                    open.Add(port);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // タイムアウト＝閉じている扱い
            }
            catch (SocketException)
            {
            }
        }

        return open;
    }

    /// <summary>既知端末マスタと突き合わせる。MAC 優先、無ければ IP で照合する。</summary>
    private void MatchKnownHosts(List<NetworkHost> hosts)
    {
        var known = _repository.GetKnownHosts();
        var byMac = new Dictionary<string, KnownHost>(StringComparer.OrdinalIgnoreCase);
        var byIp = new Dictionary<string, KnownHost>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in known)
        {
            var mac = NetworkRepository.NormalizeMac(item.MacAddress);
            if (mac is not null)
            {
                byMac[mac] = item;
            }

            if (!string.IsNullOrWhiteSpace(item.IpAddress))
            {
                byIp[item.IpAddress!] = item;
            }
        }

        foreach (var host in hosts)
        {
            var mac = NetworkRepository.NormalizeMac(host.MacAddress);
            KnownHost? match = null;

            if (mac is not null && byMac.TryGetValue(mac, out var byMacHit))
            {
                match = byMacHit;
            }
            else if (byIp.TryGetValue(host.IpAddress, out var byIpHit))
            {
                match = byIpHit;
            }

            if (match is not null)
            {
                host.IsKnown = true;
                host.KnownHostId = match.KnownHostId;
            }
        }
    }

    /// <summary>arp -a を実行して IP→MAC を得る。</summary>
    internal static async Task<Dictionary<string, string>> ReadArpTableAsync(CancellationToken cancellationToken)
    {
        try
        {
            var psi = new ProcessStartInfo("arp", "-a")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            using var process = Process.Start(psi);
            if (process is null)
            {
                return [];
            }

            var output = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return NetworkUtil.ParseArpTable(output);
        }
        catch (Exception)
        {
            // arp が使えない環境でもスキャン自体は継続する
            return [];
        }
    }
}
