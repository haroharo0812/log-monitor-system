using LogMonitor.Core.Data;
using LogMonitor.Core.Models;

namespace LogMonitor.Core.Repositories;

/// <summary>端末スキャン結果と既知端末マスタの読み書き。</summary>
public sealed class NetworkRepository
{
    private readonly SqlDatabase _db;

    public NetworkRepository(SqlDatabase db) => _db = db;

    /* ---------------- スキャン ---------------- */

    public int CreateScan(NetworkScan scan)
    {
        return _db.ExecuteScalar<int>(
            """
            INSERT INTO dbo.t_network_scan (started_at, subnet_cidr, scan_mode, total_addresses, executed_by, status)
            OUTPUT INSERTED.scan_id
            VALUES (@StartedAt, @SubnetCidr, @ScanMode, @TotalAddresses, @ExecutedBy, N'running');
            """,
            new
            {
                scan.StartedAt,
                scan.SubnetCidr,
                scan.ScanMode,
                scan.TotalAddresses,
                ExecutedBy = (object?)scan.ExecutedBy ?? DBNull.Value,
            });
    }

    public void CompleteScan(NetworkScan scan)
    {
        _db.Execute(
            """
            UPDATE dbo.t_network_scan
               SET finished_at = @FinishedAt,
                   alive_count = @AliveCount,
                   new_host_count = @NewHostCount,
                   duration_ms = @DurationMs,
                   status = @Status,
                   message = @Message
             WHERE scan_id = @ScanId;
            """,
            new
            {
                scan.ScanId,
                FinishedAt = scan.FinishedAt ?? DateTime.Now,
                scan.AliveCount,
                scan.NewHostCount,
                scan.DurationMs,
                scan.Status,
                Message = (object?)scan.Message ?? DBNull.Value,
            });
    }

    public void SaveHosts(int scanId, IEnumerable<NetworkHost> hosts)
    {
        _db.RunInTransaction((connection, transaction) =>
        {
            foreach (var host in hosts)
            {
                SqlDatabase.Execute(connection, transaction,
                    """
                    INSERT INTO dbo.t_network_host
                        (scan_id, ip_address, mac_address, host_name, vendor_name, rtt_ms, is_alive,
                         open_ports, discovery_method, is_known, known_host_id, is_self, detected_at)
                    VALUES
                        (@ScanId, @IpAddress, @MacAddress, @HostName, @VendorName, @RttMs, @IsAlive,
                         @OpenPorts, @DiscoveryMethod, @IsKnown, @KnownHostId, @IsSelf, @DetectedAt);
                    """,
                    new
                    {
                        ScanId = scanId,
                        host.IpAddress,
                        MacAddress = (object?)host.MacAddress ?? DBNull.Value,
                        HostName = (object?)host.HostName ?? DBNull.Value,
                        VendorName = (object?)host.VendorName ?? DBNull.Value,
                        RttMs = (object?)host.RttMs ?? DBNull.Value,
                        host.IsAlive,
                        OpenPorts = (object?)host.OpenPorts ?? DBNull.Value,
                        host.DiscoveryMethod,
                        host.IsKnown,
                        KnownHostId = (object?)host.KnownHostId ?? DBNull.Value,
                        host.IsSelf,
                        host.DetectedAt,
                    });
            }
        });
    }

    public List<NetworkScan> RecentScans(int maxRows = 50)
        => _db.Query(
            $"""
             SELECT TOP (@MaxRows) scan_id, started_at, finished_at, subnet_cidr, scan_mode, total_addresses,
                    alive_count, new_host_count, duration_ms, executed_by, status, message
               FROM dbo.t_network_scan
              ORDER BY started_at DESC;
             """,
            MapScan,
            new { MaxRows = maxRows });

    public NetworkScan? GetScan(int scanId)
    {
        var scan = _db.QuerySingle(
            """
            SELECT scan_id, started_at, finished_at, subnet_cidr, scan_mode, total_addresses,
                   alive_count, new_host_count, duration_ms, executed_by, status, message
              FROM dbo.t_network_scan WHERE scan_id = @ScanId;
            """,
            MapScan,
            new { ScanId = scanId });

        if (scan is not null)
        {
            scan.Hosts = GetHosts(scanId);
        }

        return scan;
    }

    public NetworkScan? GetLatestScan()
    {
        var id = _db.ExecuteScalar<int?>("SELECT MAX(scan_id) FROM dbo.t_network_scan WHERE status = N'completed';");
        return id is null or 0 ? null : GetScan(id.Value);
    }

    public List<NetworkHost> GetHosts(int scanId)
        => _db.Query(
            """
            SELECT host_id, scan_id, ip_address, mac_address, host_name, vendor_name, rtt_ms, is_alive,
                   open_ports, discovery_method, is_known, known_host_id, is_self, detected_at
              FROM dbo.t_network_host
             WHERE scan_id = @ScanId
             ORDER BY LEN(ip_address), ip_address;
            """,
            r => new NetworkHost
            {
                HostId = r.GetInt("host_id"),
                ScanId = r.GetInt("scan_id"),
                IpAddress = r.GetString("ip_address"),
                MacAddress = r.GetNullableString("mac_address"),
                HostName = r.GetNullableString("host_name"),
                VendorName = r.GetNullableString("vendor_name"),
                RttMs = r.GetNullableInt("rtt_ms"),
                IsAlive = r.GetBool("is_alive"),
                OpenPorts = r.GetNullableString("open_ports"),
                DiscoveryMethod = r.GetString("discovery_method"),
                IsKnown = r.GetBool("is_known"),
                KnownHostId = r.GetNullableInt("known_host_id"),
                IsSelf = r.GetBool("is_self"),
                DetectedAt = r.GetDateTime("detected_at"),
            },
            new { ScanId = scanId });

    private static NetworkScan MapScan(Microsoft.Data.SqlClient.SqlDataReader r) => new()
    {
        ScanId = r.GetInt("scan_id"),
        StartedAt = r.GetDateTime("started_at"),
        FinishedAt = r.GetNullableDateTime("finished_at"),
        SubnetCidr = r.GetString("subnet_cidr"),
        ScanMode = r.GetString("scan_mode"),
        TotalAddresses = r.GetInt("total_addresses"),
        AliveCount = r.GetInt("alive_count"),
        NewHostCount = r.GetInt("new_host_count"),
        DurationMs = r.GetInt("duration_ms"),
        ExecutedBy = r.GetNullableString("executed_by"),
        Status = r.GetString("status"),
        Message = r.GetNullableString("message"),
    };

    /* ---------------- 既知端末 ---------------- */

    public List<KnownHost> GetKnownHosts()
        => _db.Query(
            """
            SELECT known_host_id, mac_address, ip_address, host_label, owner_name, device_type,
                   is_approved, note, created_at, updated_at
              FROM dbo.m_known_host
             ORDER BY host_label;
            """,
            r => new KnownHost
            {
                KnownHostId = r.GetInt("known_host_id"),
                MacAddress = r.GetNullableString("mac_address"),
                IpAddress = r.GetNullableString("ip_address"),
                HostLabel = r.GetString("host_label"),
                OwnerName = r.GetNullableString("owner_name"),
                DeviceType = r.GetString("device_type"),
                IsApproved = r.GetBool("is_approved"),
                Note = r.GetNullableString("note"),
                CreatedAt = r.GetDateTime("created_at"),
                UpdatedAt = r.GetDateTime("updated_at"),
            });

    public int SaveKnownHost(KnownHost host)
    {
        if (host.KnownHostId > 0)
        {
            _db.Execute(
                """
                UPDATE dbo.m_known_host
                   SET mac_address = @MacAddress, ip_address = @IpAddress, host_label = @HostLabel,
                       owner_name = @OwnerName, device_type = @DeviceType, is_approved = @IsApproved,
                       note = @Note, updated_at = SYSDATETIME()
                 WHERE known_host_id = @KnownHostId;
                """,
                new
                {
                    host.KnownHostId,
                    MacAddress = (object?)NormalizeMac(host.MacAddress) ?? DBNull.Value,
                    IpAddress = (object?)host.IpAddress ?? DBNull.Value,
                    host.HostLabel,
                    OwnerName = (object?)host.OwnerName ?? DBNull.Value,
                    host.DeviceType,
                    host.IsApproved,
                    Note = (object?)host.Note ?? DBNull.Value,
                });
            return host.KnownHostId;
        }

        return _db.ExecuteScalar<int>(
            """
            INSERT INTO dbo.m_known_host (mac_address, ip_address, host_label, owner_name, device_type, is_approved, note)
            OUTPUT INSERTED.known_host_id
            VALUES (@MacAddress, @IpAddress, @HostLabel, @OwnerName, @DeviceType, @IsApproved, @Note);
            """,
            new
            {
                MacAddress = (object?)NormalizeMac(host.MacAddress) ?? DBNull.Value,
                IpAddress = (object?)host.IpAddress ?? DBNull.Value,
                host.HostLabel,
                OwnerName = (object?)host.OwnerName ?? DBNull.Value,
                host.DeviceType,
                host.IsApproved,
                Note = (object?)host.Note ?? DBNull.Value,
            });
    }

    public void DeleteKnownHost(int knownHostId)
    {
        _db.Execute("UPDATE dbo.t_network_host SET known_host_id = NULL, is_known = 0 WHERE known_host_id = @Id;", new { Id = knownHostId });
        _db.Execute("DELETE FROM dbo.m_known_host WHERE known_host_id = @Id;", new { Id = knownHostId });
    }

    public Dictionary<string, string> GetOuiVendors()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in _db.Query("SELECT oui, vendor_name FROM dbo.m_oui_vendor;",
                     r => (Oui: r.GetString("oui"), Vendor: r.GetString("vendor_name"))))
        {
            map[row.Oui] = row.Vendor;
        }

        return map;
    }

    internal static string? NormalizeMac(string? mac)
    {
        if (string.IsNullOrWhiteSpace(mac))
        {
            return null;
        }

        var hex = new string(mac.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length != 12)
        {
            return mac.Trim().ToUpperInvariant();
        }

        return string.Join('-', Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
    }
}
