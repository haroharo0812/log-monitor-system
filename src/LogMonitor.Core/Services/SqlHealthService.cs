using LogMonitor.Core.Data;
using LogMonitor.Core.Models;
using LogMonitor.Core.Repositories;
using Microsoft.Data.SqlClient;

namespace LogMonitor.Core.Services;

/// <summary>
/// (3) SQL Server の正常性と負荷のスキャン。
/// DMV（動的管理ビュー）とパフォーマンスカウンタを読み、
/// しきい値と突き合わせて「良好 / 注意 / 警告 / 異常」を判定する。
/// 権限不足などで読めない項目は空欄にして、診断そのものは止めない。
/// </summary>
public sealed class SqlHealthService
{
    private readonly DiagnosticsRepository _repository;

    public SqlHealthService(DiagnosticsRepository repository) => _repository = repository;

    /// <summary>診断を 1 回実行して結果を保存する。</summary>
    public SqlHealthSnapshot Check(string connectionString, SqlHealthThresholds thresholds, bool collectTopQueries = true)
    {
        var snapshot = new SqlHealthSnapshot { MeasuredAt = DateTime.Now };

        try
        {
            using var connection = new SqlConnection(connectionString);
            connection.Open();

            ReadInstanceInfo(connection, snapshot);
            ReadPerformanceCounters(connection, snapshot);
            ReadCpuUsage(connection, snapshot);
            ReadRequests(connection, snapshot);
            ReadDatabases(connection, snapshot);
            ReadWaits(connection, snapshot);
            if (collectTopQueries)
            {
                ReadTopQueries(connection, snapshot);
            }

            Evaluate(snapshot, thresholds);
        }
        catch (Exception ex)
        {
            snapshot.IsOnline = false;
            snapshot.HealthScore = 0;
            snapshot.HealthLevel = "down";
            snapshot.Message = "接続できませんでした: " + ex.Message;
            snapshot.Findings.Add(snapshot.Message);
            if (string.IsNullOrEmpty(snapshot.InstanceName))
            {
                snapshot.InstanceName = TryGetDataSource(connectionString);
            }
        }

        _repository.SaveHealth(snapshot);
        return snapshot;
    }

    private static string TryGetDataSource(string connectionString)
    {
        try
        {
            return new SqlConnectionStringBuilder(connectionString).DataSource;
        }
        catch (Exception)
        {
            return "(不明)";
        }
    }

    /* ---------------- 各項目の取得 ---------------- */

    private static void ReadInstanceInfo(SqlConnection connection, SqlHealthSnapshot snapshot)
    {
        var rows = SqlDatabase.Query(connection, null,
            """
            SELECT CONVERT(nvarchar(128), SERVERPROPERTY('ServerName'))     AS instance_name,
                   CONVERT(nvarchar(64),  SERVERPROPERTY('ProductVersion')) AS product_version,
                   CONVERT(nvarchar(64),  SERVERPROPERTY('Edition'))        AS edition,
                   DATEDIFF(minute, si.sqlserver_start_time, SYSDATETIME()) AS uptime_minutes
              FROM sys.dm_os_sys_info AS si;
            """,
            r => (
                Instance: r.GetString("instance_name"),
                Version: r.GetNullableString("product_version"),
                Edition: r.GetNullableString("edition"),
                Uptime: r.GetNullableInt("uptime_minutes")));

        if (rows.Count == 0)
        {
            return;
        }

        snapshot.InstanceName = rows[0].Instance;
        snapshot.ProductVersion = rows[0].Version;
        snapshot.Edition = rows[0].Edition;
        snapshot.UptimeMinutes = rows[0].Uptime;
        snapshot.IsOnline = true;
    }

    /// <summary>
    /// パフォーマンスカウンタを 2 回読み、累計値のカウンタは差分から毎秒値を求める。
    /// （Batch Requests/sec や Deadlocks/sec は累計のため差分が必要）
    /// </summary>
    private static void ReadPerformanceCounters(SqlConnection connection, SqlHealthSnapshot snapshot)
    {
        const string sql =
            """
            SELECT RTRIM(counter_name) AS counter_name, RTRIM(instance_name) AS instance_name, cntr_value, cntr_type
              FROM sys.dm_os_performance_counters
             WHERE counter_name IN (
                    N'Page life expectancy', N'Buffer cache hit ratio', N'Buffer cache hit ratio base',
                    N'Batch Requests/sec', N'User Connections', N'Number of Deadlocks/sec',
                    N'Memory Grants Pending', N'Transactions/sec')
               AND (instance_name = N'' OR instance_name = N'_Total');
            """;

        try
        {
            var first = ReadCounterMap(connection, sql);
            Thread.Sleep(1000);
            var second = ReadCounterMap(connection, sql);

            snapshot.PageLifeExpectancy = (long?)Pick(second, "Page life expectancy");
            snapshot.UserConnections = (int?)Pick(second, "User Connections");
            snapshot.MemoryGrantsPending = (long?)Pick(second, "Memory Grants Pending");

            var hit = Pick(second, "Buffer cache hit ratio");
            var hitBase = Pick(second, "Buffer cache hit ratio base");
            if (hit is not null && hitBase is > 0)
            {
                snapshot.BufferCacheHitRatio = Math.Round(hit.Value * 100m / hitBase.Value, 2);
            }

            var batchFirst = Pick(first, "Batch Requests/sec");
            var batchSecond = Pick(second, "Batch Requests/sec");
            if (batchFirst is not null && batchSecond is not null)
            {
                snapshot.BatchRequestsPerSec = Math.Max(0m, Math.Round(batchSecond.Value - batchFirst.Value, 2));
            }

            var deadlock = Pick(second, "Number of Deadlocks/sec");
            snapshot.DeadlockCount = (long?)deadlock;
        }
        catch (SqlException ex)
        {
            snapshot.Findings.Add("パフォーマンスカウンタを取得できませんでした: " + ex.Message);
        }
    }

    private static Dictionary<string, decimal> ReadCounterMap(SqlConnection connection, string sql)
    {
        var map = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in SqlDatabase.Query(connection, null, sql,
                     r => (Name: r.GetString("counter_name"), Value: r.GetLong("cntr_value"))))
        {
            map[row.Name] = row.Value;
        }

        return map;
    }

    private static decimal? Pick(Dictionary<string, decimal> map, string name)
        => map.TryGetValue(name, out var value) ? value : null;

    /// <summary>直近の CPU 使用率（SQL Server プロセス分）をリングバッファから読む。</summary>
    private static void ReadCpuUsage(SqlConnection connection, SqlHealthSnapshot snapshot)
    {
        try
        {
            var rows = SqlDatabase.Query(connection, null,
                """
                SELECT TOP (1)
                       record.value('(./Record/SchedulerMonitorEvent/SystemHealth/ProcessUtilization)[1]', 'int') AS sql_cpu,
                       record.value('(./Record/SchedulerMonitorEvent/SystemHealth/SystemIdle)[1]', 'int')         AS system_idle
                  FROM (SELECT CONVERT(xml, record) AS record, [timestamp]
                          FROM sys.dm_os_ring_buffers
                         WHERE ring_buffer_type = N'RING_BUFFER_SCHEDULER_MONITOR'
                           AND record LIKE N'%<SystemHealth>%') AS src
                 ORDER BY [timestamp] DESC;
                """,
                r => (SqlCpu: r.GetNullableInt("sql_cpu"), Idle: r.GetNullableInt("system_idle")));

            if (rows.Count > 0 && rows[0].SqlCpu is { } cpu)
            {
                snapshot.CpuUsagePct = cpu;
            }
        }
        catch (SqlException ex)
        {
            snapshot.Findings.Add("CPU 使用率を取得できませんでした: " + ex.Message);
        }
    }

    /// <summary>実行中要求とブロッキングの状況。</summary>
    private static void ReadRequests(SqlConnection connection, SqlHealthSnapshot snapshot)
    {
        try
        {
            var rows = SqlDatabase.Query(connection, null,
                """
                SELECT COUNT(*)                                    AS active_requests,
                       SUM(CASE WHEN blocking_session_id <> 0 THEN 1 ELSE 0 END) AS blocked_sessions,
                       ISNULL(MAX(CASE WHEN blocking_session_id <> 0 THEN wait_time ELSE 0 END) / 1000, 0) AS longest_blocking_sec
                  FROM sys.dm_exec_requests
                 WHERE session_id > 50;
                """,
                r => (
                    Active: r.GetIntOrDefault("active_requests"),
                    Blocked: r.GetIntOrDefault("blocked_sessions"),
                    Longest: r.GetIntOrDefault("longest_blocking_sec")));

            if (rows.Count > 0)
            {
                snapshot.ActiveRequests = rows[0].Active;
                snapshot.BlockedSessions = rows[0].Blocked;
                snapshot.LongestBlockingSec = rows[0].Longest;
            }
        }
        catch (SqlException ex)
        {
            snapshot.Findings.Add("実行中要求を取得できませんでした: " + ex.Message);
        }
    }

    /// <summary>データベースごとのサイズ・復旧モデル・バックアップ・ログ使用率。</summary>
    private static void ReadDatabases(SqlConnection connection, SqlHealthSnapshot snapshot)
    {
        try
        {
            snapshot.Databases = SqlDatabase.Query(connection, null,
                """
                SET NOCOUNT ON;

                IF OBJECT_ID('tempdb..#logspace') IS NOT NULL DROP TABLE #logspace;
                CREATE TABLE #logspace
                (
                    database_name sysname,
                    log_size_mb   float,
                    log_used_pct  float,
                    status        int
                );
                INSERT INTO #logspace EXEC('DBCC SQLPERF(LOGSPACE) WITH NO_INFOMSGS');

                SELECT d.name                                       AS database_name,
                       d.state_desc                                 AS state_desc,
                       d.recovery_model_desc                        AS recovery_model,
                       d.compatibility_level                        AS compatibility_level,
                       d.is_auto_shrink_on                          AS is_auto_shrink,
                       d.user_access_desc                           AS user_access_desc,
                       CONVERT(decimal(14,2), ISNULL(f.data_mb, 0)) AS data_size_mb,
                       CONVERT(decimal(14,2), ISNULL(l.log_size_mb, 0)) AS log_size_mb,
                       CONVERT(decimal(6,2),  ISNULL(l.log_used_pct, 0)) AS log_used_pct,
                       b.last_full_backup,
                       b.last_log_backup
                  FROM sys.databases AS d
                  LEFT JOIN (
                        SELECT database_id, SUM(CONVERT(float, size) * 8 / 1024.0) AS data_mb
                          FROM sys.master_files WHERE type = 0 GROUP BY database_id
                       ) AS f ON f.database_id = d.database_id
                  LEFT JOIN #logspace AS l ON l.database_name = d.name
                  LEFT JOIN (
                        SELECT database_name,
                               MAX(CASE WHEN type = 'D' THEN backup_finish_date END) AS last_full_backup,
                               MAX(CASE WHEN type = 'L' THEN backup_finish_date END) AS last_log_backup
                          FROM msdb.dbo.backupset GROUP BY database_name
                       ) AS b ON b.database_name = d.name
                 ORDER BY d.name;

                DROP TABLE #logspace;
                """,
                r => new SqlDatabaseStat
                {
                    DatabaseName = r.GetString("database_name"),
                    StateDesc = r.GetString("state_desc"),
                    RecoveryModel = r.GetNullableString("recovery_model"),
                    CompatibilityLevel = r.GetNullableInt("compatibility_level"),
                    IsAutoShrink = r.GetBool("is_auto_shrink"),
                    UserAccessDesc = r.GetNullableString("user_access_desc"),
                    DataSizeMb = r.GetNullableDecimal("data_size_mb"),
                    LogSizeMb = r.GetNullableDecimal("log_size_mb"),
                    LogUsedPct = r.GetNullableDecimal("log_used_pct"),
                    LastFullBackup = r.GetNullableDateTime("last_full_backup"),
                    LastLogBackup = r.GetNullableDateTime("last_log_backup"),
                });

            snapshot.TotalDataSizeMb = snapshot.Databases.Sum(x => (x.DataSizeMb ?? 0m) + (x.LogSizeMb ?? 0m));
        }
        catch (SqlException ex)
        {
            snapshot.Findings.Add("データベース情報を取得できませんでした: " + ex.Message);
        }

        try
        {
            var tempdb = SqlDatabase.ExecuteScalar<decimal?>(connection, null,
                "SELECT CONVERT(decimal(14,2), SUM(allocated_extent_page_count) * 8 / 1024.0) FROM tempdb.sys.dm_db_file_space_used;");
            snapshot.TempdbUsedMb = tempdb;
        }
        catch (SqlException)
        {
            // tempdb の使用量が読めなくても診断は続行する
        }
    }

    /// <summary>待ち事象の上位。システム待ちは除外して実務上の要因だけ残す。</summary>
    private static void ReadWaits(SqlConnection connection, SqlHealthSnapshot snapshot)
    {
        try
        {
            snapshot.Waits = SqlDatabase.Query(connection, null,
                """
                WITH waits AS (
                    SELECT wait_type, wait_time_ms, waiting_tasks_count, signal_wait_time_ms
                      FROM sys.dm_os_wait_stats
                     WHERE waiting_tasks_count > 0
                       AND wait_type NOT IN (
                            N'CLR_SEMAPHORE', N'LAZYWRITER_SLEEP', N'RESOURCE_QUEUE', N'SLEEP_TASK',
                            N'SLEEP_SYSTEMTASK', N'SQLTRACE_BUFFER_FLUSH', N'WAITFOR', N'LOGMGR_QUEUE',
                            N'CHECKPOINT_QUEUE', N'REQUEST_FOR_DEADLOCK_SEARCH', N'XE_TIMER_EVENT',
                            N'BROKER_TO_FLUSH', N'BROKER_TASK_STOP', N'CLR_MANUAL_EVENT', N'CLR_AUTO_EVENT',
                            N'DISPATCHER_QUEUE_SEMAPHORE', N'FT_IFTS_SCHEDULER_IDLE_WAIT', N'XE_DISPATCHER_WAIT',
                            N'XE_DISPATCHER_JOIN', N'SQLTRACE_INCREMENTAL_FLUSH_SLEEP', N'ONDEMAND_TASK_QUEUE',
                            N'BROKER_EVENTHANDLER', N'SLEEP_BPOOL_FLUSH', N'DIRTY_PAGE_POLL',
                            N'HADR_FILESTREAM_IOMGR_IOCOMPLETION', N'SP_SERVER_DIAGNOSTICS_SLEEP',
                            N'QDS_PERSIST_TASK_MAIN_LOOP_SLEEP', N'QDS_ASYNC_QUEUE', N'QDS_SHUTDOWN_QUEUE',
                            N'PREEMPTIVE_XE_GETTARGETSTATE', N'PWAIT_ALL_COMPONENTS_INITIALIZED')
                )
                SELECT TOP (10)
                       wait_type,
                       wait_time_ms,
                       waiting_tasks_count AS waiting_tasks,
                       signal_wait_time_ms AS signal_wait_ms,
                       CONVERT(decimal(6,2), 100.0 * wait_time_ms / NULLIF((SELECT SUM(wait_time_ms) FROM waits), 0)) AS pct_of_total
                  FROM waits
                 ORDER BY wait_time_ms DESC;
                """,
                r => new SqlWaitStat
                {
                    WaitType = r.GetString("wait_type"),
                    WaitTimeMs = r.GetLong("wait_time_ms"),
                    WaitingTasks = r.GetLong("waiting_tasks"),
                    SignalWaitMs = r.GetLong("signal_wait_ms"),
                    PctOfTotal = r.GetDecimalOrDefault("pct_of_total"),
                });
        }
        catch (SqlException ex)
        {
            snapshot.Findings.Add("待ち事象を取得できませんでした: " + ex.Message);
        }
    }

    /// <summary>CPU 消費の大きいクエリ上位。</summary>
    private static void ReadTopQueries(SqlConnection connection, SqlHealthSnapshot snapshot)
    {
        try
        {
            var rank = 0;
            snapshot.TopQueries = SqlDatabase.Query(connection, null,
                """
                SELECT TOP (10)
                       DB_NAME(t.dbid)                                                  AS database_name,
                       SUBSTRING(t.text, 1, 1000)                                       AS query_text,
                       qs.execution_count                                               AS execution_count,
                       CONVERT(decimal(16,2), qs.total_worker_time / 1000.0)            AS total_worker_ms,
                       CONVERT(decimal(16,2), qs.total_elapsed_time / 1000.0 / NULLIF(qs.execution_count, 0)) AS avg_elapsed_ms,
                       qs.total_logical_reads                                           AS total_logical_reads,
                       qs.last_execution_time                                           AS last_execution_time
                  FROM sys.dm_exec_query_stats AS qs
                 CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS t
                 WHERE t.text NOT LIKE N'%dm_exec_query_stats%'
                 ORDER BY qs.total_worker_time DESC;
                """,
                r => new SqlTopQuery
                {
                    RankNo = ++rank,
                    DatabaseName = r.GetNullableString("database_name"),
                    QueryText = NormalizeQueryText(r.GetNullableString("query_text")),
                    ExecutionCount = r.GetLongOrDefault("execution_count"),
                    TotalWorkerMs = r.GetDecimalOrDefault("total_worker_ms"),
                    AvgElapsedMs = r.GetDecimalOrDefault("avg_elapsed_ms"),
                    TotalLogicalReads = r.GetLongOrDefault("total_logical_reads"),
                    LastExecutionTime = r.GetNullableDateTime("last_execution_time"),
                });
        }
        catch (SqlException ex)
        {
            snapshot.Findings.Add("負荷の高いクエリを取得できませんでした: " + ex.Message);
        }
    }

    private static string? NormalizeQueryText(string? text)
        => string.IsNullOrWhiteSpace(text)
            ? text
            : System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();

    /* ---------------- 判定 ---------------- */

    /// <summary>しきい値と突き合わせて健全性スコアを算出する（単体試験対象）。</summary>
    internal static void Evaluate(SqlHealthSnapshot snapshot, SqlHealthThresholds thresholds)
    {
        var score = 100;

        if (!snapshot.IsOnline)
        {
            snapshot.HealthScore = 0;
            snapshot.HealthLevel = "down";
            return;
        }

        if (snapshot.CpuUsagePct is { } cpu && cpu >= thresholds.CpuWarnPct)
        {
            score -= 25;
            snapshot.Findings.Add($"CPU 使用率が {cpu:N0}% （しきい値 {thresholds.CpuWarnPct:N0}%）");
        }

        if (snapshot.PageLifeExpectancy is { } ple && ple < thresholds.PleWarnSeconds)
        {
            score -= 20;
            snapshot.Findings.Add($"Page Life Expectancy が {ple:N0} 秒（しきい値 {thresholds.PleWarnSeconds:N0} 秒）。メモリ不足の可能性があります。");
        }

        if (snapshot.BufferCacheHitRatio is { } hit && hit < thresholds.BufferHitWarnPct)
        {
            score -= 10;
            snapshot.Findings.Add($"バッファキャッシュヒット率が {hit:N2}%（しきい値 {thresholds.BufferHitWarnPct:N0}%）");
        }

        if (snapshot.BlockedSessions is { } blocked && blocked >= thresholds.BlockedWarnCount)
        {
            score -= 20;
            snapshot.Findings.Add($"ブロックされているセッションが {blocked} 件（最長 {snapshot.LongestBlockingSec ?? 0} 秒）");
        }

        if (snapshot.MemoryGrantsPending is { } grants && grants >= thresholds.MemoryGrantsPendingWarn)
        {
            score -= 15;
            snapshot.Findings.Add($"メモリ許可待ちが {grants} 件あります。");
        }

        foreach (var db in snapshot.Databases)
        {
            if (!string.Equals(db.StateDesc, "ONLINE", StringComparison.OrdinalIgnoreCase))
            {
                score -= 20;
                snapshot.Findings.Add($"データベース {db.DatabaseName} の状態が {db.StateDesc} です。");
            }

            if (db.LogUsedPct is { } used && used >= thresholds.LogUsedWarnPct)
            {
                score -= 10;
                snapshot.Findings.Add($"{db.DatabaseName} のログ使用率が {used:N1}%（しきい値 {thresholds.LogUsedWarnPct:N0}%）");
            }

            if (db.IsAutoShrink)
            {
                score -= 5;
                snapshot.Findings.Add($"{db.DatabaseName} で自動圧縮が有効です（断片化の原因になります）。");
            }
        }

        snapshot.HealthScore = Math.Max(0, Math.Min(100, score));
        snapshot.HealthLevel = snapshot.HealthScore switch
        {
            >= 90 => "good",
            >= 70 => "notice",
            >= 40 => "warn",
            _ => "critical",
        };

        snapshot.Message = snapshot.Findings.Count == 0
            ? "しきい値超過はありません。"
            : string.Join(" / ", snapshot.Findings);
    }

    public static string HealthLevelDisplay(string level) => level switch
    {
        "good" => "良好",
        "notice" => "注意",
        "warn" => "警告",
        "critical" => "異常",
        "down" => "接続不可",
        _ => level,
    };

    public List<SqlHealthSnapshot> RecentChecks(int maxRows = 50) => _repository.RecentHealthChecks(maxRows);

    public SqlHealthSnapshot? GetCheck(int checkId) => _repository.GetHealth(checkId);
}
