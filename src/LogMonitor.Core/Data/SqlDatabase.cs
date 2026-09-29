using System.Data;
using Microsoft.Data.SqlClient;

namespace LogMonitor.Core.Data;

/// <summary>
/// SQL Server への薄いデータアクセス層。
/// SQL は呼び出し側に書き、値は必ず名前付きパラメータで渡す（SQL インジェクション対策）。
/// </summary>
public sealed class SqlDatabase
{
    public SqlDatabase(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("接続文字列が指定されていません。", nameof(connectionString));
        }

        ConnectionString = connectionString;
    }

    public string ConnectionString { get; }

    /// <summary>接続先の表示用文字列（パスワードは含めない）。</summary>
    public string DescribeTarget()
    {
        var builder = new SqlConnectionStringBuilder(ConnectionString);
        return $"{builder.DataSource} / {builder.InitialCatalog}";
    }

    public SqlConnection OpenConnection()
    {
        var connection = new SqlConnection(ConnectionString);
        connection.Open();
        return connection;
    }

    /// <summary>接続確認。失敗した場合は例外メッセージを返す。</summary>
    public bool TryConnect(out string message)
    {
        try
        {
            using var connection = OpenConnection();
            using var command = new SqlCommand("SELECT 1", connection);
            command.ExecuteScalar();
            message = $"接続成功: {DescribeTarget()}";
            return true;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return false;
        }
    }

    public List<T> Query<T>(string sql, Func<SqlDataReader, T> map, object? parameters = null)
    {
        using var connection = OpenConnection();
        return Query(connection, null, sql, map, parameters);
    }

    public static List<T> Query<T>(SqlConnection connection, SqlTransaction? transaction, string sql,
        Func<SqlDataReader, T> map, object? parameters = null)
    {
        using var command = CreateCommand(connection, transaction, sql, parameters);
        using var reader = command.ExecuteReader();
        var list = new List<T>();
        while (reader.Read())
        {
            list.Add(map(reader));
        }

        return list;
    }

    public T? QuerySingle<T>(string sql, Func<SqlDataReader, T> map, object? parameters = null) where T : class
        => Query(sql, map, parameters).FirstOrDefault();

    public int Execute(string sql, object? parameters = null)
    {
        using var connection = OpenConnection();
        using var command = CreateCommand(connection, null, sql, parameters);
        return command.ExecuteNonQuery();
    }

    public T? ExecuteScalar<T>(string sql, object? parameters = null)
    {
        using var connection = OpenConnection();
        return ExecuteScalar<T>(connection, null, sql, parameters);
    }

    public static T? ExecuteScalar<T>(SqlConnection connection, SqlTransaction? transaction, string sql, object? parameters = null)
    {
        using var command = CreateCommand(connection, transaction, sql, parameters);
        var value = command.ExecuteScalar();
        if (value is null or DBNull)
        {
            return default;
        }

        // Nullable<T> を指定されたときは基になる型へ変換する
        var targetType = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return (T)Convert.ChangeType(value, targetType);
    }

    public static int Execute(SqlConnection connection, SqlTransaction? transaction, string sql, object? parameters = null)
    {
        using var command = CreateCommand(connection, transaction, sql, parameters);
        return command.ExecuteNonQuery();
    }

    /// <summary>トランザクション内で複数の更新をまとめて実行する。</summary>
    public T RunInTransaction<T>(Func<SqlConnection, SqlTransaction, T> action)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction(IsolationLevel.ReadCommitted);
        try
        {
            var result = action(connection, transaction);
            transaction.Commit();
            return result;
        }
        catch
        {
            try
            {
                transaction.Rollback();
            }
            catch
            {
                // ロールバック自体の失敗は元の例外を優先するため無視する
            }

            throw;
        }
    }

    public void RunInTransaction(Action<SqlConnection, SqlTransaction> action)
        => RunInTransaction<object?>((c, t) =>
        {
            action(c, t);
            return null;
        });

    internal static SqlCommand CreateCommand(SqlConnection connection, SqlTransaction? transaction, string sql, object? parameters)
    {
        var command = new SqlCommand(sql, connection, transaction)
        {
            CommandTimeout = 60,
        };
        AddParameters(command, parameters);
        return command;
    }

    /// <summary>匿名型のプロパティを @名前 のパラメータとして追加する。</summary>
    internal static void AddParameters(SqlCommand command, object? parameters)
    {
        if (parameters is null)
        {
            return;
        }

        foreach (var property in parameters.GetType().GetProperties())
        {
            var value = property.GetValue(parameters);
            var parameter = command.Parameters.AddWithValue("@" + property.Name, value ?? DBNull.Value);
            switch (value)
            {
                case DateTime:
                    parameter.SqlDbType = SqlDbType.DateTime2;
                    break;
                case decimal:
                    parameter.SqlDbType = SqlDbType.Decimal;
                    parameter.Precision = 18;
                    parameter.Scale = 3;
                    break;
            }
        }
    }
}

/// <summary>SqlDataReader から NULL 安全に値を取り出す拡張メソッド。</summary>
public static class SqlDataReaderExtensions
{
    public static int GetInt(this SqlDataReader reader, string name)
        => Convert.ToInt32(reader.GetValue(reader.GetOrdinal(name)));

    public static int GetIntOrDefault(this SqlDataReader reader, string name, int defaultValue = 0)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? defaultValue : Convert.ToInt32(reader.GetValue(ordinal));
    }

    public static int? GetNullableInt(this SqlDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : Convert.ToInt32(reader.GetValue(ordinal));
    }

    public static long GetLong(this SqlDataReader reader, string name)
        => Convert.ToInt64(reader.GetValue(reader.GetOrdinal(name)));

    public static long GetLongOrDefault(this SqlDataReader reader, string name, long defaultValue = 0)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? defaultValue : Convert.ToInt64(reader.GetValue(ordinal));
    }

    public static long? GetNullableLong(this SqlDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : Convert.ToInt64(reader.GetValue(ordinal));
    }

    public static decimal? GetNullableDecimal(this SqlDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : Convert.ToDecimal(reader.GetValue(ordinal));
    }

    public static decimal GetDecimalOrDefault(this SqlDataReader reader, string name, decimal defaultValue = 0m)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? defaultValue : Convert.ToDecimal(reader.GetValue(ordinal));
    }

    public static string GetString(this SqlDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? string.Empty : Convert.ToString(reader.GetValue(ordinal)) ?? string.Empty;
    }

    public static string? GetNullableString(this SqlDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : Convert.ToString(reader.GetValue(ordinal));
    }

    public static bool GetBool(this SqlDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return !reader.IsDBNull(ordinal) && Convert.ToBoolean(reader.GetValue(ordinal));
    }

    public static DateTime GetDateTime(this SqlDataReader reader, string name)
        => Convert.ToDateTime(reader.GetValue(reader.GetOrdinal(name)));

    public static DateTime? GetNullableDateTime(this SqlDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : Convert.ToDateTime(reader.GetValue(ordinal));
    }
}
