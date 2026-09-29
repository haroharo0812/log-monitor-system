using LogMonitor.Core.Data;
using LogMonitor.Core.Models;
using LogMonitor.Core.Services;
using MatchTypes = LogMonitor.Core.Models.MatchType;

namespace LogMonitor.Tests;

[Collection("database")]
public class ServerRepositoryTests
{
    private readonly DatabaseFixture _fixture;

    public ServerRepositoryTests(DatabaseFixture fixture)
    {
        _fixture = fixture;
        _fixture.CleanTransactionTables();
    }

    [Fact]
    public void サーバーを登録して読み戻せる()
    {
        var id = _fixture.Services.Servers.SaveServer(new TargetServer
        {
            ServerCode = "TEST-01",
            ServerName = "試験サーバー",
            HostName = "localhost",
            IpAddress = "127.0.0.1",
            RoleName = "アプリ",
        });

        var loaded = _fixture.Services.Servers.GetServer(id);

        Assert.NotNull(loaded);
        Assert.Equal("TEST-01", loaded!.ServerCode);
        Assert.Equal("試験サーバー", loaded.ServerName);
        Assert.Equal("アプリ", loaded.RoleName);
        Assert.True(loaded.IsEnabled);
    }

    [Fact]
    public void サーバーコードで検索できる()
    {
        _fixture.Services.Servers.SaveServer(new TargetServer { ServerCode = "TEST-02", ServerName = "b", HostName = "h" });

        Assert.NotNull(_fixture.Services.Servers.FindByCode("TEST-02"));
        Assert.Null(_fixture.Services.Servers.FindByCode("NOT-EXIST"));
    }

    [Fact]
    public void サーバーを更新できる()
    {
        var id = _fixture.Services.Servers.SaveServer(new TargetServer { ServerCode = "TEST-03", ServerName = "旧", HostName = "h" });

        var server = _fixture.Services.Servers.GetServer(id)!;
        server.ServerName = "新";
        server.IsEnabled = false;
        _fixture.Services.Servers.SaveServer(server);

        var reloaded = _fixture.Services.Servers.GetServer(id)!;
        Assert.Equal("新", reloaded.ServerName);
        Assert.False(reloaded.IsEnabled);
    }

    [Fact]
    public void ログソースを登録して一覧に出る()
    {
        var serverId = _fixture.Services.Servers.SaveServer(new TargetServer { ServerCode = "TEST-04", ServerName = "s", HostName = "h" });

        _fixture.Services.Servers.SaveSource(new LogSource
        {
            ServerId = serverId,
            SourceName = "application",
            SourcePath = @"C:\logs\app.log",
            MinSeverity = Severity.Warn,
        });

        var sources = _fixture.Services.Servers.GetSources(serverId);
        var source = Assert.Single(sources);
        Assert.Equal("application", source.SourceName);
        Assert.Equal(Severity.Warn, source.MinSeverity);

        Assert.NotNull(_fixture.Services.Servers.FindSource(serverId, "APPLICATION"));
    }

    [Fact]
    public void サーバーを削除してもログは残る()
    {
        var serverId = _fixture.Services.Servers.SaveServer(new TargetServer { ServerCode = "TEST-05", ServerName = "s", HostName = "h" });
        _fixture.Services.Logs.InsertBatch(
        [
            new LogEntry
            {
                ServerId = serverId,
                OccurredAt = DateTime.Now,
                ReceivedAt = DateTime.Now,
                SeverityCode = Severity.Info,
                SeverityRank = Severity.RankOf(Severity.Info),
                Message = "削除前のログ",
            },
        ]);

        _fixture.Services.Servers.DeleteServer(serverId);

        Assert.Null(_fixture.Services.Servers.GetServer(serverId));
        var entries = _fixture.Services.Logs.Search(new LogSearchCondition { Keyword = "削除前のログ" });
        Assert.Single(entries);
        Assert.Null(entries[0].ServerId);
    }

    [Fact]
    public void エージェント接続の開始と終了を記録できる()
    {
        var serverId = _fixture.Services.Servers.SaveServer(new TargetServer { ServerCode = "TEST-06", ServerName = "s", HostName = "h" });

        var sessionId = _fixture.Services.Servers.BeginSession(new AgentSession
        {
            ServerId = serverId,
            AgentName = "TEST-06",
            AgentVersion = "1.0.0",
            RemoteEndpoint = "127.0.0.1:1234",
            ConnectedAt = DateTime.Now,
        });

        _fixture.Services.Servers.Heartbeat(sessionId, 10);
        _fixture.Services.Servers.EndSession(sessionId, 25, "closed", "試験終了");

        var session = _fixture.Services.Servers.RecentSessions(10).First(x => x.SessionId == sessionId);
        Assert.Equal(25, session.ReceivedLines);
        Assert.Equal("closed", session.Status);
        Assert.NotNull(session.DisconnectedAt);
    }

    [Fact]
    public void 起動時に残った接続中セッションを閉じる()
    {
        var serverId = _fixture.Services.Servers.SaveServer(new TargetServer { ServerCode = "TEST-07", ServerName = "s", HostName = "h" });
        _fixture.Services.Servers.BeginSession(new AgentSession { ServerId = serverId, AgentName = "TEST-07", ConnectedAt = DateTime.Now });

        var closed = _fixture.Services.Servers.CloseStaleSessions();

        Assert.True(closed >= 1);
        Assert.DoesNotContain(_fixture.Services.Servers.RecentSessions(50), x => x.DisconnectedAt is null);
    }

    [Fact]
    public void 収集状況ビューを取得できる()
    {
        var serverId = _fixture.Services.Servers.SaveServer(new TargetServer { ServerCode = "TEST-08", ServerName = "s", HostName = "h" });
        _fixture.Services.Servers.SaveSource(new LogSource { ServerId = serverId, SourceName = "app", SourcePath = "x" });

        var status = _fixture.Services.Servers.GetServerStatuses().First(x => x.ServerId == serverId);

        Assert.Equal(1, status.EnabledSourceCount);
        Assert.Equal(0, status.LogCount);
        Assert.Equal("未接続", status.ConnectionDisplay);
    }
}

[Collection("database")]
public class LogRepositoryTests
{
    private readonly DatabaseFixture _fixture;

    public LogRepositoryTests(DatabaseFixture fixture)
    {
        _fixture = fixture;
        _fixture.CleanTransactionTables();
    }

    private static LogEntry Entry(string severity, string message, DateTime at, int? serverId = null, int? sourceId = null) => new()
    {
        ServerId = serverId,
        SourceId = sourceId,
        OccurredAt = at,
        ReceivedAt = at,
        SeverityCode = severity,
        SeverityRank = Severity.RankOf(severity),
        HostName = "TEST",
        SourceName = "application",
        Message = message,
        RawLine = $"{at:yyyy-MM-dd HH:mm:ss} [{severity}] {message}",
    };

    [Fact]
    public void まとめて登録するとlog_idが採番される()
    {
        var now = DateTime.Now;
        var entries = new List<LogEntry>
        {
            Entry(Severity.Info, "1 件目", now),
            Entry(Severity.Error, "2 件目", now),
        };

        var inserted = _fixture.Services.Logs.InsertBatch(entries);

        Assert.Equal(2, inserted);
        Assert.All(entries, x => Assert.True(x.LogId > 0));
        Assert.True(entries[1].LogId > entries[0].LogId);
    }

    [Fact]
    public void 空のリストは何もしない()
        => Assert.Equal(0, _fixture.Services.Logs.InsertBatch([]));

    [Fact]
    public void 重大度で絞り込める()
    {
        var now = DateTime.Now;
        _fixture.Services.Logs.InsertBatch(
        [
            Entry(Severity.Debug, "debug", now),
            Entry(Severity.Warn, "warn", now),
            Entry(Severity.Error, "error", now),
        ]);

        var result = _fixture.Services.Logs.Search(new LogSearchCondition { MinSeverity = Severity.Warn });

        Assert.Equal(2, result.Count);
        Assert.All(result, x => Assert.True(x.SeverityRank >= Severity.RankOf(Severity.Warn)));
    }

    [Fact]
    public void キーワードで絞り込める()
    {
        var now = DateTime.Now;
        _fixture.Services.Logs.InsertBatch(
        [
            Entry(Severity.Info, "受注登録に成功しました", now),
            Entry(Severity.Info, "在庫更新に成功しました", now),
        ]);

        var result = _fixture.Services.Logs.Search(new LogSearchCondition { Keyword = "受注" });

        Assert.Single(result);
    }

    [Fact]
    public void 期間で絞り込める()
    {
        var now = DateTime.Now;
        _fixture.Services.Logs.InsertBatch(
        [
            Entry(Severity.Info, "古い", now.AddHours(-5)),
            Entry(Severity.Info, "新しい", now),
        ]);

        var result = _fixture.Services.Logs.Search(new LogSearchCondition { From = now.AddHours(-1) });

        Assert.Single(result);
        Assert.Equal("新しい", result[0].Message);
    }

    [Fact]
    public void 件数上限が効く()
    {
        var now = DateTime.Now;
        _fixture.Services.Logs.InsertBatch(Enumerable.Range(0, 20).Select(i => Entry(Severity.Info, $"行 {i}", now)).ToList());

        Assert.Equal(5, _fixture.Services.Logs.Search(new LogSearchCondition { MaxRows = 5 }).Count);
    }

    [Fact]
    public void 期間内の件数を数えられる()
    {
        var now = DateTime.Now;
        _fixture.Services.Logs.InsertBatch(
        [
            Entry(Severity.Error, "a", now),
            Entry(Severity.Error, "b", now),
            Entry(Severity.Info, "c", now),
        ]);

        var count = _fixture.Services.Logs.CountInWindow(null, null, Severity.Error, now.AddMinutes(-5), now.AddMinutes(5));

        Assert.Equal(2, count);
    }

    [Fact]
    public void 重大度別の件数を集計できる()
    {
        var now = DateTime.Now;
        _fixture.Services.Logs.InsertBatch(
        [
            Entry(Severity.Error, "a", now),
            Entry(Severity.Error, "b", now),
            Entry(Severity.Warn, "c", now),
        ]);

        var counts = _fixture.Services.Logs.CountBySeverity(24).ToDictionary(x => x.SeverityCode, x => x.Count);

        Assert.Equal(2, counts[Severity.Error]);
        Assert.Equal(1, counts[Severity.Warn]);
    }

    [Fact]
    public void 保持期間を過ぎたログを削除できる()
    {
        var now = DateTime.Now;
        _fixture.Services.Logs.InsertBatch([Entry(Severity.Info, "新しい", now)]);

        // 受信日時を 100 日前に更新してから削除する
        _fixture.Services.Database.Execute("UPDATE dbo.t_log_entry SET received_at = DATEADD(day, -100, SYSDATETIME());");
        _fixture.Services.Logs.InsertBatch([Entry(Severity.Info, "今日の分", now)]);

        var deleted = _fixture.Services.Logs.PurgeOlderThan(30);

        Assert.Equal(1, deleted);
        Assert.Equal(1, _fixture.Services.Logs.TotalCount());
    }

    [Fact]
    public void 保持期間が0以下なら削除しない()
        => Assert.Equal(0, _fixture.Services.Logs.PurgeOlderThan(0));

    [Fact]
    public void 列長を超える本文でも登録できる()
    {
        var entry = Entry(Severity.Info, new string('あ', 5000), DateTime.Now);
        entry.RawLine = new string('い', 9000);

        _fixture.Services.Logs.InsertBatch([entry]);

        var loaded = _fixture.Services.Logs.Search(new LogSearchCondition { MaxRows = 1 })[0];
        Assert.Equal(2000, loaded.Message.Length);
        Assert.Equal(4000, loaded.RawLine!.Length);
    }
}

[Collection("database")]
public class AlertRepositoryTests
{
    private readonly DatabaseFixture _fixture;

    public AlertRepositoryTests(DatabaseFixture fixture)
    {
        _fixture = fixture;
        _fixture.CleanTransactionTables();
    }

    private static AlertRule Rule(string name) => new()
    {
        RuleName = name,
        MatchTypeCode = MatchTypes.Severity,
        MinSeverity = Severity.Error,
        ThresholdCount = 1,
        WindowSeconds = 60,
        CooldownSeconds = 120,
        AlertSeverity = Severity.Error,
        NotifyMail = true,
        NotifyTeams = true,
    };

    [Fact]
    public void ルールを登録して読み戻せる()
    {
        var id = _fixture.Services.Alerts.SaveRule(Rule("試験ルール"));

        var loaded = _fixture.Services.Alerts.GetRule(id);

        Assert.NotNull(loaded);
        Assert.Equal("試験ルール", loaded!.RuleName);
        Assert.Equal(MatchTypes.Severity, loaded.MatchTypeCode);
        Assert.Equal(120, loaded.CooldownSeconds);
    }

    [Fact]
    public void 不正なルールは保存できない()
    {
        var rule = Rule("不正");
        rule.MatchTypeCode = MatchTypes.Regex;
        rule.Pattern = "([a-z";

        Assert.Throws<InvalidOperationException>(() => _fixture.Services.Alerts.SaveRule(rule));
    }

    [Fact]
    public void 有効無効を切り替えられる()
    {
        var id = _fixture.Services.Alerts.SaveRule(Rule("切り替え"));

        _fixture.Services.Alerts.SetRuleEnabled(id, false);

        Assert.False(_fixture.Services.Alerts.GetRule(id)!.IsEnabled);
        Assert.DoesNotContain(_fixture.Services.Alerts.GetRules(onlyEnabled: true), x => x.RuleId == id);
    }

    [Fact]
    public void アラートと通知記録を保存できる()
    {
        var ruleId = _fixture.Services.Alerts.SaveRule(Rule("通知試験"));

        var alertId = _fixture.Services.Alerts.InsertAlert(new Alert
        {
            RuleId = ruleId,
            RuleName = "通知試験",
            ServerName = "SRV-APP01",
            SeverityCode = Severity.Error,
            Title = "エラーを検知",
            Detail = "詳細",
            MatchedCount = 3,
            WindowSeconds = 60,
            SampleMessage = "サンプル",
        });

        _fixture.Services.Alerts.InsertNotification(new NotificationRecord
        {
            AlertId = alertId,
            Channel = NotificationRecord.ChannelMail,
            Destination = "ops@example.local",
            Subject = "[ログ監視] ERROR",
            Body = "本文",
            Status = "sent",
            AttemptCount = 1,
            SentAt = DateTime.Now,
        });

        var alert = _fixture.Services.Alerts.GetAlert(alertId);

        Assert.NotNull(alert);
        Assert.Equal(3, alert!.MatchedCount);
        var notification = Assert.Single(alert.Notifications);
        Assert.Equal("sent", notification.Status);
        Assert.Equal("ops@example.local", notification.Destination);
    }

    [Fact]
    public void 状態を確認済と対応済に変えられる()
    {
        var alertId = _fixture.Services.Alerts.InsertAlert(new Alert { RuleName = "x", SeverityCode = Severity.Error, Title = "t" });

        _fixture.Services.Alerts.UpdateAlertStatus(alertId, "ack", "tester", "確認しました");
        var acked = _fixture.Services.Alerts.GetAlert(alertId)!;
        Assert.Equal("ack", acked.Status);
        Assert.NotNull(acked.AcknowledgedAt);
        Assert.Equal("tester", acked.AcknowledgedBy);

        _fixture.Services.Alerts.UpdateAlertStatus(alertId, "closed", "tester", null);
        var closed = _fixture.Services.Alerts.GetAlert(alertId)!;
        Assert.Equal("closed", closed.Status);
        Assert.NotNull(closed.ClosedAt);
    }

    [Fact]
    public void 未対応件数を数えられる()
    {
        _fixture.Services.Alerts.InsertAlert(new Alert { RuleName = "a", SeverityCode = Severity.Error, Title = "t1" });
        var second = _fixture.Services.Alerts.InsertAlert(new Alert { RuleName = "b", SeverityCode = Severity.Error, Title = "t2" });
        _fixture.Services.Alerts.UpdateAlertStatus(second, "closed", "tester", null);

        Assert.Equal(1, _fixture.Services.Alerts.CountOpenAlerts());
    }

    [Fact]
    public void ルールごとの直近発生日時を取得できる()
    {
        var ruleId = _fixture.Services.Alerts.SaveRule(Rule("直近"));
        _fixture.Services.Alerts.InsertAlert(new Alert { RuleId = ruleId, RuleName = "直近", SeverityCode = Severity.Error, Title = "t" });

        var map = _fixture.Services.Alerts.GetLastRaisedAtByRule();

        Assert.True(map.ContainsKey(ruleId));
    }

    [Fact]
    public void 状態で絞り込める()
    {
        _fixture.Services.Alerts.InsertAlert(new Alert { RuleName = "a", SeverityCode = Severity.Error, Title = "t1" });
        var closedId = _fixture.Services.Alerts.InsertAlert(new Alert { RuleName = "b", SeverityCode = Severity.Error, Title = "t2" });
        _fixture.Services.Alerts.UpdateAlertStatus(closedId, "closed", "tester", null);

        Assert.Single(_fixture.Services.Alerts.SearchAlerts(new AlertSearchCondition { Status = "open" }));
        Assert.Single(_fixture.Services.Alerts.SearchAlerts(new AlertSearchCondition { Status = "closed" }));
    }

    [Fact]
    public void ルールを削除してもアラート履歴は残る()
    {
        var ruleId = _fixture.Services.Alerts.SaveRule(Rule("削除対象"));
        _fixture.Services.Alerts.InsertAlert(new Alert { RuleId = ruleId, RuleName = "削除対象", SeverityCode = Severity.Error, Title = "t" });

        _fixture.Services.Alerts.DeleteRule(ruleId);

        Assert.Null(_fixture.Services.Alerts.GetRule(ruleId));
        Assert.Single(_fixture.Services.Alerts.SearchAlerts(new AlertSearchCondition()));
    }
}

[Collection("database")]
public class NetworkAndDiagnosticsRepositoryTests
{
    private readonly DatabaseFixture _fixture;

    public NetworkAndDiagnosticsRepositoryTests(DatabaseFixture fixture)
    {
        _fixture = fixture;
        _fixture.CleanTransactionTables();
    }

    [Fact]
    public void スキャン結果を保存して読み戻せる()
    {
        var scan = new NetworkScan
        {
            StartedAt = DateTime.Now,
            SubnetCidr = "192.168.1.0/24",
            TotalAddresses = 254,
            ExecutedBy = "tester",
        };

        scan.ScanId = _fixture.Services.Network.CreateScan(scan);
        _fixture.Services.Network.SaveHosts(scan.ScanId,
        [
            new NetworkHost { IpAddress = "192.168.1.1", MacAddress = "AA-BB-CC-DD-EE-FF", HostName = "gw", RttMs = 1, OpenPorts = "80,443" },
            new NetworkHost { IpAddress = "192.168.1.10", DiscoveryMethod = "arp" },
        ]);

        scan.AliveCount = 2;
        scan.NewHostCount = 2;
        scan.FinishedAt = DateTime.Now;
        scan.Status = "completed";
        scan.Message = "2 台を検出";
        _fixture.Services.Network.CompleteScan(scan);

        var loaded = _fixture.Services.Network.GetScan(scan.ScanId);

        Assert.NotNull(loaded);
        Assert.Equal("completed", loaded!.Status);
        Assert.Equal(2, loaded.Hosts.Count);
        Assert.Equal("80,443", loaded.Hosts[0].OpenPorts);
        Assert.NotNull(_fixture.Services.Network.GetLatestScan());
    }

    [Fact]
    public void 既知端末を登録して削除できる()
    {
        var id = _fixture.Services.Network.SaveKnownHost(new KnownHost
        {
            MacAddress = "00:15:5d:01:02:03",
            IpAddress = "192.168.1.50",
            HostLabel = "営業部PC",
            OwnerName = "営業部",
        });

        var loaded = _fixture.Services.Network.GetKnownHosts().First(x => x.KnownHostId == id);
        Assert.Equal("00-15-5D-01-02-03", loaded.MacAddress);

        _fixture.Services.Network.DeleteKnownHost(id);
        Assert.DoesNotContain(_fixture.Services.Network.GetKnownHosts(), x => x.KnownHostId == id);
    }

    [Fact]
    public void OUIマスタからベンダ名を引ける()
    {
        var vendors = _fixture.Services.Network.GetOuiVendors();

        Assert.True(vendors.Count > 0);
        Assert.True(vendors.ContainsKey("00-15-5D"));
    }

    [Fact]
    public void 速度測定の結果を保存できる()
    {
        var result = new SpeedTestResult
        {
            TestMode = SpeedTestMode.Nic,
            TargetLabel = "NIC 実効スループット",
            TargetHost = "イーサネット",
            DownloadMbps = 123.456m,
            UploadMbps = 78.9m,
            LatencyAvgMs = 12.5m,
            JitterMs = 1.25m,
            PacketLossPct = 0m,
            LinkSpeedMbps = 1000,
            Message = "試験",
        };

        _fixture.Services.Diagnostics.SaveSpeedTest(result);

        var loaded = _fixture.Services.Diagnostics.RecentSpeedTests(1).Single();
        Assert.Equal(123.456m, loaded.DownloadMbps);
        Assert.Equal(1000, loaded.LinkSpeedMbps);
    }

    [Fact]
    public void 経路とホップを保存できる()
    {
        var trace = new TraceRouteResult
        {
            TargetHost = "example.com",
            ResolvedIp = "93.184.216.34",
            HopCount = 2,
            Reached = true,
            TotalMs = 120,
        };
        trace.Hops.Add(new TraceHop { HopNo = 1, IpAddress = "192.168.1.1", HostName = "gw", RttMs = 1, NetworkZone = "private" });
        trace.Hops.Add(new TraceHop { HopNo = 2, IpAddress = "93.184.216.34", RttMs = 20, NetworkZone = "public", Status = "reached" });

        _fixture.Services.Diagnostics.SaveTrace(trace);

        var hops = _fixture.Services.Diagnostics.GetHops(trace.TraceId);
        Assert.Equal(2, hops.Count);
        Assert.Equal("private", hops[0].NetworkZone);
    }

    [Fact]
    public void SQL診断の結果を明細ごと保存できる()
    {
        var snapshot = new SqlHealthSnapshot
        {
            InstanceName = "TEST\\SQLEXPRESS",
            ProductVersion = "16.0.1000.6",
            Edition = "Express Edition",
            IsOnline = true,
            UptimeMinutes = 100,
            CpuUsagePct = 10m,
            PageLifeExpectancy = 4000,
            UserConnections = 5,
            HealthScore = 100,
            HealthLevel = "good",
            Message = "問題なし",
        };
        snapshot.Databases.Add(new SqlDatabaseStat { DatabaseName = "master", StateDesc = "ONLINE", DataSizeMb = 10m, LogSizeMb = 2m, LogUsedPct = 5m });
        snapshot.Waits.Add(new SqlWaitStat { WaitType = "PAGEIOLATCH_SH", WaitTimeMs = 100, WaitingTasks = 5, SignalWaitMs = 1, PctOfTotal = 50m });
        snapshot.TopQueries.Add(new SqlTopQuery { RankNo = 1, DatabaseName = "master", QueryText = "SELECT 1", ExecutionCount = 3, TotalWorkerMs = 1m, AvgElapsedMs = 0.3m, TotalLogicalReads = 10 });

        _fixture.Services.Diagnostics.SaveHealth(snapshot);
        var loaded = _fixture.Services.Diagnostics.GetHealth(snapshot.CheckId);

        Assert.NotNull(loaded);
        Assert.Single(loaded!.Databases);
        Assert.Single(loaded.Waits);
        Assert.Single(loaded.TopQueries);
        Assert.Equal("PAGEIOLATCH_SH", loaded.Waits[0].WaitType);
    }

    [Fact]
    public void 操作ログを記録できる()
    {
        _fixture.Services.Diagnostics.WriteOperation("test", "試験操作", "詳細");

        var operations = _fixture.Services.Diagnostics.RecentOperations(10);
        Assert.Contains(operations, x => x.Operation == "試験操作");
    }
}

[Collection("database")]
public class SettingsStoreTests
{
    private readonly DatabaseFixture _fixture;

    public SettingsStoreTests(DatabaseFixture fixture) => _fixture = fixture;

    [Fact]
    public void 既定のマスタが投入されている()
    {
        Assert.True(_fixture.Services.Settings.All().Count >= 30);
        Assert.Equal(9701, _fixture.Services.Settings.GetInt(SettingKeys.CollectorPort, 0));
    }

    [Fact]
    public void 値を書き換えて読み直せる()
    {
        var original = _fixture.Services.Settings.GetString(SettingKeys.AppOrganizationName);
        try
        {
            _fixture.Services.Settings.Set(SettingKeys.AppOrganizationName, "試験組織");
            Assert.Equal("試験組織", _fixture.Services.Settings.GetString(SettingKeys.AppOrganizationName));

            _fixture.Services.Settings.Reload();
            Assert.Equal("試験組織", _fixture.Services.Settings.GetString(SettingKeys.AppOrganizationName));
        }
        finally
        {
            _fixture.Services.Settings.Set(SettingKeys.AppOrganizationName, original);
        }
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("1", true)]
    [InlineData("yes", true)]
    [InlineData("false", false)]
    [InlineData("0", false)]
    [InlineData("off", false)]
    public void 真偽値の表記ゆれを解釈する(string value, bool expected)
    {
        const string key = "test.bool";
        _fixture.Services.Settings.Set(key, value);
        Assert.Equal(expected, _fixture.Services.Settings.GetBool(key, !expected));
    }

    [Fact]
    public void 未設定のキーは既定値を返す()
    {
        Assert.Equal("既定", _fixture.Services.Settings.GetString("not.exist", "既定"));
        Assert.Equal(42, _fixture.Services.Settings.GetInt("not.exist", 42));
        Assert.Equal(1.5m, _fixture.Services.Settings.GetDecimal("not.exist", 1.5m));
        Assert.True(_fixture.Services.Settings.GetBool("not.exist", true));
    }

    [Fact]
    public void 区分ごとに取り出せる()
    {
        Assert.NotEmpty(_fixture.Services.Settings.ByCategory("mail"));
        Assert.NotEmpty(_fixture.Services.Settings.ByCategory("teams"));
    }
}
