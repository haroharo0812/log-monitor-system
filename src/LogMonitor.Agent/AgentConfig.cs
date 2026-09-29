using System.Text.Json;
using System.Text.Json.Serialization;

namespace LogMonitor.Agent;

/// <summary>エージェントの設定（agent.json）。</summary>
public sealed class AgentConfig
{
    [JsonPropertyName("collector")]
    public CollectorConfig Collector { get; set; } = new();

    [JsonPropertyName("agent")]
    public AgentIdentity Agent { get; set; } = new();

    [JsonPropertyName("sources")]
    public List<SourceConfig> Sources { get; set; } = [];

    /// <summary>設定ファイルの位置（相対パスの基準にする）。</summary>
    [JsonIgnore]
    public string BaseDirectory { get; set; } = AppContext.BaseDirectory;

    public static AgentConfig Load(string path)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
        {
            throw new FileNotFoundException($"設定ファイルが見つかりません: {full}");
        }

        var json = File.ReadAllText(full);
        var config = JsonSerializer.Deserialize<AgentConfig>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) ?? throw new InvalidDataException($"設定ファイルを読み取れません: {full}");

        config.BaseDirectory = Path.GetDirectoryName(full) ?? AppContext.BaseDirectory;
        return config;
    }

    /// <summary>相対パスを設定ファイルの位置から解決する。</summary>
    public string ResolvePath(string path)
        => Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(BaseDirectory, path));

    public List<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Agent.Name))
        {
            errors.Add("agent.name（サーバーコード）は必須です。");
        }

        if (string.IsNullOrWhiteSpace(Collector.Host))
        {
            errors.Add("collector.host は必須です。");
        }

        if (Collector.Port is < 1 or > 65535)
        {
            errors.Add("collector.port が不正です。");
        }

        if (Sources.Count == 0)
        {
            errors.Add("sources に最低 1 件のログソースが必要です。");
        }

        foreach (var source in Sources)
        {
            if (string.IsNullOrWhiteSpace(source.Name))
            {
                errors.Add("sources[].name は必須です。");
            }

            if (string.IsNullOrWhiteSpace(source.Path))
            {
                errors.Add($"sources[{source.Name}].path は必須です。");
            }

            if (source.Type is not ("file" or "eventlog"))
            {
                errors.Add($"sources[{source.Name}].type は file または eventlog を指定してください。");
            }
        }

        return errors;
    }
}

public sealed class CollectorConfig
{
    [JsonPropertyName("host")]
    public string Host { get; set; } = "127.0.0.1";

    [JsonPropertyName("port")]
    public int Port { get; set; } = 9701;

    [JsonPropertyName("secret")]
    public string? Secret { get; set; }

    /// <summary>切断時の再接続待ち（秒）。</summary>
    [JsonPropertyName("reconnectSeconds")]
    public int ReconnectSeconds { get; set; } = 5;
}

public sealed class AgentIdentity
{
    /// <summary>監視サーバー側の server_code と一致させる。</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("heartbeatSeconds")]
    public int HeartbeatSeconds { get; set; } = 30;

    /// <summary>1 回の送信でまとめる最大行数。</summary>
    [JsonPropertyName("batchSize")]
    public int BatchSize { get; set; } = 100;

    /// <summary>送信間隔（ミリ秒）。小さくすると即時性が上がる。</summary>
    [JsonPropertyName("flushMs")]
    public int FlushMs { get; set; } = 500;

    /// <summary>ファイル監視のポーリング間隔（ミリ秒）。</summary>
    [JsonPropertyName("pollMs")]
    public int PollMs { get; set; } = 500;
}

public sealed class SourceConfig
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>file または eventlog。</summary>
    [JsonPropertyName("type")]
    public string Type { get; set; } = "file";

    /// <summary>ファイルパス、または イベントログ名（System / Application など）。</summary>
    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;

    [JsonPropertyName("encoding")]
    public string Encoding { get; set; } = "utf-8";

    [JsonPropertyName("minSeverity")]
    public string MinSeverity { get; set; } = "TRACE";

    /// <summary>起動時にファイル先頭から読むか（既定は末尾から＝起動後の追記のみ）。</summary>
    [JsonPropertyName("readFromBeginning")]
    public bool ReadFromBeginning { get; set; }

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;
}
