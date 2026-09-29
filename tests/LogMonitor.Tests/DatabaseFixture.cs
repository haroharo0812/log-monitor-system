using LogMonitor.Core.Data;
using LogMonitor.Core.Services;

namespace LogMonitor.Tests;

/// <summary>
/// 試験用データベース（既定: LogMonitorDb_Test）へ接続するための共有資源。
/// 事前に build\setup-test-database.ps1 を実行して作成しておく。
/// </summary>
public sealed class DatabaseFixture : IDisposable
{
    public const string EnvironmentVariableName = "LOGMONITOR_TEST_CONNECTION";

    public DatabaseFixture()
    {
        var connectionString = Environment.GetEnvironmentVariable(EnvironmentVariableName)
            ?? @"Server=.\SQLEXPRESS;Database=LogMonitorDb_Test;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=False;Application Name=LogMonitorTests;";

        Config = new AppConfig { ConnectionString = connectionString, SourceDescription = "試験用" };
        Services = new AppServices(Config);

        if (!Services.Database.TryConnect(out var message))
        {
            throw new InvalidOperationException(
                "試験用データベースへ接続できません。build\\setup-test-database.ps1 を実行してください。" + Environment.NewLine + message);
        }

        CleanTransactionTables();
    }

    public AppConfig Config { get; }

    public AppServices Services { get; }

    /// <summary>試験ごとに残骸が残らないよう、トランザクション系のテーブルを空にする。</summary>
    public void CleanTransactionTables()
    {
        Services.Database.Execute(
            """
            DELETE FROM dbo.t_notification;
            DELETE FROM dbo.t_alert;
            DELETE FROM dbo.t_log_entry;
            DELETE FROM dbo.t_agent_session;
            DELETE FROM dbo.t_sql_top_query;
            DELETE FROM dbo.t_sql_wait_stat;
            DELETE FROM dbo.t_sql_database_stat;
            DELETE FROM dbo.t_sql_health;
            DELETE FROM dbo.t_trace_hop;
            DELETE FROM dbo.t_trace_route;
            DELETE FROM dbo.t_speed_test;
            DELETE FROM dbo.t_network_host;
            DELETE FROM dbo.t_network_scan;
            DELETE FROM dbo.t_operation_log;
            DELETE FROM dbo.m_alert_rule;
            DELETE FROM dbo.m_log_source;
            DELETE FROM dbo.m_target_server;
            DELETE FROM dbo.m_known_host;
            """);
    }

    public void Dispose() => Services.DisposeAsync().AsTask().GetAwaiter().GetResult();
}

[CollectionDefinition("database")]
public sealed class DatabaseCollection : ICollectionFixture<DatabaseFixture>
{
    // xUnit がこのクラスを使って ICollectionFixture を共有する（実装は不要）
}
