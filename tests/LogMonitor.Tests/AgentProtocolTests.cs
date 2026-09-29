using LogMonitor.Core.Models;
using LogMonitor.Core.Services;

namespace LogMonitor.Tests;

public class AgentProtocolTests
{
    [Fact]
    public void Hello_必要な情報を積んで往復できる()
    {
        var message = AgentMessage.Hello("SRV-APP01", "1.0.0", "PC-01", "secret", ["application", "batch-job"]);

        var restored = AgentProtocol.Deserialize(AgentProtocol.Serialize(message));

        Assert.NotNull(restored);
        Assert.Equal(AgentProtocol.TypeHello, restored!.Type);
        Assert.Equal("SRV-APP01", restored.AgentName);
        Assert.Equal("1.0.0", restored.AgentVersion);
        Assert.Equal("PC-01", restored.HostName);
        Assert.Equal("secret", restored.Secret);
        Assert.Equal(2, restored.Sources!.Count);
    }

    [Fact]
    public void Batch_ログの内容が失われない()
    {
        var timestamp = new DateTimeOffset(2026, 9, 22, 10, 20, 30, TimeSpan.FromHours(9));
        var message = AgentMessage.Batch(
        [
            new AgentLogItem
            {
                SourceName = "application",
                Timestamp = timestamp,
                Severity = Severity.Error,
                Message = "受注登録に失敗しました",
                RawLine = "2026-09-22 10:20:30 [ERROR] 受注登録に失敗しました",
            },
        ]);

        var restored = AgentProtocol.Deserialize(AgentProtocol.Serialize(message));

        Assert.NotNull(restored);
        Assert.Equal(AgentProtocol.TypeBatch, restored!.Type);
        var item = Assert.Single(restored.Items!);
        Assert.Equal("application", item.SourceName);
        Assert.Equal(timestamp, item.Timestamp);
        Assert.Equal(Severity.Error, item.Severity);
        Assert.Equal("受注登録に失敗しました", item.Message);
    }

    [Fact]
    public void Serialize_日本語はそのまま読める形で出力する()
    {
        var json = AgentProtocol.Serialize(AgentMessage.Error("共有シークレットが一致しません。"));
        Assert.Contains("共有シークレット", json);
    }

    [Fact]
    public void Serialize_1行のJSONになる()
    {
        var json = AgentProtocol.Serialize(AgentMessage.Ping());
        Assert.DoesNotContain("\n", json);
    }

    [Fact]
    public void Deserialize_壊れた行はnullを返し接続を切らない()
    {
        Assert.Null(AgentProtocol.Deserialize("{ this is not json"));
        Assert.Null(AgentProtocol.Deserialize(string.Empty));
        Assert.Null(AgentProtocol.Deserialize("   "));
    }

    [Fact]
    public void Welcome_セッション情報を返す()
    {
        var restored = AgentProtocol.Deserialize(AgentProtocol.Serialize(AgentMessage.Welcome(42, 7)));

        Assert.Equal(AgentProtocol.TypeWelcome, restored!.Type);
        Assert.Equal(42, restored.SessionId);
        Assert.Equal(7, restored.ServerId);
    }

    [Fact]
    public void Ack_件数を返す()
    {
        var restored = AgentProtocol.Deserialize(AgentProtocol.Serialize(AgentMessage.Ack(25)));
        Assert.Equal(25, restored!.Count);
    }

    [Fact]
    public void DefaultPort_既定値は9701()
        => Assert.Equal(9701, AgentProtocol.DefaultPort);
}

public class LogCollectorConversionTests
{
    private static ConnectedAgent Agent() => new()
    {
        SessionId = 5,
        ServerId = 3,
        AgentName = "SRV-APP01",
        RemoteEndpoint = "127.0.0.1:50000",
    };

    private static Dictionary<string, LogSource> SourceMap(params LogSource[] sources)
        => sources.ToDictionary(x => x.SourceName, x => x, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void ToLogEntry_登録済みソースならIDを埋める()
    {
        var map = SourceMap(new LogSource { SourceId = 11, SourceName = "application", MinSeverity = Severity.Debug, IsEnabled = true });
        var item = new AgentLogItem { SourceName = "application", Severity = "error", Message = "失敗" };

        var entry = LogCollectorService.ToLogEntry(Agent(), map, item);

        Assert.NotNull(entry);
        Assert.Equal(3, entry!.ServerId);
        Assert.Equal(11, entry.SourceId);
        Assert.Equal(5, entry.SessionId);
        Assert.Equal(Severity.Error, entry.SeverityCode);
        Assert.Equal(Severity.RankOf(Severity.Error), entry.SeverityRank);
        Assert.Equal("SRV-APP01", entry.HostName);
    }

    [Fact]
    public void ToLogEntry_未登録のソースでも取り込む()
    {
        var item = new AgentLogItem { SourceName = "unknown-source", Severity = "INFO", Message = "x" };

        var entry = LogCollectorService.ToLogEntry(Agent(), SourceMap(), item);

        Assert.NotNull(entry);
        Assert.Null(entry!.SourceId);
        Assert.Equal("unknown-source", entry.SourceName);
    }

    [Fact]
    public void ToLogEntry_下限重大度に満たない行は捨てる()
    {
        var map = SourceMap(new LogSource { SourceId = 11, SourceName = "application", MinSeverity = Severity.Warn, IsEnabled = true });
        var item = new AgentLogItem { SourceName = "application", Severity = "INFO", Message = "x" };

        Assert.Null(LogCollectorService.ToLogEntry(Agent(), map, item));
    }

    [Fact]
    public void ToLogEntry_収集対象外のソースは捨てる()
    {
        var map = SourceMap(new LogSource { SourceId = 11, SourceName = "application", MinSeverity = Severity.Trace, IsEnabled = false });
        var item = new AgentLogItem { SourceName = "application", Severity = "FATAL", Message = "x" };

        Assert.Null(LogCollectorService.ToLogEntry(Agent(), map, item));
    }

    [Fact]
    public void ToLogEntry_長すぎる本文は列長に収める()
    {
        var item = new AgentLogItem
        {
            SourceName = "application",
            Severity = "INFO",
            Message = new string('a', 5000),
            RawLine = new string('b', 9000),
        };

        var entry = LogCollectorService.ToLogEntry(Agent(), SourceMap(), item);

        Assert.Equal(2000, entry!.Message.Length);
        Assert.Equal(4000, entry.RawLine!.Length);
    }

    [Fact]
    public void ToLogEntry_未知の重大度はINFO扱いにする()
    {
        var item = new AgentLogItem { SourceName = "x", Severity = "SOMETHING", Message = "y" };

        var entry = LogCollectorService.ToLogEntry(Agent(), SourceMap(), item);

        Assert.Equal(Severity.Info, entry!.SeverityCode);
    }

    [Fact]
    public void ToLogEntry_RawLineが無ければ本文を使う()
    {
        var item = new AgentLogItem { SourceName = "x", Severity = "INFO", Message = "本文のみ", RawLine = null };

        var entry = LogCollectorService.ToLogEntry(Agent(), SourceMap(), item);

        Assert.Equal("本文のみ", entry!.RawLine);
    }
}
