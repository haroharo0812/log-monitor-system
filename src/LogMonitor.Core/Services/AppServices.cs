using LogMonitor.Core.Data;
using LogMonitor.Core.Models;
using LogMonitor.Core.Repositories;

namespace LogMonitor.Core.Services;

/// <summary>
/// 画面から使う一式をまとめた入れ物（簡易 DI コンテナ）。
/// アプリ起動時に 1 個だけ作り、各画面へ渡す。
/// </summary>
public sealed class AppServices : IAsyncDisposable
{
    public AppServices(AppConfig config)
    {
        Config = config;
        Database = new SqlDatabase(config.ConnectionString);
        Settings = new SettingsStore(Database);

        Network = new NetworkRepository(Database);
        Servers = new ServerRepository(Database);
        Logs = new LogRepository(Database);
        Alerts = new AlertRepository(Database);
        Diagnostics = new DiagnosticsRepository(Database);

        Scanner = new NetworkScanService(Network);
        SpeedTest = new SpeedTestService(Diagnostics);
        TraceRoute = new TraceRouteService(Diagnostics);
        SqlHealth = new SqlHealthService(Diagnostics);
        Notifications = new NotificationService(Settings, Alerts);
        AlertEngine = new AlertEngine(Alerts, Notifications);
        Collector = new LogCollectorService(Servers, Logs, AlertEngine, Settings);
    }

    public AppConfig Config { get; }

    public SqlDatabase Database { get; }

    public SettingsStore Settings { get; }

    public NetworkRepository Network { get; }

    public ServerRepository Servers { get; }

    public LogRepository Logs { get; }

    public AlertRepository Alerts { get; }

    public DiagnosticsRepository Diagnostics { get; }

    public NetworkScanService Scanner { get; }

    public SpeedTestService SpeedTest { get; }

    public TraceRouteService TraceRoute { get; }

    public SqlHealthService SqlHealth { get; }

    public NotificationService Notifications { get; }

    public AlertEngine AlertEngine { get; }

    public LogCollectorService Collector { get; }

    public string OrganizationName => Settings.GetString(SettingKeys.AppOrganizationName, "運用監視チーム");

    /// <summary>診断対象の接続文字列（未設定なら本体と同じ接続先を見る）。</summary>
    public string SqlTargetConnectionString
    {
        get
        {
            var configured = Settings.GetString(SettingKeys.SqlTargetConnection);
            return string.IsNullOrWhiteSpace(configured) ? Config.ConnectionString : configured;
        }
    }

    public SqlHealthThresholds BuildThresholds() => new()
    {
        CpuWarnPct = Settings.GetDecimal(SettingKeys.SqlCpuWarnPct, 80m),
        PleWarnSeconds = Settings.GetInt(SettingKeys.SqlPleWarnSec, 300),
        BlockedWarnCount = Settings.GetInt(SettingKeys.SqlBlockedWarnCount, 1),
        LogUsedWarnPct = Settings.GetDecimal(SettingKeys.SqlLogUsedWarnPct, 80m),
    };

    public NetworkScanOptions BuildScanOptions(string subnetCidr) => new()
    {
        SubnetCidr = subnetCidr,
        PingTimeoutMs = Settings.GetInt(SettingKeys.ScanPingTimeoutMs, 500),
        Parallelism = Settings.GetInt(SettingKeys.ScanParallelism, 64),
        PortTimeoutMs = Settings.GetInt(SettingKeys.ScanPortTimeoutMs, 300),
        Ports = NetworkScanOptions.ParsePorts(Settings.GetString(SettingKeys.ScanDefaultPorts)),
        ExecutedBy = Environment.UserName,
    };

    /// <summary>ログソース名の表示用ラベルを作る（通知本文で使う）。</summary>
    public string? ResolveSourceLabel(LogEntry entry)
    {
        if (entry.SourceId is null or 0)
        {
            return entry.SourceName;
        }

        var source = Servers.GetAllSources().FirstOrDefault(x => x.SourceId == entry.SourceId);
        return source is null ? entry.SourceName : $"{source.SourceName} ({source.SourcePath})";
    }

    public async ValueTask DisposeAsync() => await Collector.DisposeAsync().ConfigureAwait(false);
}
