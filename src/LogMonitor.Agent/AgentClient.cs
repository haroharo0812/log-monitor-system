using System.Net.Sockets;
using System.Text;
using LogMonitor.Core.Services;

namespace LogMonitor.Agent;

/// <summary>
/// コレクタへの接続・送信を受け持つ。
/// エージェント側から接続するため、監視対象サーバーで受信ポートを開ける必要がない。
/// 切断されたら一定間隔で再接続し、その間の行はメモリ上のキューに保持する。
/// </summary>
public sealed class AgentClient : IAsyncDisposable
{
    public const string AgentVersion = "1.0.0";

    private readonly AgentConfig _config;
    private TcpClient? _client;
    private StreamWriter? _writer;
    private StreamReader? _reader;

    public AgentClient(AgentConfig config) => _config = config;

    public bool IsConnected => _client?.Connected == true;

    public int? SessionId { get; private set; }

    public int? ServerId { get; private set; }

    public event EventHandler<string>? Log;

    public async Task<bool> ConnectAsync(IEnumerable<string> sourceNames, CancellationToken cancellationToken)
    {
        await DisconnectAsync().ConfigureAwait(false);

        try
        {
            _client = new TcpClient { NoDelay = true };
            await _client.ConnectAsync(_config.Collector.Host, _config.Collector.Port, cancellationToken).ConfigureAwait(false);

            var stream = _client.GetStream();
            _reader = new StreamReader(stream, new UTF8Encoding(false), false, 16 * 1024, leaveOpen: true);
            _writer = new StreamWriter(stream, new UTF8Encoding(false), 16 * 1024, leaveOpen: true)
            {
                NewLine = "\n",
                AutoFlush = true,
            };

            var hello = AgentMessage.Hello(
                _config.Agent.Name,
                AgentVersion,
                Environment.MachineName,
                _config.Collector.Secret,
                sourceNames);

            await _writer.WriteLineAsync(AgentProtocol.Serialize(hello)).ConfigureAwait(false);

            var response = await _reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            var message = response is null ? null : AgentProtocol.Deserialize(response);

            if (message is null)
            {
                Log?.Invoke(this, "コレクタからの応答がありません。");
                await DisconnectAsync().ConfigureAwait(false);
                return false;
            }

            if (message.Type == AgentProtocol.TypeError)
            {
                Log?.Invoke(this, "コレクタに拒否されました: " + message.Message);
                await DisconnectAsync().ConfigureAwait(false);
                return false;
            }

            SessionId = message.SessionId;
            ServerId = message.ServerId;
            Log?.Invoke(this, $"接続しました（セッション {SessionId}, サーバーID {ServerId?.ToString() ?? "未登録"}）。");
            return true;
        }
        catch (Exception ex)
        {
            Log?.Invoke(this, "接続に失敗しました: " + ex.Message);
            await DisconnectAsync().ConfigureAwait(false);
            return false;
        }
    }

    /// <summary>ログをまとめて送る。失敗したら false を返し、呼び出し側で再接続する。</summary>
    public async Task<bool> SendBatchAsync(IReadOnlyList<AgentLogItem> items, CancellationToken cancellationToken)
    {
        if (_writer is null || _reader is null || items.Count == 0)
        {
            return items.Count == 0;
        }

        try
        {
            await _writer.WriteLineAsync(AgentProtocol.Serialize(AgentMessage.Batch(items))).ConfigureAwait(false);
            var response = await _reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            var message = response is null ? null : AgentProtocol.Deserialize(response);
            if (message is null)
            {
                return false;
            }

            if (message.Type == AgentProtocol.TypeError)
            {
                Log?.Invoke(this, "送信が拒否されました: " + message.Message);
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            Log?.Invoke(this, "送信に失敗しました: " + ex.Message);
            return false;
        }
    }

    public async Task<bool> PingAsync(CancellationToken cancellationToken)
    {
        if (_writer is null || _reader is null)
        {
            return false;
        }

        try
        {
            await _writer.WriteLineAsync(AgentProtocol.Serialize(AgentMessage.Ping())).ConfigureAwait(false);
            var response = await _reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            return response is not null && AgentProtocol.Deserialize(response)?.Type == AgentProtocol.TypePong;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public async Task DisconnectAsync()
    {
        try
        {
            if (_writer is not null && _client?.Connected == true)
            {
                await _writer.WriteLineAsync(AgentProtocol.Serialize(new AgentMessage { Type = AgentProtocol.TypeBye })).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // 切断時の失敗は無視する
        }

        _writer?.Dispose();
        _reader?.Dispose();
        _client?.Dispose();
        _writer = null;
        _reader = null;
        _client = null;
        SessionId = null;
        ServerId = null;
    }

    public async ValueTask DisposeAsync() => await DisconnectAsync().ConfigureAwait(false);
}
