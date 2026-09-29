using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LogMonitor.NotifySink;

/// <summary>受信したメールの要約。</summary>
public sealed record ReceivedMail(string From, string To, string Subject, string FilePath);

/// <summary>
/// 検証用の最小 SMTP サーバー。認証も TLS も行わず、受け取った内容を .eml に保存する。
/// 本番の SMTP サーバーの代わりに使い、通知の中身を目視確認できるようにするためのもの。
/// </summary>
public sealed class SmtpSinkServer
{
    private readonly int _port;
    private readonly string _outputDirectory;

    public SmtpSinkServer(int port, string outputDirectory)
    {
        _port = port;
        _outputDirectory = outputDirectory;
    }

    public event EventHandler<ReceivedMail>? Received;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var listener = new TcpListener(IPAddress.Any, _port);
        listener.Start();

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                _ = Task.Run(() => HandleAsync(client, cancellationToken), CancellationToken.None);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            listener.Stop();
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken cancellationToken)
    {
        try
        {
            using (client)
            await using (var stream = client.GetStream())
            {
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 8192, leaveOpen: true);
                await using var writer = new StreamWriter(stream, Encoding.ASCII, 8192, leaveOpen: true)
                {
                    NewLine = "\r\n",
                    AutoFlush = true,
                };

                await writer.WriteLineAsync("220 logmonitor-sink ESMTP ready").ConfigureAwait(false);

                var from = string.Empty;
                var recipients = new List<string>();

                while (!cancellationToken.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    if (line is null)
                    {
                        break;
                    }

                    var upper = line.ToUpperInvariant();

                    if (upper.StartsWith("EHLO", StringComparison.Ordinal) || upper.StartsWith("HELO", StringComparison.Ordinal))
                    {
                        await writer.WriteLineAsync("250-logmonitor-sink").ConfigureAwait(false);
                        await writer.WriteLineAsync("250-8BITMIME").ConfigureAwait(false);
                        await writer.WriteLineAsync("250 AUTH LOGIN PLAIN").ConfigureAwait(false);
                    }
                    else if (upper.StartsWith("AUTH LOGIN", StringComparison.Ordinal))
                    {
                        await writer.WriteLineAsync("334 VXNlcm5hbWU6").ConfigureAwait(false);
                        await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                        await writer.WriteLineAsync("334 UGFzc3dvcmQ6").ConfigureAwait(false);
                        await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                        await writer.WriteLineAsync("235 2.7.0 Authentication successful").ConfigureAwait(false);
                    }
                    else if (upper.StartsWith("MAIL FROM", StringComparison.Ordinal))
                    {
                        from = ExtractAddress(line);
                        await writer.WriteLineAsync("250 2.1.0 OK").ConfigureAwait(false);
                    }
                    else if (upper.StartsWith("RCPT TO", StringComparison.Ordinal))
                    {
                        recipients.Add(ExtractAddress(line));
                        await writer.WriteLineAsync("250 2.1.5 OK").ConfigureAwait(false);
                    }
                    else if (upper.StartsWith("DATA", StringComparison.Ordinal))
                    {
                        await writer.WriteLineAsync("354 End data with <CR><LF>.<CR><LF>").ConfigureAwait(false);
                        var body = await ReadDataAsync(reader, cancellationToken).ConfigureAwait(false);
                        var path = Save(from, recipients, body);
                        await writer.WriteLineAsync("250 2.0.0 OK: queued").ConfigureAwait(false);

                        Received?.Invoke(this, new ReceivedMail(
                            from,
                            string.Join("; ", recipients),
                            DecodeSubject(ExtractHeader(body, "Subject")),
                            path));

                        recipients.Clear();
                    }
                    else if (upper.StartsWith("RSET", StringComparison.Ordinal))
                    {
                        recipients.Clear();
                        from = string.Empty;
                        await writer.WriteLineAsync("250 2.0.0 OK").ConfigureAwait(false);
                    }
                    else if (upper.StartsWith("NOOP", StringComparison.Ordinal))
                    {
                        await writer.WriteLineAsync("250 2.0.0 OK").ConfigureAwait(false);
                    }
                    else if (upper.StartsWith("QUIT", StringComparison.Ordinal))
                    {
                        await writer.WriteLineAsync("221 2.0.0 Bye").ConfigureAwait(false);
                        break;
                    }
                    else
                    {
                        await writer.WriteLineAsync("250 2.0.0 OK").ConfigureAwait(false);
                    }
                }
            }
        }
        catch (Exception)
        {
            // 検証用のため、個々の接続の失敗はスタブ全体を止めない
        }
    }

    private static async Task<string> ReadDataAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();
        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null || line == ".")
            {
                break;
            }

            // 先頭のドットは送信側でエスケープされている
            builder.AppendLine(line.StartsWith("..", StringComparison.Ordinal) ? line[1..] : line);
        }

        return builder.ToString();
    }

    private string Save(string from, List<string> recipients, string body)
    {
        var name = $"mail_{DateTime.Now:yyyyMMdd_HHmmss_fff}.eml";
        var path = Path.Combine(_outputDirectory, name);
        var content = new StringBuilder();
        content.AppendLine($"X-Sink-From: {from}");
        content.AppendLine($"X-Sink-To: {string.Join("; ", recipients)}");
        content.AppendLine($"X-Sink-Received: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        content.Append(body);
        File.WriteAllText(path, content.ToString(), new UTF8Encoding(false));

        // 本文が Base64 の場合に備え、復号したものも並べて保存する（目視確認用）
        var decoded = TryDecodeBase64Body(body);
        if (decoded is not null)
        {
            File.WriteAllText(Path.ChangeExtension(path, ".txt"), decoded, new UTF8Encoding(false));
        }

        return path;
    }

    internal static string ExtractAddress(string line)
    {
        var start = line.IndexOf('<');
        var end = line.IndexOf('>');
        if (start >= 0 && end > start)
        {
            return line[(start + 1)..end];
        }

        var colon = line.IndexOf(':');
        return colon >= 0 ? line[(colon + 1)..].Trim() : line.Trim();
    }

    internal static string ExtractHeader(string message, string headerName)
    {
        foreach (var line in message.Split('\n'))
        {
            var trimmed = line.TrimEnd('\r');
            if (trimmed.Length == 0)
            {
                break;
            }

            if (trimmed.StartsWith(headerName + ":", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed[(headerName.Length + 1)..].Trim();
            }
        }

        return string.Empty;
    }

    /// <summary>=?UTF-8?B?...?= 形式のヘッダを復号する。</summary>
    internal static string DecodeSubject(string value)
    {
        if (!value.StartsWith("=?UTF-8?B?", StringComparison.OrdinalIgnoreCase) || !value.EndsWith("?=", StringComparison.Ordinal))
        {
            return value;
        }

        try
        {
            var payload = value["=?UTF-8?B?".Length..^2];
            return Encoding.UTF8.GetString(Convert.FromBase64String(payload));
        }
        catch (FormatException)
        {
            return value;
        }
    }

    /// <summary>Base64 本文を復号する。復号できなければ null。</summary>
    internal static string? TryDecodeBase64Body(string message)
    {
        var separator = message.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (separator < 0)
        {
            separator = message.IndexOf("\n\n", StringComparison.Ordinal);
            if (separator < 0)
            {
                return null;
            }

            separator += 2;
        }
        else
        {
            separator += 4;
        }

        var body = message[separator..].Replace("\r", string.Empty).Replace("\n", string.Empty).Trim();
        if (body.Length == 0)
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(body));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
