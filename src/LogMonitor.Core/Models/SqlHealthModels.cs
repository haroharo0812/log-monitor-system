namespace LogMonitor.Core.Models;

/// <summary>SQL Server 正常性チェック 1 回分。</summary>
public sealed class SqlHealthSnapshot
{
    public int CheckId { get; set; }
    public DateTime MeasuredAt { get; set; } = DateTime.Now;
    public string InstanceName { get; set; } = string.Empty;
    public string? ProductVersion { get; set; }
    public string? Edition { get; set; }
    public bool IsOnline { get; set; } = true;
    public int? UptimeMinutes { get; set; }
    public decimal? CpuUsagePct { get; set; }
    public long? PageLifeExpectancy { get; set; }
    public decimal? BufferCacheHitRatio { get; set; }
    public decimal? BatchRequestsPerSec { get; set; }
    public int? UserConnections { get; set; }
    public int? ActiveRequests { get; set; }
    public int? BlockedSessions { get; set; }
    public int? LongestBlockingSec { get; set; }
    public long? DeadlockCount { get; set; }
    public decimal? TotalDataSizeMb { get; set; }
    public decimal? TempdbUsedMb { get; set; }
    public long? MemoryGrantsPending { get; set; }
    public int HealthScore { get; set; } = 100;
    public string HealthLevel { get; set; } = "good";
    public string? Message { get; set; }

    public List<SqlDatabaseStat> Databases { get; set; } = [];
    public List<SqlWaitStat> Waits { get; set; } = [];
    public List<SqlTopQuery> TopQueries { get; set; } = [];

    /// <summary>判定に引っかかった項目（画面と通知本文に出す）。</summary>
    public List<string> Findings { get; set; } = [];

    public string UptimeDisplay
    {
        get
        {
            if (UptimeMinutes is null)
            {
                return "-";
            }

            var days = UptimeMinutes.Value / 1440;
            var hours = UptimeMinutes.Value % 1440 / 60;
            var minutes = UptimeMinutes.Value % 60;
            return days > 0 ? $"{days}日 {hours}時間 {minutes}分" : $"{hours}時間 {minutes}分";
        }
    }
}

/// <summary>診断の判定しきい値。</summary>
public sealed class SqlHealthThresholds
{
    public decimal CpuWarnPct { get; set; } = 80m;
    public long PleWarnSeconds { get; set; } = 300;
    public int BlockedWarnCount { get; set; } = 1;
    public decimal LogUsedWarnPct { get; set; } = 80m;
    public decimal BufferHitWarnPct { get; set; } = 90m;
    public long MemoryGrantsPendingWarn { get; set; } = 1;
}

public sealed class SqlDatabaseStat
{
    public int StatId { get; set; }
    public int CheckId { get; set; }
    public string DatabaseName { get; set; } = string.Empty;
    public string StateDesc { get; set; } = string.Empty;
    public string? RecoveryModel { get; set; }
    public decimal? DataSizeMb { get; set; }
    public decimal? LogSizeMb { get; set; }
    public decimal? LogUsedPct { get; set; }
    public int? CompatibilityLevel { get; set; }
    public DateTime? LastFullBackup { get; set; }
    public DateTime? LastLogBackup { get; set; }
    public bool IsAutoShrink { get; set; }
    public string? UserAccessDesc { get; set; }
}

public sealed class SqlWaitStat
{
    public int WaitId { get; set; }
    public int CheckId { get; set; }
    public string WaitType { get; set; } = string.Empty;
    public long WaitTimeMs { get; set; }
    public long WaitingTasks { get; set; }
    public long SignalWaitMs { get; set; }
    public decimal PctOfTotal { get; set; }
}

public sealed class SqlTopQuery
{
    public int QueryId { get; set; }
    public int CheckId { get; set; }
    public int RankNo { get; set; }
    public string? DatabaseName { get; set; }
    public string? QueryText { get; set; }
    public long ExecutionCount { get; set; }
    public decimal TotalWorkerMs { get; set; }
    public decimal AvgElapsedMs { get; set; }
    public long TotalLogicalReads { get; set; }
    public DateTime? LastExecutionTime { get; set; }
}
