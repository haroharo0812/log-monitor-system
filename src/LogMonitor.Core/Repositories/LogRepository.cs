using System.Text;
using LogMonitor.Core.Data;
using LogMonitor.Core.Models;
using LogMonitor.Core.Services;
using Microsoft.Data.SqlClient;

namespace LogMonitor.Core.Repositories;

/// <summary>収集したログの書き込みと検索。</summary>
public sealed class LogRepository
{
    private readonly SqlDatabase _db;

    public LogRepository(SqlDatabase db) => _db = db;

    /// <summary>
    /// ログをまとめて登録し、採番された log_id を各エントリへ書き戻す。
    /// 1 トランザクションで流すことで、取りこぼしと部分登録を防ぐ。
    /// </summary>
    public int InsertBatch(IReadOnlyList<LogEntry> entries)
    {
        if (entries.Count == 0)
        {
            return 0;
        }

        return _db.RunInTransaction((connection, transaction) =>
        {
            var inserted = 0;
            foreach (var entry in entries)
            {
                entry.LogId = SqlDatabase.ExecuteScalar<long>(connection, transaction,
                    """
                    INSERT INTO dbo.t_log_entry
                        (server_id, source_id, session_id, occurred_at, received_at, severity_code, severity_rank,
                         host_name, source_name, message, raw_line)
                    OUTPUT INSERTED.log_id
                    VALUES
                        (@ServerId, @SourceId, @SessionId, @OccurredAt, @ReceivedAt, @SeverityCode, @SeverityRank,
                         @HostName, @SourceName, @Message, @RawLine);
                    """,
                    new
                    {
                        ServerId = (object?)entry.ServerId ?? DBNull.Value,
                        SourceId = (object?)entry.SourceId ?? DBNull.Value,
                        SessionId = (object?)entry.SessionId ?? DBNull.Value,
                        entry.OccurredAt,
                        entry.ReceivedAt,
                        entry.SeverityCode,
                        entry.SeverityRank,
                        HostName = (object?)entry.HostName ?? DBNull.Value,
                        SourceName = (object?)entry.SourceName ?? DBNull.Value,
                        Message = LogLineParser.Truncate(entry.Message, 2000),
                        RawLine = (object?)LogLineParser.Truncate(entry.RawLine, 4000) ?? DBNull.Value,
                    });
                inserted++;
            }

            return inserted;
        });
    }

    public List<LogEntry> Search(LogSearchCondition condition)
    {
        var sql = new StringBuilder(
            """
            SELECT TOP (@MaxRows) log_id, occurred_at, received_at, severity_code, severity_rank, severity_name,
                   server_id, server_name, source_id, source_name, host_name, message, raw_line
              FROM dbo.v_log_entry
             WHERE 1 = 1
            """);

        var parameters = new List<SqlParameter>
        {
            new("@MaxRows", condition.MaxRows <= 0 ? 500 : condition.MaxRows),
        };

        if (condition.ServerId is > 0)
        {
            sql.AppendLine(" AND server_id = @ServerId");
            parameters.Add(new SqlParameter("@ServerId", condition.ServerId.Value));
        }

        if (condition.SourceId is > 0)
        {
            sql.AppendLine(" AND source_id = @SourceId");
            parameters.Add(new SqlParameter("@SourceId", condition.SourceId.Value));
        }

        if (!string.IsNullOrWhiteSpace(condition.MinSeverity))
        {
            sql.AppendLine(" AND severity_rank >= @MinRank");
            parameters.Add(new SqlParameter("@MinRank", Severity.RankOf(condition.MinSeverity)));
        }

        if (!string.IsNullOrWhiteSpace(condition.Keyword))
        {
            sql.AppendLine(" AND (message LIKE @Keyword OR raw_line LIKE @Keyword)");
            parameters.Add(new SqlParameter("@Keyword", "%" + condition.Keyword.Trim() + "%"));
        }

        if (condition.From is not null)
        {
            sql.AppendLine(" AND occurred_at >= @From");
            parameters.Add(new SqlParameter("@From", condition.From.Value));
        }

        if (condition.To is not null)
        {
            sql.AppendLine(" AND occurred_at <= @To");
            parameters.Add(new SqlParameter("@To", condition.To.Value));
        }

        sql.AppendLine(" ORDER BY log_id DESC;");

        using var connection = _db.OpenConnection();
        using var command = new SqlCommand(sql.ToString(), connection) { CommandTimeout = 60 };
        command.Parameters.AddRange(parameters.ToArray());
        using var reader = command.ExecuteReader();

        var list = new List<LogEntry>();
        while (reader.Read())
        {
            list.Add(MapEntry(reader));
        }

        return list;
    }

    /// <summary>ルール判定に使う「期間内の一致件数」を DB 側で数える。</summary>
    public int CountInWindow(int? serverId, int? sourceId, string? minSeverity, DateTime from, DateTime to)
    {
        var sql = new StringBuilder("SELECT COUNT(*) FROM dbo.t_log_entry WHERE received_at >= @From AND received_at <= @To");
        var parameters = new List<SqlParameter>
        {
            new("@From", from),
            new("@To", to),
        };

        if (serverId is > 0)
        {
            sql.Append(" AND server_id = @ServerId");
            parameters.Add(new SqlParameter("@ServerId", serverId.Value));
        }

        if (sourceId is > 0)
        {
            sql.Append(" AND source_id = @SourceId");
            parameters.Add(new SqlParameter("@SourceId", sourceId.Value));
        }

        if (!string.IsNullOrWhiteSpace(minSeverity))
        {
            sql.Append(" AND severity_rank >= @MinRank");
            parameters.Add(new SqlParameter("@MinRank", Severity.RankOf(minSeverity)));
        }

        using var connection = _db.OpenConnection();
        using var command = new SqlCommand(sql.ToString(), connection);
        command.Parameters.AddRange(parameters.ToArray());
        return Convert.ToInt32(command.ExecuteScalar() ?? 0);
    }

    /// <summary>直近 N 時間の重大度別件数（ダッシュボード用）。</summary>
    public List<(string SeverityCode, int Count)> CountBySeverity(int hours)
        => _db.Query(
            """
            SELECT severity_code, COUNT(*) AS cnt
              FROM dbo.t_log_entry
             WHERE received_at >= DATEADD(hour, -@Hours, SYSDATETIME())
             GROUP BY severity_code;
            """,
            r => (r.GetString("severity_code"), r.GetInt("cnt")),
            new { Hours = hours });

    public long TotalCount() => _db.ExecuteScalar<long>("SELECT COUNT_BIG(*) FROM dbo.t_log_entry;");

    /// <summary>保持期間を過ぎたログを削除する。0 以下なら何もしない。</summary>
    public int PurgeOlderThan(int retentionDays)
    {
        if (retentionDays <= 0)
        {
            return 0;
        }

        return _db.Execute(
            "DELETE FROM dbo.t_log_entry WHERE received_at < DATEADD(day, -@Days, SYSDATETIME());",
            new { Days = retentionDays });
    }

    private static LogEntry MapEntry(SqlDataReader r) => new()
    {
        LogId = r.GetLong("log_id"),
        OccurredAt = r.GetDateTime("occurred_at"),
        ReceivedAt = r.GetDateTime("received_at"),
        SeverityCode = r.GetString("severity_code"),
        SeverityRank = r.GetInt("severity_rank"),
        ServerId = r.GetNullableInt("server_id"),
        ServerName = r.GetNullableString("server_name"),
        SourceId = r.GetNullableInt("source_id"),
        SourceName = r.GetNullableString("source_name"),
        HostName = r.GetNullableString("host_name"),
        Message = r.GetString("message"),
        RawLine = r.GetNullableString("raw_line"),
    };
}
