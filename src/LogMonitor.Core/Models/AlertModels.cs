namespace LogMonitor.Core.Models;

/// <summary>異常判定の方式。</summary>
public static class MatchType
{
    /// <summary>重大度が min_severity 以上。</summary>
    public const string Severity = "severity";

    /// <summary>キーワード（; 区切りのいずれか）を含む。</summary>
    public const string Keyword = "keyword";

    /// <summary>正規表現に一致。</summary>
    public const string Regex = "regex";

    /// <summary>重大度条件に一致した件数が期間内にしきい値以上。</summary>
    public const string Count = "count";

    public static readonly string[] All = [Severity, Keyword, Regex, Count];

    public static string DisplayName(string? value) => value switch
    {
        Severity => "重大度",
        Keyword => "キーワード",
        Regex => "正規表現",
        Count => "件数しきい値",
        _ => value ?? string.Empty,
    };
}

/// <summary>異常判定ルール。</summary>
public sealed class AlertRule
{
    public int RuleId { get; set; }
    public string RuleName { get; set; } = string.Empty;
    public int? ServerId { get; set; }
    public int? SourceId { get; set; }
    public string MatchTypeCode { get; set; } = MatchType.Severity;
    public string? Pattern { get; set; }
    public string? MinSeverity { get; set; }
    public int ThresholdCount { get; set; } = 1;
    public int WindowSeconds { get; set; } = 60;
    public int CooldownSeconds { get; set; } = 300;
    public string AlertSeverity { get; set; } = Models.Severity.Error;
    public bool NotifyMail { get; set; } = true;
    public bool NotifyTeams { get; set; } = true;
    public string? MailTo { get; set; }
    public bool IsEnabled { get; set; } = true;
    public int SortNo { get; set; }
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    /// <summary>キーワード方式の判定語を分解する。</summary>
    public IReadOnlyList<string> KeywordList()
    {
        if (string.IsNullOrWhiteSpace(Pattern))
        {
            return [];
        }

        return Pattern
            .Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim())
            .Where(x => x.Length > 0)
            .ToList();
    }

    /// <summary>設定内容の妥当性を検査する。問題があればメッセージを返す。</summary>
    public List<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(RuleName))
        {
            errors.Add("ルール名は必須です。");
        }

        if (!MatchType.All.Contains(MatchTypeCode))
        {
            errors.Add($"判定方式 '{MatchTypeCode}' は使用できません。");
        }

        if (MatchTypeCode is MatchType.Keyword or MatchType.Regex && string.IsNullOrWhiteSpace(Pattern))
        {
            errors.Add("キーワード／正規表現の判定にはパターンの入力が必要です。");
        }

        if (MatchTypeCode == MatchType.Regex && !string.IsNullOrWhiteSpace(Pattern))
        {
            try
            {
                _ = System.Text.RegularExpressions.Regex.Match(string.Empty, Pattern,
                    System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(200));
            }
            catch (ArgumentException ex)
            {
                errors.Add("正規表現が不正です: " + ex.Message);
            }
        }

        if (ThresholdCount < 1)
        {
            errors.Add("しきい値件数は 1 以上にしてください。");
        }

        if (WindowSeconds < 1)
        {
            errors.Add("判定期間は 1 秒以上にしてください。");
        }

        if (CooldownSeconds < 0)
        {
            errors.Add("再通知抑止時間は 0 以上にしてください。");
        }

        if (!NotifyMail && !NotifyTeams)
        {
            errors.Add("メールと Teams の少なくとも一方を通知先に指定してください。");
        }

        return errors;
    }

    public string ConditionDisplay => MatchTypeCode switch
    {
        MatchType.Severity => $"重大度 {MinSeverity} 以上",
        MatchType.Keyword => $"キーワード: {Pattern}",
        MatchType.Regex => $"正規表現: {Pattern}",
        MatchType.Count => $"重大度 {MinSeverity} 以上が {WindowSeconds} 秒で {ThresholdCount} 件",
        _ => string.Empty,
    };
}

/// <summary>発生したアラート。</summary>
public sealed class Alert
{
    public int AlertId { get; set; }
    public int? RuleId { get; set; }
    public string RuleName { get; set; } = string.Empty;
    public int? ServerId { get; set; }
    public string? ServerName { get; set; }
    public DateTime RaisedAt { get; set; } = DateTime.Now;
    public string SeverityCode { get; set; } = Severity.Error;
    public string Title { get; set; } = string.Empty;
    public string? Detail { get; set; }
    public int MatchedCount { get; set; } = 1;
    public int WindowSeconds { get; set; }
    public long? FirstLogId { get; set; }
    public long? LastLogId { get; set; }
    public string? SampleMessage { get; set; }
    public string Status { get; set; } = "open";
    public DateTime? AcknowledgedAt { get; set; }
    public string? AcknowledgedBy { get; set; }
    public DateTime? ClosedAt { get; set; }
    public string? Note { get; set; }

    public List<NotificationRecord> Notifications { get; set; } = [];
}

/// <summary>通知 1 件の送信記録。</summary>
public sealed class NotificationRecord
{
    public const string ChannelMail = "mail";
    public const string ChannelTeams = "teams";

    public int NotificationId { get; set; }
    public int AlertId { get; set; }
    public string Channel { get; set; } = ChannelMail;
    public string? Destination { get; set; }
    public string? Subject { get; set; }
    public string? Body { get; set; }
    public string Status { get; set; } = "pending";
    public int AttemptCount { get; set; }
    public DateTime? SentAt { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTime CreatedAt { get; set; }

    public string ChannelDisplay => Channel == ChannelTeams ? "Teams" : "メール";
}

/// <summary>アラート一覧の絞り込み条件。</summary>
public sealed class AlertSearchCondition
{
    public int? ServerId { get; set; }
    public string? Status { get; set; }
    public string? MinSeverity { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public int MaxRows { get; set; } = 300;
}
