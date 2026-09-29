/*
  ログ監視システム  マスタ投入
  実行: sqlcmd -S .\SQLEXPRESS -E -C -b -i db\02_seed_master.sql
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

/* ---------------- 重大度 ---------------- */
DELETE FROM dbo.m_severity;
INSERT INTO dbo.m_severity (severity_code, severity_name, severity_rank, color_hex, sort_no) VALUES
    (N'TRACE',    N'トレース', 10, N'#9E9E9E', 1),
    (N'DEBUG',    N'デバッグ', 20, N'#78909C', 2),
    (N'INFO',     N'情報',     30, N'#2E7D32', 3),
    (N'NOTICE',   N'注意',     40, N'#00796B', 4),
    (N'WARN',     N'警告',     50, N'#F9A825', 5),
    (N'ERROR',    N'エラー',   60, N'#E65100', 6),
    (N'CRITICAL', N'重大',     70, N'#C62828', 7),
    (N'FATAL',    N'致命的',   80, N'#B71C1C', 8);
GO

/* ---------------- 設定値 ---------------- */
MERGE dbo.m_setting AS target
USING (VALUES
    (N'collector.port',            N'9701',                              N'collector', N'エージェント受信ポート（TCP）', 0),
    (N'collector.bind_address',    N'0.0.0.0',                           N'collector', N'待ち受けアドレス', 0),
    (N'collector.auto_start',      N'true',                              N'collector', N'アプリ起動時に収集を自動開始する', 0),
    (N'collector.batch_size',      N'200',                               N'collector', N'DBへまとめて書き込む件数', 0),
    (N'collector.flush_ms',        N'1000',                              N'collector', N'書き込み間隔（ミリ秒）', 0),
    (N'collector.shared_secret',   N'logmon-local-secret',               N'collector', N'エージェント認証の共有シークレット', 1),
    (N'scan.default_ports',        N'22,80,135,139,443,445,3389,1433,5985', N'scan',   N'ポート確認の既定値', 0),
    (N'scan.ping_timeout_ms',      N'500',                               N'scan',     N'Ping タイムアウト（ミリ秒）', 0),
    (N'scan.parallelism',          N'64',                                N'scan',     N'同時スキャン数', 0),
    (N'scan.port_timeout_ms',      N'300',                               N'scan',     N'ポート確認タイムアウト（ミリ秒）', 0),
    (N'speed.ping_target',         N'8.8.8.8',                           N'speed',    N'遅延測定の既定ターゲット', 0),
    (N'speed.trace_target',        N'www.microsoft.com',                 N'speed',    N'経路表示の既定ターゲット', 0),
    (N'speed.http_download_url',   N'http://127.0.0.1:8088/speedtest/download?mb=8', N'speed', N'スループット測定（下り）URL', 0),
    (N'speed.http_upload_url',     N'http://127.0.0.1:8088/speedtest/upload',        N'speed', N'スループット測定（上り）URL', 0),
    (N'speed.nic_sample_ms',       N'3000',                              N'speed',    N'NIC 実測のサンプリング時間（ミリ秒）', 0),
    (N'sql.target_connection',     N'',                                  N'sql',      N'診断対象の接続文字列（空欄なら本体と同じ）', 1),
    (N'sql.cpu_warn_pct',          N'80',                                N'sql',      N'CPU 使用率の警告しきい値(%)', 0),
    (N'sql.ple_warn_sec',          N'300',                               N'sql',      N'Page Life Expectancy の警告しきい値(秒)', 0),
    (N'sql.blocked_warn_count',    N'1',                                 N'sql',      N'ブロックセッション数の警告しきい値', 0),
    (N'sql.log_used_warn_pct',     N'80',                                N'sql',      N'ログ使用率の警告しきい値(%)', 0),
    (N'mail.enabled',              N'true',                              N'mail',     N'メール通知を行う', 0),
    (N'mail.smtp_host',            N'127.0.0.1',                         N'mail',     N'SMTP サーバー', 0),
    (N'mail.smtp_port',            N'2525',                              N'mail',     N'SMTP ポート', 0),
    (N'mail.use_ssl',              N'false',                             N'mail',     N'暗黙的 TLS(SMTPS) を使う', 0),
    (N'mail.use_starttls',         N'false',                             N'mail',     N'STARTTLS を使う', 0),
    (N'mail.user_name',            N'',                                  N'mail',     N'SMTP 認証ユーザー', 0),
    (N'mail.password',             N'',                                  N'mail',     N'SMTP 認証パスワード', 1),
    (N'mail.from_address',         N'logmonitor@example.local',          N'mail',     N'差出人アドレス', 0),
    (N'mail.from_name',            N'ログ監視システム',                  N'mail',     N'差出人表示名', 0),
    (N'mail.to_address',           N'ops-team@example.local',            N'mail',     N'既定の宛先（; 区切り）', 0),
    (N'mail.timeout_ms',           N'10000',                             N'mail',     N'SMTP タイムアウト（ミリ秒）', 0),
    (N'teams.enabled',             N'true',                              N'teams',    N'Teams 通知を行う', 0),
    (N'teams.webhook_url',         N'http://127.0.0.1:8088/teams/webhook', N'teams',  N'Incoming Webhook / Workflows の URL', 1),
    (N'teams.card_format',         N'adaptive',                          N'teams',    N'adaptive または messagecard', 0),
    (N'teams.timeout_ms',          N'10000',                             N'teams',    N'HTTP タイムアウト（ミリ秒）', 0),
    (N'notify.retry_count',        N'2',                                 N'notify',   N'通知失敗時の再試行回数', 0),
    (N'notify.retry_wait_ms',      N'1500',                              N'notify',   N'再試行の待ち時間（ミリ秒）', 0),
    (N'app.organization_name',     N'情報システム部 運用監視チーム',     N'general',  N'画面に表示する組織名', 0),
    (N'app.dashboard_refresh_sec', N'15',                                N'general',  N'ダッシュボード自動更新間隔（秒）', 0),
    (N'app.log_retention_days',    N'30',                                N'general',  N'ログ保持日数（0で無制限）', 0)
) AS source (setting_key, setting_value, category, description, is_secret)
ON target.setting_key = source.setting_key
WHEN MATCHED THEN UPDATE SET
    target.category = source.category,
    target.description = source.description,
    target.is_secret = source.is_secret
WHEN NOT MATCHED THEN
    INSERT (setting_key, setting_value, category, description, is_secret)
    VALUES (source.setting_key, source.setting_value, source.category, source.description, source.is_secret);
GO

/* ---------------- OUI（代表的なベンダのみ） ---------------- */
DELETE FROM dbo.m_oui_vendor;
INSERT INTO dbo.m_oui_vendor (oui, vendor_name) VALUES
    (N'00-50-56', N'VMware'),
    (N'00-0C-29', N'VMware'),
    (N'00-05-69', N'VMware'),
    (N'00-1C-14', N'VMware'),
    (N'00-15-5D', N'Microsoft (Hyper-V)'),
    (N'00-03-FF', N'Microsoft'),
    (N'00-16-3E', N'Xen / Linux KVM'),
    (N'52-54-00', N'QEMU / KVM'),
    (N'08-00-27', N'Oracle VirtualBox'),
    (N'00-1A-11', N'Google'),
    (N'3C-5A-B4', N'Google'),
    (N'B8-27-EB', N'Raspberry Pi Foundation'),
    (N'DC-A6-32', N'Raspberry Pi Trading'),
    (N'E4-5F-01', N'Raspberry Pi Trading'),
    (N'00-1B-63', N'Apple'),
    (N'00-25-00', N'Apple'),
    (N'AC-DE-48', N'Apple'),
    (N'F0-18-98', N'Apple'),
    (N'00-00-0C', N'Cisco Systems'),
    (N'00-1A-A1', N'Cisco Systems'),
    (N'00-24-97', N'Cisco Systems'),
    (N'00-0E-8F', N'Sercomm (ルータ等)'),
    (N'00-90-FE', N'ELMO / 日本電気系'),
    (N'00-60-B9', N'NEC Infrontia'),
    (N'00-00-4C', N'NEC Corporation'),
    (N'00-01-02', N'BUFFALO'),
    (N'00-24-A5', N'BUFFALO'),
    (N'10-6F-3F', N'BUFFALO'),
    (N'00-0F-B5', N'NETGEAR'),
    (N'A0-63-91', N'NETGEAR'),
    (N'00-1D-73', N'BUFFALO'),
    (N'00-26-5A', N'D-Link'),
    (N'00-1E-58', N'D-Link'),
    (N'00-14-6C', N'NETGEAR'),
    (N'00-E0-4C', N'Realtek'),
    (N'00-07-E9', N'Intel'),
    (N'00-1B-21', N'Intel'),
    (N'3C-97-0E', N'Wistron / Lenovo'),
    (N'00-21-CC', N'Foxconn'),
    (N'00-23-24', N'G-PRO Computer'),
    (N'B0-83-FE', N'Dell'),
    (N'00-14-22', N'Dell'),
    (N'18-03-73', N'Dell'),
    (N'00-1F-29', N'Hewlett Packard'),
    (N'3C-D9-2B', N'Hewlett Packard'),
    (N'00-26-55', N'Hewlett Packard'),
    (N'00-11-25', N'IBM'),
    (N'00-09-6B', N'IBM'),
    (N'00-24-81', N'Hewlett Packard'),
    (N'F4-8E-38', N'Dell'),
    (N'00-80-77', N'Brother Industries'),
    (N'00-1B-A9', N'Brother Industries'),
    (N'00-00-85', N'Canon'),
    (N'00-1E-8F', N'Canon'),
    (N'00-26-AB', N'Seiko Epson'),
    (N'00-00-48', N'Seiko Epson'),
    (N'00-20-6B', N'Konica Minolta'),
    (N'00-0A-E4', N'Sharp'),
    (N'00-1C-C4', N'Hewlett Packard'),
    (N'00-13-EF', N'Yamaha (RTX ルータ)'),
    (N'00-A0-DE', N'Yamaha'),
    (N'00-60-B0', N'Hewlett Packard'),
    (N'00-1D-8B', N'Fujitsu'),
    (N'00-0B-5D', N'Fujitsu'),
    (N'00-17-42', N'Fujitsu'),
    (N'00-E0-00', N'Fujitsu'),
    (N'00-30-13', N'NEC Corporation'),
    (N'00-16-97', N'NEC Corporation');
GO

PRINT N'--- master seeded ---';
GO
