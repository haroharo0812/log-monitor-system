using System.Text;
using System.Text.RegularExpressions;
using LogMonitor.Core.Models;
using LogMonitor.Core.Repositories;
using MatchType = LogMonitor.Core.Models.MatchType;

namespace LogMonitor.Core.Services;

/// <summary>
/// (5) 異常判定。受信したログをルールに突き合わせ、しきい値に達したらアラートを起こす。
/// 判定期間は「直近 N 秒のスライディングウィンドウ」、
/// 同じルールの鳴り続けは「再通知抑止（クールダウン）」で抑える。
/// </summary>
public sealed class AlertEngine
{
    private readonly AlertRepository _alerts;
    private readonly NotificationService _notifications;
    private readonly Lock _gate = new();
    private readonly Dictionary<int, List<LogEntry>> _windows = [];
    private readonly Dictionary<int, DateTime> _lastRaised = [];
    private List<AlertRule> _rules = [];

    public AlertEngine(AlertRepository alerts, NotificationService notifications)
    {
        _alerts = alerts;
        _notifications = notifications;
        ReloadRules();
    }

    /// <summary>
    /// 判定ロジックだけを試験するための生成方法。DB も通知も使わないため
    /// <see cref="DetectAlerts"/> 以外は呼べない。
    /// </summary>
    internal static AlertEngine CreateForRuleTest(IEnumerable<AlertRule> rules)
        => new(rules);

    private AlertEngine(IEnumerable<AlertRule> rules)
    {
        _alerts = null!;
        _notifications = null!;
        _rules = rules.ToList();
    }

    /// <summary>アラートが発生したときに発火する（画面の更新用）。</summary>
    public event EventHandler<Alert>? AlertRaised;

    /// <summary>通知の送信が終わったときに発火する。</summary>
    public event EventHandler<(Alert Alert, IReadOnlyList<NotificationResult> Results)>? Notified;

    public IReadOnlyList<AlertRule> Rules
    {
        get
        {
            lock (_gate)
            {
                return _rules.ToList();
            }
        }
    }

    /// <summary>DB からルールを読み直す。クールダウンの状態も DB の実績から復元する。</summary>
    public void ReloadRules()
    {
        var rules = _alerts.GetRules(onlyEnabled: true);
        var lastRaised = _alerts.GetLastRaisedAtByRule();

        lock (_gate)
        {
            _rules = rules;
            _windows.Clear();
            _lastRaised.Clear();
            foreach (var pair in lastRaised)
            {
                _lastRaised[pair.Key] = pair.Value;
            }
        }
    }

    /// <summary>
    /// ログの束を判定する。発生したアラートを返し、通知は呼び出し側で待てるよう Task で返す。
    /// </summary>
    public async Task<List<Alert>> EvaluateAsync(IReadOnlyList<LogEntry> entries, Func<LogEntry, string?>? sourceLabelResolver = null, CancellationToken cancellationToken = default)
    {
        var raised = DetectAlerts(entries, DateTime.Now);

        foreach (var (alert, rule, sample) in raised)
        {
            alert.AlertId = _alerts.InsertAlert(alert);
            AlertRaised?.Invoke(this, alert);

            var label = sample is null ? null : sourceLabelResolver?.Invoke(sample);
            try
            {
                var results = await _notifications.NotifyAsync(alert, rule, label, cancellationToken).ConfigureAwait(false);
                Notified?.Invoke(this, (alert, results));
            }
            catch (Exception ex)
            {
                // 通知の失敗で監視を止めない
                Notified?.Invoke(this, (alert, new List<NotificationResult>
                {
                    new("unknown", false, null, ex.Message, 0),
                }));
            }
        }

        return raised.Select(x => x.Alert).ToList();
    }

    /// <summary>
    /// 判定だけを行う（DB 書き込み・通知なし）。単体試験と「ルールの試し打ち」に使う。
    /// </summary>
    internal List<(Alert Alert, AlertRule Rule, LogEntry? Sample)> DetectAlerts(IReadOnlyList<LogEntry> entries, DateTime now)
    {
        var raised = new List<(Alert, AlertRule, LogEntry?)>();

        lock (_gate)
        {
            foreach (var rule in _rules)
            {
                if (!_windows.TryGetValue(rule.RuleId, out var window))
                {
                    window = [];
                    _windows[rule.RuleId] = window;
                }

                foreach (var entry in entries)
                {
                    if (MatchesScope(rule, entry) && MatchesCondition(rule, entry))
                    {
                        window.Add(entry);
                    }
                }

                // 判定期間から外れたものを捨てる
                var limit = now.AddSeconds(-rule.WindowSeconds);
                window.RemoveAll(x => x.ReceivedAt < limit);

                if (window.Count < rule.ThresholdCount)
                {
                    continue;
                }

                // 再通知抑止（クールダウン）中なら鳴らさない
                if (_lastRaised.TryGetValue(rule.RuleId, out var last)
                    && (now - last).TotalSeconds < rule.CooldownSeconds)
                {
                    continue;
                }

                var matched = window.ToList();
                var alert = BuildAlert(rule, matched, now);
                _lastRaised[rule.RuleId] = now;
                window.Clear();
                raised.Add((alert, rule, matched.LastOrDefault()));
            }
        }

        return raised;
    }

    /* ---------------- 判定ロジック ---------------- */

    /// <summary>ルールの適用範囲（サーバー／ログソース）に合致するか。</summary>
    internal static bool MatchesScope(AlertRule rule, LogEntry entry)
    {
        if (rule.ServerId is > 0 && entry.ServerId != rule.ServerId)
        {
            return false;
        }

        if (rule.SourceId is > 0 && entry.SourceId != rule.SourceId)
        {
            return false;
        }

        return true;
    }

    /// <summary>判定方式ごとの条件に合致するか。</summary>
    internal static bool MatchesCondition(AlertRule rule, LogEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(rule.MinSeverity)
            && entry.SeverityRank < Severity.RankOf(rule.MinSeverity))
        {
            return false;
        }

        var text = entry.RawLine ?? entry.Message;

        switch (rule.MatchTypeCode)
        {
            case MatchType.Severity:
            case MatchType.Count:
                // 重大度の条件は上で判定済み。min_severity 未指定なら全件対象。
                return true;

            case MatchType.Keyword:
                var keywords = rule.KeywordList();
                if (keywords.Count == 0)
                {
                    return false;
                }

                foreach (var keyword in keywords)
                {
                    if (text.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                        || entry.Message.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }

                return false;

            case MatchType.Regex:
                if (string.IsNullOrWhiteSpace(rule.Pattern))
                {
                    return false;
                }

                try
                {
                    return Regex.IsMatch(text, rule.Pattern, RegexOptions.None, TimeSpan.FromMilliseconds(500));
                }
                catch (ArgumentException)
                {
                    return false;
                }
                catch (RegexMatchTimeoutException)
                {
                    return false;
                }

            default:
                return false;
        }
    }

    /// <summary>該当ログからアラートの本文を組み立てる。</summary>
    internal static Alert BuildAlert(AlertRule rule, IReadOnlyList<LogEntry> matched, DateTime now)
    {
        var sample = matched.LastOrDefault();
        var serverName = matched.Select(x => x.ServerName).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
        var serverId = matched.Select(x => x.ServerId).FirstOrDefault(x => x is > 0);

        var detail = new StringBuilder();
        detail.AppendLine($"判定条件: {rule.ConditionDisplay}");
        detail.AppendLine($"該当件数: {matched.Count} 件（直近 {rule.WindowSeconds} 秒）");
        var servers = matched
            .Select(x => x.ServerName ?? x.HostName ?? "(不明)")
            .Distinct()
            .Take(5)
            .ToList();
        detail.AppendLine($"対象サーバー: {string.Join(", ", servers)}");

        detail.AppendLine();
        detail.AppendLine("該当ログ（最大 5 件）:");
        foreach (var entry in matched.TakeLast(5))
        {
            detail.AppendLine($"  [{entry.OccurredAt:HH:mm:ss}] {entry.SeverityCode} {entry.SourceName}: {LogLineParser.Truncate(entry.Message, 200)}");
        }

        var title = matched.Count > 1
            ? $"{rule.RuleName}（{matched.Count} 件）"
            : rule.RuleName;

        return new Alert
        {
            RuleId = rule.RuleId,
            RuleName = rule.RuleName,
            ServerId = serverId,
            ServerName = serverName,
            RaisedAt = now,
            SeverityCode = rule.AlertSeverity,
            Title = title,
            Detail = detail.ToString(),
            MatchedCount = matched.Count,
            WindowSeconds = rule.WindowSeconds,
            FirstLogId = matched.FirstOrDefault()?.LogId,
            LastLogId = sample?.LogId,
            SampleMessage = sample is null
                ? null
                : $"[{sample.OccurredAt:yyyy-MM-dd HH:mm:ss}] {sample.SeverityCode} {sample.SourceName}: {sample.Message}",
            Status = "open",
        };
    }

    /// <summary>ルールの試し打ち（画面の「判定テスト」用）。DB も通知も使わない。</summary>
    public static List<LogEntry> TestRule(AlertRule rule, IEnumerable<LogEntry> entries)
        => entries.Where(x => MatchesScope(rule, x) && MatchesCondition(rule, x)).ToList();
}
