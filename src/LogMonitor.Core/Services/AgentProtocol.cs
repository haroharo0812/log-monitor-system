using System.Text.Json;
using System.Text.Json.Serialization;

namespace LogMonitor.Core.Services;

/// <summary>
/// エージェント ⇔ コレクタ間のプロトコル。
/// 1 行 1 JSON（改行区切り／UTF-8）のテキストで、エージェント側から TCP 接続する。
/// 依存を増やさないため System.Text.Json だけで組み立てる。
/// </summary>
public static class AgentProtocol
{
    public const string Version = "1.0";
    public const int DefaultPort = 9701;

    public const string TypeHello = "hello";
    public const string TypeWelcome = "welcome";
    public const string TypeLog = "log";
    public const string TypeBatch = "batch";
    public const string TypePing = "ping";
    public const string TypePong = "pong";
    public const string TypeAck = "ack";
    public const string TypeError = "error";
    public const string TypeBye = "bye";

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize(AgentMessage message) => JsonSerializer.Serialize(message, JsonOptions);

    /// <summary>1 行を復元する。壊れた行は null を返す（接続は切らない）。</summary>
    public static AgentMessage? Deserialize(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<AgentMessage>(line, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>プロトコルのメッセージ 1 件。</summary>
public sealed class AgentMessage
{
    [JsonPropertyName("t")]
    public string Type { get; set; } = string.Empty;

    /// <summary>エージェント名（m_target_server.server_code と突き合わせる）。</summary>
    [JsonPropertyName("agent")]
    public string? AgentName { get; set; }

    [JsonPropertyName("version")]
    public string? AgentVersion { get; set; }

    [JsonPropertyName("host")]
    public string? HostName { get; set; }

    /// <summary>共有シークレット（hello のみ）。</summary>
    [JsonPropertyName("secret")]
    public string? Secret { get; set; }

    [JsonPropertyName("sources")]
    public List<string>? Sources { get; set; }

    [JsonPropertyName("session")]
    public int? SessionId { get; set; }

    [JsonPropertyName("serverId")]
    public int? ServerId { get; set; }

    [JsonPropertyName("n")]
    public int? Count { get; set; }

    [JsonPropertyName("message")]
    public string? Message { get; set; }

    /// <summary>単体のログ（t=log）。</summary>
    [JsonPropertyName("item")]
    public AgentLogItem? Item { get; set; }

    /// <summary>まとめ送信（t=batch）。</summary>
    [JsonPropertyName("items")]
    public List<AgentLogItem>? Items { get; set; }

    public static AgentMessage Hello(string agentName, string agentVersion, string hostName, string? secret, IEnumerable<string> sources)
        => new()
        {
            Type = AgentProtocol.TypeHello,
            AgentName = agentName,
            AgentVersion = agentVersion,
            HostName = hostName,
            Secret = secret,
            Sources = sources.ToList(),
        };

    public static AgentMessage Batch(IEnumerable<AgentLogItem> items)
        => new() { Type = AgentProtocol.TypeBatch, Items = items.ToList() };

    public static AgentMessage Ping() => new() { Type = AgentProtocol.TypePing };

    public static AgentMessage Pong() => new() { Type = AgentProtocol.TypePong };

    public static AgentMessage Ack(int count) => new() { Type = AgentProtocol.TypeAck, Count = count };

    public static AgentMessage Error(string message) => new() { Type = AgentProtocol.TypeError, Message = message };

    public static AgentMessage Welcome(int sessionId, int? serverId)
        => new() { Type = AgentProtocol.TypeWelcome, SessionId = sessionId, ServerId = serverId };
}

/// <summary>送信されるログ 1 行。</summary>
public sealed class AgentLogItem
{
    /// <summary>ログソース名（m_log_source.source_name）。</summary>
    [JsonPropertyName("src")]
    public string SourceName { get; set; } = string.Empty;

    /// <summary>発生日時（ISO 8601）。ログ行から取れなければ読み取り時刻。</summary>
    [JsonPropertyName("ts")]
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;

    [JsonPropertyName("sev")]
    public string Severity { get; set; } = "INFO";

    [JsonPropertyName("msg")]
    public string Message { get; set; } = string.Empty;

    [JsonPropertyName("raw")]
    public string? RawLine { get; set; }
}
