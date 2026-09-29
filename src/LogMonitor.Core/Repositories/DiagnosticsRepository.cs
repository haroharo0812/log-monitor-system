using LogMonitor.Core.Data;
using LogMonitor.Core.Models;
using Microsoft.Data.SqlClient;

namespace LogMonitor.Core.Repositories;

/// <summary>速度測定・経路・SQL Server 診断の履歴を保存する。</summary>
public sealed class DiagnosticsRepository
{
    private readonly SqlDatabase _db;

    public DiagnosticsRepository(SqlDatabase db) => _db = db;

    /* ---------------- 速度測定 ---------------- */

    public int SaveSpeedTest(SpeedTestResult result)
    {
        result.TestId = _db.ExecuteScalar<int>(
            """
            INSERT INTO dbo.t_speed_test
                (measured_at, test_mode, target_label, target_host, download_mbps, upload_mbps, transferred_mb,
                 latency_avg_ms, latency_min_ms, latency_max_ms, jitter_ms, packet_loss_pct,
                 nic_name, nic_rx_mbps, nic_tx_mbps, link_speed_mbps, status, message)
            OUTPUT INSERTED.test_id
            VALUES
                (@MeasuredAt, @TestMode, @TargetLabel, @TargetHost, @DownloadMbps, @UploadMbps, @TransferredMb,
                 @LatencyAvgMs, @LatencyMinMs, @LatencyMaxMs, @JitterMs, @PacketLossPct,
                 @NicName, @NicRxMbps, @NicTxMbps, @LinkSpeedMbps, @Status, @Message);
            """,
            new
            {
                result.MeasuredAt,
                result.TestMode,
                result.TargetLabel,
                TargetHost = (object?)result.TargetHost ?? DBNull.Value,
                DownloadMbps = (object?)result.DownloadMbps ?? DBNull.Value,
                UploadMbps = (object?)result.UploadMbps ?? DBNull.Value,
                TransferredMb = (object?)result.TransferredMb ?? DBNull.Value,
                LatencyAvgMs = (object?)result.LatencyAvgMs ?? DBNull.Value,
                LatencyMinMs = (object?)result.LatencyMinMs ?? DBNull.Value,
                LatencyMaxMs = (object?)result.LatencyMaxMs ?? DBNull.Value,
                JitterMs = (object?)result.JitterMs ?? DBNull.Value,
                PacketLossPct = (object?)result.PacketLossPct ?? DBNull.Value,
                NicName = (object?)result.NicName ?? DBNull.Value,
                NicRxMbps = (object?)result.NicRxMbps ?? DBNull.Value,
                NicTxMbps = (object?)result.NicTxMbps ?? DBNull.Value,
                LinkSpeedMbps = (object?)result.LinkSpeedMbps ?? DBNull.Value,
                result.Status,
                Message = (object?)result.Message ?? DBNull.Value,
            });
        return result.TestId;
    }

    public List<SpeedTestResult> RecentSpeedTests(int maxRows = 100)
        => _db.Query(
            """
            SELECT TOP (@MaxRows) test_id, measured_at, test_mode, target_label, target_host, download_mbps,
                   upload_mbps, transferred_mb, latency_avg_ms, latency_min_ms, latency_max_ms, jitter_ms,
                   packet_loss_pct, nic_name, nic_rx_mbps, nic_tx_mbps, link_speed_mbps, status, message
              FROM dbo.t_speed_test ORDER BY test_id DESC;
            """,
            r => new SpeedTestResult
            {
                TestId = r.GetInt("test_id"),
                MeasuredAt = r.GetDateTime("measured_at"),
                TestMode = r.GetString("test_mode"),
                TargetLabel = r.GetString("target_label"),
                TargetHost = r.GetNullableString("target_host"),
                DownloadMbps = r.GetNullableDecimal("download_mbps"),
                UploadMbps = r.GetNullableDecimal("upload_mbps"),
                TransferredMb = r.GetNullableDecimal("transferred_mb"),
                LatencyAvgMs = r.GetNullableDecimal("latency_avg_ms"),
                LatencyMinMs = r.GetNullableDecimal("latency_min_ms"),
                LatencyMaxMs = r.GetNullableDecimal("latency_max_ms"),
                JitterMs = r.GetNullableDecimal("jitter_ms"),
                PacketLossPct = r.GetNullableDecimal("packet_loss_pct"),
                NicName = r.GetNullableString("nic_name"),
                NicRxMbps = r.GetNullableDecimal("nic_rx_mbps"),
                NicTxMbps = r.GetNullableDecimal("nic_tx_mbps"),
                LinkSpeedMbps = r.GetNullableLong("link_speed_mbps"),
                Status = r.GetString("status"),
                Message = r.GetNullableString("message"),
            },
            new { MaxRows = maxRows });

    /* ---------------- 経路 ---------------- */

    public int SaveTrace(TraceRouteResult trace)
    {
        trace.TraceId = _db.ExecuteScalar<int>(
            """
            INSERT INTO dbo.t_trace_route (measured_at, target_host, resolved_ip, hop_count, reached, total_ms, status, message)
            OUTPUT INSERTED.trace_id
            VALUES (@MeasuredAt, @TargetHost, @ResolvedIp, @HopCount, @Reached, @TotalMs, @Status, @Message);
            """,
            new
            {
                trace.MeasuredAt,
                trace.TargetHost,
                ResolvedIp = (object?)trace.ResolvedIp ?? DBNull.Value,
                trace.HopCount,
                trace.Reached,
                trace.TotalMs,
                trace.Status,
                Message = (object?)trace.Message ?? DBNull.Value,
            });

        _db.RunInTransaction((connection, transaction) =>
        {
            foreach (var hop in trace.Hops)
            {
                SqlDatabase.Execute(connection, transaction,
                    """
                    INSERT INTO dbo.t_trace_hop (trace_id, hop_no, ip_address, host_name, rtt_ms, status, network_zone)
                    VALUES (@TraceId, @HopNo, @IpAddress, @HostName, @RttMs, @Status, @NetworkZone);
                    """,
                    new
                    {
                        TraceId = trace.TraceId,
                        hop.HopNo,
                        IpAddress = (object?)hop.IpAddress ?? DBNull.Value,
                        HostName = (object?)hop.HostName ?? DBNull.Value,
                        RttMs = (object?)hop.RttMs ?? DBNull.Value,
                        hop.Status,
                        hop.NetworkZone,
                    });
            }
        });

        return trace.TraceId;
    }

    public List<TraceRouteResult> RecentTraces(int maxRows = 50)
        => _db.Query(
            """
            SELECT TOP (@MaxRows) trace_id, measured_at, target_host, resolved_ip, hop_count, reached, total_ms, status, message
              FROM dbo.t_trace_route ORDER BY trace_id DESC;
            """,
            r => new TraceRouteResult
            {
                TraceId = r.GetInt("trace_id"),
                MeasuredAt = r.GetDateTime("measured_at"),
                TargetHost = r.GetString("target_host"),
                ResolvedIp = r.GetNullableString("resolved_ip"),
                HopCount = r.GetInt("hop_count"),
                Reached = r.GetBool("reached"),
                TotalMs = r.GetInt("total_ms"),
                Status = r.GetString("status"),
                Message = r.GetNullableString("message"),
            },
            new { MaxRows = maxRows });

    public List<TraceHop> GetHops(int traceId)
        => _db.Query(
            """
            SELECT hop_id, trace_id, hop_no, ip_address, host_name, rtt_ms, status, network_zone
              FROM dbo.t_trace_hop WHERE trace_id = @TraceId ORDER BY hop_no;
            """,
            r => new TraceHop
            {
                HopId = r.GetInt("hop_id"),
                TraceId = r.GetInt("trace_id"),
                HopNo = r.GetInt("hop_no"),
                IpAddress = r.GetNullableString("ip_address"),
                HostName = r.GetNullableString("host_name"),
                RttMs = r.GetNullableInt("rtt_ms"),
                Status = r.GetString("status"),
                NetworkZone = r.GetString("network_zone"),
            },
            new { TraceId = traceId });

    /* ---------------- SQL Server 診断 ---------------- */

    public int SaveHealth(SqlHealthSnapshot snapshot)
    {
        snapshot.CheckId = _db.ExecuteScalar<int>(
            """
            INSERT INTO dbo.t_sql_health
                (measured_at, instance_name, product_version, edition, is_online, uptime_minutes, cpu_usage_pct,
                 page_life_expectancy, buffer_cache_hit_ratio, batch_requests_per_sec, user_connections,
                 active_requests, blocked_sessions, longest_blocking_sec, deadlock_count, total_data_size_mb,
                 tempdb_used_mb, memory_grants_pending, health_score, health_level, message)
            OUTPUT INSERTED.check_id
            VALUES
                (@MeasuredAt, @InstanceName, @ProductVersion, @Edition, @IsOnline, @UptimeMinutes, @CpuUsagePct,
                 @PageLifeExpectancy, @BufferCacheHitRatio, @BatchRequestsPerSec, @UserConnections,
                 @ActiveRequests, @BlockedSessions, @LongestBlockingSec, @DeadlockCount, @TotalDataSizeMb,
                 @TempdbUsedMb, @MemoryGrantsPending, @HealthScore, @HealthLevel, @Message);
            """,
            new
            {
                snapshot.MeasuredAt,
                snapshot.InstanceName,
                ProductVersion = (object?)snapshot.ProductVersion ?? DBNull.Value,
                Edition = (object?)snapshot.Edition ?? DBNull.Value,
                snapshot.IsOnline,
                UptimeMinutes = (object?)snapshot.UptimeMinutes ?? DBNull.Value,
                CpuUsagePct = (object?)snapshot.CpuUsagePct ?? DBNull.Value,
                PageLifeExpectancy = (object?)snapshot.PageLifeExpectancy ?? DBNull.Value,
                BufferCacheHitRatio = (object?)snapshot.BufferCacheHitRatio ?? DBNull.Value,
                BatchRequestsPerSec = (object?)snapshot.BatchRequestsPerSec ?? DBNull.Value,
                UserConnections = (object?)snapshot.UserConnections ?? DBNull.Value,
                ActiveRequests = (object?)snapshot.ActiveRequests ?? DBNull.Value,
                BlockedSessions = (object?)snapshot.BlockedSessions ?? DBNull.Value,
                LongestBlockingSec = (object?)snapshot.LongestBlockingSec ?? DBNull.Value,
                DeadlockCount = (object?)snapshot.DeadlockCount ?? DBNull.Value,
                TotalDataSizeMb = (object?)snapshot.TotalDataSizeMb ?? DBNull.Value,
                TempdbUsedMb = (object?)snapshot.TempdbUsedMb ?? DBNull.Value,
                MemoryGrantsPending = (object?)snapshot.MemoryGrantsPending ?? DBNull.Value,
                snapshot.HealthScore,
                snapshot.HealthLevel,
                Message = (object?)snapshot.Message ?? DBNull.Value,
            });

        _db.RunInTransaction((connection, transaction) =>
        {
            foreach (var db in snapshot.Databases)
            {
                SqlDatabase.Execute(connection, transaction,
                    """
                    INSERT INTO dbo.t_sql_database_stat
                        (check_id, database_name, state_desc, recovery_model, data_size_mb, log_size_mb, log_used_pct,
                         compatibility_level, last_full_backup, last_log_backup, is_auto_shrink, user_access_desc)
                    VALUES
                        (@CheckId, @DatabaseName, @StateDesc, @RecoveryModel, @DataSizeMb, @LogSizeMb, @LogUsedPct,
                         @CompatibilityLevel, @LastFullBackup, @LastLogBackup, @IsAutoShrink, @UserAccessDesc);
                    """,
                    new
                    {
                        CheckId = snapshot.CheckId,
                        db.DatabaseName,
                        db.StateDesc,
                        RecoveryModel = (object?)db.RecoveryModel ?? DBNull.Value,
                        DataSizeMb = (object?)db.DataSizeMb ?? DBNull.Value,
                        LogSizeMb = (object?)db.LogSizeMb ?? DBNull.Value,
                        LogUsedPct = (object?)db.LogUsedPct ?? DBNull.Value,
                        CompatibilityLevel = (object?)db.CompatibilityLevel ?? DBNull.Value,
                        LastFullBackup = (object?)db.LastFullBackup ?? DBNull.Value,
                        LastLogBackup = (object?)db.LastLogBackup ?? DBNull.Value,
                        db.IsAutoShrink,
                        UserAccessDesc = (object?)db.UserAccessDesc ?? DBNull.Value,
                    });
            }

            foreach (var wait in snapshot.Waits)
            {
                SqlDatabase.Execute(connection, transaction,
                    """
                    INSERT INTO dbo.t_sql_wait_stat (check_id, wait_type, wait_time_ms, waiting_tasks, signal_wait_ms, pct_of_total)
                    VALUES (@CheckId, @WaitType, @WaitTimeMs, @WaitingTasks, @SignalWaitMs, @PctOfTotal);
                    """,
                    new
                    {
                        CheckId = snapshot.CheckId,
                        wait.WaitType,
                        wait.WaitTimeMs,
                        wait.WaitingTasks,
                        wait.SignalWaitMs,
                        wait.PctOfTotal,
                    });
            }

            foreach (var query in snapshot.TopQueries)
            {
                SqlDatabase.Execute(connection, transaction,
                    """
                    INSERT INTO dbo.t_sql_top_query
                        (check_id, rank_no, database_name, query_text, execution_count, total_worker_ms,
                         avg_elapsed_ms, total_logical_reads, last_execution_time)
                    VALUES
                        (@CheckId, @RankNo, @DatabaseName, @QueryText, @ExecutionCount, @TotalWorkerMs,
                         @AvgElapsedMs, @TotalLogicalReads, @LastExecutionTime);
                    """,
                    new
                    {
                        CheckId = snapshot.CheckId,
                        query.RankNo,
                        DatabaseName = (object?)query.DatabaseName ?? DBNull.Value,
                        QueryText = (object?)Services.LogLineParser.Truncate(query.QueryText, 2000) ?? DBNull.Value,
                        query.ExecutionCount,
                        query.TotalWorkerMs,
                        query.AvgElapsedMs,
                        query.TotalLogicalReads,
                        LastExecutionTime = (object?)query.LastExecutionTime ?? DBNull.Value,
                    });
            }
        });

        return snapshot.CheckId;
    }

    public List<SqlHealthSnapshot> RecentHealthChecks(int maxRows = 50)
        => _db.Query(
            """
            SELECT TOP (@MaxRows) check_id, measured_at, instance_name, product_version, edition, is_online,
                   uptime_minutes, cpu_usage_pct, page_life_expectancy, buffer_cache_hit_ratio,
                   batch_requests_per_sec, user_connections, active_requests, blocked_sessions,
                   longest_blocking_sec, deadlock_count, total_data_size_mb, tempdb_used_mb,
                   memory_grants_pending, health_score, health_level, message
              FROM dbo.t_sql_health ORDER BY check_id DESC;
            """,
            MapHealth,
            new { MaxRows = maxRows });

    public SqlHealthSnapshot? GetHealth(int checkId)
    {
        var snapshot = _db.QuerySingle(
            """
            SELECT check_id, measured_at, instance_name, product_version, edition, is_online,
                   uptime_minutes, cpu_usage_pct, page_life_expectancy, buffer_cache_hit_ratio,
                   batch_requests_per_sec, user_connections, active_requests, blocked_sessions,
                   longest_blocking_sec, deadlock_count, total_data_size_mb, tempdb_used_mb,
                   memory_grants_pending, health_score, health_level, message
              FROM dbo.t_sql_health WHERE check_id = @CheckId;
            """,
            MapHealth,
            new { CheckId = checkId });

        if (snapshot is null)
        {
            return null;
        }

        snapshot.Databases = _db.Query(
            """
            SELECT stat_id, check_id, database_name, state_desc, recovery_model, data_size_mb, log_size_mb,
                   log_used_pct, compatibility_level, last_full_backup, last_log_backup, is_auto_shrink, user_access_desc
              FROM dbo.t_sql_database_stat WHERE check_id = @CheckId ORDER BY database_name;
            """,
            r => new SqlDatabaseStat
            {
                StatId = r.GetInt("stat_id"),
                CheckId = r.GetInt("check_id"),
                DatabaseName = r.GetString("database_name"),
                StateDesc = r.GetString("state_desc"),
                RecoveryModel = r.GetNullableString("recovery_model"),
                DataSizeMb = r.GetNullableDecimal("data_size_mb"),
                LogSizeMb = r.GetNullableDecimal("log_size_mb"),
                LogUsedPct = r.GetNullableDecimal("log_used_pct"),
                CompatibilityLevel = r.GetNullableInt("compatibility_level"),
                LastFullBackup = r.GetNullableDateTime("last_full_backup"),
                LastLogBackup = r.GetNullableDateTime("last_log_backup"),
                IsAutoShrink = r.GetBool("is_auto_shrink"),
                UserAccessDesc = r.GetNullableString("user_access_desc"),
            },
            new { CheckId = checkId });

        snapshot.Waits = _db.Query(
            """
            SELECT wait_id, check_id, wait_type, wait_time_ms, waiting_tasks, signal_wait_ms, pct_of_total
              FROM dbo.t_sql_wait_stat WHERE check_id = @CheckId ORDER BY wait_time_ms DESC;
            """,
            r => new SqlWaitStat
            {
                WaitId = r.GetInt("wait_id"),
                CheckId = r.GetInt("check_id"),
                WaitType = r.GetString("wait_type"),
                WaitTimeMs = r.GetLong("wait_time_ms"),
                WaitingTasks = r.GetLong("waiting_tasks"),
                SignalWaitMs = r.GetLong("signal_wait_ms"),
                PctOfTotal = r.GetDecimalOrDefault("pct_of_total"),
            },
            new { CheckId = checkId });

        snapshot.TopQueries = _db.Query(
            """
            SELECT query_id, check_id, rank_no, database_name, query_text, execution_count, total_worker_ms,
                   avg_elapsed_ms, total_logical_reads, last_execution_time
              FROM dbo.t_sql_top_query WHERE check_id = @CheckId ORDER BY rank_no;
            """,
            r => new SqlTopQuery
            {
                QueryId = r.GetInt("query_id"),
                CheckId = r.GetInt("check_id"),
                RankNo = r.GetInt("rank_no"),
                DatabaseName = r.GetNullableString("database_name"),
                QueryText = r.GetNullableString("query_text"),
                ExecutionCount = r.GetLong("execution_count"),
                TotalWorkerMs = r.GetDecimalOrDefault("total_worker_ms"),
                AvgElapsedMs = r.GetDecimalOrDefault("avg_elapsed_ms"),
                TotalLogicalReads = r.GetLong("total_logical_reads"),
                LastExecutionTime = r.GetNullableDateTime("last_execution_time"),
            },
            new { CheckId = checkId });

        return snapshot;
    }

    private static SqlHealthSnapshot MapHealth(SqlDataReader r) => new()
    {
        CheckId = r.GetInt("check_id"),
        MeasuredAt = r.GetDateTime("measured_at"),
        InstanceName = r.GetString("instance_name"),
        ProductVersion = r.GetNullableString("product_version"),
        Edition = r.GetNullableString("edition"),
        IsOnline = r.GetBool("is_online"),
        UptimeMinutes = r.GetNullableInt("uptime_minutes"),
        CpuUsagePct = r.GetNullableDecimal("cpu_usage_pct"),
        PageLifeExpectancy = r.GetNullableLong("page_life_expectancy"),
        BufferCacheHitRatio = r.GetNullableDecimal("buffer_cache_hit_ratio"),
        BatchRequestsPerSec = r.GetNullableDecimal("batch_requests_per_sec"),
        UserConnections = r.GetNullableInt("user_connections"),
        ActiveRequests = r.GetNullableInt("active_requests"),
        BlockedSessions = r.GetNullableInt("blocked_sessions"),
        LongestBlockingSec = r.GetNullableInt("longest_blocking_sec"),
        DeadlockCount = r.GetNullableLong("deadlock_count"),
        TotalDataSizeMb = r.GetNullableDecimal("total_data_size_mb"),
        TempdbUsedMb = r.GetNullableDecimal("tempdb_used_mb"),
        MemoryGrantsPending = r.GetNullableLong("memory_grants_pending"),
        HealthScore = r.GetInt("health_score"),
        HealthLevel = r.GetString("health_level"),
        Message = r.GetNullableString("message"),
    };

    /* ---------------- 操作ログ ---------------- */

    public void WriteOperation(string category, string operation, string? detail, string result = "ok")
        => _db.Execute(
            """
            INSERT INTO dbo.t_operation_log (category, operation, detail, result, user_name, machine_name)
            VALUES (@Category, @Operation, @Detail, @Result, @UserName, @MachineName);
            """,
            new
            {
                Category = category,
                Operation = Services.LogLineParser.Truncate(operation, 120),
                Detail = (object?)Services.LogLineParser.Truncate(detail, 1000) ?? DBNull.Value,
                Result = result,
                UserName = Environment.UserName,
                MachineName = Environment.MachineName,
            });

    public List<(DateTime OccurredAt, string Category, string Operation, string? Detail, string Result, string? UserName)> RecentOperations(int maxRows = 200)
        => _db.Query(
            """
            SELECT TOP (@MaxRows) occurred_at, category, operation, detail, result, user_name
              FROM dbo.t_operation_log ORDER BY op_id DESC;
            """,
            r => (r.GetDateTime("occurred_at"), r.GetString("category"), r.GetString("operation"),
                  r.GetNullableString("detail"), r.GetString("result"), r.GetNullableString("user_name")),
            new { MaxRows = maxRows });
}
