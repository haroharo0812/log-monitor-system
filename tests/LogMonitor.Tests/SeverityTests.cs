using LogMonitor.Core.Models;

namespace LogMonitor.Tests;

public class SeverityTests
{
    [Theory]
    [InlineData("ERROR", "ERROR")]
    [InlineData("error", "ERROR")]
    [InlineData("Err", "ERROR")]
    [InlineData("WARNING", "WARN")]
    [InlineData("[WARN]", "WARN")]
    [InlineData("INFORMATION", "INFO")]
    [InlineData("crit", "CRITICAL")]
    [InlineData("emergency", "FATAL")]
    [InlineData("致命的", "FATAL")]
    [InlineData("警告", "WARN")]
    public void Normalize_表記ゆれを正規コードへ寄せる(string input, string expected)
        => Assert.Equal(expected, Severity.Normalize(input));

    [Fact]
    public void Normalize_空文字はINFOになる()
    {
        Assert.Equal(Severity.Info, Severity.Normalize(null));
        Assert.Equal(Severity.Info, Severity.Normalize("   "));
    }

    [Fact]
    public void RankOf_深刻なほど大きい()
    {
        Assert.True(Severity.RankOf(Severity.Fatal) > Severity.RankOf(Severity.Critical));
        Assert.True(Severity.RankOf(Severity.Critical) > Severity.RankOf(Severity.Error));
        Assert.True(Severity.RankOf(Severity.Error) > Severity.RankOf(Severity.Warn));
        Assert.True(Severity.RankOf(Severity.Warn) > Severity.RankOf(Severity.Info));
        Assert.True(Severity.RankOf(Severity.Info) > Severity.RankOf(Severity.Debug));
        Assert.True(Severity.RankOf(Severity.Debug) > Severity.RankOf(Severity.Trace));
    }

    [Fact]
    public void RankOf_未知のコードはINFO相当()
        => Assert.Equal(Severity.RankOf(Severity.Info), Severity.RankOf("UNKNOWN_LEVEL"));

    [Theory]
    [InlineData("ERROR", "WARN", true)]
    [InlineData("WARN", "ERROR", false)]
    [InlineData("ERROR", "ERROR", true)]
    [InlineData("DEBUG", null, true)]
    public void IsAtLeast_下限との比較(string code, string? minimum, bool expected)
        => Assert.Equal(expected, Severity.IsAtLeast(code, minimum));

    [Fact]
    public void List_DBの定義と件数が一致する()
    {
        Assert.Equal(8, Severity.List.Count);
        Assert.Equal(Severity.List.Select(x => x.Rank).Distinct().Count(), Severity.List.Count);
    }

    [Fact]
    public void ColorOf_必ず色コードを返す()
    {
        foreach (var item in Severity.List)
        {
            Assert.StartsWith("#", Severity.ColorOf(item.Code));
        }
    }
}
