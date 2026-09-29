using System.Globalization;

namespace LogMonitor.Core.Data;

/// <summary>m_setting で使うキー。</summary>
public static class SettingKeys
{
    public const string CollectorPort = "collector.port";
    public const string CollectorBindAddress = "collector.bind_address";
    public const string CollectorAutoStart = "collector.auto_start";
    public const string CollectorBatchSize = "collector.batch_size";
    public const string CollectorFlushMs = "collector.flush_ms";
    public const string CollectorSharedSecret = "collector.shared_secret";

    public const string ScanDefaultPorts = "scan.default_ports";
    public const string ScanPingTimeoutMs = "scan.ping_timeout_ms";
    public const string ScanParallelism = "scan.parallelism";
    public const string ScanPortTimeoutMs = "scan.port_timeout_ms";

    public const string SpeedPingTarget = "speed.ping_target";
    public const string SpeedTraceTarget = "speed.trace_target";
    public const string SpeedHttpDownloadUrl = "speed.http_download_url";
    public const string SpeedHttpUploadUrl = "speed.http_upload_url";
    public const string SpeedNicSampleMs = "speed.nic_sample_ms";

    public const string SqlTargetConnection = "sql.target_connection";
    public const string SqlCpuWarnPct = "sql.cpu_warn_pct";
    public const string SqlPleWarnSec = "sql.ple_warn_sec";
    public const string SqlBlockedWarnCount = "sql.blocked_warn_count";
    public const string SqlLogUsedWarnPct = "sql.log_used_warn_pct";

    public const string MailEnabled = "mail.enabled";
    public const string MailSmtpHost = "mail.smtp_host";
    public const string MailSmtpPort = "mail.smtp_port";
    public const string MailUseSsl = "mail.use_ssl";
    public const string MailUseStartTls = "mail.use_starttls";
    public const string MailUserName = "mail.user_name";
    public const string MailPassword = "mail.password";
    public const string MailFromAddress = "mail.from_address";
    public const string MailFromName = "mail.from_name";
    public const string MailToAddress = "mail.to_address";
    public const string MailTimeoutMs = "mail.timeout_ms";

    public const string TeamsEnabled = "teams.enabled";
    public const string TeamsWebhookUrl = "teams.webhook_url";
    public const string TeamsCardFormat = "teams.card_format";
    public const string TeamsTimeoutMs = "teams.timeout_ms";

    public const string NotifyRetryCount = "notify.retry_count";
    public const string NotifyRetryWaitMs = "notify.retry_wait_ms";

    public const string AppOrganizationName = "app.organization_name";
    public const string AppDashboardRefreshSec = "app.dashboard_refresh_sec";
    public const string AppLogRetentionDays = "app.log_retention_days";
}

/// <summary>設定値 1 件。</summary>
public sealed class SettingItem
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string Category { get; set; } = "general";
    public string? Description { get; set; }
    public bool IsSecret { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// m_setting をメモリにキャッシュして読み書きする。
/// 画面・サービスはここから設定値を取得する。
/// </summary>
public sealed class SettingsStore
{
    private readonly SqlDatabase _database;
    private readonly Dictionary<string, SettingItem> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    public SettingsStore(SqlDatabase database)
    {
        _database = database;
        Reload();
    }

    public void Reload()
    {
        var items = _database.Query(
            "SELECT setting_key, setting_value, category, description, is_secret, updated_at FROM dbo.m_setting",
            r => new SettingItem
            {
                Key = r.GetString("setting_key"),
                Value = r.GetString("setting_value"),
                Category = r.GetString("category"),
                Description = r.GetNullableString("description"),
                IsSecret = r.GetBool("is_secret"),
                UpdatedAt = r.GetDateTime("updated_at"),
            });

        lock (_gate)
        {
            _cache.Clear();
            foreach (var item in items)
            {
                _cache[item.Key] = item;
            }
        }
    }

    public IReadOnlyList<SettingItem> All()
    {
        lock (_gate)
        {
            return _cache.Values.OrderBy(x => x.Category).ThenBy(x => x.Key).ToList();
        }
    }

    public IReadOnlyList<SettingItem> ByCategory(string category)
        => All().Where(x => string.Equals(x.Category, category, StringComparison.OrdinalIgnoreCase)).ToList();

    public string GetString(string key, string defaultValue = "")
    {
        lock (_gate)
        {
            return _cache.TryGetValue(key, out var item) && !string.IsNullOrEmpty(item.Value)
                ? item.Value
                : defaultValue;
        }
    }

    public int GetInt(string key, int defaultValue)
        => int.TryParse(GetString(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : defaultValue;

    public decimal GetDecimal(string key, decimal defaultValue)
        => decimal.TryParse(GetString(key), NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? value
            : defaultValue;

    public bool GetBool(string key, bool defaultValue)
    {
        var text = GetString(key);
        if (string.IsNullOrWhiteSpace(text))
        {
            return defaultValue;
        }

        return text.Trim().ToLowerInvariant() switch
        {
            "true" or "1" or "yes" or "on" => true,
            "false" or "0" or "no" or "off" => false,
            _ => defaultValue,
        };
    }

    public void Set(string key, string value)
    {
        _database.Execute(
            """
            UPDATE dbo.m_setting SET setting_value = @Value, updated_at = SYSDATETIME() WHERE setting_key = @Key;
            IF @@ROWCOUNT = 0
                INSERT INTO dbo.m_setting (setting_key, setting_value) VALUES (@Key, @Value);
            """,
            new { Key = key, Value = value });

        lock (_gate)
        {
            if (_cache.TryGetValue(key, out var item))
            {
                item.Value = value;
                item.UpdatedAt = DateTime.Now;
            }
            else
            {
                _cache[key] = new SettingItem { Key = key, Value = value, UpdatedAt = DateTime.Now };
            }
        }
    }

    /// <summary>複数の設定値をまとめて保存する。</summary>
    public void SetMany(IEnumerable<KeyValuePair<string, string>> values)
    {
        foreach (var pair in values)
        {
            Set(pair.Key, pair.Value);
        }
    }
}
