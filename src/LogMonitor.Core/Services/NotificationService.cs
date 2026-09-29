using System.Text;
using LogMonitor.Core.Data;
using LogMonitor.Core.Models;
using LogMonitor.Core.Repositories;

namespace LogMonitor.Core.Services;

/// <summary>1 チャネル分の送信結果。</summary>
public sealed record NotificationResult(string Channel, bool Success, string? Destination, string? Error, int Attempts);

/// <summary>
/// (5) 異常検知時のメール送信と Teams 通知。
/// 送信の成否は必ず t_notification に残し、失敗しても監視は止めない。
/// </summary>
public sealed class NotificationService
{
    private readonly SettingsStore _settings;
    private readonly AlertRepository _alerts;
    private readonly SmtpMailSender _mail = new();
    private readonly TeamsNotifier _teams = new();

    public NotificationService(SettingsStore settings, AlertRepository alerts)
    {
        _settings = settings;
        _alerts = alerts;
    }

    public SmtpSettings BuildSmtpSettings() => new()
    {
        Host = _settings.GetString(SettingKeys.MailSmtpHost, "127.0.0.1"),
        Port = _settings.GetInt(SettingKeys.MailSmtpPort, 25),
        UseSsl = _settings.GetBool(SettingKeys.MailUseSsl, false),
        UseStartTls = _settings.GetBool(SettingKeys.MailUseStartTls, false),
        UserName = _settings.GetString(SettingKeys.MailUserName),
        Password = _settings.GetString(SettingKeys.MailPassword),
        FromAddress = _settings.GetString(SettingKeys.MailFromAddress, "logmonitor@example.local"),
        FromName = _settings.GetString(SettingKeys.MailFromName, "ログ監視システム"),
        TimeoutMs = _settings.GetInt(SettingKeys.MailTimeoutMs, 10000),
    };

    public TeamsSettings BuildTeamsSettings() => new()
    {
        WebhookUrl = _settings.GetString(SettingKeys.TeamsWebhookUrl),
        CardFormat = _settings.GetString(SettingKeys.TeamsCardFormat, "adaptive"),
        TimeoutMs = _settings.GetInt(SettingKeys.TeamsTimeoutMs, 10000),
    };

    /// <summary>アラート 1 件についてメールと Teams へ通知する。</summary>
    public async Task<List<NotificationResult>> NotifyAsync(Alert alert, AlertRule? rule, string? sourceLabel, CancellationToken cancellationToken = default)
    {
        var results = new List<NotificationResult>();
        var retryCount = Math.Max(0, _settings.GetInt(SettingKeys.NotifyRetryCount, 2));
        var retryWaitMs = Math.Max(0, _settings.GetInt(SettingKeys.NotifyRetryWaitMs, 1500));

        var wantMail = rule?.NotifyMail ?? true;
        var wantTeams = rule?.NotifyTeams ?? true;

        if (wantMail && _settings.GetBool(SettingKeys.MailEnabled, true))
        {
            results.Add(await SendMailAsync(alert, rule, sourceLabel, retryCount, retryWaitMs, cancellationToken).ConfigureAwait(false));
        }
        else if (wantMail)
        {
            RecordSkipped(alert, NotificationRecord.ChannelMail, "設定でメール通知が無効化されています。");
            results.Add(new NotificationResult(NotificationRecord.ChannelMail, false, null, "メール通知は無効", 0));
        }

        if (wantTeams && _settings.GetBool(SettingKeys.TeamsEnabled, true))
        {
            results.Add(await SendTeamsAsync(alert, sourceLabel, retryCount, retryWaitMs, cancellationToken).ConfigureAwait(false));
        }
        else if (wantTeams)
        {
            RecordSkipped(alert, NotificationRecord.ChannelTeams, "設定で Teams 通知が無効化されています。");
            results.Add(new NotificationResult(NotificationRecord.ChannelTeams, false, null, "Teams 通知は無効", 0));
        }

        return results;
    }

    private async Task<NotificationResult> SendMailAsync(Alert alert, AlertRule? rule, string? sourceLabel, int retryCount, int retryWaitMs, CancellationToken cancellationToken)
    {
        var settings = BuildSmtpSettings();
        var toText = !string.IsNullOrWhiteSpace(rule?.MailTo)
            ? rule!.MailTo!
            : _settings.GetString(SettingKeys.MailToAddress);

        var message = new MailMessageData
        {
            To = MailMessageData.ParseAddressList(toText),
            Subject = BuildSubject(alert),
            Body = BuildMailBody(alert, rule, sourceLabel),
        };

        var destination = string.Join("; ", message.To);
        if (message.To.Count == 0)
        {
            var record = new NotificationRecord
            {
                AlertId = alert.AlertId,
                Channel = NotificationRecord.ChannelMail,
                Destination = destination,
                Subject = message.Subject,
                Body = message.Body,
                Status = "failed",
                AttemptCount = 0,
                ErrorMessage = "宛先メールアドレスが設定されていません。",
            };
            _alerts.InsertNotification(record);
            return new NotificationResult(NotificationRecord.ChannelMail, false, destination, record.ErrorMessage, 0);
        }

        string? error = null;
        var attempts = 0;
        for (var i = 0; i <= retryCount; i++)
        {
            attempts++;
            try
            {
                await _mail.SendAsync(settings, message, cancellationToken).ConfigureAwait(false);
                _alerts.InsertNotification(new NotificationRecord
                {
                    AlertId = alert.AlertId,
                    Channel = NotificationRecord.ChannelMail,
                    Destination = destination,
                    Subject = message.Subject,
                    Body = message.Body,
                    Status = "sent",
                    AttemptCount = attempts,
                    SentAt = DateTime.Now,
                });
                return new NotificationResult(NotificationRecord.ChannelMail, true, destination, null, attempts);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                if (i < retryCount)
                {
                    await Task.Delay(retryWaitMs, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        _alerts.InsertNotification(new NotificationRecord
        {
            AlertId = alert.AlertId,
            Channel = NotificationRecord.ChannelMail,
            Destination = destination,
            Subject = message.Subject,
            Body = message.Body,
            Status = "failed",
            AttemptCount = attempts,
            ErrorMessage = error,
        });
        return new NotificationResult(NotificationRecord.ChannelMail, false, destination, error, attempts);
    }

    private async Task<NotificationResult> SendTeamsAsync(Alert alert, string? sourceLabel, int retryCount, int retryWaitMs, CancellationToken cancellationToken)
    {
        var settings = BuildTeamsSettings();
        var payload = TeamsNotifier.BuildPayload(settings.CardFormat, alert, sourceLabel);

        string? error = null;
        var attempts = 0;
        for (var i = 0; i <= retryCount; i++)
        {
            attempts++;
            try
            {
                await _teams.SendAsync(settings, alert, sourceLabel, cancellationToken).ConfigureAwait(false);
                _alerts.InsertNotification(new NotificationRecord
                {
                    AlertId = alert.AlertId,
                    Channel = NotificationRecord.ChannelTeams,
                    Destination = settings.WebhookUrl,
                    Subject = BuildSubject(alert),
                    Body = payload,
                    Status = "sent",
                    AttemptCount = attempts,
                    SentAt = DateTime.Now,
                });
                return new NotificationResult(NotificationRecord.ChannelTeams, true, settings.WebhookUrl, null, attempts);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                if (i < retryCount)
                {
                    await Task.Delay(retryWaitMs, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        _alerts.InsertNotification(new NotificationRecord
        {
            AlertId = alert.AlertId,
            Channel = NotificationRecord.ChannelTeams,
            Destination = settings.WebhookUrl,
            Subject = BuildSubject(alert),
            Body = payload,
            Status = "failed",
            AttemptCount = attempts,
            ErrorMessage = error,
        });
        return new NotificationResult(NotificationRecord.ChannelTeams, false, settings.WebhookUrl, error, attempts);
    }

    private void RecordSkipped(Alert alert, string channel, string reason)
        => _alerts.InsertNotification(new NotificationRecord
        {
            AlertId = alert.AlertId,
            Channel = channel,
            Status = "skipped",
            Subject = BuildSubject(alert),
            ErrorMessage = reason,
        });

    /* ---------------- 本文の組み立て ---------------- */

    internal static string BuildSubject(Alert alert)
        => $"[ログ監視] {alert.SeverityCode} {alert.Title}";

    internal static string BuildMailBody(Alert alert, AlertRule? rule, string? sourceLabel)
    {
        var builder = new StringBuilder();
        builder.AppendLine("ログ監視システムが異常を検知しました。");
        builder.AppendLine();
        builder.AppendLine("■ 概要");
        builder.AppendLine($"  発生日時 : {alert.RaisedAt:yyyy-MM-dd HH:mm:ss}");
        builder.AppendLine($"  重大度   : {Severity.NameOf(alert.SeverityCode)} ({alert.SeverityCode})");
        builder.AppendLine($"  ルール   : {alert.RuleName}");
        builder.AppendLine($"  対象     : {alert.ServerName ?? "（全サーバー）"}");
        if (!string.IsNullOrWhiteSpace(sourceLabel))
        {
            builder.AppendLine($"  ログソース: {sourceLabel}");
        }

        builder.AppendLine($"  該当件数 : {alert.MatchedCount} 件 / 直近 {alert.WindowSeconds} 秒");
        builder.AppendLine();

        if (rule is not null)
        {
            builder.AppendLine("■ 判定条件");
            builder.AppendLine($"  {rule.ConditionDisplay}");
            builder.AppendLine($"  再通知抑止: {rule.CooldownSeconds} 秒");
            builder.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(alert.SampleMessage))
        {
            builder.AppendLine("■ 該当ログ（抜粋）");
            builder.AppendLine(alert.SampleMessage);
            builder.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(alert.Detail))
        {
            builder.AppendLine("■ 詳細");
            builder.AppendLine(alert.Detail);
            builder.AppendLine();
        }

        builder.AppendLine("――――――――――――――――――――");
        builder.AppendLine($"送信元: {Environment.MachineName} / ログ監視システム");
        builder.AppendLine($"アラート番号: {alert.AlertId}");
        return builder.ToString();
    }

    /// <summary>設定画面の「テスト送信」用。実際の通知経路をそのまま使う。</summary>
    public async Task<List<NotificationResult>> SendTestAsync(CancellationToken cancellationToken = default)
    {
        var alert = new Alert
        {
            RuleName = "テスト送信",
            Title = "通知設定のテスト送信",
            SeverityCode = Severity.Info,
            Detail = "この通知はログ監視システムの設定確認のために送信されました。実際の異常ではありません。",
            SampleMessage = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} INFO  テスト送信です。",
            MatchedCount = 1,
            WindowSeconds = 0,
            ServerName = Environment.MachineName,
        };

        alert.AlertId = _alerts.InsertAlert(alert);
        _alerts.UpdateAlertStatus(alert.AlertId, "closed", Environment.UserName, "テスト送信のため自動クローズ");
        return await NotifyAsync(alert, null, null, cancellationToken).ConfigureAwait(false);
    }
}
