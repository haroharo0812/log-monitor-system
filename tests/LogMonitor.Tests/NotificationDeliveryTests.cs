using System.Net;
using System.Net.Sockets;
using System.Text;
using LogMonitor.Core.Models;
using LogMonitor.Core.Services;

namespace LogMonitor.Tests;

/// <summary>
/// 実際に TCP / HTTP で通信して、メール送信と Teams 通知が成立することを確認する。
/// 外部サービスには一切つながず、試験内に立てた受信側とだけやり取りする。
/// </summary>
public class NotificationDeliveryTests
{
    /* ---------------- SMTP ---------------- */

    /// <summary>試験用の最小 SMTP 受信サーバー。受け取った本文を返す。</summary>
    private static (int Port, Task<string> Received, CancellationTokenSource Cts) StartSmtpStub(bool requireAuth = false)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        var task = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(cts.Token);
            listener.Stop();
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
            await using var writer = new StreamWriter(stream, Encoding.ASCII, 4096, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };

            await writer.WriteLineAsync("220 test-smtp ready");
            var body = new StringBuilder();

            while (!cts.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cts.Token);
                if (line is null)
                {
                    break;
                }

                var upper = line.ToUpperInvariant();
                if (upper.StartsWith("EHLO", StringComparison.Ordinal))
                {
                    await writer.WriteLineAsync("250-test-smtp");
                    await writer.WriteLineAsync(requireAuth ? "250 AUTH LOGIN" : "250 OK");
                }
                else if (upper.StartsWith("AUTH LOGIN", StringComparison.Ordinal))
                {
                    await writer.WriteLineAsync("334 VXNlcm5hbWU6");
                    await reader.ReadLineAsync(cts.Token);
                    await writer.WriteLineAsync("334 UGFzc3dvcmQ6");
                    await reader.ReadLineAsync(cts.Token);
                    await writer.WriteLineAsync("235 Authentication successful");
                }
                else if (upper.StartsWith("DATA", StringComparison.Ordinal))
                {
                    await writer.WriteLineAsync("354 Start mail input");
                    while (true)
                    {
                        var dataLine = await reader.ReadLineAsync(cts.Token);
                        if (dataLine is null || dataLine == ".")
                        {
                            break;
                        }

                        body.AppendLine(dataLine);
                    }

                    await writer.WriteLineAsync("250 OK queued");
                }
                else if (upper.StartsWith("QUIT", StringComparison.Ordinal))
                {
                    await writer.WriteLineAsync("221 Bye");
                    break;
                }
                else
                {
                    await writer.WriteLineAsync("250 OK");
                }
            }

            return body.ToString();
        }, cts.Token);

        return (port, task, cts);
    }

    [Fact]
    public async Task メールを送信すると受信側に本文が届く()
    {
        var (port, received, cts) = StartSmtpStub();
        using (cts)
        {
            var settings = new SmtpSettings
            {
                Host = "127.0.0.1",
                Port = port,
                FromAddress = "logmonitor@example.local",
                FromName = "ログ監視システム",
                TimeoutMs = 10000,
            };

            var message = new MailMessageData
            {
                To = ["ops@example.local"],
                Subject = "[ログ監視] ERROR 受注登録に失敗しました",
                Body = "詳細な本文です。\r\n2 行目。",
            };

            await new SmtpMailSender().SendAsync(settings, message);

            var body = await received;
            Assert.Contains("To: ops@example.local", body);
            Assert.Contains("Content-Transfer-Encoding: base64", body);

            var separator = body.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
            var payload = body[separator..].Replace("\r\n", string.Empty).Trim();
            Assert.Equal("詳細な本文です。\r\n2 行目。", Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
        }
    }

    [Fact]
    public async Task 認証つきSMTPにも送信できる()
    {
        var (port, received, cts) = StartSmtpStub(requireAuth: true);
        using (cts)
        {
            var settings = new SmtpSettings
            {
                Host = "127.0.0.1",
                Port = port,
                UserName = "monitor",
                Password = "P@ssw0rd",
                FromAddress = "logmonitor@example.local",
                TimeoutMs = 10000,
            };

            await new SmtpMailSender().SendAsync(settings, new MailMessageData
            {
                To = ["ops@example.local"],
                Subject = "件名",
                Body = "本文",
            });

            Assert.Contains("Subject:", await received);
        }
    }

    [Fact]
    public async Task 接続できない場合は例外になる()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var settings = new SmtpSettings { Host = "127.0.0.1", Port = port, TimeoutMs = 2000 };

        await Assert.ThrowsAnyAsync<Exception>(() => new SmtpMailSender().SendAsync(settings, new MailMessageData
        {
            To = ["ops@example.local"],
            Subject = "件名",
            Body = "本文",
        }));
    }

    /* ---------------- Teams Webhook ---------------- */

    private static (string Url, Task<string> Received, HttpListener Listener) StartWebhookStub(int statusCode = 200)
    {
        var listener = new HttpListener();
        var port = FindFreePort();
        var url = $"http://127.0.0.1:{port}/teams/webhook";
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();

        var task = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();

            var bytes = Encoding.UTF8.GetBytes(statusCode == 200 ? "1" : "エラー");
            context.Response.StatusCode = statusCode;
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
            return body;
        });

        return (url, task, listener);
    }

    private static int FindFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static Alert SampleAlert() => new()
    {
        AlertId = 100,
        RuleName = "ERROR 検知",
        ServerName = "SRV-APP01",
        RaisedAt = new DateTime(2026, 9, 22, 11, 0, 0),
        SeverityCode = Severity.Error,
        Title = "ERROR を検知しました",
        Detail = "詳細",
        MatchedCount = 1,
        WindowSeconds = 60,
        SampleMessage = "[2026-09-22 11:00:00] ERROR application: 失敗",
    };

    [Fact]
    public async Task Teams通知を送るとWebhookがJSONを受け取る()
    {
        var (url, received, listener) = StartWebhookStub();
        try
        {
            var settings = new TeamsSettings { WebhookUrl = url, CardFormat = "adaptive", TimeoutMs = 10000 };

            var response = await new TeamsNotifier().SendAsync(settings, SampleAlert(), "application (app.log)");

            Assert.Equal("1", response);
            var body = await received;
            Assert.Contains("AdaptiveCard", body);
            Assert.Contains("ERROR を検知しました", body);
            Assert.Contains("SRV-APP01", body);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task Webhookがエラーを返したら例外になる()
    {
        var (url, _, listener) = StartWebhookStub(statusCode: 500);
        try
        {
            var settings = new TeamsSettings { WebhookUrl = url, TimeoutMs = 10000 };

            var ex = await Assert.ThrowsAsync<HttpRequestException>(
                () => new TeamsNotifier().SendAsync(settings, SampleAlert(), null));

            Assert.Contains("500", ex.Message);
        }
        finally
        {
            listener.Stop();
        }
    }
}
