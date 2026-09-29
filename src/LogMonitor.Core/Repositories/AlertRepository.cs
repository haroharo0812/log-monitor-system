using System.Text;
using LogMonitor.Core.Data;
using LogMonitor.Core.Models;
using Microsoft.Data.SqlClient;

namespace LogMonitor.Core.Repositories;

/// <summary>異常判定ルール・アラート・通知記録の読み書き。</summary>
public sealed class AlertRepository
{
    private readonly SqlDatabase _db;

    public AlertRepository(SqlDatabase db) => _db = db;

    /* ---------------- ルール ---------------- */

    public List<AlertRule> GetRules(bool onlyEnabled = false)
        => _db.Query(
            $"""
             SELECT rule_id, rule_name, server_id, source_id, match_type, pattern, min_severity,
                    threshold_count, window_seconds, cooldown_seconds, alert_severity,
                    notify_mail, notify_teams, mail_to, is_enabled, sort_no, note, created_at, updated_at
               FROM dbo.m_alert_rule
              {(onlyEnabled ? "WHERE is_enabled = 1" : string.Empty)}
              ORDER BY sort_no, rule_id;
             """,
            MapRule);

    public AlertRule? GetRule(int ruleId)
        => _db.QuerySingle(
            """
            SELECT rule_id, rule_name, server_id, source_id, match_type, pattern, min_severity,
                   threshold_count, window_seconds, cooldown_seconds, alert_severity,
                   notify_mail, notify_teams, mail_to, is_enabled, sort_no, note, created_at, updated_at
              FROM dbo.m_alert_rule WHERE rule_id = @RuleId;
            """,
            MapRule,
            new { RuleId = ruleId });

    public int SaveRule(AlertRule rule)
    {
        var errors = rule.Validate();
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        }

        if (rule.RuleId > 0)
        {
            _db.Execute(
                """
                UPDATE dbo.m_alert_rule
                   SET rule_name = @RuleName, server_id = @ServerId, source_id = @SourceId,
                       match_type = @MatchTypeCode, pattern = @Pattern, min_severity = @MinSeverity,
                       threshold_count = @ThresholdCount, window_seconds = @WindowSeconds,
                       cooldown_seconds = @CooldownSeconds, alert_severity = @AlertSeverity,
                       notify_mail = @NotifyMail, notify_teams = @NotifyTeams, mail_to = @MailTo,
                       is_enabled = @IsEnabled, sort_no = @SortNo, note = @Note, updated_at = SYSDATETIME()
                 WHERE rule_id = @RuleId;
                """,
                RuleParameters(rule, includeId: true));
            return rule.RuleId;
        }

        return _db.ExecuteScalar<int>(
            """
            INSERT INTO dbo.m_alert_rule
                (rule_name, server_id, source_id, match_type, pattern, min_severity, threshold_count,
                 window_seconds, cooldown_seconds, alert_severity, notify_mail, notify_teams, mail_to,
                 is_enabled, sort_no, note)
            OUTPUT INSERTED.rule_id
            VALUES
                (@RuleName, @ServerId, @SourceId, @MatchTypeCode, @Pattern, @MinSeverity, @ThresholdCount,
                 @WindowSeconds, @CooldownSeconds, @AlertSeverity, @NotifyMail, @NotifyTeams, @MailTo,
                 @IsEnabled, @SortNo, @Note);
            """,
            RuleParameters(rule, includeId: false));
    }

    public void DeleteRule(int ruleId)
    {
        _db.RunInTransaction((connection, transaction) =>
        {
            SqlDatabase.Execute(connection, transaction, "UPDATE dbo.t_alert SET rule_id = NULL WHERE rule_id = @RuleId;", new { RuleId = ruleId });
            SqlDatabase.Execute(connection, transaction, "DELETE FROM dbo.m_alert_rule WHERE rule_id = @RuleId;", new { RuleId = ruleId });
        });
    }

    public void SetRuleEnabled(int ruleId, bool enabled)
        => _db.Execute("UPDATE dbo.m_alert_rule SET is_enabled = @Enabled, updated_at = SYSDATETIME() WHERE rule_id = @RuleId;",
            new { RuleId = ruleId, Enabled = enabled });

    private static object RuleParameters(AlertRule rule, bool includeId) => includeId
        ? new
        {
            rule.RuleId,
            rule.RuleName,
            ServerId = (object?)rule.ServerId ?? DBNull.Value,
            SourceId = (object?)rule.SourceId ?? DBNull.Value,
            rule.MatchTypeCode,
            Pattern = (object?)rule.Pattern ?? DBNull.Value,
            MinSeverity = (object?)rule.MinSeverity ?? DBNull.Value,
            rule.ThresholdCount,
            rule.WindowSeconds,
            rule.CooldownSeconds,
            rule.AlertSeverity,
            rule.NotifyMail,
            rule.NotifyTeams,
            MailTo = (object?)rule.MailTo ?? DBNull.Value,
            rule.IsEnabled,
            rule.SortNo,
            Note = (object?)rule.Note ?? DBNull.Value,
        }
        : new
        {
            rule.RuleName,
            ServerId = (object?)rule.ServerId ?? DBNull.Value,
            SourceId = (object?)rule.SourceId ?? DBNull.Value,
            rule.MatchTypeCode,
            Pattern = (object?)rule.Pattern ?? DBNull.Value,
            MinSeverity = (object?)rule.MinSeverity ?? DBNull.Value,
            rule.ThresholdCount,
            rule.WindowSeconds,
            rule.CooldownSeconds,
            rule.AlertSeverity,
            rule.NotifyMail,
            rule.NotifyTeams,
            MailTo = (object?)rule.MailTo ?? DBNull.Value,
            rule.IsEnabled,
            rule.SortNo,
            Note = (object?)rule.Note ?? DBNull.Value,
        };

    private static AlertRule MapRule(SqlDataReader r) => new()
    {
        RuleId = r.GetInt("rule_id"),
        RuleName = r.GetString("rule_name"),
        ServerId = r.GetNullableInt("server_id"),
        SourceId = r.GetNullableInt("source_id"),
        MatchTypeCode = r.GetString("match_type"),
        Pattern = r.GetNullableString("pattern"),
        MinSeverity = r.GetNullableString("min_severity"),
        ThresholdCount = r.GetInt("threshold_count"),
        WindowSeconds = r.GetInt("window_seconds"),
        CooldownSeconds = r.GetInt("cooldown_seconds"),
        AlertSeverity = r.GetString("alert_severity"),
        NotifyMail = r.GetBool("notify_mail"),
        NotifyTeams = r.GetBool("notify_teams"),
        MailTo = r.GetNullableString("mail_to"),
        IsEnabled = r.GetBool("is_enabled"),
        SortNo = r.GetInt("sort_no"),
        Note = r.GetNullableString("note"),
        CreatedAt = r.GetDateTime("created_at"),
        UpdatedAt = r.GetDateTime("updated_at"),
    };

    /* ---------------- アラート ---------------- */

    public int InsertAlert(Alert alert)
        => _db.ExecuteScalar<int>(
            """
            INSERT INTO dbo.t_alert
                (rule_id, rule_name, server_id, server_name, raised_at, severity_code, title, detail,
                 matched_count, window_seconds, first_log_id, last_log_id, sample_message, status)
            OUTPUT INSERTED.alert_id
            VALUES
                (@RuleId, @RuleName, @ServerId, @ServerName, @RaisedAt, @SeverityCode, @Title, @Detail,
                 @MatchedCount, @WindowSeconds, @FirstLogId, @LastLogId, @SampleMessage, @Status);
            """,
            new
            {
                RuleId = (object?)alert.RuleId ?? DBNull.Value,
                alert.RuleName,
                ServerId = (object?)alert.ServerId ?? DBNull.Value,
                ServerName = (object?)alert.ServerName ?? DBNull.Value,
                alert.RaisedAt,
                alert.SeverityCode,
                Title = Services.LogLineParser.Truncate(alert.Title, 200),
                Detail = (object?)Services.LogLineParser.Truncate(alert.Detail, 2000) ?? DBNull.Value,
                alert.MatchedCount,
                alert.WindowSeconds,
                FirstLogId = (object?)alert.FirstLogId ?? DBNull.Value,
                LastLogId = (object?)alert.LastLogId ?? DBNull.Value,
                SampleMessage = (object?)Services.LogLineParser.Truncate(alert.SampleMessage, 1000) ?? DBNull.Value,
                alert.Status,
            });

    public List<Alert> SearchAlerts(AlertSearchCondition condition)
    {
        var sql = new StringBuilder(
            """
            SELECT TOP (@MaxRows) alert_id, rule_id, rule_name, server_id, server_name, raised_at,
                   severity_code, title, detail, matched_count, window_seconds, first_log_id, last_log_id,
                   sample_message, status, acknowledged_at, acknowledged_by, closed_at, note
              FROM dbo.t_alert
             WHERE 1 = 1
            """);

        var parameters = new List<SqlParameter>
        {
            new("@MaxRows", condition.MaxRows <= 0 ? 300 : condition.MaxRows),
        };

        if (condition.ServerId is > 0)
        {
            sql.AppendLine(" AND server_id = @ServerId");
            parameters.Add(new SqlParameter("@ServerId", condition.ServerId.Value));
        }

        if (!string.IsNullOrWhiteSpace(condition.Status))
        {
            sql.AppendLine(" AND status = @Status");
            parameters.Add(new SqlParameter("@Status", condition.Status));
        }

        if (!string.IsNullOrWhiteSpace(condition.MinSeverity))
        {
            sql.AppendLine(" AND severity_code IN (SELECT severity_code FROM dbo.m_severity WHERE severity_rank >= @MinRank)");
            parameters.Add(new SqlParameter("@MinRank", Severity.RankOf(condition.MinSeverity)));
        }

        if (condition.From is not null)
        {
            sql.AppendLine(" AND raised_at >= @From");
            parameters.Add(new SqlParameter("@From", condition.From.Value));
        }

        if (condition.To is not null)
        {
            sql.AppendLine(" AND raised_at <= @To");
            parameters.Add(new SqlParameter("@To", condition.To.Value));
        }

        sql.AppendLine(" ORDER BY alert_id DESC;");

        using var connection = _db.OpenConnection();
        using var command = new SqlCommand(sql.ToString(), connection) { CommandTimeout = 60 };
        command.Parameters.AddRange(parameters.ToArray());
        using var reader = command.ExecuteReader();

        var list = new List<Alert>();
        while (reader.Read())
        {
            list.Add(MapAlert(reader));
        }

        return list;
    }

    public Alert? GetAlert(int alertId)
    {
        var alert = _db.QuerySingle(
            """
            SELECT alert_id, rule_id, rule_name, server_id, server_name, raised_at, severity_code, title,
                   detail, matched_count, window_seconds, first_log_id, last_log_id, sample_message,
                   status, acknowledged_at, acknowledged_by, closed_at, note
              FROM dbo.t_alert WHERE alert_id = @AlertId;
            """,
            MapAlert,
            new { AlertId = alertId });

        if (alert is not null)
        {
            alert.Notifications = GetNotifications(alertId);
        }

        return alert;
    }

    public void UpdateAlertStatus(int alertId, string status, string? userName, string? note)
        => _db.Execute(
            """
            UPDATE dbo.t_alert
               SET status = @Status,
                   acknowledged_at = CASE WHEN @Status = N'ack' THEN SYSDATETIME() ELSE acknowledged_at END,
                   acknowledged_by = CASE WHEN @Status = N'ack' THEN @UserName ELSE acknowledged_by END,
                   closed_at = CASE WHEN @Status = N'closed' THEN SYSDATETIME() ELSE closed_at END,
                   note = COALESCE(@Note, note)
             WHERE alert_id = @AlertId;
            """,
            new
            {
                AlertId = alertId,
                Status = status,
                UserName = (object?)userName ?? DBNull.Value,
                Note = (object?)note ?? DBNull.Value,
            });

    /// <summary>ルールごとの直近アラート日時（再通知抑止の判定に使う）。</summary>
    public Dictionary<int, DateTime> GetLastRaisedAtByRule()
    {
        var map = new Dictionary<int, DateTime>();
        foreach (var row in _db.Query(
                     "SELECT rule_id, MAX(raised_at) AS last_at FROM dbo.t_alert WHERE rule_id IS NOT NULL GROUP BY rule_id;",
                     r => (RuleId: r.GetInt("rule_id"), LastAt: r.GetDateTime("last_at"))))
        {
            map[row.RuleId] = row.LastAt;
        }

        return map;
    }

    public int CountOpenAlerts()
        => _db.ExecuteScalar<int>("SELECT COUNT(*) FROM dbo.t_alert WHERE status = N'open';");

    private static Alert MapAlert(SqlDataReader r) => new()
    {
        AlertId = r.GetInt("alert_id"),
        RuleId = r.GetNullableInt("rule_id"),
        RuleName = r.GetString("rule_name"),
        ServerId = r.GetNullableInt("server_id"),
        ServerName = r.GetNullableString("server_name"),
        RaisedAt = r.GetDateTime("raised_at"),
        SeverityCode = r.GetString("severity_code"),
        Title = r.GetString("title"),
        Detail = r.GetNullableString("detail"),
        MatchedCount = r.GetInt("matched_count"),
        WindowSeconds = r.GetInt("window_seconds"),
        FirstLogId = r.GetNullableLong("first_log_id"),
        LastLogId = r.GetNullableLong("last_log_id"),
        SampleMessage = r.GetNullableString("sample_message"),
        Status = r.GetString("status"),
        AcknowledgedAt = r.GetNullableDateTime("acknowledged_at"),
        AcknowledgedBy = r.GetNullableString("acknowledged_by"),
        ClosedAt = r.GetNullableDateTime("closed_at"),
        Note = r.GetNullableString("note"),
    };

    /* ---------------- 通知記録 ---------------- */

    public int InsertNotification(NotificationRecord record)
        => _db.ExecuteScalar<int>(
            """
            INSERT INTO dbo.t_notification (alert_id, channel, destination, subject, body, status, attempt_count, sent_at, error_message)
            OUTPUT INSERTED.notification_id
            VALUES (@AlertId, @Channel, @Destination, @Subject, @Body, @Status, @AttemptCount, @SentAt, @ErrorMessage);
            """,
            new
            {
                record.AlertId,
                record.Channel,
                Destination = (object?)record.Destination ?? DBNull.Value,
                Subject = (object?)Services.LogLineParser.Truncate(record.Subject, 200) ?? DBNull.Value,
                Body = (object?)record.Body ?? DBNull.Value,
                record.Status,
                record.AttemptCount,
                SentAt = (object?)record.SentAt ?? DBNull.Value,
                ErrorMessage = (object?)Services.LogLineParser.Truncate(record.ErrorMessage, 1000) ?? DBNull.Value,
            });

    public List<NotificationRecord> GetNotifications(int alertId)
        => _db.Query(
            """
            SELECT notification_id, alert_id, channel, destination, subject, body, status,
                   attempt_count, sent_at, error_message, created_at
              FROM dbo.t_notification WHERE alert_id = @AlertId ORDER BY notification_id;
            """,
            MapNotification,
            new { AlertId = alertId });

    public List<NotificationRecord> RecentNotifications(int maxRows = 200)
        => _db.Query(
            """
            SELECT TOP (@MaxRows) notification_id, alert_id, channel, destination, subject, body, status,
                   attempt_count, sent_at, error_message, created_at
              FROM dbo.t_notification ORDER BY notification_id DESC;
            """,
            MapNotification,
            new { MaxRows = maxRows });

    private static NotificationRecord MapNotification(SqlDataReader r) => new()
    {
        NotificationId = r.GetInt("notification_id"),
        AlertId = r.GetInt("alert_id"),
        Channel = r.GetString("channel"),
        Destination = r.GetNullableString("destination"),
        Subject = r.GetNullableString("subject"),
        Body = r.GetNullableString("body"),
        Status = r.GetString("status"),
        AttemptCount = r.GetInt("attempt_count"),
        SentAt = r.GetNullableDateTime("sent_at"),
        ErrorMessage = r.GetNullableString("error_message"),
        CreatedAt = r.GetDateTime("created_at"),
    };
}
