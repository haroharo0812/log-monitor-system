using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using LogMonitor.Core.Data;
using LogMonitor.Core.Models;
using LogMonitor.Core.Repositories;

namespace LogMonitor.Core.Services;

/// <summary>接続中のエージェント 1 台。</summary>
public sealed class ConnectedAgent
{
    public int SessionId { get; init; }
    public int? ServerId { get; init; }
    public string AgentName { get; init; } = string.Empty;
    public string? ServerName { get; init; }
    public string? AgentVersion { get; init; }
    public string RemoteEndpoint { get; init; } = string.Empty;
    public DateTime ConnectedAt { get; init; } = DateTime.Now;
    public DateTime LastActivityAt { get; set; } = DateTime.Now;
    public int ReceivedLines;
}

/// <summary>コレクタの稼働状況。</summary>
public sealed record CollectorStatus(bool IsRunning, string Endpoint, int AgentCount, long TotalReceived, DateTime? StartedAt);

/// <summary>
/// (4) 登録サーバーのリアルタイムログ収集。
/// アプリ起動中だけ TCP で待ち受け、エージェントからの接続を受けてログを取り込む。
/// 受信 → まとめて DB 登録 → 異常判定、の順で流す。
/// </summary>
public sealed class LogCollectorService : IAsyncDisposable
{
    private readonly ServerRepository _servers;
    private readonly LogRepository _logs;
    private readonly AlertEngine _alertEngine;
    private readonly SettingsStore _settings;

    private readonly ConcurrentDictionary<int, ConnectedAgent> _agents = new();
    private readonly Channel<LogEntry> _queue = Channel.CreateUnbounded<LogEntry>();
    private readonly Lock _gate = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private Task? _flushTask;
    private long _totalReceived;
    private int _nextAgentKey;

    public LogCollectorService(ServerRepository servers, LogRepository logs, AlertEngine alertEngine, SettingsStore settings)
    {
        _servers = servers;
        _logs = logs;
        _alertEngine = alertEngine;
        _settings = settings;
    }

    public bool IsRunning { get; private set; }

    public DateTime? StartedAt { get; private set; }

    public string Endpoint { get; private set; } = string.Empty;

    /// <summary>ログを DB へ書き込んだ直後に発火する。</summary>
    public event EventHandler<IReadOnlyList<LogEntry>>? LogsStored;

    /// <summary>エージェントの接続／切断。</summary>
    public event EventHandler<ConnectedAgent>? AgentConnected;

    public event EventHandler<ConnectedAgent>? AgentDisconnected;

    /// <summary>コレクタ自体の状態変化・エラー（画面のログ表示用）。</summary>
    public event EventHandler<string>? StatusMessage;

    public IReadOnlyList<ConnectedAgent> Agents => _agents.Values.ToList();

    public CollectorStatus GetStatus()
        => new(IsRunning, Endpoint, _agents.Count, Interlocked.Read(ref _totalReceived), StartedAt);

    /// <summary>待ち受けを開始する。</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (IsRunning)
            {
                return;
            }

            var bindText = _settings.GetString(SettingKeys.CollectorBindAddress, "0.0.0.0");
            var port = _settings.GetInt(SettingKeys.CollectorPort, AgentProtocol.DefaultPort);
            var bind = IPAddress.TryParse(bindText, out var parsed) ? parsed : IPAddress.Any;

            _servers.CloseStaleSessions();

            _listener = new TcpListener(bind, port);
            _listener.Start();
            _cts = new CancellationTokenSource();
            IsRunning = true;
            StartedAt = DateTime.Now;
            Endpoint = $"{bind}:{port}";
            _totalReceived = 0;

            _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
            _flushTask = Task.Run(() => FlushLoopAsync(_cts.Token));
            StatusMessage?.Invoke(this, $"ログ収集を開始しました（待ち受け {Endpoint}）。");
        }
    }

    /// <summary>待ち受けを停止する。アプリ終了時に必ず呼ぶ。</summary>
    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task? accept;
        Task? flush;

        lock (_gate)
        {
            if (!IsRunning)
            {
                return;
            }

            IsRunning = false;
            cts = _cts;
            accept = _acceptTask;
            flush = _flushTask;
            _cts = null;
            _acceptTask = null;
            _flushTask = null;
        }

        try
        {
            cts?.Cancel();
            _listener?.Stop();
        }
        catch (Exception)
        {
            // 停止時の例外は握りつぶす
        }

        foreach (var agent in _agents.Values)
        {
            _servers.EndSession(agent.SessionId, agent.ReceivedLines, "closed", "コレクタ停止により切断");
        }

        _agents.Clear();

        try
        {
            if (accept is not null)
            {
                await accept.ConfigureAwait(false);
            }

            if (flush is not null)
            {
                await flush.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke(this, "停止処理で例外: " + ex.Message);
        }
        finally
        {
            cts?.Dispose();
            _listener = null;
        }

        StatusMessage?.Invoke(this, "ログ収集を停止しました。");
    }

    /* ---------------- 受信 ---------------- */

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        var listener = _listener;
        if (listener is null)
        {
            return;
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }

            _ = Task.Run(() => HandleClientAsync(client, cancellationToken), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        var remote = client.Client.RemoteEndPoint?.ToString() ?? "(不明)";
        ConnectedAgent? agent = null;
        var agentKey = Interlocked.Increment(ref _nextAgentKey);
        Dictionary<string, LogSource> sourceMap = new(StringComparer.OrdinalIgnoreCase);
        var reason = "closed";
        string? message = null;

        try
        {
            using (client)
            await using (var stream = client.GetStream())
            {
                using var reader = new StreamReader(stream, new UTF8Encoding(false), false, 16 * 1024, leaveOpen: true);
                await using var writer = new StreamWriter(stream, new UTF8Encoding(false), 16 * 1024, leaveOpen: true)
                {
                    NewLine = "\n",
                    AutoFlush = true,
                };

                while (!cancellationToken.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                    if (line is null)
                    {
                        break;
                    }

                    var message2 = AgentProtocol.Deserialize(line);
                    if (message2 is null)
                    {
                        continue;
                    }

                    switch (message2.Type)
                    {
                        case AgentProtocol.TypeHello:
                        {
                            var expected = _settings.GetString(SettingKeys.CollectorSharedSecret);
                            if (!string.IsNullOrWhiteSpace(expected) && !string.Equals(expected, message2.Secret, StringComparison.Ordinal))
                            {
                                await writer.WriteLineAsync(AgentProtocol.Serialize(AgentMessage.Error("共有シークレットが一致しません。"))).ConfigureAwait(false);
                                reason = "rejected";
                                message = $"認証に失敗しました（{message2.AgentName}）";
                                StatusMessage?.Invoke(this, message);
                                return;
                            }

                            var server = string.IsNullOrWhiteSpace(message2.AgentName)
                                ? null
                                : _servers.FindByCode(message2.AgentName!);

                            if (server is not null && !server.IsEnabled)
                            {
                                await writer.WriteLineAsync(AgentProtocol.Serialize(AgentMessage.Error("このサーバーは収集対象外に設定されています。"))).ConfigureAwait(false);
                                reason = "rejected";
                                message = $"収集対象外のサーバーから接続がありました（{message2.AgentName}）";
                                StatusMessage?.Invoke(this, message);
                                return;
                            }

                            var sessionId = _servers.BeginSession(new AgentSession
                            {
                                ServerId = server?.ServerId,
                                AgentName = message2.AgentName ?? remote,
                                AgentVersion = message2.AgentVersion,
                                RemoteEndpoint = remote,
                                ConnectedAt = DateTime.Now,
                            });

                            if (server is not null)
                            {
                                _servers.UpdateAgentVersion(server.ServerId, message2.AgentVersion);
                                sourceMap = _servers.GetSources(server.ServerId)
                                    .ToDictionary(x => x.SourceName, x => x, StringComparer.OrdinalIgnoreCase);
                            }

                            agent = new ConnectedAgent
                            {
                                SessionId = sessionId,
                                ServerId = server?.ServerId,
                                ServerName = server?.ServerName,
                                AgentName = message2.AgentName ?? remote,
                                AgentVersion = message2.AgentVersion,
                                RemoteEndpoint = remote,
                            };
                            _agents[agentKey] = agent;
                            AgentConnected?.Invoke(this, agent);
                            StatusMessage?.Invoke(this, $"エージェントが接続しました: {agent.AgentName} ({remote})");

                            await writer.WriteLineAsync(AgentProtocol.Serialize(AgentMessage.Welcome(sessionId, server?.ServerId))).ConfigureAwait(false);
                            break;
                        }

                        case AgentProtocol.TypePing:
                            if (agent is not null)
                            {
                                agent.LastActivityAt = DateTime.Now;
                                _servers.Heartbeat(agent.SessionId, agent.ReceivedLines);
                            }

                            await writer.WriteLineAsync(AgentProtocol.Serialize(AgentMessage.Pong())).ConfigureAwait(false);
                            break;

                        case AgentProtocol.TypeLog:
                        case AgentProtocol.TypeBatch:
                        {
                            if (agent is null)
                            {
                                await writer.WriteLineAsync(AgentProtocol.Serialize(AgentMessage.Error("hello が先に必要です。"))).ConfigureAwait(false);
                                break;
                            }

                            var items = message2.Items ?? (message2.Item is null ? [] : [message2.Item]);
                            foreach (var item in items)
                            {
                                var entry = ToLogEntry(agent, sourceMap, item);
                                if (entry is null)
                                {
                                    continue;
                                }

                                await _queue.Writer.WriteAsync(entry, cancellationToken).ConfigureAwait(false);
                                Interlocked.Increment(ref agent.ReceivedLines);
                                Interlocked.Increment(ref _totalReceived);
                            }

                            agent.LastActivityAt = DateTime.Now;
                            await writer.WriteLineAsync(AgentProtocol.Serialize(AgentMessage.Ack(items.Count))).ConfigureAwait(false);
                            break;
                        }

                        case AgentProtocol.TypeBye:
                            reason = "closed";
                            message = "エージェントから切断要求";
                            return;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            reason = "closed";
            message = "コレクタ停止";
        }
        catch (IOException)
        {
            reason = "closed";
            message = "接続が切断されました。";
        }
        catch (Exception ex)
        {
            reason = "error";
            message = ex.Message;
            StatusMessage?.Invoke(this, $"受信処理で例外: {ex.Message}");
        }
        finally
        {
            if (agent is not null)
            {
                _agents.TryRemove(agentKey, out _);
                _servers.EndSession(agent.SessionId, agent.ReceivedLines, reason, message);
                AgentDisconnected?.Invoke(this, agent);
                StatusMessage?.Invoke(this, $"エージェントが切断しました: {agent.AgentName}（受信 {agent.ReceivedLines} 行）");
            }
        }
    }

    /// <summary>受信したログをフィルタして LogEntry に変換する。ソース未登録なら名前だけ残す。</summary>
    internal static LogEntry? ToLogEntry(ConnectedAgent agent, IReadOnlyDictionary<string, LogSource> sourceMap, AgentLogItem item)
    {
        var severity = Severity.Resolve(item.Severity);
        LogSource? source = null;
        if (!string.IsNullOrWhiteSpace(item.SourceName) && sourceMap.TryGetValue(item.SourceName, out var found))
        {
            source = found;

            if (!source.IsEnabled)
            {
                return null;
            }

            if (severity.Rank < Severity.RankOf(source.MinSeverity))
            {
                return null;
            }
        }

        return new LogEntry
        {
            ServerId = agent.ServerId,
            SourceId = source?.SourceId,
            SessionId = agent.SessionId,
            OccurredAt = item.Timestamp.LocalDateTime,
            ReceivedAt = DateTime.Now,
            SeverityCode = severity.Code,
            SeverityRank = severity.Rank,
            ServerName = agent.ServerName ?? agent.AgentName,
            HostName = agent.AgentName,
            SourceName = LogLineParser.Truncate(item.SourceName, 80),
            Message = LogLineParser.Truncate(item.Message, 2000),
            RawLine = LogLineParser.Truncate(item.RawLine ?? item.Message, 4000),
        };
    }

    /* ---------------- DB 書き込みと判定 ---------------- */

    private async Task FlushLoopAsync(CancellationToken cancellationToken)
    {
        var batchSize = Math.Max(1, _settings.GetInt(SettingKeys.CollectorBatchSize, 200));
        var flushMs = Math.Max(100, _settings.GetInt(SettingKeys.CollectorFlushMs, 1000));
        var buffer = new List<LogEntry>(batchSize);

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                // まず 1 件待ち、あとは溜まっている分をまとめて取り出す
                var first = await _queue.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                buffer.Add(first);

                using var window = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                window.CancelAfter(flushMs);
                try
                {
                    while (buffer.Count < batchSize && await _queue.Reader.WaitToReadAsync(window.Token).ConfigureAwait(false))
                    {
                        while (buffer.Count < batchSize && _queue.Reader.TryRead(out var next))
                        {
                            buffer.Add(next);
                        }
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // まとめ待ちの時間切れ。溜まった分を書き込む。
                }

                await StoreAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                StatusMessage?.Invoke(this, "ログ書き込みで例外: " + ex.Message);
            }
            finally
            {
                buffer.Clear();
            }
        }

        // 停止時に残っている分を書き出す
        var rest = new List<LogEntry>();
        while (_queue.Reader.TryRead(out var entry))
        {
            rest.Add(entry);
        }

        if (rest.Count > 0)
        {
            try
            {
                await StoreAsync(rest, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                StatusMessage?.Invoke(this, "終了時のログ書き込みで例外: " + ex.Message);
            }
        }
    }

    private async Task StoreAsync(List<LogEntry> buffer, CancellationToken cancellationToken)
    {
        if (buffer.Count == 0)
        {
            return;
        }

        var stored = buffer.ToList();
        _logs.InsertBatch(stored);
        LogsStored?.Invoke(this, stored);
        await _alertEngine.EvaluateAsync(stored, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
