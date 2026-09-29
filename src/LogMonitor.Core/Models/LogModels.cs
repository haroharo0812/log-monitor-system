namespace LogMonitor.Core.Models;

/// <summary>監視対象サーバー。</summary>
public sealed class TargetServer
{
    public int ServerId { get; set; }
    public string ServerCode { get; set; } = string.Empty;
    public string ServerName { get; set; } = string.Empty;
    public string HostName { get; set; } = string.Empty;
    public string? IpAddress { get; set; }
    public string OsType { get; set; } = "Windows";
    public string? RoleName { get; set; }
    public string? AgentVersion { get; set; }
    public bool IsEnabled { get; set; } = true;
    public bool CollectOnStartup { get; set; } = true;
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public List<LogSource> Sources { get; set; } = [];

    public override string ToString() => $"{ServerCode} {ServerName}";
}

/// <summary>ログソース（ファイル or Windows イベントログ）。</summary>
public sealed class LogSource
{
    public const string TypeFile = "file";
    public const string TypeEventLog = "eventlog";

    public int SourceId { get; set; }
    public int ServerId { get; set; }
    public string SourceName { get; set; } = string.Empty;
    public string SourceType { get; set; } = TypeFile;
    public string SourcePath { get; set; } = string.Empty;
    public string EncodingName { get; set; } = "utf-8";
    public string MinSeverity { get; set; } = Severity.Debug;
    public bool ReadFromBeginning { get; set; }
    public bool IsEnabled { get; set; } = true;
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public override string ToString() => SourceName;
}

/// <summary>収集した 1 行のログ。</summary>
public sealed class LogEntry
{
    public long LogId { get; set; }
    public int? ServerId { get; set; }
    public string? ServerName { get; set; }
    public int? SourceId { get; set; }
    public int? SessionId { get; set; }
    public DateTime OccurredAt { get; set; }
    public DateTime ReceivedAt { get; set; }
    public string SeverityCode { get; set; } = Severity.Info;
    public int SeverityRank { get; set; } = 30;
    public string? HostName { get; set; }
    public string? SourceName { get; set; }
    public string Message { get; set; } = string.Empty;
    public string? RawLine { get; set; }
}

/// <summary>ログ一覧の絞り込み条件。</summary>
public sealed class LogSearchCondition
{
    public int? ServerId { get; set; }
    public int? SourceId { get; set; }
    public string? MinSeverity { get; set; }
    public string? Keyword { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public int MaxRows { get; set; } = 500;
}

/// <summary>エージェント接続 1 回分。</summary>
public sealed class AgentSession
{
    public int SessionId { get; set; }
    public int? ServerId { get; set; }
    public string AgentName { get; set; } = string.Empty;
    public string? AgentVersion { get; set; }
    public string? RemoteEndpoint { get; set; }
    public DateTime ConnectedAt { get; set; }
    public DateTime? LastHeartbeatAt { get; set; }
    public DateTime? DisconnectedAt { get; set; }
    public int ReceivedLines { get; set; }
    public string Status { get; set; } = "connected";
    public string? Message { get; set; }
}

/// <summary>画面に出すサーバーごとの収集状況。</summary>
public sealed class ServerStatus
{
    public int ServerId { get; set; }
    public string ServerCode { get; set; } = string.Empty;
    public string ServerName { get; set; } = string.Empty;
    public string HostName { get; set; } = string.Empty;
    public string? IpAddress { get; set; }
    public string? RoleName { get; set; }
    public bool IsEnabled { get; set; }
    public bool CollectOnStartup { get; set; }
    public int EnabledSourceCount { get; set; }
    public DateTime? LastConnectedAt { get; set; }
    public long LogCount { get; set; }
    public DateTime? LastLogAt { get; set; }

    /// <summary>コレクタに接続中か（実行時に設定する）。</summary>
    public bool IsConnected { get; set; }

    public string ConnectionDisplay => IsConnected ? "接続中" : (IsEnabled ? "未接続" : "対象外");
}
