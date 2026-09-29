using LogMonitor.Core.Models;
using MatchTypes = LogMonitor.Core.Models.MatchType;

namespace LogMonitor.Tests;

public class AlertRuleTests
{
    private static AlertRule Valid() => new()
    {
        RuleName = "テストルール",
        MatchTypeCode = MatchTypes.Severity,
        MinSeverity = Severity.Error,
        ThresholdCount = 1,
        WindowSeconds = 60,
        CooldownSeconds = 300,
        AlertSeverity = Severity.Error,
        NotifyMail = true,
        NotifyTeams = true,
    };

    [Fact]
    public void Validate_妥当なルールはエラーなし()
        => Assert.Empty(Valid().Validate());

    [Fact]
    public void Validate_ルール名は必須()
    {
        var rule = Valid();
        rule.RuleName = "  ";
        Assert.Contains(rule.Validate(), x => x.Contains("ルール名"));
    }

    [Fact]
    public void Validate_未知の判定方式を弾く()
    {
        var rule = Valid();
        rule.MatchTypeCode = "something";
        Assert.Contains(rule.Validate(), x => x.Contains("判定方式"));
    }

    [Fact]
    public void Validate_キーワード方式はパターン必須()
    {
        var rule = Valid();
        rule.MatchTypeCode = MatchTypes.Keyword;
        rule.Pattern = null;
        Assert.Contains(rule.Validate(), x => x.Contains("パターン"));
    }

    [Fact]
    public void Validate_不正な正規表現を弾く()
    {
        var rule = Valid();
        rule.MatchTypeCode = MatchTypes.Regex;
        rule.Pattern = "([a-z";
        Assert.Contains(rule.Validate(), x => x.Contains("正規表現"));
    }

    [Fact]
    public void Validate_正しい正規表現は通す()
    {
        var rule = Valid();
        rule.MatchTypeCode = MatchTypes.Regex;
        rule.Pattern = @"^\[ERROR\].*失敗$";
        Assert.Empty(rule.Validate());
    }

    [Theory]
    [InlineData(0, "しきい値")]
    [InlineData(-1, "しきい値")]
    public void Validate_しきい値は1以上(int threshold, string expected)
    {
        var rule = Valid();
        rule.ThresholdCount = threshold;
        Assert.Contains(rule.Validate(), x => x.Contains(expected));
    }

    [Fact]
    public void Validate_判定期間は1秒以上()
    {
        var rule = Valid();
        rule.WindowSeconds = 0;
        Assert.Contains(rule.Validate(), x => x.Contains("判定期間"));
    }

    [Fact]
    public void Validate_抑止時間は0以上()
    {
        var rule = Valid();
        rule.CooldownSeconds = -1;
        Assert.Contains(rule.Validate(), x => x.Contains("再通知抑止"));
    }

    [Fact]
    public void Validate_通知先が無ければ弾く()
    {
        var rule = Valid();
        rule.NotifyMail = false;
        rule.NotifyTeams = false;
        Assert.Contains(rule.Validate(), x => x.Contains("通知先"));
    }

    [Fact]
    public void KeywordList_セミコロンで分解し空要素を捨てる()
    {
        var rule = Valid();
        rule.Pattern = " disk full ; ;空き容量 ;\n ディスク領域 ";

        var keywords = rule.KeywordList();

        Assert.Equal(3, keywords.Count);
        Assert.Equal("disk full", keywords[0]);
        Assert.Equal("空き容量", keywords[1]);
        Assert.Equal("ディスク領域", keywords[2]);
    }

    [Fact]
    public void KeywordList_未設定なら空を返す()
    {
        var rule = Valid();
        rule.Pattern = null;
        Assert.Empty(rule.KeywordList());
    }

    [Fact]
    public void ConditionDisplay_判定方式ごとに説明を返す()
    {
        var rule = Valid();
        Assert.Contains("ERROR 以上", rule.ConditionDisplay);

        rule.MatchTypeCode = MatchTypes.Keyword;
        rule.Pattern = "disk full";
        Assert.Contains("キーワード", rule.ConditionDisplay);

        rule.MatchTypeCode = MatchTypes.Regex;
        Assert.Contains("正規表現", rule.ConditionDisplay);

        rule.MatchTypeCode = MatchTypes.Count;
        rule.ThresholdCount = 10;
        rule.WindowSeconds = 300;
        Assert.Contains("300 秒で 10 件", rule.ConditionDisplay);
    }

    [Fact]
    public void DisplayName_すべての判定方式に日本語名がある()
    {
        foreach (var type in MatchTypes.All)
        {
            var name = MatchTypes.DisplayName(type);
            Assert.False(string.IsNullOrWhiteSpace(name));
            Assert.NotEqual(type, name);
        }
    }
}
