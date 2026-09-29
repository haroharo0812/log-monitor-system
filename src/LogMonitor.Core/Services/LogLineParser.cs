using System.Globalization;
using System.Text.RegularExpressions;
using LogMonitor.Core.Models;

namespace LogMonitor.Core.Services;

/// <summary>ログ 1 行を解析した結果。</summary>
public sealed record ParsedLogLine(DateTime Timestamp, bool TimestampFound, string Severity, string Message, string RawLine);

/// <summary>
/// ログ行から「発生日時」と「重大度」を推定する。
/// 現場のログは書式が揃わないため、代表的な書式を順に当てて、
/// 当たらなければ読み取り時刻と INFO を採用する（取りこぼしを出さない方針）。
/// </summary>
public static partial class LogLineParser
{
    // 2026-09-22 10:20:30.123 / 2026-09-22T10:20:30 / 2026/09/22 10:20:30
    [GeneratedRegex(@"(?<ts>\d{4}[-/]\d{2}[-/]\d{2}[ T]\d{2}:\d{2}:\d{2}(?:[.,]\d{1,7})?)", RegexOptions.Compiled)]
    private static partial Regex IsoTimestampRegex();

    // Sep 22 10:20:30 （syslog 形式）
    [GeneratedRegex(@"^(?<mon>[A-Z][a-z]{2})\s+(?<day>\d{1,2})\s+(?<time>\d{2}:\d{2}:\d{2})", RegexOptions.Compiled)]
    private static partial Regex SyslogTimestampRegex();

    // [ERROR] / ERROR: / |ERROR| / <ERROR>
    [GeneratedRegex(@"(?<=^|[\s\[\|\<\(])(?<sev>TRACE|DEBUG|INFO(?:RMATION)?|NOTICE|WARN(?:ING)?|ERROR|ERR|CRITICAL|CRIT|FATAL|SEVERE|EMERGENCY)(?=$|[\s\]\|\>\):])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex SeverityRegex();

    // 例外らしさの判定（重大度表記が無いログ向け）
    [GeneratedRegex(@"(Unhandled\s+exception|System\.[A-Za-z]+Exception|Stack\s*trace|例外が発生)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex ExceptionRegex();

    private static readonly string[] TimestampFormats =
    [
        "yyyy-MM-dd HH:mm:ss.fff", "yyyy-MM-dd HH:mm:ss,fff", "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-ddTHH:mm:ss.fff", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.fffffff",
        "yyyy/MM/dd HH:mm:ss.fff", "yyyy/MM/dd HH:mm:ss", "yyyy/MM/ddTHH:mm:ss",
    ];

    /// <summary>1 行を解析する。</summary>
    /// <param name="line">ログ行。</param>
    /// <param name="fallbackTime">日時が取れなかったときに使う時刻。</param>
    /// <param name="defaultSeverity">重大度が取れなかったときの既定値。</param>
    public static ParsedLogLine Parse(string line, DateTime fallbackTime, string defaultSeverity = Severity.Info)
    {
        var raw = line ?? string.Empty;
        var trimmed = raw.TrimEnd('\r', '\n');

        var timestamp = fallbackTime;
        var found = false;

        var match = IsoTimestampRegex().Match(trimmed);
        if (match.Success)
        {
            var text = match.Groups["ts"].Value.Replace(',', '.');
            if (DateTime.TryParseExact(text, TimestampFormats, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var parsed)
                || DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
            {
                timestamp = parsed;
                found = true;
            }
        }
        else
        {
            var syslog = SyslogTimestampRegex().Match(trimmed);
            if (syslog.Success)
            {
                var text = $"{syslog.Groups["mon"].Value} {syslog.Groups["day"].Value} {fallbackTime.Year} {syslog.Groups["time"].Value}";
                if (DateTime.TryParseExact(text, "MMM d yyyy HH:mm:ss", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var parsed))
                {
                    timestamp = parsed;
                    found = true;
                }
            }
        }

        var severity = defaultSeverity;
        var sevMatch = SeverityRegex().Match(trimmed);
        if (sevMatch.Success)
        {
            severity = Severity.Normalize(sevMatch.Groups["sev"].Value);
        }
        else if (ExceptionRegex().IsMatch(trimmed))
        {
            severity = Severity.Error;
        }

        var message = BuildMessage(trimmed, match.Success ? match.Value : null, sevMatch.Success ? sevMatch.Value : null);
        return new ParsedLogLine(timestamp, found, severity, message, trimmed);
    }

    /// <summary>日時と重大度の表記を取り除いた本文を作る。空になったら元の行を返す。</summary>
    private static string BuildMessage(string line, string? timestampText, string? severityText)
    {
        var work = line;
        if (!string.IsNullOrEmpty(timestampText))
        {
            var index = work.IndexOf(timestampText, StringComparison.Ordinal);
            if (index >= 0)
            {
                work = work.Remove(index, timestampText.Length);
            }
        }

        if (!string.IsNullOrEmpty(severityText))
        {
            var index = work.IndexOf(severityText, StringComparison.OrdinalIgnoreCase);
            if (index >= 0)
            {
                work = work.Remove(index, severityText.Length);
            }
        }

        work = work.Trim().Trim('[', ']', '|', '-', ':', ' ').Trim();
        return string.IsNullOrWhiteSpace(work) ? line.Trim() : work;
    }

    /// <summary>DB 列長に収まるよう文字列を切り詰める。</summary>
    public static string Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.Length <= maxLength ? value : value[..maxLength];
    }
}
