using LogMonitor.Core.Data;
using LogMonitor.Core.Models;
using Microsoft.Data.SqlClient;

namespace LogMonitor.Core.Repositories;

/// <summary>監視対象サーバー・ログソース・エージェント接続の読み書き。</summary>
public sealed class ServerRepository
{
    private readonly SqlDatabase _db;

    public ServerRepository(SqlDatabase db) => _db = db;

    /* ---------------- 監視対象サーバー ---------------- */

    public List<TargetServer> GetServers(bool onlyEnabled = false)
    {
        var servers = _db.Query(
            $"""
             SELECT server_id, server_code, server_name, host_name, ip_address, os_type, role_name,
                    agent_version, is_enabled, collect_on_startup, note, created_at, updated_at
               FROM dbo.m_target_server
              {(onlyEnabled ? "WHERE is_enabled = 1" : string.Empty)}
              ORDER BY server_code;
             """,
            MapServer);

        var sources = GetAllSources();
        foreach (var server in servers)
        {
            server.Sources = sources.Where(x => x.ServerId == server.ServerId).ToList();
        }

        return servers;
    }

    public TargetServer? GetServer(int serverId)
    {
        var server = _db.QuerySingle(
            """
            SELECT server_id, server_code, server_name, host_name, ip_address, os_type, role_name,
                   agent_version, is_enabled, collect_on_startup, note, created_at, updated_at
              FROM dbo.m_target_server WHERE server_id = @ServerId;
            """,
            MapServer,
            new { ServerId = serverId });

        if (server is not null)
        {
            server.Sources = GetSources(serverId);
        }

        return server;
    }

    public TargetServer? FindByCode(string serverCode)
        => _db.QuerySingle(
            """
            SELECT server_id, server_code, server_name, host_name, ip_address, os_type, role_name,
                   agent_version, is_enabled, collect_on_startup, note, created_at, updated_at
              FROM dbo.m_target_server WHERE server_code = @ServerCode;
            """,
            MapServer,
            new { ServerCode = serverCode });

    public int SaveServer(TargetServer server)
    {
        if (server.ServerId > 0)
        {
            _db.Execute(
                """
                UPDATE dbo.m_target_server
                   SET server_code = @ServerCode, server_name = @ServerName, host_name = @HostName,
                       ip_address = @IpAddress, os_type = @OsType, role_name = @RoleName,
                       is_enabled = @IsEnabled, collect_on_startup = @CollectOnStartup,
                       note = @Note, updated_at = SYSDATETIME()
                 WHERE server_id = @ServerId;
                """,
                new
                {
                    server.ServerId,
                    server.ServerCode,
                    server.ServerName,
                    server.HostName,
                    IpAddress = (object?)server.IpAddress ?? DBNull.Value,
                    server.OsType,
                    RoleName = (object?)server.RoleName ?? DBNull.Value,
                    server.IsEnabled,
                    server.CollectOnStartup,
                    Note = (object?)server.Note ?? DBNull.Value,
                });
            return server.ServerId;
        }

        return _db.ExecuteScalar<int>(
            """
            INSERT INTO dbo.m_target_server
                (server_code, server_name, host_name, ip_address, os_type, role_name, is_enabled, collect_on_startup, note)
            OUTPUT INSERTED.server_id
            VALUES (@ServerCode, @ServerName, @HostName, @IpAddress, @OsType, @RoleName, @IsEnabled, @CollectOnStartup, @Note);
            """,
            new
            {
                server.ServerCode,
                server.ServerName,
                server.HostName,
                IpAddress = (object?)server.IpAddress ?? DBNull.Value,
                server.OsType,
                RoleName = (object?)server.RoleName ?? DBNull.Value,
                server.IsEnabled,
                server.CollectOnStartup,
                Note = (object?)server.Note ?? DBNull.Value,
            });
    }

    public void UpdateAgentVersion(int serverId, string? agentVersion)
        => _db.Execute("UPDATE dbo.m_target_server SET agent_version = @AgentVersion, updated_at = SYSDATETIME() WHERE server_id = @ServerId;",
            new { ServerId = serverId, AgentVersion = (object?)agentVersion ?? DBNull.Value });

    /// <summary>サーバーを削除する。収集済みログは server_id を外して残す（監査のため）。</summary>
    public void DeleteServer(int serverId)
    {
        _db.RunInTransaction((connection, transaction) =>
        {
            SqlDatabase.Execute(connection, transaction, "UPDATE dbo.t_log_entry SET server_id = NULL, source_id = NULL WHERE server_id = @ServerId;", new { ServerId = serverId });
            SqlDatabase.Execute(connection, transaction, "UPDATE dbo.t_agent_session SET server_id = NULL WHERE server_id = @ServerId;", new { ServerId = serverId });
            SqlDatabase.Execute(connection, transaction, "UPDATE dbo.m_alert_rule SET server_id = NULL, source_id = NULL WHERE server_id = @ServerId;", new { ServerId = serverId });
            SqlDatabase.Execute(connection, transaction, "DELETE FROM dbo.m_target_server WHERE server_id = @ServerId;", new { ServerId = serverId });
        });
    }

    private static TargetServer MapServer(SqlDataReader r) => new()
    {
        ServerId = r.GetInt("server_id"),
        ServerCode = r.GetString("server_code"),
        ServerName = r.GetString("server_name"),
        HostName = r.GetString("host_name"),
        IpAddress = r.GetNullableString("ip_address"),
        OsType = r.GetString("os_type"),
        RoleName = r.GetNullableString("role_name"),
        AgentVersion = r.GetNullableString("agent_version"),
        IsEnabled = r.GetBool("is_enabled"),
        CollectOnStartup = r.GetBool("collect_on_startup"),
        Note = r.GetNullableString("note"),
        CreatedAt = r.GetDateTime("created_at"),
        UpdatedAt = r.GetDateTime("updated_at"),
    };

    /* ---------------- ログソース ---------------- */

    public List<LogSource> GetAllSources()
        => _db.Query(
            """
            SELECT source_id, server_id, source_name, source_type, source_path, encoding_name,
                   min_severity, read_from_beginning, is_enabled, note, created_at, updated_at
              FROM dbo.m_log_source ORDER BY server_id, source_name;
            """,
            MapSource);

    public List<LogSource> GetSources(int serverId)
        => _db.Query(
            """
            SELECT source_id, server_id, source_name, source_type, source_path, encoding_name,
                   min_severity, read_from_beginning, is_enabled, note, created_at, updated_at
              FROM dbo.m_log_source WHERE server_id = @ServerId ORDER BY source_name;
            """,
            MapSource,
            new { ServerId = serverId });

    public LogSource? FindSource(int serverId, string sourceName)
        => _db.QuerySingle(
            """
            SELECT source_id, server_id, source_name, source_type, source_path, encoding_name,
                   min_severity, read_from_beginning, is_enabled, note, created_at, updated_at
              FROM dbo.m_log_source WHERE server_id = @ServerId AND source_name = @SourceName;
            """,
            MapSource,
            new { ServerId = serverId, SourceName = sourceName });

    public int SaveSource(LogSource source)
    {
        if (source.SourceId > 0)
        {
            _db.Execute(
                """
                UPDATE dbo.m_log_source
                   SET source_name = @SourceName, source_type = @SourceType, source_path = @SourcePath,
                       encoding_name = @EncodingName, min_severity = @MinSeverity,
                       read_from_beginning = @ReadFromBeginning, is_enabled = @IsEnabled,
                       note = @Note, updated_at = SYSDATETIME()
                 WHERE source_id = @SourceId;
                """,
                new
                {
                    source.SourceId,
                    source.SourceName,
                    source.SourceType,
                    source.SourcePath,
                    source.EncodingName,
                    source.MinSeverity,
                    source.ReadFromBeginning,
                    source.IsEnabled,
                    Note = (object?)source.Note ?? DBNull.Value,
                });
            return source.SourceId;
        }

        return _db.ExecuteScalar<int>(
            """
            INSERT INTO dbo.m_log_source
                (server_id, source_name, source_type, source_path, encoding_name, min_severity, read_from_beginning, is_enabled, note)
            OUTPUT INSERTED.source_id
            VALUES (@ServerId, @SourceName, @SourceType, @SourcePath, @EncodingName, @MinSeverity, @ReadFromBeginning, @IsEnabled, @Note);
            """,
            new
            {
                source.ServerId,
                source.SourceName,
                source.SourceType,
                source.SourcePath,
                source.EncodingName,
                source.MinSeverity,
                source.ReadFromBeginning,
                source.IsEnabled,
                Note = (object?)source.Note ?? DBNull.Value,
            });
    }

    public void DeleteSource(int sourceId)
    {
        _db.RunInTransaction((connection, transaction) =>
        {
            SqlDatabase.Execute(connection, transaction, "UPDATE dbo.t_log_entry SET source_id = NULL WHERE source_id = @SourceId;", new { SourceId = sourceId });
            SqlDatabase.Execute(connection, transaction, "UPDATE dbo.m_alert_rule SET source_id = NULL WHERE source_id = @SourceId;", new { SourceId = sourceId });
            SqlDatabase.Execute(connection, transaction, "DELETE FROM dbo.m_log_source WHERE source_id = @SourceId;", new { SourceId = sourceId });
        });
    }

    private static LogSource MapSource(SqlDataReader r) => new()
    {
        SourceId = r.GetInt("source_id"),
        ServerId = r.GetInt("server_id"),
        SourceName = r.GetString("source_name"),
        SourceType = r.GetString("source_type"),
        SourcePath = r.GetString("source_path"),
        EncodingName = r.GetString("encoding_name"),
        MinSeverity = r.GetString("min_severity"),
        ReadFromBeginning = r.GetBool("read_from_beginning"),
        IsEnabled = r.GetBool("is_enabled"),
        Note = r.GetNullableString("note"),
        CreatedAt = r.GetDateTime("created_at"),
        UpdatedAt = r.GetDateTime("updated_at"),
    };

    /* ---------------- エージェント接続 ---------------- */

    public int BeginSession(AgentSession session)
        => _db.ExecuteScalar<int>(
            """
            INSERT INTO dbo.t_agent_session (server_id, agent_name, agent_version, remote_endpoint, connected_at, last_heartbeat_at, status)
            OUTPUT INSERTED.session_id
            VALUES (@ServerId, @AgentName, @AgentVersion, @RemoteEndpoint, @ConnectedAt, @ConnectedAt, N'connected');
            """,
            new
            {
                ServerId = (object?)session.ServerId ?? DBNull.Value,
                session.AgentName,
                AgentVersion = (object?)session.AgentVersion ?? DBNull.Value,
                RemoteEndpoint = (object?)session.RemoteEndpoint ?? DBNull.Value,
                ConnectedAt = session.ConnectedAt == default ? DateTime.Now : session.ConnectedAt,
            });

    public void Heartbeat(int sessionId, int receivedLines)
        => _db.Execute(
            "UPDATE dbo.t_agent_session SET last_heartbeat_at = SYSDATETIME(), received_lines = @ReceivedLines WHERE session_id = @SessionId;",
            new { SessionId = sessionId, ReceivedLines = receivedLines });

    public void EndSession(int sessionId, int receivedLines, string status, string? message)
        => _db.Execute(
            """
            UPDATE dbo.t_agent_session
               SET disconnected_at = SYSDATETIME(), received_lines = @ReceivedLines, status = @Status, message = @Message
             WHERE session_id = @SessionId;
            """,
            new
            {
                SessionId = sessionId,
                ReceivedLines = receivedLines,
                Status = status,
                Message = (object?)message ?? DBNull.Value,
            });

    /// <summary>アプリ起動時に、前回終了時の「接続中」を落とす。</summary>
    public int CloseStaleSessions()
        => _db.Execute(
            "UPDATE dbo.t_agent_session SET status = N'aborted', disconnected_at = SYSDATETIME(), message = N'アプリ終了により切断' WHERE disconnected_at IS NULL;");

    public List<AgentSession> RecentSessions(int maxRows = 100)
        => _db.Query(
            """
            SELECT TOP (@MaxRows) session_id, server_id, agent_name, agent_version, remote_endpoint,
                   connected_at, last_heartbeat_at, disconnected_at, received_lines, status, message
              FROM dbo.t_agent_session ORDER BY connected_at DESC;
            """,
            r => new AgentSession
            {
                SessionId = r.GetInt("session_id"),
                ServerId = r.GetNullableInt("server_id"),
                AgentName = r.GetString("agent_name"),
                AgentVersion = r.GetNullableString("agent_version"),
                RemoteEndpoint = r.GetNullableString("remote_endpoint"),
                ConnectedAt = r.GetDateTime("connected_at"),
                LastHeartbeatAt = r.GetNullableDateTime("last_heartbeat_at"),
                DisconnectedAt = r.GetNullableDateTime("disconnected_at"),
                ReceivedLines = r.GetInt("received_lines"),
                Status = r.GetString("status"),
                Message = r.GetNullableString("message"),
            },
            new { MaxRows = maxRows });

    /* ---------------- 収集状況 ---------------- */

    public List<ServerStatus> GetServerStatuses()
        => _db.Query(
            """
            SELECT server_id, server_code, server_name, host_name, ip_address, role_name, is_enabled,
                   collect_on_startup, enabled_source_count, last_connected_at, log_count, last_log_at
              FROM dbo.v_server_status ORDER BY server_code;
            """,
            r => new ServerStatus
            {
                ServerId = r.GetInt("server_id"),
                ServerCode = r.GetString("server_code"),
                ServerName = r.GetString("server_name"),
                HostName = r.GetString("host_name"),
                IpAddress = r.GetNullableString("ip_address"),
                RoleName = r.GetNullableString("role_name"),
                IsEnabled = r.GetBool("is_enabled"),
                CollectOnStartup = r.GetBool("collect_on_startup"),
                EnabledSourceCount = r.GetInt("enabled_source_count"),
                LastConnectedAt = r.GetNullableDateTime("last_connected_at"),
                LogCount = r.GetLong("log_count"),
                LastLogAt = r.GetNullableDateTime("last_log_at"),
            });
}
