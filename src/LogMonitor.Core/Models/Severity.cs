namespace LogMonitor.Core.Models;

/// <summary>重大度。数値が大きいほど深刻（DB の m_severity.severity_rank と一致させる）。</summary>
public sealed record SeverityInfo(string Code, string Name, int Rank, string ColorHex);

/// <summary>
/// 重大度コードと順位の対応。ログ行から重大度を推定する処理もここに置く。
/// </summary>
public static class Severity
{
    public const string Trace = "TRACE";
    public const string Debug = "DEBUG";
    public const string Info = "INFO";
    public const string Notice = "NOTICE";
    public const string Warn = "WARN";
    public const string Error = "ERROR";
    public const string Critical = "CRITICAL";
    public const string Fatal = "FATAL";

    private static readonly SeverityInfo[] All =
    [
        new(Trace,    "トレース", 10, "#9E9E9E"),
        new(Debug,    "デバッグ", 20, "#78909C"),
        new(Info,     "情報",     30, "#2E7D32"),
        new(Notice,   "注意",     40, "#00796B"),
        new(Warn,     "警告",     50, "#F9A825"),
        new(Error,    "エラー",   60, "#E65100"),
        new(Critical, "重大",     70, "#C62828"),
        new(Fatal,    "致命的",   80, "#B71C1C"),
    ];

    /// <summary>ログ本文に現れる表記ゆれ → 正規コード。</summary>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TRACE"] = Trace,
        ["TRC"] = Trace,
        ["VERBOSE"] = Trace,
        ["DEBUG"] = Debug,
        ["DBG"] = Debug,
        ["INFO"] = Info,
        ["INFORMATION"] = Info,
        ["INFORMATIONAL"] = Info,
        ["INF"] = Info,
        ["NOTICE"] = Notice,
        ["WARN"] = Warn,
        ["WARNING"] = Warn,
        ["WRN"] = Warn,
        ["ERROR"] = Error,
        ["ERR"] = Error,
        ["SEVERE"] = Error,
        ["EXCEPTION"] = Error,
        ["CRITICAL"] = Critical,
        ["CRIT"] = Critical,
        ["ALERT"] = Critical,
        ["FATAL"] = Fatal,
        ["EMERGENCY"] = Fatal,
        ["EMERG"] = Fatal,
        ["致命的"] = Fatal,
        ["重大"] = Critical,
        ["エラー"] = Error,
        ["警告"] = Warn,
        ["情報"] = Info,
    };

    public static IReadOnlyList<SeverityInfo> List => All;

    /// <summary>未知のコードは INFO 相当として扱う。</summary>
    public static SeverityInfo Resolve(string? code)
    {
        if (!string.IsNullOrWhiteSpace(code))
        {
            var normalized = Normalize(code);
            foreach (var item in All)
            {
                if (string.Equals(item.Code, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    return item;
                }
            }
        }

        return All[2];
    }

    /// <summary>表記ゆれを正規コードへ寄せる。該当がなければ大文字化して返す。</summary>
    public static string Normalize(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return Info;
        }

        var trimmed = token.Trim().Trim('[', ']', '(', ')', '<', '>', ':', '-');
        return Aliases.TryGetValue(trimmed, out var code) ? code : trimmed.ToUpperInvariant();
    }

    public static int RankOf(string? code) => Resolve(code).Rank;

    public static string NameOf(string? code) => Resolve(code).Name;

    public static string ColorOf(string? code) => Resolve(code).ColorHex;

    /// <summary>code が minimum 以上の深刻度か。</summary>
    public static bool IsAtLeast(string? code, string? minimum)
        => string.IsNullOrWhiteSpace(minimum) || RankOf(code) >= RankOf(minimum);
}
