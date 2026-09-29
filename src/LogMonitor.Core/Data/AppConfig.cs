using System.Text.Json;

namespace LogMonitor.Core.Data;

/// <summary>
/// appsettings.json から接続文字列を読み込む。
/// 探索順： 環境変数 LOGMONITOR_CONNECTION → 実行フォルダの appsettings.json → 既定値。
/// 接続文字列以外の設定値は DB の m_setting（<see cref="SettingsStore"/>）で管理する。
/// </summary>
public sealed class AppConfig
{
    public const string EnvironmentVariableName = "LOGMONITOR_CONNECTION";

    public const string DefaultConnectionString =
        @"Server=.\SQLEXPRESS;Database=LogMonitorDb;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=False;Application Name=LogMonitor;";

    public string ConnectionString { get; init; } = DefaultConnectionString;

    /// <summary>設定ファイルの読み込み元（診断表示用）。</summary>
    public string SourceDescription { get; init; } = "既定値";

    public static AppConfig Load(string? baseDirectory = null)
    {
        var envValue = Environment.GetEnvironmentVariable(EnvironmentVariableName);
        if (!string.IsNullOrWhiteSpace(envValue))
        {
            return new AppConfig
            {
                ConnectionString = envValue,
                SourceDescription = $"環境変数 {EnvironmentVariableName}",
            };
        }

        var dir = baseDirectory ?? AppContext.BaseDirectory;
        var path = Path.Combine(dir, "appsettings.json");
        if (!File.Exists(path))
        {
            return new AppConfig();
        }

        try
        {
            using var stream = File.OpenRead(path);
            using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });

            var connection = DefaultConnectionString;
            if (doc.RootElement.TryGetProperty("ConnectionStrings", out var cs)
                && cs.TryGetProperty("LogMonitor", out var value)
                && value.ValueKind == JsonValueKind.String)
            {
                var text = value.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    connection = text!;
                }
            }

            return new AppConfig
            {
                ConnectionString = connection,
                SourceDescription = path,
            };
        }
        catch (Exception ex)
        {
            return new AppConfig
            {
                SourceDescription = $"既定値（{Path.GetFileName(path)} の読み込みに失敗: {ex.Message}）",
            };
        }
    }
}
