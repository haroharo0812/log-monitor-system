using LogMonitor.Core.Models;
using LogMonitor.Core.Services;

namespace LogMonitor.Tests;

public class LogLineParserTests
{
    private static readonly DateTime Fallback = new(2026, 9, 22, 12, 0, 0);

    [Fact]
    public void Parse_ハイフン区切りの日時を読み取る()
    {
        var parsed = LogLineParser.Parse("2026-09-22 10:20:30.123 [ERROR] 受注登録に失敗しました", Fallback);

        Assert.True(parsed.TimestampFound);
        Assert.Equal(new DateTime(2026, 9, 22, 10, 20, 30, 123), parsed.Timestamp);
        Assert.Equal(Severity.Error, parsed.Severity);
        Assert.Equal("受注登録に失敗しました", parsed.Message);
    }

    [Fact]
    public void Parse_スラッシュ区切りとT区切りも読み取る()
    {
        Assert.True(LogLineParser.Parse("2026/09/22 10:20:30 INFO ok", Fallback).TimestampFound);
        Assert.True(LogLineParser.Parse("2026-09-22T10:20:30 INFO ok", Fallback).TimestampFound);
    }

    [Fact]
    public void Parse_syslog形式の日時を読み取る()
    {
        var parsed = LogLineParser.Parse("Sep 22 10:20:30 host01 sshd[1234]: Failed password", Fallback);

        Assert.True(parsed.TimestampFound);
        Assert.Equal(2026, parsed.Timestamp.Year);
        Assert.Equal(9, parsed.Timestamp.Month);
        Assert.Equal(22, parsed.Timestamp.Day);
    }

    [Fact]
    public void Parse_日時が無ければ読み取り時刻を使う()
    {
        var parsed = LogLineParser.Parse("バッチ処理を開始しました", Fallback);

        Assert.False(parsed.TimestampFound);
        Assert.Equal(Fallback, parsed.Timestamp);
        Assert.Equal(Severity.Info, parsed.Severity);
    }

    [Theory]
    [InlineData("2026-09-22 10:00:00 WARN ディスク残量が少なくなっています", "WARN")]
    [InlineData("2026-09-22 10:00:00 | FATAL | 停止します", "FATAL")]
    [InlineData("2026-09-22 10:00:00 <CRITICAL> 異常", "CRITICAL")]
    [InlineData("2026-09-22 10:00:00 DEBUG: 詳細", "DEBUG")]
    public void Parse_さまざまな囲み記号の重大度を読み取る(string line, string expected)
        => Assert.Equal(expected, LogLineParser.Parse(line, Fallback).Severity);

    [Fact]
    public void Parse_重大度表記が無い例外行はERROR扱いにする()
    {
        var parsed = LogLineParser.Parse("Unhandled exception: System.NullReferenceException at Foo()", Fallback);
        Assert.Equal(Severity.Error, parsed.Severity);
    }

    [Fact]
    public void Parse_重大度も例外も無ければ既定値を使う()
    {
        var parsed = LogLineParser.Parse("処理件数 100 件", Fallback, Severity.Debug);
        Assert.Equal(Severity.Debug, parsed.Severity);
    }

    [Fact]
    public void Parse_本文が空になる行は元の行を残す()
    {
        var parsed = LogLineParser.Parse("2026-09-22 10:20:30 [INFO]", Fallback);
        Assert.False(string.IsNullOrWhiteSpace(parsed.Message));
    }

    [Fact]
    public void Parse_改行は取り除く()
    {
        var parsed = LogLineParser.Parse("2026-09-22 10:20:30 INFO ok\r\n", Fallback);
        Assert.DoesNotContain("\r", parsed.RawLine);
        Assert.DoesNotContain("\n", parsed.RawLine);
    }

    [Fact]
    public void Truncate_指定長で切り詰める()
    {
        Assert.Equal("abcde", LogLineParser.Truncate("abcdefghij", 5));
        Assert.Equal("abc", LogLineParser.Truncate("abc", 10));
        Assert.Equal(string.Empty, LogLineParser.Truncate(null, 10));
    }
}
