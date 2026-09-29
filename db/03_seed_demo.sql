/*
  ログ監視システム  動作確認用データ投入
  実行: sqlcmd -S .\SQLEXPRESS -E -C -b -i db\03_seed_demo.sql
  監視対象サーバー・ログソース・異常判定ルールの初期セットを登録する。
*/
:setvar DbName "LogMonitorDb"
:on error exit
GO

USE [$(DbName)];
GO

SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
GO

/* 既存の参照を外してからマスタを入れ替える。
   識別子の採番は DBCC CHECKIDENT に依存しない（DELETE 後の RESEED は
   「空テーブル扱い」になるか否かで次の値が 1 ずれるため使わない）。 */
UPDATE dbo.t_network_host SET known_host_id = NULL, is_known = 0 WHERE known_host_id IS NOT NULL;
DELETE FROM dbo.t_notification;
DELETE FROM dbo.t_alert;
DELETE FROM dbo.m_alert_rule;
DELETE FROM dbo.t_log_entry;
DELETE FROM dbo.t_agent_session;
DELETE FROM dbo.m_log_source;
DELETE FROM dbo.m_target_server;
DELETE FROM dbo.m_known_host;
GO

/* ---------------- 監視対象サーバー ---------------- */
INSERT INTO dbo.m_target_server (server_code, server_name, host_name, ip_address, os_type, role_name, is_enabled, collect_on_startup, note) VALUES
    (N'SRV-APP01', N'業務アプリサーバー', N'localhost',   N'127.0.0.1', N'Windows', N'アプリケーション', 1, 1, N'動作確認用。エージェントを同一PCで起動して検証する'),
    (N'SRV-DB01',  N'データベースサーバー', N'localhost', N'127.0.0.1', N'Windows', N'SQL Server',       1, 1, N'SQL Server のエラーログを収集する'),
    (N'SRV-WEB01', N'Webサーバー',        N'localhost',   N'127.0.0.1', N'Windows', N'IIS',             1, 1, N'IIS のアクセス/エラーログを収集する'),
    (N'SRV-BAT01', N'バッチサーバー',      N'localhost',   N'127.0.0.1', N'Windows', N'ジョブ実行',      0, 0, N'停止中の例（収集対象外）');
GO

/* ---------------- ログソース ---------------- */
DECLARE @app int = (SELECT server_id FROM dbo.m_target_server WHERE server_code = N'SRV-APP01');
DECLARE @db  int = (SELECT server_id FROM dbo.m_target_server WHERE server_code = N'SRV-DB01');
DECLARE @web int = (SELECT server_id FROM dbo.m_target_server WHERE server_code = N'SRV-WEB01');
DECLARE @bat int = (SELECT server_id FROM dbo.m_target_server WHERE server_code = N'SRV-BAT01');

INSERT INTO dbo.m_log_source (server_id, source_name, source_type, source_path, encoding_name, min_severity, read_from_beginning, is_enabled, note) VALUES
    (@app, N'application',     N'file',     N'sample-logs\app.log',        N'utf-8', N'DEBUG', 0, 1, N'業務アプリの稼働ログ'),
    (@app, N'batch-job',       N'file',     N'sample-logs\batch.log',      N'utf-8', N'INFO',  0, 1, N'夜間バッチのログ'),
    (@app, N'windows-system',  N'eventlog', N'System',                     N'utf-8', N'WARN',  0, 0, N'Windows イベントログ System（管理者権限が必要）'),
    (@db,  N'sqlserver-error', N'file',     N'sample-logs\sqlerror.log',   N'utf-8', N'INFO',  0, 1, N'SQL Server ERRORLOG 相当'),
    (@web, N'iis-error',       N'file',     N'sample-logs\web.log',        N'utf-8', N'INFO',  0, 1, N'Web サーバーのエラーログ'),
    (@bat, N'nightly',         N'file',     N'sample-logs\nightly.log',    N'utf-8', N'INFO',  0, 0, N'停止中');
GO

/* ---------------- 異常判定ルール ---------------- */
INSERT INTO dbo.m_alert_rule
    (rule_name, server_id, source_id, match_type, pattern, min_severity, threshold_count, window_seconds, cooldown_seconds,
     alert_severity, notify_mail, notify_teams, mail_to, is_enabled, sort_no, note)
VALUES
    (N'ERROR 以上のログを検知', NULL, NULL, N'severity', NULL, N'ERROR', 1, 60, 120,
     N'ERROR', 1, 1, NULL, 1, 10, N'重大度 ERROR 以上のログを 1 件でも受信したら通知する'),
    (N'WARN が 5 分間に 10 件', NULL, NULL, N'count', NULL, N'WARN', 10, 300, 300,
     N'WARN', 1, 1, NULL, 1, 20, N'警告の多発を検知する（件数しきい値）'),
    (N'ディスク空き容量の枯渇', NULL, NULL, N'keyword', N'disk full;No space left;空き容量;ディスク領域', NULL, 1, 60, 600,
     N'CRITICAL', 1, 1, NULL, 1, 30, N'キーワードは ; 区切りでいずれかに一致'),
    (N'サービス停止・異常終了', NULL, NULL, N'regex', N'(?i)(service|サービス).*(stopped|failed to start|停止|異常終了)', NULL, 1, 60, 300,
     N'CRITICAL', 1, 1, NULL, 1, 40, N'正規表現による判定'),
    (N'データベース接続失敗', NULL, NULL, N'keyword', N'SqlException;Login failed;接続がタイムアウト;Cannot open database', NULL, 3, 180, 300,
     N'ERROR', 1, 1, NULL, 1, 50, N'3 分間に 3 件で通知'),
    (N'致命エラー（即時エスカレーション）', NULL, NULL, N'severity', NULL, N'FATAL', 1, 30, 60,
     N'FATAL', 1, 1, N'oncall@example.local', 1, 60, N'宛先を個別指定する例');
GO

/* ---------------- 既知端末（棚卸し済み） ---------------- */
INSERT INTO dbo.m_known_host (mac_address, ip_address, host_label, owner_name, device_type, is_approved, note) VALUES
    (NULL, N'192.168.1.1',   N'既定ゲートウェイ',       N'情報システム部', N'Router',  1, N'サンプル。実環境に合わせて修正する'),
    (NULL, N'192.168.1.10',  N'ファイルサーバー',       N'情報システム部', N'Server',  1, N'サンプル'),
    (NULL, N'192.168.1.200', N'複合機（1F）',           N'総務部',         N'Printer', 1, N'サンプル');
GO

PRINT N'--- demo data seeded ---';
GO
