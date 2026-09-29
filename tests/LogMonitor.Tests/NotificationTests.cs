using System.Text;
using System.Text.Json;
using LogMonitor.Core.Models;
using LogMonitor.Core.Services;

namespace LogMonitor.Tests;

public class MailMessageTests
{
    [Theory]
    [InlineData("a@example.com", true)]
    [InlineData("a.b+c@example.co.jp", true)]
    [InlineData("a@@example.com", false)]
    [InlineData("@example.com", false)]
    [InlineData("a@", false)]
    [InlineData("a example@com", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidAddress_最低限の書式を確認する(string? address, bool expected)
        => Assert.Equal(expected, MailMessageData.IsValidAddress(address));

    [Fact]
    public void ParseAddressList_区切り文字で分解し重複を除く()
    {
        var list = MailMessageData.ParseAddressList("a@example.com; b@example.com , a@example.com\nc@example.com");

        Assert.Equal(3, list.Count);
        Assert.Contains("a@example.com", list);
        Assert.Contains("c@example.com", list);
    }

    [Fact]
    public void ParseAddressList_不正なアドレスは除外する()
    {
        var list = MailMessageData.ParseAddressList("good@example.com; bad-address; also@example.com");
        Assert.Equal(2, list.Count);
    }

    [Fact]
    public void ParseAddressList_空文字なら空リスト()
        => Assert.Empty(MailMessageData.ParseAddressList(null));
}

public class SmtpMailSenderTests
{
    private static SmtpSettings Settings() => new()
    {
        FromAddress = "logmonitor@example.local",
        FromName = "ログ監視システム",
    };

    [Fact]
    public void BuildMessage_必要なヘッダをすべて含む()
    {
        var message = new MailMessageData
        {
            To = ["ops@example.local"],
            Subject = "[ログ監視] ERROR 発生",
            Body = "本文です。",
        };

        var text = SmtpMailSender.BuildMessage(Settings(), message);

        Assert.Contains("From: ", text);
        Assert.Contains("To: ops@example.local", text);
        Assert.Contains("Subject: ", text);
        Assert.Contains("MIME-Version: 1.0", text);
        Assert.Contains("Content-Type: text/plain; charset=UTF-8", text);
        Assert.Contains("Content-Transfer-Encoding: base64", text);
        Assert.Contains("Message-ID: <", text);
    }

    [Fact]
    public void BuildMessage_本文はBase64で復号できる()
    {
        var message = new MailMessageData
        {
            To = ["ops@example.local"],
            Subject = "件名",
            Body = "日本語の本文です。\r\n2 行目。",
        };

        var text = SmtpMailSender.BuildMessage(Settings(), message);
        var separator = text.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
        var body = text[separator..].Replace("\r\n", string.Empty);

        Assert.Equal("日本語の本文です。\r\n2 行目。", Encoding.UTF8.GetString(Convert.FromBase64String(body)));
    }

    [Fact]
    public void BuildMessage_Base64本文は76文字ごとに折り返す()
    {
        var message = new MailMessageData
        {
            To = ["ops@example.local"],
            Subject = "件名",
            Body = new string('a', 1000),
        };

        var text = SmtpMailSender.BuildMessage(Settings(), message);
        var separator = text.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
        var lines = text[separator..].Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.All(lines, line => Assert.True(line.Length <= 76));
        Assert.True(lines.Length > 1);
    }

    [Fact]
    public void BuildMessage_HTML指定でContentTypeが変わる()
    {
        var message = new MailMessageData
        {
            To = ["ops@example.local"],
            Subject = "件名",
            Body = "<p>本文</p>",
            IsHtml = true,
        };

        Assert.Contains("Content-Type: text/html; charset=UTF-8", SmtpMailSender.BuildMessage(Settings(), message));
    }

    [Fact]
    public void EncodeHeader_日本語はMIMEエンコードする()
    {
        var encoded = SmtpMailSender.EncodeHeader("ログ監視システム");

        Assert.StartsWith("=?UTF-8?B?", encoded);
        Assert.EndsWith("?=", encoded);
        var payload = encoded["=?UTF-8?B?".Length..^2];
        Assert.Equal("ログ監視システム", Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
    }

    [Fact]
    public void EncodeHeader_ASCIIのみならそのまま返す()
    {
        Assert.Equal("Alert from LogMonitor", SmtpMailSender.EncodeHeader("Alert from LogMonitor"));
        Assert.Equal(string.Empty, SmtpMailSender.EncodeHeader(string.Empty));
    }

    [Fact]
    public async Task SendAsync_宛先が無ければ例外にする()
    {
        var sender = new SmtpMailSender();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => sender.SendAsync(Settings(), new MailMessageData { Subject = "x", Body = "y" }));
    }
}

public class TeamsNotifierTests
{
    private static Alert SampleAlert() => new()
    {
        AlertId = 12,
        RuleName = "ERROR 以上のログを検知",
        ServerName = "SRV-APP01",
        RaisedAt = new DateTime(2026, 9, 22, 10, 30, 0),
        SeverityCode = Severity.Error,
        Title = "ERROR 以上のログを検知（3 件）",
        Detail = "詳細テキスト",
        MatchedCount = 3,
        WindowSeconds = 60,
        SampleMessage = "[2026-09-22 10:29:58] ERROR application: 受注登録に失敗しました",
    };

    [Fact]
    public void BuildPayload_AdaptiveCardの構造になっている()
    {
        var json = TeamsNotifier.BuildPayload("adaptive", SampleAlert(), "application (app.log)");

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("message", root.GetProperty("type").GetString());
        var attachment = root.GetProperty("attachments")[0];
        Assert.Equal("application/vnd.microsoft.card.adaptive", attachment.GetProperty("contentType").GetString());

        var content = attachment.GetProperty("content");
        Assert.Equal("AdaptiveCard", content.GetProperty("type").GetString());
        Assert.Equal("1.4", content.GetProperty("version").GetString());
        Assert.True(content.GetProperty("body").GetArrayLength() >= 2);
    }

    [Fact]
    public void BuildPayload_AdaptiveCardにログソース名が入る()
    {
        var json = TeamsNotifier.BuildPayload("adaptive", SampleAlert(), "application (app.log)");
        Assert.Contains("application (app.log)", json);
        Assert.Contains("ログソース", json);
    }

    [Fact]
    public void BuildPayload_MessageCard形式も生成できる()
    {
        var json = TeamsNotifier.BuildPayload("messagecard", SampleAlert(), null);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("MessageCard", root.GetProperty("@type").GetString());
        Assert.Equal("https://schema.org/extensions", root.GetProperty("@context").GetString());
        Assert.Contains("ERROR", root.GetProperty("title").GetString());
        Assert.True(root.GetProperty("sections")[0].GetProperty("facts").GetArrayLength() >= 5);
    }

    [Fact]
    public void BuildPayload_日本語がエスケープされず読める形で入る()
    {
        var json = TeamsNotifier.BuildPayload("adaptive", SampleAlert(), null);
        Assert.Contains("発生日時", json);
        Assert.DoesNotContain("\\u767a", json);
    }

    [Fact]
    public async Task SendAsync_URL未設定なら例外にする()
    {
        var notifier = new TeamsNotifier();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => notifier.SendAsync(new TeamsSettings { WebhookUrl = string.Empty }, SampleAlert(), null));
    }
}

public class NotificationBodyTests
{
    private static Alert SampleAlert() => new()
    {
        AlertId = 7,
        RuleName = "ディスク空き容量の枯渇",
        ServerName = "SRV-DB01",
        RaisedAt = new DateTime(2026, 9, 22, 2, 15, 0),
        SeverityCode = Severity.Critical,
        Title = "ディスク空き容量の枯渇",
        Detail = "判定条件: キーワード: disk full",
        MatchedCount = 1,
        WindowSeconds = 60,
        SampleMessage = "[2026-09-22 02:14:59] CRITICAL sqlserver-error: disk full on E:",
    };

    [Fact]
    public void BuildSubject_重大度と題名を含む()
    {
        var subject = NotificationService.BuildSubject(SampleAlert());

        Assert.StartsWith("[ログ監視]", subject);
        Assert.Contains("CRITICAL", subject);
        Assert.Contains("ディスク空き容量の枯渇", subject);
    }

    [Fact]
    public void BuildMailBody_必要な項目を並べる()
    {
        var rule = new AlertRule
        {
            RuleName = "ディスク空き容量の枯渇",
            MatchTypeCode = MatchTypes.Keyword,
            Pattern = "disk full",
            CooldownSeconds = 600,
        };

        var body = NotificationService.BuildMailBody(SampleAlert(), rule, "sqlserver-error (ERRORLOG)");

        Assert.Contains("■ 概要", body);
        Assert.Contains("2026-09-22 02:15:00", body);
        Assert.Contains("SRV-DB01", body);
        Assert.Contains("sqlserver-error (ERRORLOG)", body);
        Assert.Contains("■ 判定条件", body);
        Assert.Contains("600 秒", body);
        Assert.Contains("■ 該当ログ（抜粋）", body);
        Assert.Contains("disk full on E:", body);
        Assert.Contains("アラート番号: 7", body);
    }

    [Fact]
    public void BuildMailBody_ルール未指定でも本文を作れる()
    {
        var body = NotificationService.BuildMailBody(SampleAlert(), null, null);

        Assert.Contains("■ 概要", body);
        Assert.DoesNotContain("■ 判定条件", body);
    }
}

file static class MatchTypes
{
    public const string Keyword = LogMonitor.Core.Models.MatchType.Keyword;
}
