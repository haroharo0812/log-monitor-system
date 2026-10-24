/*
  ログ監視システム  スキーマ定義
  対象: SQL Server 2019 以降 (Express Edition で動作確認)
  実行: sqlcmd -S .\SQLEXPRESS -E -C -b -i db\01_schema.sql
*/
:setvar DbName "LogMonitorDb"
:on error exit
GO

USE master;
GO

IF DB_ID(N'$(DbName)') IS NULL
BEGIN
    DECLARE @sql nvarchar(max) = N'CREATE DATABASE [' + N'$(DbName)' + N']';
    EXEC sp_executesql @sql;
END
GO

/* SQL Server Express は新しい DB を AUTO_CLOSE ON で作る。使っていない間に DB が閉じ、
   アプリを起動するたびに開き直して数秒遅れるので OFF にする（既にある DB にも効く） */
IF EXISTS (SELECT 1 FROM sys.databases WHERE name = N'$(DbName)' AND is_auto_close_on = 1)
    ALTER DATABASE [$(DbName)] SET AUTO_CLOSE OFF;
GO

ALTER DATABASE [$(DbName)] SET RECOVERY SIMPLE;
GO

USE [$(DbName)];
GO

SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

/* ============================================================
   既存オブジェクトの削除（何度でも実行できるようにする）
   ============================================================ */
IF OBJECT_ID(N'dbo.v_server_status', N'V') IS NOT NULL DROP VIEW dbo.v_server_status;
IF OBJECT_ID(N'dbo.v_log_entry', N'V') IS NOT NULL DROP VIEW dbo.v_log_entry;
IF OBJECT_ID(N'dbo.v_alert_summary', N'V') IS NOT NULL DROP VIEW dbo.v_alert_summary;
IF OBJECT_ID(N'dbo.v_latest_network_host', N'V') IS NOT NULL DROP VIEW dbo.v_latest_network_host;
GO

IF OBJECT_ID(N'dbo.t_notification', N'U') IS NOT NULL DROP TABLE dbo.t_notification;
IF OBJECT_ID(N'dbo.t_alert', N'U') IS NOT NULL DROP TABLE dbo.t_alert;
IF OBJECT_ID(N'dbo.m_alert_rule', N'U') IS NOT NULL DROP TABLE dbo.m_alert_rule;
IF OBJECT_ID(N'dbo.t_log_entry', N'U') IS NOT NULL DROP TABLE dbo.t_log_entry;
IF OBJECT_ID(N'dbo.t_agent_session', N'U') IS NOT NULL DROP TABLE dbo.t_agent_session;
IF OBJECT_ID(N'dbo.m_log_source', N'U') IS NOT NULL DROP TABLE dbo.m_log_source;
IF OBJECT_ID(N'dbo.m_target_server', N'U') IS NOT NULL DROP TABLE dbo.m_target_server;
IF OBJECT_ID(N'dbo.t_sql_top_query', N'U') IS NOT NULL DROP TABLE dbo.t_sql_top_query;
IF OBJECT_ID(N'dbo.t_sql_wait_stat', N'U') IS NOT NULL DROP TABLE dbo.t_sql_wait_stat;
IF OBJECT_ID(N'dbo.t_sql_database_stat', N'U') IS NOT NULL DROP TABLE dbo.t_sql_database_stat;
IF OBJECT_ID(N'dbo.t_sql_health', N'U') IS NOT NULL DROP TABLE dbo.t_sql_health;
IF OBJECT_ID(N'dbo.t_trace_hop', N'U') IS NOT NULL DROP TABLE dbo.t_trace_hop;
IF OBJECT_ID(N'dbo.t_trace_route', N'U') IS NOT NULL DROP TABLE dbo.t_trace_route;
IF OBJECT_ID(N'dbo.t_speed_test', N'U') IS NOT NULL DROP TABLE dbo.t_speed_test;
IF OBJECT_ID(N'dbo.t_network_host', N'U') IS NOT NULL DROP TABLE dbo.t_network_host;
IF OBJECT_ID(N'dbo.t_network_scan', N'U') IS NOT NULL DROP TABLE dbo.t_network_scan;
IF OBJECT_ID(N'dbo.m_known_host', N'U') IS NOT NULL DROP TABLE dbo.m_known_host;
IF OBJECT_ID(N'dbo.m_oui_vendor', N'U') IS NOT NULL DROP TABLE dbo.m_oui_vendor;
IF OBJECT_ID(N'dbo.t_operation_log', N'U') IS NOT NULL DROP TABLE dbo.t_operation_log;
IF OBJECT_ID(N'dbo.m_severity', N'U') IS NOT NULL DROP TABLE dbo.m_severity;
IF OBJECT_ID(N'dbo.m_setting', N'U') IS NOT NULL DROP TABLE dbo.m_setting;
GO

/* ============================================================
   マスタ
   ============================================================ */

/* アプリ全体の設定値（SMTP / Teams / 既定のしきい値など） */
CREATE TABLE dbo.m_setting
(
    setting_key   nvarchar(64)   NOT NULL CONSTRAINT PK_m_setting PRIMARY KEY,
    setting_value nvarchar(1000) NOT NULL CONSTRAINT DF_m_setting_value DEFAULT (N''),
    category      nvarchar(32)   NOT NULL CONSTRAINT DF_m_setting_category DEFAULT (N'general'),
    description   nvarchar(200)  NULL,
    is_secret     bit            NOT NULL CONSTRAINT DF_m_setting_secret DEFAULT (0),
    updated_at    datetime2(3)   NOT NULL CONSTRAINT DF_m_setting_updated DEFAULT (SYSDATETIME())
);
GO

/* 重大度マスタ。severity_rank が大きいほど深刻 */
CREATE TABLE dbo.m_severity
(
    severity_code nvarchar(16) NOT NULL CONSTRAINT PK_m_severity PRIMARY KEY,
    severity_name nvarchar(32) NOT NULL,
    severity_rank int          NOT NULL,
    color_hex     nvarchar(7)  NOT NULL CONSTRAINT DF_m_severity_color DEFAULT (N'#808080'),
    sort_no       int          NOT NULL CONSTRAINT DF_m_severity_sort DEFAULT (0),
    CONSTRAINT UQ_m_severity_rank UNIQUE (severity_rank)
);
GO

/* MAC アドレス先頭3バイト(OUI)からベンダ名を引くための表 */
CREATE TABLE dbo.m_oui_vendor
(
    oui         nvarchar(8)   NOT NULL CONSTRAINT PK_m_oui_vendor PRIMARY KEY,
    vendor_name nvarchar(120) NOT NULL
);
GO

/* 既知端末（棚卸し済みの端末）。スキャン結果との差分で未登録端末を検知する */
CREATE TABLE dbo.m_known_host
(
    known_host_id int            NOT NULL IDENTITY(1,1) CONSTRAINT PK_m_known_host PRIMARY KEY,
    mac_address   nvarchar(20)   NULL,
    ip_address    nvarchar(45)   NULL,
    host_label    nvarchar(120)  NOT NULL,
    owner_name    nvarchar(80)   NULL,
    device_type   nvarchar(40)   NOT NULL CONSTRAINT DF_m_known_host_type DEFAULT (N'PC'),
    is_approved   bit            NOT NULL CONSTRAINT DF_m_known_host_approved DEFAULT (1),
    note          nvarchar(400)  NULL,
    created_at    datetime2(3)   NOT NULL CONSTRAINT DF_m_known_host_created DEFAULT (SYSDATETIME()),
    updated_at    datetime2(3)   NOT NULL CONSTRAINT DF_m_known_host_updated DEFAULT (SYSDATETIME())
);
GO

CREATE UNIQUE INDEX UX_m_known_host_mac ON dbo.m_known_host(mac_address) WHERE mac_address IS NOT NULL;
CREATE INDEX IX_m_known_host_ip ON dbo.m_known_host(ip_address);
GO

/* ============================================================
   (1) 同一ネットワーク内の端末スキャン
   ============================================================ */
CREATE TABLE dbo.t_network_scan
(
    scan_id         int           NOT NULL IDENTITY(1,1) CONSTRAINT PK_t_network_scan PRIMARY KEY,
    started_at      datetime2(3)  NOT NULL CONSTRAINT DF_t_network_scan_started DEFAULT (SYSDATETIME()),
    finished_at     datetime2(3)  NULL,
    subnet_cidr     nvarchar(32)  NOT NULL,
    scan_mode       nvarchar(20)  NOT NULL CONSTRAINT DF_t_network_scan_mode DEFAULT (N'ping+arp'),
    total_addresses int           NOT NULL CONSTRAINT DF_t_network_scan_total DEFAULT (0),
    alive_count     int           NOT NULL CONSTRAINT DF_t_network_scan_alive DEFAULT (0),
    new_host_count  int           NOT NULL CONSTRAINT DF_t_network_scan_new DEFAULT (0),
    duration_ms     int           NOT NULL CONSTRAINT DF_t_network_scan_duration DEFAULT (0),
    executed_by     nvarchar(80)  NULL,
    status          nvarchar(20)  NOT NULL CONSTRAINT DF_t_network_scan_status DEFAULT (N'running'),
    message         nvarchar(400) NULL
);
GO

CREATE TABLE dbo.t_network_host
(
    host_id          int           NOT NULL IDENTITY(1,1) CONSTRAINT PK_t_network_host PRIMARY KEY,
    scan_id          int           NOT NULL CONSTRAINT FK_t_network_host_scan REFERENCES dbo.t_network_scan(scan_id) ON DELETE CASCADE,
    ip_address       nvarchar(45)  NOT NULL,
    mac_address      nvarchar(20)  NULL,
    host_name        nvarchar(200) NULL,
    vendor_name      nvarchar(120) NULL,
    rtt_ms           int           NULL,
    is_alive         bit           NOT NULL CONSTRAINT DF_t_network_host_alive DEFAULT (1),
    open_ports       nvarchar(200) NULL,
    discovery_method nvarchar(20)  NOT NULL CONSTRAINT DF_t_network_host_method DEFAULT (N'ping'),
    is_known         bit           NOT NULL CONSTRAINT DF_t_network_host_known DEFAULT (0),
    known_host_id    int           NULL CONSTRAINT FK_t_network_host_known REFERENCES dbo.m_known_host(known_host_id),
    is_self          bit           NOT NULL CONSTRAINT DF_t_network_host_self DEFAULT (0),
    detected_at      datetime2(3)  NOT NULL CONSTRAINT DF_t_network_host_detected DEFAULT (SYSDATETIME())
);
GO

CREATE INDEX IX_t_network_host_scan ON dbo.t_network_host(scan_id, ip_address);
CREATE INDEX IX_t_network_host_mac ON dbo.t_network_host(mac_address);
GO

/* ============================================================
   (2) 送受信速度の測定と外部通信経路
   ============================================================ */
CREATE TABLE dbo.t_speed_test
(
    test_id          int            NOT NULL IDENTITY(1,1) CONSTRAINT PK_t_speed_test PRIMARY KEY,
    measured_at      datetime2(3)   NOT NULL CONSTRAINT DF_t_speed_test_measured DEFAULT (SYSDATETIME()),
    test_mode        nvarchar(20)   NOT NULL,
    target_label     nvarchar(80)   NOT NULL,
    target_host      nvarchar(200)  NULL,
    download_mbps    decimal(12,3)  NULL,
    upload_mbps      decimal(12,3)  NULL,
    transferred_mb   decimal(12,3)  NULL,
    latency_avg_ms   decimal(10,3)  NULL,
    latency_min_ms   decimal(10,3)  NULL,
    latency_max_ms   decimal(10,3)  NULL,
    jitter_ms        decimal(10,3)  NULL,
    packet_loss_pct  decimal(6,2)   NULL,
    nic_name         nvarchar(200)  NULL,
    nic_rx_mbps      decimal(12,3)  NULL,
    nic_tx_mbps      decimal(12,3)  NULL,
    link_speed_mbps  bigint         NULL,
    status           nvarchar(20)   NOT NULL CONSTRAINT DF_t_speed_test_status DEFAULT (N'ok'),
    message          nvarchar(400)  NULL
);
GO

CREATE INDEX IX_t_speed_test_measured ON dbo.t_speed_test(measured_at DESC);
GO

CREATE TABLE dbo.t_trace_route
(
    trace_id     int            NOT NULL IDENTITY(1,1) CONSTRAINT PK_t_trace_route PRIMARY KEY,
    measured_at  datetime2(3)   NOT NULL CONSTRAINT DF_t_trace_route_measured DEFAULT (SYSDATETIME()),
    target_host  nvarchar(200)  NOT NULL,
    resolved_ip  nvarchar(45)   NULL,
    hop_count    int            NOT NULL CONSTRAINT DF_t_trace_route_hop DEFAULT (0),
    reached      bit            NOT NULL CONSTRAINT DF_t_trace_route_reached DEFAULT (0),
    total_ms     int            NOT NULL CONSTRAINT DF_t_trace_route_total DEFAULT (0),
    status       nvarchar(20)   NOT NULL CONSTRAINT DF_t_trace_route_status DEFAULT (N'ok'),
    message      nvarchar(400)  NULL
);
GO

CREATE TABLE dbo.t_trace_hop
(
    hop_id       int            NOT NULL IDENTITY(1,1) CONSTRAINT PK_t_trace_hop PRIMARY KEY,
    trace_id     int            NOT NULL CONSTRAINT FK_t_trace_hop_trace REFERENCES dbo.t_trace_route(trace_id) ON DELETE CASCADE,
    hop_no       int            NOT NULL,
    ip_address   nvarchar(45)   NULL,
    host_name    nvarchar(200)  NULL,
    rtt_ms       int            NULL,
    status       nvarchar(20)   NOT NULL CONSTRAINT DF_t_trace_hop_status DEFAULT (N'ok'),
    network_zone nvarchar(20)   NOT NULL CONSTRAINT DF_t_trace_hop_zone DEFAULT (N'unknown'),
    CONSTRAINT UQ_t_trace_hop UNIQUE (trace_id, hop_no)
);
GO

/* ============================================================
   (3) SQL Server の正常性と負荷
   ============================================================ */
CREATE TABLE dbo.t_sql_health
(
    check_id                int            NOT NULL IDENTITY(1,1) CONSTRAINT PK_t_sql_health PRIMARY KEY,
    measured_at             datetime2(3)   NOT NULL CONSTRAINT DF_t_sql_health_measured DEFAULT (SYSDATETIME()),
    instance_name           nvarchar(128)  NOT NULL,
    product_version         nvarchar(64)   NULL,
    edition                 nvarchar(64)   NULL,
    is_online               bit            NOT NULL CONSTRAINT DF_t_sql_health_online DEFAULT (1),
    uptime_minutes          int            NULL,
    cpu_usage_pct           decimal(5,2)   NULL,
    page_life_expectancy    bigint         NULL,
    buffer_cache_hit_ratio  decimal(6,2)   NULL,
    batch_requests_per_sec  decimal(14,2)  NULL,
    user_connections        int            NULL,
    active_requests         int            NULL,
    blocked_sessions        int            NULL,
    longest_blocking_sec    int            NULL,
    deadlock_count          bigint         NULL,
    total_data_size_mb      decimal(14,2)  NULL,
    tempdb_used_mb          decimal(14,2)  NULL,
    memory_grants_pending   bigint         NULL,
    health_score            int            NOT NULL CONSTRAINT DF_t_sql_health_score DEFAULT (100),
    health_level            nvarchar(16)   NOT NULL CONSTRAINT DF_t_sql_health_level DEFAULT (N'good'),
    message                 nvarchar(1000) NULL
);
GO

CREATE INDEX IX_t_sql_health_measured ON dbo.t_sql_health(measured_at DESC);
GO

CREATE TABLE dbo.t_sql_database_stat
(
    stat_id             int            NOT NULL IDENTITY(1,1) CONSTRAINT PK_t_sql_database_stat PRIMARY KEY,
    check_id            int            NOT NULL CONSTRAINT FK_t_sql_db_stat_check REFERENCES dbo.t_sql_health(check_id) ON DELETE CASCADE,
    database_name       nvarchar(128)  NOT NULL,
    state_desc          nvarchar(40)   NOT NULL,
    recovery_model      nvarchar(20)   NULL,
    data_size_mb        decimal(14,2)  NULL,
    log_size_mb         decimal(14,2)  NULL,
    log_used_pct        decimal(6,2)   NULL,
    compatibility_level int            NULL,
    last_full_backup    datetime2(3)   NULL,
    last_log_backup     datetime2(3)   NULL,
    is_auto_shrink      bit            NOT NULL CONSTRAINT DF_t_sql_db_stat_shrink DEFAULT (0),
    user_access_desc    nvarchar(30)   NULL
);
GO

CREATE TABLE dbo.t_sql_wait_stat
(
    wait_id        int            NOT NULL IDENTITY(1,1) CONSTRAINT PK_t_sql_wait_stat PRIMARY KEY,
    check_id       int            NOT NULL CONSTRAINT FK_t_sql_wait_check REFERENCES dbo.t_sql_health(check_id) ON DELETE CASCADE,
    wait_type      nvarchar(64)   NOT NULL,
    wait_time_ms   bigint         NOT NULL,
    waiting_tasks  bigint         NOT NULL,
    signal_wait_ms bigint         NOT NULL,
    pct_of_total   decimal(6,2)   NOT NULL
);
GO

CREATE TABLE dbo.t_sql_top_query
(
    query_id            int            NOT NULL IDENTITY(1,1) CONSTRAINT PK_t_sql_top_query PRIMARY KEY,
    check_id            int            NOT NULL CONSTRAINT FK_t_sql_top_query_check REFERENCES dbo.t_sql_health(check_id) ON DELETE CASCADE,
    rank_no             int            NOT NULL,
    database_name       nvarchar(128)  NULL,
    query_text          nvarchar(2000) NULL,
    execution_count     bigint         NOT NULL,
    total_worker_ms     decimal(16,2)  NOT NULL,
    avg_elapsed_ms      decimal(16,2)  NOT NULL,
    total_logical_reads bigint         NOT NULL,
    last_execution_time datetime2(3)   NULL
);
GO

/* ============================================================
   (4) 登録サーバーのリアルタイムログ収集
   ============================================================ */
CREATE TABLE dbo.m_target_server
(
    server_id          int            NOT NULL IDENTITY(1,1) CONSTRAINT PK_m_target_server PRIMARY KEY,
    server_code        nvarchar(32)   NOT NULL CONSTRAINT UQ_m_target_server_code UNIQUE,
    server_name        nvarchar(120)  NOT NULL,
    host_name          nvarchar(200)  NOT NULL,
    ip_address         nvarchar(45)   NULL,
    os_type            nvarchar(40)   NOT NULL CONSTRAINT DF_m_target_server_os DEFAULT (N'Windows'),
    role_name          nvarchar(60)   NULL,
    agent_version      nvarchar(32)   NULL,
    is_enabled         bit            NOT NULL CONSTRAINT DF_m_target_server_enabled DEFAULT (1),
    collect_on_startup bit            NOT NULL CONSTRAINT DF_m_target_server_startup DEFAULT (1),
    note               nvarchar(400)  NULL,
    created_at         datetime2(3)   NOT NULL CONSTRAINT DF_m_target_server_created DEFAULT (SYSDATETIME()),
    updated_at         datetime2(3)   NOT NULL CONSTRAINT DF_m_target_server_updated DEFAULT (SYSDATETIME())
);
GO

CREATE TABLE dbo.m_log_source
(
    source_id           int            NOT NULL IDENTITY(1,1) CONSTRAINT PK_m_log_source PRIMARY KEY,
    server_id           int            NOT NULL CONSTRAINT FK_m_log_source_server REFERENCES dbo.m_target_server(server_id) ON DELETE CASCADE,
    source_name         nvarchar(80)   NOT NULL,
    source_type         nvarchar(20)   NOT NULL CONSTRAINT DF_m_log_source_type DEFAULT (N'file'),
    source_path         nvarchar(400)  NOT NULL,
    encoding_name       nvarchar(32)   NOT NULL CONSTRAINT DF_m_log_source_enc DEFAULT (N'utf-8'),
    min_severity        nvarchar(16)   NOT NULL CONSTRAINT DF_m_log_source_sev DEFAULT (N'DEBUG'),
    read_from_beginning bit            NOT NULL CONSTRAINT DF_m_log_source_begin DEFAULT (0),
    is_enabled          bit            NOT NULL CONSTRAINT DF_m_log_source_enabled DEFAULT (1),
    note                nvarchar(400)  NULL,
    created_at          datetime2(3)   NOT NULL CONSTRAINT DF_m_log_source_created DEFAULT (SYSDATETIME()),
    updated_at          datetime2(3)   NOT NULL CONSTRAINT DF_m_log_source_updated DEFAULT (SYSDATETIME()),
    CONSTRAINT UQ_m_log_source UNIQUE (server_id, source_name)
);
GO

CREATE TABLE dbo.t_agent_session
(
    session_id        int            NOT NULL IDENTITY(1,1) CONSTRAINT PK_t_agent_session PRIMARY KEY,
    server_id         int            NULL CONSTRAINT FK_t_agent_session_server REFERENCES dbo.m_target_server(server_id),
    agent_name        nvarchar(120)  NOT NULL,
    agent_version     nvarchar(32)   NULL,
    remote_endpoint   nvarchar(64)   NULL,
    connected_at      datetime2(3)   NOT NULL CONSTRAINT DF_t_agent_session_connected DEFAULT (SYSDATETIME()),
    last_heartbeat_at datetime2(3)   NULL,
    disconnected_at   datetime2(3)   NULL,
    received_lines    int            NOT NULL CONSTRAINT DF_t_agent_session_lines DEFAULT (0),
    status            nvarchar(20)   NOT NULL CONSTRAINT DF_t_agent_session_status DEFAULT (N'connected'),
    message           nvarchar(400)  NULL
);
GO

CREATE INDEX IX_t_agent_session_server ON dbo.t_agent_session(server_id, connected_at DESC);
GO

CREATE TABLE dbo.t_log_entry
(
    log_id        bigint         NOT NULL IDENTITY(1,1) CONSTRAINT PK_t_log_entry PRIMARY KEY,
    server_id     int            NULL CONSTRAINT FK_t_log_entry_server REFERENCES dbo.m_target_server(server_id),
    source_id     int            NULL CONSTRAINT FK_t_log_entry_source REFERENCES dbo.m_log_source(source_id),
    session_id    int            NULL,
    occurred_at   datetime2(3)   NOT NULL,
    received_at   datetime2(3)   NOT NULL CONSTRAINT DF_t_log_entry_received DEFAULT (SYSDATETIME()),
    severity_code nvarchar(16)   NOT NULL CONSTRAINT DF_t_log_entry_sev DEFAULT (N'INFO'),
    severity_rank int            NOT NULL CONSTRAINT DF_t_log_entry_rank DEFAULT (30),
    host_name     nvarchar(200)  NULL,
    source_name   nvarchar(80)   NULL,
    message       nvarchar(2000) NOT NULL,
    raw_line      nvarchar(4000) NULL
);
GO

CREATE INDEX IX_t_log_entry_occurred ON dbo.t_log_entry(occurred_at DESC) INCLUDE (severity_rank, server_id);
CREATE INDEX IX_t_log_entry_server ON dbo.t_log_entry(server_id, occurred_at DESC);
CREATE INDEX IX_t_log_entry_severity ON dbo.t_log_entry(severity_rank DESC, occurred_at DESC);
GO

/* ============================================================
   (5) 異常判定ルールと通知
   ============================================================ */
CREATE TABLE dbo.m_alert_rule
(
    rule_id          int            NOT NULL IDENTITY(1,1) CONSTRAINT PK_m_alert_rule PRIMARY KEY,
    rule_name        nvarchar(120)  NOT NULL,
    server_id        int            NULL CONSTRAINT FK_m_alert_rule_server REFERENCES dbo.m_target_server(server_id),
    source_id        int            NULL CONSTRAINT FK_m_alert_rule_source REFERENCES dbo.m_log_source(source_id),
    match_type       nvarchar(20)   NOT NULL CONSTRAINT DF_m_alert_rule_match DEFAULT (N'severity'),
    pattern          nvarchar(400)  NULL,
    min_severity     nvarchar(16)   NULL,
    threshold_count  int            NOT NULL CONSTRAINT DF_m_alert_rule_threshold DEFAULT (1),
    window_seconds   int            NOT NULL CONSTRAINT DF_m_alert_rule_window DEFAULT (60),
    cooldown_seconds int            NOT NULL CONSTRAINT DF_m_alert_rule_cooldown DEFAULT (300),
    alert_severity   nvarchar(16)   NOT NULL CONSTRAINT DF_m_alert_rule_sev DEFAULT (N'ERROR'),
    notify_mail      bit            NOT NULL CONSTRAINT DF_m_alert_rule_mail DEFAULT (1),
    notify_teams     bit            NOT NULL CONSTRAINT DF_m_alert_rule_teams DEFAULT (1),
    mail_to          nvarchar(400)  NULL,
    is_enabled       bit            NOT NULL CONSTRAINT DF_m_alert_rule_enabled DEFAULT (1),
    sort_no          int            NOT NULL CONSTRAINT DF_m_alert_rule_sort DEFAULT (0),
    note             nvarchar(400)  NULL,
    created_at       datetime2(3)   NOT NULL CONSTRAINT DF_m_alert_rule_created DEFAULT (SYSDATETIME()),
    updated_at       datetime2(3)   NOT NULL CONSTRAINT DF_m_alert_rule_updated DEFAULT (SYSDATETIME())
);
GO

CREATE TABLE dbo.t_alert
(
    alert_id        int            NOT NULL IDENTITY(1,1) CONSTRAINT PK_t_alert PRIMARY KEY,
    rule_id         int            NULL CONSTRAINT FK_t_alert_rule REFERENCES dbo.m_alert_rule(rule_id),
    rule_name       nvarchar(120)  NOT NULL,
    server_id       int            NULL,
    server_name     nvarchar(120)  NULL,
    raised_at       datetime2(3)   NOT NULL CONSTRAINT DF_t_alert_raised DEFAULT (SYSDATETIME()),
    severity_code   nvarchar(16)   NOT NULL,
    title           nvarchar(200)  NOT NULL,
    detail          nvarchar(2000) NULL,
    matched_count   int            NOT NULL CONSTRAINT DF_t_alert_count DEFAULT (1),
    window_seconds  int            NOT NULL CONSTRAINT DF_t_alert_window DEFAULT (0),
    first_log_id    bigint         NULL,
    last_log_id     bigint         NULL,
    sample_message  nvarchar(1000) NULL,
    status          nvarchar(20)   NOT NULL CONSTRAINT DF_t_alert_status DEFAULT (N'open'),
    acknowledged_at datetime2(3)   NULL,
    acknowledged_by nvarchar(80)   NULL,
    closed_at       datetime2(3)   NULL,
    note            nvarchar(400)  NULL
);
GO

CREATE INDEX IX_t_alert_raised ON dbo.t_alert(raised_at DESC);
CREATE INDEX IX_t_alert_rule ON dbo.t_alert(rule_id, raised_at DESC);
GO

CREATE TABLE dbo.t_notification
(
    notification_id int            NOT NULL IDENTITY(1,1) CONSTRAINT PK_t_notification PRIMARY KEY,
    alert_id        int            NOT NULL CONSTRAINT FK_t_notification_alert REFERENCES dbo.t_alert(alert_id) ON DELETE CASCADE,
    channel         nvarchar(16)   NOT NULL,
    destination     nvarchar(400)  NULL,
    subject         nvarchar(200)  NULL,
    body            nvarchar(max)  NULL,
    status          nvarchar(20)   NOT NULL CONSTRAINT DF_t_notification_status DEFAULT (N'pending'),
    attempt_count   int            NOT NULL CONSTRAINT DF_t_notification_attempt DEFAULT (0),
    sent_at         datetime2(3)   NULL,
    error_message   nvarchar(1000) NULL,
    created_at      datetime2(3)   NOT NULL CONSTRAINT DF_t_notification_created DEFAULT (SYSDATETIME())
);
GO

CREATE INDEX IX_t_notification_alert ON dbo.t_notification(alert_id);
GO

/* ============================================================
   操作ログ
   ============================================================ */
CREATE TABLE dbo.t_operation_log
(
    op_id        int            NOT NULL IDENTITY(1,1) CONSTRAINT PK_t_operation_log PRIMARY KEY,
    occurred_at  datetime2(3)   NOT NULL CONSTRAINT DF_t_operation_log_at DEFAULT (SYSDATETIME()),
    category     nvarchar(30)   NOT NULL,
    operation    nvarchar(120)  NOT NULL,
    detail       nvarchar(1000) NULL,
    result       nvarchar(20)   NOT NULL CONSTRAINT DF_t_operation_log_result DEFAULT (N'ok'),
    user_name    nvarchar(80)   NULL,
    machine_name nvarchar(80)   NULL
);
GO

CREATE INDEX IX_t_operation_log_at ON dbo.t_operation_log(occurred_at DESC);
GO

/* ============================================================
   ビュー
   ============================================================ */
CREATE VIEW dbo.v_latest_network_host
AS
SELECT
    h.host_id,
    h.scan_id,
    s.started_at,
    s.subnet_cidr,
    h.ip_address,
    h.mac_address,
    h.host_name,
    h.vendor_name,
    h.rtt_ms,
    h.open_ports,
    h.discovery_method,
    h.is_known,
    h.is_self,
    k.host_label,
    k.owner_name
FROM dbo.t_network_host AS h
INNER JOIN dbo.t_network_scan AS s ON s.scan_id = h.scan_id
LEFT JOIN dbo.m_known_host AS k ON k.known_host_id = h.known_host_id;
GO

CREATE VIEW dbo.v_log_entry
AS
SELECT
    e.log_id,
    e.occurred_at,
    e.received_at,
    e.severity_code,
    e.severity_rank,
    ISNULL(sv.severity_name, e.severity_code) AS severity_name,
    e.server_id,
    ISNULL(t.server_name, e.host_name) AS server_name,
    e.source_id,
    e.source_name,
    e.host_name,
    e.message,
    e.raw_line
FROM dbo.t_log_entry AS e
LEFT JOIN dbo.m_target_server AS t ON t.server_id = e.server_id
LEFT JOIN dbo.m_severity AS sv ON sv.severity_code = e.severity_code;
GO

CREATE VIEW dbo.v_alert_summary
AS
SELECT
    a.alert_id,
    a.raised_at,
    a.rule_id,
    a.rule_name,
    a.server_name,
    a.severity_code,
    a.title,
    a.matched_count,
    a.status,
    SUM(CASE WHEN n.channel = N'mail' AND n.status = N'sent' THEN 1 ELSE 0 END) AS mail_sent,
    SUM(CASE WHEN n.channel = N'teams' AND n.status = N'sent' THEN 1 ELSE 0 END) AS teams_sent,
    SUM(CASE WHEN n.status = N'failed' THEN 1 ELSE 0 END) AS failed_count
FROM dbo.t_alert AS a
LEFT JOIN dbo.t_notification AS n ON n.alert_id = a.alert_id
GROUP BY a.alert_id, a.raised_at, a.rule_id, a.rule_name, a.server_name,
         a.severity_code, a.title, a.matched_count, a.status;
GO

CREATE VIEW dbo.v_server_status
AS
SELECT
    t.server_id,
    t.server_code,
    t.server_name,
    t.host_name,
    t.ip_address,
    t.role_name,
    t.is_enabled,
    t.collect_on_startup,
    (SELECT COUNT(*) FROM dbo.m_log_source AS s WHERE s.server_id = t.server_id AND s.is_enabled = 1) AS enabled_source_count,
    (SELECT MAX(g.connected_at) FROM dbo.t_agent_session AS g WHERE g.server_id = t.server_id) AS last_connected_at,
    (SELECT COUNT(*) FROM dbo.t_log_entry AS e WHERE e.server_id = t.server_id) AS log_count,
    (SELECT MAX(e.received_at) FROM dbo.t_log_entry AS e WHERE e.server_id = t.server_id) AS last_log_at
FROM dbo.m_target_server AS t;
GO

PRINT N'--- schema created ---';
GO
