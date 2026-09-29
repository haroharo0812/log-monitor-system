using System.Diagnostics;
using System.Runtime.Versioning;
using LogMonitor.Core.Models;
using LogMonitor.Core.Services;

namespace LogMonitor.Agent;

/// <summary>
/// Windows イベントログ（System / Application など）を追いかける。
/// 読み取りには権限が要る場合があるため、失敗しても他のソースは止めない。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class EventLogTailer
{
    private readonly SourceConfig _source;
    private int _lastIndex = -1;
    private bool _initialized;

    public EventLogTailer(SourceConfig source) => _source = source;

    public string SourceName => _source.Name;

    public string LogName => _source.Path;

    public string? LastError { get; private set; }

    public List<AgentLogItem> ReadNewEntries()
    {
        var items = new List<AgentLogItem>();

        try
        {
            using var log = new EventLog(_source.Path);
            var entries = log.Entries;
            var count = entries.Count;
            if (count == 0)
            {
                LastError = null;
                return items;
            }

            if (!_initialized)
            {
                _lastIndex = _source.ReadFromBeginning ? -1 : entries[count - 1].Index;
                _initialized = true;
                if (!_source.ReadFromBeginning)
                {
                    return items;
                }
            }

            var minRank = Severity.RankOf(_source.MinSeverity);

            for (var i = 0; i < count; i++)
            {
                var entry = entries[i];
                if (entry.Index <= _lastIndex)
                {
                    continue;
                }

                _lastIndex = entry.Index;
                var severity = MapSeverity(entry.EntryType);
                if (Severity.RankOf(severity) < minRank)
                {
                    continue;
                }

                var message = $"{entry.Source}: {entry.Message}".Replace("\r\n", " ").Replace('\n', ' ');
                items.Add(new AgentLogItem
                {
                    SourceName = _source.Name,
                    Timestamp = new DateTimeOffset(entry.TimeGenerated, TimeZoneInfo.Local.GetUtcOffset(entry.TimeGenerated)),
                    Severity = severity,
                    Message = LogLineParser.Truncate(message, 2000),
                    RawLine = LogLineParser.Truncate($"[{entry.TimeGenerated:yyyy-MM-dd HH:mm:ss}] {entry.EntryType} {message}", 4000),
                });
            }

            LastError = null;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }

        return items;
    }

    /// <summary>イベントログの種別を重大度へ対応付ける。</summary>
    internal static string MapSeverity(EventLogEntryType type) => type switch
    {
        EventLogEntryType.Error => Severity.Error,
        EventLogEntryType.Warning => Severity.Warn,
        EventLogEntryType.FailureAudit => Severity.Warn,
        EventLogEntryType.SuccessAudit => Severity.Info,
        _ => Severity.Info,
    };
}
