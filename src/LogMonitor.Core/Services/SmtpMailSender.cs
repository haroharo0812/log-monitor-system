using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace LogMonitor.Core.Services;

/// <summary>SMTP の接続設定。</summary>
public sealed class SmtpSettings
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 25;

    /// <summary>接続直後から TLS を使う（SMTPS / 通常は 465 番）。</summary>
    public bool UseSsl { get; set; }

    /// <summary>平文で接続してから STARTTLS で暗号化する（通常は 587 番）。</summary>
    public bool UseStartTls { get; set; }

    public string? UserName { get; set; }
    public string? Password { get; set; }
    public string FromAddress { get; set; } = "logmonitor@example.local";
    public string? FromName { get; set; }
    public int TimeoutMs { get; set; } = 10000;
}

/// <summary>送信するメール。</summary>
public sealed class MailMessageData
{
    public List<string> To { get; set; } = [];
    public string Subject { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public bool IsHtml { get; set; }

    /// <summary>"a@example.com; b@example.com" 形式を分解する。</summary>
    public static List<string> ParseAddressList(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        return text
            .Split([';', ',', '\n', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Trim())
            .Where(IsValidAddress)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>最低限の書式確認（ローカル環境の検証用サーバーも通るよう緩めにする）。</summary>
    public static bool IsValidAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return false;
        }

        var at = address.IndexOf('@');
        return at > 0
               && at < address.Length - 1
               && !address.Contains(' ')
               && address.IndexOf('@', at + 1) < 0;
    }
}

/// <summary>
/// 依存ライブラリを増やさずに SMTP 送信を行う最小実装。
/// 平文 / STARTTLS / SMTPS と AUTH LOGIN に対応する。
/// ローカル検証では tools/LogMonitor.NotifySink の受信スタブへ送る。
/// </summary>
public sealed class SmtpMailSender
{
    /// <summary>1 通送信する。失敗時は例外を投げる。</summary>
    public async Task SendAsync(SmtpSettings settings, MailMessageData message, CancellationToken cancellationToken = default)
    {
        if (message.To.Count == 0)
        {
            throw new InvalidOperationException("宛先が指定されていません。");
        }

        using var client = new TcpClient();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(settings.TimeoutMs);
        var token = timeoutCts.Token;

        await client.ConnectAsync(settings.Host, settings.Port, token).ConfigureAwait(false);

        Stream stream = client.GetStream();
        SslStream? ssl = null;
        try
        {
            if (settings.UseSsl)
            {
                ssl = new SslStream(stream, leaveInnerStreamOpen: false, ValidateCertificate);
                await ssl.AuthenticateAsClientAsync(settings.Host).ConfigureAwait(false);
                stream = ssl;
            }

            var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
            var writer = new StreamWriter(stream, Encoding.ASCII, 4096, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };

            await ExpectAsync(reader, 220, token).ConfigureAwait(false);
            await SendCommandAsync(writer, reader, $"EHLO {Environment.MachineName}", 250, token).ConfigureAwait(false);

            if (settings.UseStartTls && !settings.UseSsl)
            {
                await SendCommandAsync(writer, reader, "STARTTLS", 220, token).ConfigureAwait(false);
                ssl = new SslStream(client.GetStream(), leaveInnerStreamOpen: false, ValidateCertificate);
                await ssl.AuthenticateAsClientAsync(settings.Host).ConfigureAwait(false);
                stream = ssl;
                reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
                writer = new StreamWriter(stream, Encoding.ASCII, 4096, leaveOpen: true) { NewLine = "\r\n", AutoFlush = true };
                await SendCommandAsync(writer, reader, $"EHLO {Environment.MachineName}", 250, token).ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(settings.UserName))
            {
                await SendCommandAsync(writer, reader, "AUTH LOGIN", 334, token).ConfigureAwait(false);
                await SendCommandAsync(writer, reader, Convert.ToBase64String(Encoding.UTF8.GetBytes(settings.UserName!)), 334, token).ConfigureAwait(false);
                await SendCommandAsync(writer, reader, Convert.ToBase64String(Encoding.UTF8.GetBytes(settings.Password ?? string.Empty)), 235, token).ConfigureAwait(false);
            }

            await SendCommandAsync(writer, reader, $"MAIL FROM:<{settings.FromAddress}>", 250, token).ConfigureAwait(false);
            foreach (var to in message.To)
            {
                await SendCommandAsync(writer, reader, $"RCPT TO:<{to}>", 250, token).ConfigureAwait(false);
            }

            await SendCommandAsync(writer, reader, "DATA", 354, token).ConfigureAwait(false);

            var payload = BuildMessage(settings, message);
            await writer.WriteAsync(payload).ConfigureAwait(false);
            await writer.WriteLineAsync(".").ConfigureAwait(false);
            await ExpectAsync(reader, 250, token).ConfigureAwait(false);

            try
            {
                await SendCommandAsync(writer, reader, "QUIT", 221, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // QUIT の応答を返さないサーバーもあるため、ここでの失敗は無視する
            }
        }
        finally
        {
            ssl?.Dispose();
        }
    }

    /// <summary>ローカル検証用のサーバーは自己署名証明書のことが多いため、TLS 検証は緩めにする。</summary>
    private static bool ValidateCertificate(object sender, System.Security.Cryptography.X509Certificates.X509Certificate? certificate,
        System.Security.Cryptography.X509Certificates.X509Chain? chain, SslPolicyErrors errors)
        => true;

    /// <summary>RFC 5322 形式の本文を組み立てる（単体試験対象）。</summary>
    internal static string BuildMessage(SmtpSettings settings, MailMessageData message)
    {
        var builder = new StringBuilder();
        var from = string.IsNullOrWhiteSpace(settings.FromName)
            ? settings.FromAddress
            : $"{EncodeHeader(settings.FromName!)} <{settings.FromAddress}>";

        builder.Append("From: ").Append(from).Append("\r\n");
        builder.Append("To: ").Append(string.Join(", ", message.To)).Append("\r\n");
        builder.Append("Subject: ").Append(EncodeHeader(message.Subject)).Append("\r\n");
        builder.Append("Date: ").Append(DateTime.Now.ToString("ddd, dd MMM yyyy HH:mm:ss zzz", System.Globalization.CultureInfo.InvariantCulture)).Append("\r\n");
        builder.Append("Message-ID: <").Append(Guid.NewGuid().ToString("N")).Append('@').Append(Environment.MachineName).Append(">\r\n");
        builder.Append("MIME-Version: 1.0\r\n");
        builder.Append("Content-Type: ").Append(message.IsHtml ? "text/html" : "text/plain").Append("; charset=UTF-8\r\n");
        builder.Append("Content-Transfer-Encoding: base64\r\n");
        builder.Append("\r\n");

        var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(message.Body));
        for (var i = 0; i < base64.Length; i += 76)
        {
            builder.Append(base64, i, Math.Min(76, base64.Length - i)).Append("\r\n");
        }

        return builder.ToString();
    }

    /// <summary>非 ASCII を含むヘッダを MIME encoded-word へ変換する。</summary>
    internal static string EncodeHeader(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var needsEncoding = value.Any(c => c > 127);
        if (!needsEncoding)
        {
            return value;
        }

        return "=?UTF-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)) + "?=";
    }

    private static async Task SendCommandAsync(StreamWriter writer, StreamReader reader, string command, int expectedCode, CancellationToken cancellationToken)
    {
        await writer.WriteLineAsync(command).ConfigureAwait(false);
        await ExpectAsync(reader, expectedCode, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>応答行を読み、期待した応答コードでなければ例外にする（複数行応答に対応）。</summary>
    private static async Task<string> ExpectAsync(StreamReader reader, int expectedCode, CancellationToken cancellationToken)
    {
        string? line;
        var last = string.Empty;
        do
        {
            line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                throw new IOException("SMTP サーバーとの接続が切断されました。");
            }

            last = line;
        }
        while (line.Length >= 4 && line[3] == '-');

        if (!int.TryParse(last.AsSpan(0, Math.Min(3, last.Length)), out var code) || code != expectedCode)
        {
            throw new IOException($"SMTP 応答が想定と異なります（期待 {expectedCode} / 実際 \"{last}\"）。");
        }

        return last;
    }
}
