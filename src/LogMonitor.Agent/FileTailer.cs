using System.Text;
using LogMonitor.Core.Models;
using LogMonitor.Core.Services;

namespace LogMonitor.Agent;

/// <summary>
/// ログファイルの追記を追いかける（tail -f 相当）。
/// ・起動時は既定で末尾から読む（過去ログの再送を避ける）
/// ・ローテーションでサイズが縮んだら先頭から読み直す
/// ・書き込み中のファイルも読めるよう共有モードで開く
/// </summary>
public sealed class FileTailer
{
    private readonly SourceConfig _source;
    private readonly string _path;
    private readonly Encoding _encoding;
    private long _position;
    private bool _initialized;
    private string _pendingPartialLine = string.Empty;

    public FileTailer(SourceConfig source, string resolvedPath)
    {
        _source = source;
        _path = resolvedPath;
        _encoding = ResolveEncoding(source.Encoding);
    }

    public string SourceName => _source.Name;

    public string Path => _path;

    /// <summary>直近の読み取りで発生した問題（画面表示用）。</summary>
    public string? LastError { get; private set; }

    public static Encoding ResolveEncoding(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return new UTF8Encoding(false);
        }

        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(name);
        }
        catch (Exception)
        {
            return new UTF8Encoding(false);
        }
    }

    /// <summary>新しく追記された行を読み出す。</summary>
    public List<AgentLogItem> ReadNewLines()
    {
        var items = new List<AgentLogItem>();

        try
        {
            if (!File.Exists(_path))
            {
                LastError = "ファイルが存在しません。";
                _initialized = false;
                _position = 0;
                return items;
            }

            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            if (!_initialized)
            {
                _position = _source.ReadFromBeginning ? 0 : stream.Length;
                _initialized = true;
            }

            if (stream.Length < _position)
            {
                // ローテーションされた（または切り詰められた）とみなして先頭から
                _position = 0;
                _pendingPartialLine = string.Empty;
            }

            if (stream.Length == _position)
            {
                LastError = null;
                return items;
            }

            stream.Seek(_position, SeekOrigin.Begin);
            using var reader = new StreamReader(stream, _encoding, detectEncodingFromByteOrderMarks: _position == 0);

            var text = reader.ReadToEnd();
            _position = stream.Length;

            var combined = _pendingPartialLine + text;
            _pendingPartialLine = string.Empty;

            // 最終行が改行で終わっていない場合は「書き込み途中」とみなして次回へ繰り越す
            var endsWithNewLine = combined.EndsWith('\n') || combined.EndsWith('\r');
            var lines = combined.Split('\n');
            var count = endsWithNewLine ? lines.Length : lines.Length - 1;
            if (!endsWithNewLine && lines.Length > 0)
            {
                _pendingPartialLine = lines[^1];
            }

            var now = DateTime.Now;
            var minRank = Severity.RankOf(_source.MinSeverity);

            for (var i = 0; i < count; i++)
            {
                var line = lines[i].TrimEnd('\r');
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                var parsed = LogLineParser.Parse(line, now);
                if (Severity.RankOf(parsed.Severity) < minRank)
                {
                    continue;
                }

                items.Add(new AgentLogItem
                {
                    SourceName = _source.Name,
                    Timestamp = new DateTimeOffset(parsed.Timestamp, TimeZoneInfo.Local.GetUtcOffset(parsed.Timestamp)),
                    Severity = parsed.Severity,
                    Message = LogLineParser.Truncate(parsed.Message, 2000),
                    RawLine = LogLineParser.Truncate(parsed.RawLine, 4000),
                });
            }

            LastError = null;
        }
        catch (IOException ex)
        {
            LastError = ex.Message;
        }
        catch (UnauthorizedAccessException ex)
        {
            LastError = "アクセス権がありません: " + ex.Message;
        }

        return items;
    }
}
