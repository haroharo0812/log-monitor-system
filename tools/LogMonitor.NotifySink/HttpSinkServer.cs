using System.Net;
using System.Text;

namespace LogMonitor.NotifySink;

/// <summary>
/// 検証用の HTTP サーバー。
///   POST /teams/webhook        … Teams 通知を受け取り JSON として保存する
///   GET  /speedtest/download   … 指定サイズのダミーデータを返す（下り測定用）
///   POST /speedtest/upload     … 受け取って捨てる（上り測定用）
///   GET  /received             … 受信済みファイルの一覧を返す
/// </summary>
public sealed class HttpSinkServer
{
    private readonly int _port;
    private readonly string _outputDirectory;

    public HttpSinkServer(int port, string outputDirectory)
    {
        _port = port;
        _outputDirectory = outputDirectory;
    }

    public event EventHandler<string>? Received;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
        listener.Prefixes.Add($"http://localhost:{_port}/");
        listener.Start();

        using var registration = cancellationToken.Register(() =>
        {
            try
            {
                listener.Stop();
            }
            catch (Exception)
            {
                // 停止時の例外は無視する
            }
        });

        while (!cancellationToken.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (InvalidOperationException)
            {
                break;
            }

            _ = Task.Run(() => HandleAsync(context), CancellationToken.None);
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        try
        {
            var path = context.Request.Url?.AbsolutePath ?? "/";

            if (path.Equals("/teams/webhook", StringComparison.OrdinalIgnoreCase))
            {
                await HandleWebhookAsync(context).ConfigureAwait(false);
            }
            else if (path.Equals("/speedtest/download", StringComparison.OrdinalIgnoreCase))
            {
                await HandleDownloadAsync(context).ConfigureAwait(false);
            }
            else if (path.Equals("/speedtest/upload", StringComparison.OrdinalIgnoreCase))
            {
                await HandleUploadAsync(context).ConfigureAwait(false);
            }
            else if (path.Equals("/received", StringComparison.OrdinalIgnoreCase))
            {
                await HandleListAsync(context).ConfigureAwait(false);
            }
            else
            {
                await WriteTextAsync(context, 404, "not found").ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            try
            {
                await WriteTextAsync(context, 500, ex.Message).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 応答も返せない場合は諦める
            }
        }
    }

    private async Task HandleWebhookAsync(HttpListenerContext context)
    {
        using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
        var body = await reader.ReadToEndAsync().ConfigureAwait(false);

        var name = $"teams_{DateTime.Now:yyyyMMdd_HHmmss_fff}.json";
        var path = Path.Combine(_outputDirectory, name);
        await File.WriteAllTextAsync(path, body, new UTF8Encoding(false)).ConfigureAwait(false);

        Received?.Invoke(this, $"POST /teams/webhook ({body.Length} バイト) → {name}");
        await WriteTextAsync(context, 200, "1").ConfigureAwait(false);
    }

    private static async Task HandleDownloadAsync(HttpListenerContext context)
    {
        var megabytes = 8;
        var query = context.Request.QueryString["mb"];
        if (int.TryParse(query, out var parsed) && parsed is > 0 and <= 1024)
        {
            megabytes = parsed;
        }

        context.Response.StatusCode = 200;
        context.Response.ContentType = "application/octet-stream";
        context.Response.ContentLength64 = megabytes * 1024L * 1024L;

        var buffer = new byte[64 * 1024];
        Random.Shared.NextBytes(buffer);
        var remaining = context.Response.ContentLength64;
        while (remaining > 0)
        {
            var chunk = (int)Math.Min(buffer.Length, remaining);
            await context.Response.OutputStream.WriteAsync(buffer.AsMemory(0, chunk)).ConfigureAwait(false);
            remaining -= chunk;
        }

        context.Response.Close();
    }

    private async Task HandleUploadAsync(HttpListenerContext context)
    {
        var buffer = new byte[64 * 1024];
        long total = 0;
        int read;
        while ((read = await context.Request.InputStream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            total += read;
        }

        Received?.Invoke(this, $"POST /speedtest/upload ({total / 1024 / 1024} MB)");
        await WriteTextAsync(context, 200, total.ToString()).ConfigureAwait(false);
    }

    private async Task HandleListAsync(HttpListenerContext context)
    {
        var files = Directory.GetFiles(_outputDirectory)
            .OrderByDescending(File.GetLastWriteTime)
            .Take(50)
            .Select(x => new { name = Path.GetFileName(x), size = new FileInfo(x).Length, at = File.GetLastWriteTime(x) });

        var json = System.Text.Json.JsonSerializer.Serialize(files);
        context.Response.ContentType = "application/json; charset=utf-8";
        await WriteTextAsync(context, 200, json).ConfigureAwait(false);
    }

    private static async Task WriteTextAsync(HttpListenerContext context, int statusCode, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        context.Response.StatusCode = statusCode;
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        context.Response.Close();
    }
}
