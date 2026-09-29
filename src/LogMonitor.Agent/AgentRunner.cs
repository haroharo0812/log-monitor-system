using System.Runtime.Versioning;
using LogMonitor.Core.Services;

namespace LogMonitor.Agent;

/// <summary>
/// エージェント本体のループ。
///   1. 各ログソースを一定間隔で読む
///   2. 読んだ行をキューに積む
///   3. まとまり次第コレクタへ送る（切断中は保持して再接続後に送る）
/// CPU とメモリの負荷を抑えるため、ポーリング間隔と保持上限を設けている。
/// </summary>
public sealed class AgentRunner
{
    /// <summary>切断中に保持する最大行数（超えたら古いものから捨てる）。</summary>
    private const int MaxPendingLines = 20000;

    private readonly AgentConfig _config;
    private readonly List<FileTailer> _fileTailers = [];
    private readonly List<object> _eventTailers = [];
    private readonly Queue<AgentLogItem> _pending = new();
    private readonly Lock _gate = new();

    public AgentRunner(AgentConfig config)
    {
        _config = config;
        Prepare();
    }

    public event EventHandler<string>? Log;

    public long TotalSent { get; private set; }

    public long TotalDropped { get; private set; }

    private void Prepare()
    {
        foreach (var source in _config.Sources.Where(x => x.Enabled))
        {
            if (string.Equals(source.Type, "eventlog", StringComparison.OrdinalIgnoreCase))
            {
                if (OperatingSystem.IsWindows())
                {
                    _eventTailers.Add(new EventLogTailer(source));
                }
                else
                {
                    Log?.Invoke(this, $"[{source.Name}] イベントログは Windows でのみ監視できます。");
                }
            }
            else
            {
                _fileTailers.Add(new FileTailer(source, _config.ResolvePath(source.Path)));
            }
        }
    }

    /// <summary>設定と接続の確認だけを行う。</summary>
    public async Task<bool> CheckAsync()
    {
        var ok = true;

        foreach (var tailer in _fileTailers)
        {
            if (File.Exists(tailer.Path))
            {
                Log?.Invoke(this, $"[OK] ファイル {tailer.SourceName}: {tailer.Path}");
            }
            else
            {
                ok = false;
                Log?.Invoke(this, $"[NG] ファイルが見つかりません {tailer.SourceName}: {tailer.Path}");
            }
        }

        foreach (var tailer in _eventTailers.OfType<object>())
        {
            if (OperatingSystem.IsWindows() && tailer is EventLogTailer eventTailer)
            {
                var items = ReadEventLog(eventTailer);
                Log?.Invoke(this, eventTailer.LastError is null
                    ? $"[OK] イベントログ {eventTailer.SourceName}: {eventTailer.LogName}（{items.Count} 件）"
                    : $"[NG] イベントログ {eventTailer.SourceName}: {eventTailer.LastError}");
                ok &= eventTailer.LastError is null;
            }
        }

        await using var client = new AgentClient(_config);
        client.Log += (_, message) => Log?.Invoke(this, message);
        var connected = await client.ConnectAsync(SourceNames(), CancellationToken.None).ConfigureAwait(false);
        if (connected)
        {
            Log?.Invoke(this, "[OK] コレクタへの接続を確認しました。");
            await client.DisconnectAsync().ConfigureAwait(false);
        }
        else
        {
            ok = false;
            Log?.Invoke(this, "[NG] コレクタへ接続できません。監視アプリ側で収集が開始されているか確認してください。");
        }

        return ok;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await using var client = new AgentClient(_config);
        client.Log += (_, message) => Log?.Invoke(this, message);

        var lastHeartbeat = DateTime.Now;
        var reconnectWait = TimeSpan.FromSeconds(Math.Max(1, _config.Collector.ReconnectSeconds));

        while (!cancellationToken.IsCancellationRequested)
        {
            if (!client.IsConnected)
            {
                var connected = await client.ConnectAsync(SourceNames(), cancellationToken).ConfigureAwait(false);
                if (!connected)
                {
                    await Task.Delay(reconnectWait, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                lastHeartbeat = DateTime.Now;
            }

            CollectFromSources();

            var batch = TakePending(_config.Agent.BatchSize);
            if (batch.Count > 0)
            {
                var sent = await client.SendBatchAsync(batch, cancellationToken).ConfigureAwait(false);
                if (sent)
                {
                    TotalSent += batch.Count;
                }
                else
                {
                    // 送信できなかった分は戻して再接続を待つ
                    ReturnPending(batch);
                    await client.DisconnectAsync().ConfigureAwait(false);
                    await Task.Delay(reconnectWait, cancellationToken).ConfigureAwait(false);
                    continue;
                }
            }
            else if ((DateTime.Now - lastHeartbeat).TotalSeconds >= _config.Agent.HeartbeatSeconds)
            {
                if (!await client.PingAsync(cancellationToken).ConfigureAwait(false))
                {
                    Log?.Invoke(this, "コレクタとの通信が途絶しました。再接続します。");
                    await client.DisconnectAsync().ConfigureAwait(false);
                    await Task.Delay(reconnectWait, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                lastHeartbeat = DateTime.Now;
            }

            await Task.Delay(Math.Max(100, _config.Agent.FlushMs), cancellationToken).ConfigureAwait(false);
        }

        await client.DisconnectAsync().ConfigureAwait(false);
    }

    /// <summary>全ソースから新着行を読み取ってキューへ積む。</summary>
    internal void CollectFromSources()
    {
        foreach (var tailer in _fileTailers)
        {
            var items = tailer.ReadNewLines();
            if (items.Count > 0)
            {
                Enqueue(items);
            }
        }

        foreach (var tailer in _eventTailers)
        {
            if (OperatingSystem.IsWindows() && tailer is EventLogTailer eventTailer)
            {
                var items = ReadEventLog(eventTailer);
                if (items.Count > 0)
                {
                    Enqueue(items);
                }
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static List<AgentLogItem> ReadEventLog(EventLogTailer tailer) => tailer.ReadNewEntries();

    private void Enqueue(IEnumerable<AgentLogItem> items)
    {
        lock (_gate)
        {
            foreach (var item in items)
            {
                if (_pending.Count >= MaxPendingLines)
                {
                    _pending.Dequeue();
                    TotalDropped++;
                }

                _pending.Enqueue(item);
            }
        }
    }

    private List<AgentLogItem> TakePending(int max)
    {
        var list = new List<AgentLogItem>();
        lock (_gate)
        {
            while (list.Count < Math.Max(1, max) && _pending.Count > 0)
            {
                list.Add(_pending.Dequeue());
            }
        }

        return list;
    }

    private void ReturnPending(List<AgentLogItem> batch)
    {
        lock (_gate)
        {
            var rest = _pending.ToList();
            _pending.Clear();
            foreach (var item in batch)
            {
                _pending.Enqueue(item);
            }

            foreach (var item in rest)
            {
                _pending.Enqueue(item);
            }
        }
    }

    private List<string> SourceNames()
        => _config.Sources.Where(x => x.Enabled).Select(x => x.Name).ToList();
}
