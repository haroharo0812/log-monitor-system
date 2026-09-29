using System.Net;
using System.Net.Sockets;
using System.Text;
using LogMonitor.Core.Data;
using LogMonitor.Core.Models;
using LogMonitor.Core.Services;
using MatchTypes = LogMonitor.Core.Models.MatchType;

namespace LogMonitor.Tests;

/// <summary>
/// コレクタ（受信側）とエージェント（送信側）を実際に TCP でつないで、
/// 受信 → DB 登録 → 異常判定 → 通知記録 までが通ることを確認する。
/// </summary>
[Collection("database")]
public class CollectorIntegrationTests : IDisposable
{
    private readonly DatabaseFixture _fixture;
    private readonly string _originalPort;
    private readonly string _originalMail;
    private readonly string _originalTeams;

    public CollectorIntegrationTests(DatabaseFixture fixture)
    {
        _fixture = fixture;
        _fixture.CleanTransactionTables();

        _originalPort = fixture.Services.Settings.GetString(SettingKeys.CollectorPort);
        _originalMail = fixture.Services.Settings.GetString(SettingKeys.MailEnabled);
        _originalTeams = fixture.Services.Settings.GetString(SettingKeys.TeamsEnabled);

        // 試験では外部への送信を行わない（通知記録は「送信対象外」として残る）
        fixture.Services.Settings.Set(SettingKeys.MailEnabled, "false");
        fixture.Services.Settings.Set(SettingKeys.TeamsEnabled, "false");
        fixture.Services.Settings.Set(SettingKeys.CollectorPort, FindFreePort().ToString());
        fixture.Services.Settings.Set(SettingKeys.CollectorFlushMs, "200");
        fixture.Services.Settings.Set(SettingKeys.CollectorBatchSize, "50");
    }

    public void Dispose()
    {
        _fixture.Services.Collector.StopAsync().GetAwaiter().GetResult();
        _fixture.Services.Settings.Set(SettingKeys.CollectorPort, _originalPort);
        _fixture.Services.Settings.Set(SettingKeys.MailEnabled, _originalMail);
        _fixture.Services.Settings.Set(SettingKeys.TeamsEnabled, _originalTeams);
    }

    private static int FindFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private int CurrentPort() => _fixture.Services.Settings.GetInt(SettingKeys.CollectorPort, 9701);

    private async Task<(TcpClient Client, StreamReader Reader, StreamWriter Writer)> ConnectAgentAsync(string agentName, string? secret = null)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, CurrentPort());
        var stream = client.GetStream();
        var reader = new StreamReader(stream, new UTF8Encoding(false), false, 8192, leaveOpen: true);
        var writer = new StreamWriter(stream, new UTF8Encoding(false), 8192, leaveOpen: true) { NewLine = "\n", AutoFlush = true };

        secret ??= _fixture.Services.Settings.GetString(SettingKeys.CollectorSharedSecret);
        await writer.WriteLineAsync(AgentProtocol.Serialize(
            AgentMessage.Hello(agentName, "1.0.0-test", "TESTPC", secret, ["application"])));

        return (client, reader, writer);
    }

    /// <summary>条件が満たされるまで待つ（最大 timeoutMs）。</summary>
    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 8000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(100);
        }

        return condition();
    }

    [Fact]
    public async Task エージェントが接続するとセッションが記録される()
    {
        var serverId = _fixture.Services.Servers.SaveServer(new TargetServer
        {
            ServerCode = "E2E-01",
            ServerName = "E2E サーバー",
            HostName = "localhost",
        });

        _fixture.Services.Collector.Start();
        var (client, reader, _) = await ConnectAgentAsync("E2E-01");

        using (client)
        {
            var response = AgentProtocol.Deserialize(await reader.ReadLineAsync() ?? string.Empty);

            Assert.NotNull(response);
            Assert.Equal(AgentProtocol.TypeWelcome, response!.Type);
            Assert.Equal(serverId, response.ServerId);
            Assert.True(await WaitUntilAsync(() => _fixture.Services.Collector.Agents.Count == 1));
        }

        Assert.True(await WaitUntilAsync(() =>
            _fixture.Services.Servers.RecentSessions(10).Any(x => x.AgentName == "E2E-01" && x.DisconnectedAt is not null)));
    }

    [Fact]
    public async Task 共有シークレットが違う接続は拒否される()
    {
        _fixture.Services.Servers.SaveServer(new TargetServer { ServerCode = "E2E-02", ServerName = "s", HostName = "h" });
        _fixture.Services.Collector.Start();

        var (client, reader, _) = await ConnectAgentAsync("E2E-02", "wrong-secret");
        using (client)
        {
            var response = AgentProtocol.Deserialize(await reader.ReadLineAsync() ?? string.Empty);

            Assert.NotNull(response);
            Assert.Equal(AgentProtocol.TypeError, response!.Type);
            Assert.Contains("シークレット", response.Message);
        }
    }

    [Fact]
    public async Task 収集対象外のサーバーからの接続は拒否される()
    {
        _fixture.Services.Servers.SaveServer(new TargetServer
        {
            ServerCode = "E2E-03",
            ServerName = "停止中",
            HostName = "h",
            IsEnabled = false,
        });
        _fixture.Services.Collector.Start();

        var (client, reader, _) = await ConnectAgentAsync("E2E-03");
        using (client)
        {
            var response = AgentProtocol.Deserialize(await reader.ReadLineAsync() ?? string.Empty);
            Assert.Equal(AgentProtocol.TypeError, response!.Type);
        }
    }

    [Fact]
    public async Task 送られたログがDBに保存される()
    {
        var serverId = _fixture.Services.Servers.SaveServer(new TargetServer { ServerCode = "E2E-04", ServerName = "s", HostName = "h" });
        _fixture.Services.Servers.SaveSource(new LogSource
        {
            ServerId = serverId,
            SourceName = "application",
            SourcePath = "app.log",
            MinSeverity = Severity.Debug,
        });

        _fixture.Services.Collector.Start();
        var (client, reader, writer) = await ConnectAgentAsync("E2E-04");

        using (client)
        {
            await reader.ReadLineAsync();

            await writer.WriteLineAsync(AgentProtocol.Serialize(AgentMessage.Batch(
            [
                new AgentLogItem { SourceName = "application", Severity = "INFO", Message = "受注登録を開始しました" },
                new AgentLogItem { SourceName = "application", Severity = "WARN", Message = "再試行します" },
            ])));

            var ack = AgentProtocol.Deserialize(await reader.ReadLineAsync() ?? string.Empty);
            Assert.Equal(AgentProtocol.TypeAck, ack!.Type);
            Assert.Equal(2, ack.Count);

            Assert.True(await WaitUntilAsync(() => _fixture.Services.Logs.TotalCount() == 2));
        }

        var entries = _fixture.Services.Logs.Search(new LogSearchCondition());
        Assert.Equal(2, entries.Count);
        Assert.All(entries, x => Assert.Equal(serverId, x.ServerId));
        Assert.Contains(entries, x => x.Message.Contains("受注登録"));
    }

    [Fact]
    public async Task 下限重大度に満たないログは保存されない()
    {
        var serverId = _fixture.Services.Servers.SaveServer(new TargetServer { ServerCode = "E2E-05", ServerName = "s", HostName = "h" });
        _fixture.Services.Servers.SaveSource(new LogSource
        {
            ServerId = serverId,
            SourceName = "application",
            SourcePath = "app.log",
            MinSeverity = Severity.Error,
        });

        _fixture.Services.Collector.Start();
        var (client, reader, writer) = await ConnectAgentAsync("E2E-05");

        using (client)
        {
            await reader.ReadLineAsync();
            await writer.WriteLineAsync(AgentProtocol.Serialize(AgentMessage.Batch(
            [
                new AgentLogItem { SourceName = "application", Severity = "INFO", Message = "無視される" },
                new AgentLogItem { SourceName = "application", Severity = "ERROR", Message = "保存される" },
            ])));

            await reader.ReadLineAsync();
            Assert.True(await WaitUntilAsync(() => _fixture.Services.Logs.TotalCount() == 1));
        }

        var entry = Assert.Single(_fixture.Services.Logs.Search(new LogSearchCondition()));
        Assert.Equal("保存される", entry.Message);
    }

    [Fact]
    public async Task 異常なログでアラートが発生し通知が記録される()
    {
        var serverId = _fixture.Services.Servers.SaveServer(new TargetServer { ServerCode = "E2E-06", ServerName = "E2E アプリ", HostName = "h" });
        _fixture.Services.Servers.SaveSource(new LogSource { ServerId = serverId, SourceName = "application", SourcePath = "app.log" });
        _fixture.Services.Alerts.SaveRule(new AlertRule
        {
            RuleName = "ERROR 検知（E2E）",
            MatchTypeCode = MatchTypes.Severity,
            MinSeverity = Severity.Error,
            ThresholdCount = 1,
            WindowSeconds = 60,
            CooldownSeconds = 0,
            AlertSeverity = Severity.Error,
            NotifyMail = true,
            NotifyTeams = true,
        });
        _fixture.Services.AlertEngine.ReloadRules();

        _fixture.Services.Collector.Start();
        var (client, reader, writer) = await ConnectAgentAsync("E2E-06");

        using (client)
        {
            await reader.ReadLineAsync();
            await writer.WriteLineAsync(AgentProtocol.Serialize(AgentMessage.Batch(
            [
                new AgentLogItem { SourceName = "application", Severity = "ERROR", Message = "受注登録に失敗しました" },
            ])));
            await reader.ReadLineAsync();

            Assert.True(await WaitUntilAsync(() => _fixture.Services.Alerts.CountOpenAlerts() == 1));
        }

        var alert = _fixture.Services.Alerts.SearchAlerts(new AlertSearchCondition()).Single();
        Assert.Equal("ERROR 検知（E2E）", alert.RuleName);
        Assert.Equal(Severity.Error, alert.SeverityCode);
        Assert.Equal("E2E アプリ", alert.ServerName);

        var notifications = _fixture.Services.Alerts.GetNotifications(alert.AlertId);
        Assert.Equal(2, notifications.Count);
        Assert.All(notifications, x => Assert.Equal("skipped", x.Status));
    }

    [Fact]
    public async Task しきい値に達しないログではアラートが出ない()
    {
        var serverId = _fixture.Services.Servers.SaveServer(new TargetServer { ServerCode = "E2E-07", ServerName = "s", HostName = "h" });
        _fixture.Services.Servers.SaveSource(new LogSource { ServerId = serverId, SourceName = "application", SourcePath = "app.log" });
        _fixture.Services.Alerts.SaveRule(new AlertRule
        {
            RuleName = "WARN 5 件（E2E）",
            MatchTypeCode = MatchTypes.Count,
            MinSeverity = Severity.Warn,
            ThresholdCount = 5,
            WindowSeconds = 300,
            CooldownSeconds = 0,
            AlertSeverity = Severity.Warn,
        });
        _fixture.Services.AlertEngine.ReloadRules();

        _fixture.Services.Collector.Start();
        var (client, reader, writer) = await ConnectAgentAsync("E2E-07");

        using (client)
        {
            await reader.ReadLineAsync();
            await writer.WriteLineAsync(AgentProtocol.Serialize(AgentMessage.Batch(
            [
                new AgentLogItem { SourceName = "application", Severity = "WARN", Message = "1" },
                new AgentLogItem { SourceName = "application", Severity = "WARN", Message = "2" },
            ])));
            await reader.ReadLineAsync();

            Assert.True(await WaitUntilAsync(() => _fixture.Services.Logs.TotalCount() == 2));
        }

        Assert.Equal(0, _fixture.Services.Alerts.CountOpenAlerts());
    }

    [Fact]
    public async Task ハートビートに応答する()
    {
        _fixture.Services.Servers.SaveServer(new TargetServer { ServerCode = "E2E-08", ServerName = "s", HostName = "h" });
        _fixture.Services.Collector.Start();

        var (client, reader, writer) = await ConnectAgentAsync("E2E-08");
        using (client)
        {
            await reader.ReadLineAsync();
            await writer.WriteLineAsync(AgentProtocol.Serialize(AgentMessage.Ping()));

            var pong = AgentProtocol.Deserialize(await reader.ReadLineAsync() ?? string.Empty);
            Assert.Equal(AgentProtocol.TypePong, pong!.Type);
        }
    }

    [Fact]
    public async Task 複数のエージェントから同時に受信できる()
    {
        _fixture.Services.Servers.SaveServer(new TargetServer { ServerCode = "E2E-09A", ServerName = "a", HostName = "h" });
        _fixture.Services.Servers.SaveServer(new TargetServer { ServerCode = "E2E-09B", ServerName = "b", HostName = "h" });
        _fixture.Services.Collector.Start();

        var first = await ConnectAgentAsync("E2E-09A");
        var second = await ConnectAgentAsync("E2E-09B");

        using (first.Client)
        using (second.Client)
        {
            await first.Reader.ReadLineAsync();
            await second.Reader.ReadLineAsync();

            Assert.True(await WaitUntilAsync(() => _fixture.Services.Collector.Agents.Count == 2));

            await first.Writer.WriteLineAsync(AgentProtocol.Serialize(AgentMessage.Batch(
                [new AgentLogItem { SourceName = "application", Severity = "INFO", Message = "A から" }])));
            await second.Writer.WriteLineAsync(AgentProtocol.Serialize(AgentMessage.Batch(
                [new AgentLogItem { SourceName = "application", Severity = "INFO", Message = "B から" }])));

            await first.Reader.ReadLineAsync();
            await second.Reader.ReadLineAsync();

            Assert.True(await WaitUntilAsync(() => _fixture.Services.Logs.TotalCount() == 2));
        }

        var messages = _fixture.Services.Logs.Search(new LogSearchCondition()).Select(x => x.Message).ToList();
        Assert.Contains("A から", messages);
        Assert.Contains("B から", messages);
    }

    [Fact]
    public async Task helloを送らずにログを送ると拒否される()
    {
        _fixture.Services.Collector.Start();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, CurrentPort());
        var stream = client.GetStream();
        using var reader = new StreamReader(stream, new UTF8Encoding(false), false, 8192, leaveOpen: true);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false), 8192, leaveOpen: true) { NewLine = "\n", AutoFlush = true };

        await writer.WriteLineAsync(AgentProtocol.Serialize(AgentMessage.Batch(
            [new AgentLogItem { SourceName = "x", Severity = "INFO", Message = "y" }])));

        var response = AgentProtocol.Deserialize(await reader.ReadLineAsync() ?? string.Empty);
        Assert.Equal(AgentProtocol.TypeError, response!.Type);
    }

    [Fact]
    public async Task 壊れた行を送っても接続は維持される()
    {
        _fixture.Services.Servers.SaveServer(new TargetServer { ServerCode = "E2E-10", ServerName = "s", HostName = "h" });
        _fixture.Services.Collector.Start();

        var (client, reader, writer) = await ConnectAgentAsync("E2E-10");
        using (client)
        {
            await reader.ReadLineAsync();

            await writer.WriteLineAsync("{ this is broken");
            await writer.WriteLineAsync(AgentProtocol.Serialize(AgentMessage.Ping()));

            var pong = AgentProtocol.Deserialize(await reader.ReadLineAsync() ?? string.Empty);
            Assert.Equal(AgentProtocol.TypePong, pong!.Type);
        }
    }

    [Fact]
    public async Task 停止するとエージェントのセッションが閉じられる()
    {
        _fixture.Services.Servers.SaveServer(new TargetServer { ServerCode = "E2E-11", ServerName = "s", HostName = "h" });
        _fixture.Services.Collector.Start();

        var (client, reader, _) = await ConnectAgentAsync("E2E-11");
        using (client)
        {
            await reader.ReadLineAsync();
            Assert.True(await WaitUntilAsync(() => _fixture.Services.Collector.Agents.Count == 1));

            await _fixture.Services.Collector.StopAsync();

            Assert.False(_fixture.Services.Collector.IsRunning);
            Assert.Empty(_fixture.Services.Collector.Agents);
            Assert.DoesNotContain(_fixture.Services.Servers.RecentSessions(20), x => x.DisconnectedAt is null);
        }
    }
}
