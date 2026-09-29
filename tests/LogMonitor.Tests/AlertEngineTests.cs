using LogMonitor.Core.Models;
using LogMonitor.Core.Services;
using MatchTypes = LogMonitor.Core.Models.MatchType;

namespace LogMonitor.Tests;

public class AlertEngineTests
{
    private static LogEntry Entry(string severity, string message, DateTime? at = null, int? serverId = 1, int? sourceId = 10)
    {
        var timestamp = at ?? new DateTime(2026, 9, 22, 10, 0, 0);
        return new LogEntry
        {
            ServerId = serverId,
            SourceId = sourceId,
            ServerName = "SRV-APP01",
            SourceName = "application",
            OccurredAt = timestamp,
            ReceivedAt = timestamp,
            SeverityCode = severity,
            SeverityRank = Severity.RankOf(severity),
            Message = message,
            RawLine = $"{timestamp:yyyy-MM-dd HH:mm:ss} [{severity}] {message}",
        };
    }

    /* ---------------- 適用範囲 ---------------- */

    [Fact]
    public void MatchesScope_サーバー指定なしは全サーバーが対象()
    {
        var rule = new AlertRule();
        Assert.True(AlertEngine.MatchesScope(rule, Entry(Severity.Error, "x", serverId: 99)));
    }

    [Fact]
    public void MatchesScope_サーバー指定は一致したものだけ()
    {
        var rule = new AlertRule { ServerId = 1 };
        Assert.True(AlertEngine.MatchesScope(rule, Entry(Severity.Error, "x", serverId: 1)));
        Assert.False(AlertEngine.MatchesScope(rule, Entry(Severity.Error, "x", serverId: 2)));
    }

    [Fact]
    public void MatchesScope_ログソース指定も効く()
    {
        var rule = new AlertRule { SourceId = 10 };
        Assert.True(AlertEngine.MatchesScope(rule, Entry(Severity.Error, "x", sourceId: 10)));
        Assert.False(AlertEngine.MatchesScope(rule, Entry(Severity.Error, "x", sourceId: 11)));
    }

    /* ---------------- 判定条件 ---------------- */

    [Fact]
    public void MatchesCondition_重大度方式は下限以上だけ通す()
    {
        var rule = new AlertRule { MatchTypeCode = MatchTypes.Severity, MinSeverity = Severity.Error };

        Assert.True(AlertEngine.MatchesCondition(rule, Entry(Severity.Error, "x")));
        Assert.True(AlertEngine.MatchesCondition(rule, Entry(Severity.Fatal, "x")));
        Assert.False(AlertEngine.MatchesCondition(rule, Entry(Severity.Warn, "x")));
    }

    [Fact]
    public void MatchesCondition_キーワードは大文字小文字を区別しない()
    {
        var rule = new AlertRule { MatchTypeCode = MatchTypes.Keyword, Pattern = "disk full;空き容量" };

        Assert.True(AlertEngine.MatchesCondition(rule, Entry(Severity.Info, "DISK FULL on drive C")));
        Assert.True(AlertEngine.MatchesCondition(rule, Entry(Severity.Info, "空き容量が不足しています")));
        Assert.False(AlertEngine.MatchesCondition(rule, Entry(Severity.Info, "正常に完了しました")));
    }

    [Fact]
    public void MatchesCondition_キーワード方式でも下限重大度が効く()
    {
        var rule = new AlertRule { MatchTypeCode = MatchTypes.Keyword, Pattern = "失敗", MinSeverity = Severity.Error };

        Assert.True(AlertEngine.MatchesCondition(rule, Entry(Severity.Error, "登録に失敗")));
        Assert.False(AlertEngine.MatchesCondition(rule, Entry(Severity.Info, "登録に失敗")));
    }

    [Fact]
    public void MatchesCondition_パターン未設定のキーワード方式は一致しない()
    {
        var rule = new AlertRule { MatchTypeCode = MatchTypes.Keyword, Pattern = null };
        Assert.False(AlertEngine.MatchesCondition(rule, Entry(Severity.Error, "何か")));
    }

    [Fact]
    public void MatchesCondition_正規表現で判定できる()
    {
        var rule = new AlertRule
        {
            MatchTypeCode = MatchTypes.Regex,
            Pattern = "(?i)(service|サービス).*(stopped|停止)",
        };

        Assert.True(AlertEngine.MatchesCondition(rule, Entry(Severity.Info, "Service W3SVC stopped unexpectedly")));
        Assert.True(AlertEngine.MatchesCondition(rule, Entry(Severity.Info, "サービスが停止しました")));
        Assert.False(AlertEngine.MatchesCondition(rule, Entry(Severity.Info, "サービスを開始しました")));
    }

    [Fact]
    public void MatchesCondition_壊れた正規表現は一致させない()
    {
        var rule = new AlertRule { MatchTypeCode = MatchTypes.Regex, Pattern = "([a-z" };
        Assert.False(AlertEngine.MatchesCondition(rule, Entry(Severity.Error, "abc")));
    }

    [Fact]
    public void MatchesCondition_未知の判定方式は一致させない()
    {
        var rule = new AlertRule { MatchTypeCode = "unknown" };
        Assert.False(AlertEngine.MatchesCondition(rule, Entry(Severity.Fatal, "x")));
    }

    /* ---------------- しきい値・期間・抑止 ---------------- */

    private static AlertRule CountRule(int threshold, int window, int cooldown) => new()
    {
        RuleId = 1,
        RuleName = "件数ルール",
        MatchTypeCode = MatchTypes.Count,
        MinSeverity = Severity.Warn,
        ThresholdCount = threshold,
        WindowSeconds = window,
        CooldownSeconds = cooldown,
        AlertSeverity = Severity.Warn,
    };

    [Fact]
    public void DetectAlerts_しきい値未満では鳴らさない()
    {
        var engine = AlertEngine.CreateForRuleTest([CountRule(3, 60, 0)]);
        var now = new DateTime(2026, 9, 22, 10, 0, 0);

        var raised = engine.DetectAlerts([Entry(Severity.Warn, "a", now), Entry(Severity.Warn, "b", now)], now);

        Assert.Empty(raised);
    }

    [Fact]
    public void DetectAlerts_しきい値に達したら鳴らす()
    {
        var engine = AlertEngine.CreateForRuleTest([CountRule(3, 60, 0)]);
        var now = new DateTime(2026, 9, 22, 10, 0, 0);

        var raised = engine.DetectAlerts(
            [Entry(Severity.Warn, "a", now), Entry(Severity.Warn, "b", now), Entry(Severity.Warn, "c", now)],
            now);

        var alert = Assert.Single(raised);
        Assert.Equal(3, alert.Alert.MatchedCount);
        Assert.Equal(Severity.Warn, alert.Alert.SeverityCode);
    }

    [Fact]
    public void DetectAlerts_複数回に分けて受信してもウィンドウ内なら合算する()
    {
        var engine = AlertEngine.CreateForRuleTest([CountRule(3, 60, 0)]);
        var now = new DateTime(2026, 9, 22, 10, 0, 0);

        Assert.Empty(engine.DetectAlerts([Entry(Severity.Warn, "a", now)], now));
        Assert.Empty(engine.DetectAlerts([Entry(Severity.Warn, "b", now.AddSeconds(10))], now.AddSeconds(10)));
        var raised = engine.DetectAlerts([Entry(Severity.Warn, "c", now.AddSeconds(20))], now.AddSeconds(20));

        Assert.Single(raised);
    }

    [Fact]
    public void DetectAlerts_判定期間から外れた古いログは数えない()
    {
        var engine = AlertEngine.CreateForRuleTest([CountRule(3, 60, 0)]);
        var start = new DateTime(2026, 9, 22, 10, 0, 0);

        engine.DetectAlerts([Entry(Severity.Warn, "a", start), Entry(Severity.Warn, "b", start)], start);

        // 2 分後には最初の 2 件は期間外。新しい 1 件だけでは鳴らない
        var later = start.AddMinutes(2);
        var raised = engine.DetectAlerts([Entry(Severity.Warn, "c", later)], later);

        Assert.Empty(raised);
    }

    [Fact]
    public void DetectAlerts_クールダウン中は再通知しない()
    {
        var engine = AlertEngine.CreateForRuleTest([CountRule(1, 60, 300)]);
        var now = new DateTime(2026, 9, 22, 10, 0, 0);

        Assert.Single(engine.DetectAlerts([Entry(Severity.Error, "a", now)], now));

        var soon = now.AddSeconds(60);
        Assert.Empty(engine.DetectAlerts([Entry(Severity.Error, "b", soon)], soon));
    }

    [Fact]
    public void DetectAlerts_クールダウンを過ぎれば再び通知する()
    {
        var engine = AlertEngine.CreateForRuleTest([CountRule(1, 60, 300)]);
        var now = new DateTime(2026, 9, 22, 10, 0, 0);

        Assert.Single(engine.DetectAlerts([Entry(Severity.Error, "a", now)], now));

        var later = now.AddSeconds(301);
        Assert.Single(engine.DetectAlerts([Entry(Severity.Error, "b", later)], later));
    }

    [Fact]
    public void DetectAlerts_鳴った後はウィンドウを空にして重複を防ぐ()
    {
        var engine = AlertEngine.CreateForRuleTest([CountRule(2, 600, 0)]);
        var now = new DateTime(2026, 9, 22, 10, 0, 0);

        Assert.Single(engine.DetectAlerts([Entry(Severity.Warn, "a", now), Entry(Severity.Warn, "b", now)], now));

        // 直後に 1 件だけ来ても、前回分は消えているので鳴らない
        Assert.Empty(engine.DetectAlerts([Entry(Severity.Warn, "c", now.AddSeconds(1))], now.AddSeconds(1)));
    }

    [Fact]
    public void DetectAlerts_複数ルールがそれぞれ独立して判定される()
    {
        var severityRule = new AlertRule
        {
            RuleId = 1,
            RuleName = "ERROR 検知",
            MatchTypeCode = MatchTypes.Severity,
            MinSeverity = Severity.Error,
            ThresholdCount = 1,
            WindowSeconds = 60,
            CooldownSeconds = 0,
            AlertSeverity = Severity.Error,
        };
        var keywordRule = new AlertRule
        {
            RuleId = 2,
            RuleName = "ディスク枯渇",
            MatchTypeCode = MatchTypes.Keyword,
            Pattern = "disk full",
            ThresholdCount = 1,
            WindowSeconds = 60,
            CooldownSeconds = 0,
            AlertSeverity = Severity.Critical,
        };

        var engine = AlertEngine.CreateForRuleTest([severityRule, keywordRule]);
        var now = new DateTime(2026, 9, 22, 10, 0, 0);

        var raised = engine.DetectAlerts([Entry(Severity.Error, "disk full on C:", now)], now);

        Assert.Equal(2, raised.Count);
        Assert.Contains(raised, x => x.Rule.RuleId == 1);
        Assert.Contains(raised, x => x.Rule.RuleId == 2);
    }

    /* ---------------- 本文の組み立て ---------------- */

    [Fact]
    public void BuildAlert_件数と抜粋を本文に入れる()
    {
        var rule = CountRule(2, 60, 0);
        var now = new DateTime(2026, 9, 22, 10, 0, 0);
        var matched = new List<LogEntry>
        {
            Entry(Severity.Warn, "1 件目", now),
            Entry(Severity.Warn, "2 件目", now.AddSeconds(1)),
        };

        var alert = AlertEngine.BuildAlert(rule, matched, now);

        Assert.Equal(2, alert.MatchedCount);
        Assert.Contains("件数ルール", alert.Title);
        Assert.Contains("2 件", alert.Title);
        Assert.Contains("該当ログ", alert.Detail);
        Assert.Contains("2 件目", alert.SampleMessage);
        Assert.Equal("SRV-APP01", alert.ServerName);
        Assert.Equal("open", alert.Status);
    }

    [Fact]
    public void BuildAlert_1件のときは件数を題名に付けない()
    {
        var rule = CountRule(1, 60, 0);
        var now = new DateTime(2026, 9, 22, 10, 0, 0);

        var alert = AlertEngine.BuildAlert(rule, [Entry(Severity.Error, "失敗", now)], now);

        Assert.Equal("件数ルール", alert.Title);
    }

    /* ---------------- ルールの試し打ち ---------------- */

    [Fact]
    public void TestRule_該当するログだけ返す()
    {
        var rule = new AlertRule { MatchTypeCode = MatchTypes.Severity, MinSeverity = Severity.Error };
        var entries = new List<LogEntry>
        {
            Entry(Severity.Info, "a"),
            Entry(Severity.Error, "b"),
            Entry(Severity.Fatal, "c"),
        };

        var matched = AlertEngine.TestRule(rule, entries);

        Assert.Equal(2, matched.Count);
    }
}
