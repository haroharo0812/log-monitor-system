using System.Net;
using System.Text;

namespace LogMonitor.NotifySink;

/// <summary>
/// ローカル検証用の受信スタブ。
///   ・SMTP サーバー（既定 2525）  … メール通知を受け取り .eml として保存する
///   ・HTTP サーバー（既定 8088）  … Teams Webhook を受け取り .json として保存する
///                                   合わせて速度測定用の /speedtest/download, /speedtest/upload を提供する
///
/// 使い方:
///   LogMonitor.NotifySink.exe [--smtp-port 2525] [--http-port 8088] [--out 保存先フォルダ]
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        var smtpPort = GetInt(args, "--smtp-port", 2525);
        var httpPort = GetInt(args, "--http-port", 8088);
        var outDir = GetString(args, "--out", Path.Combine(AppContext.BaseDirectory, "received"));
        Directory.CreateDirectory(outDir);

        Console.WriteLine("ログ監視システム 受信スタブ");
        Console.WriteLine($"  SMTP      : 0.0.0.0:{smtpPort}");
        Console.WriteLine($"  HTTP      : http://127.0.0.1:{httpPort}/");
        Console.WriteLine($"  保存先    : {outDir}");
        Console.WriteLine("  Ctrl+C で終了します。");
        Console.WriteLine();

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        var smtp = new SmtpSinkServer(smtpPort, outDir);
        var http = new HttpSinkServer(httpPort, outDir);
        smtp.Received += (_, info) => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] MAIL  差出人={info.From} 宛先={info.To} 件名={info.Subject}");
        http.Received += (_, info) => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] HTTP  {info}");

        try
        {
            await Task.WhenAll(
                smtp.RunAsync(cts.Token),
                http.RunAsync(cts.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 正常終了
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("異常終了: " + ex.Message);
            return 1;
        }

        Console.WriteLine("受信スタブを終了しました。");
        return 0;
    }

    private static int GetInt(string[] args, string name, int defaultValue)
    {
        var text = GetString(args, name, null);
        return int.TryParse(text, out var value) ? value : defaultValue;
    }

    private static string GetString(string[] args, string name, string? defaultValue)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return defaultValue ?? string.Empty;
    }
}
