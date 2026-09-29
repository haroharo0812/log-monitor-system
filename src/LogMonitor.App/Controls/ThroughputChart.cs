using System.Drawing.Drawing2D;

namespace LogMonitor.App.Controls;

/// <summary>
/// 送受信スループットの推移を描く簡易グラフ。
/// 外部ライブラリを使わず、直近 N 点を折れ線で描画する。
/// </summary>
public sealed class ThroughputChart : Control
{
    private readonly List<(decimal Rx, decimal Tx)> _samples = [];
    private int _capacity = 120;

    public ThroughputChart()
    {
        DoubleBuffered = true;
        BackColor = UiTheme.Surface;
        SetStyle(ControlStyles.ResizeRedraw, true);
    }

    /// <summary>保持する点の数。</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int Capacity
    {
        get => _capacity;
        set => _capacity = Math.Max(10, value);
    }

    public void AddSample(decimal rxMbps, decimal txMbps)
    {
        _samples.Add((rxMbps, txMbps));
        while (_samples.Count > _capacity)
        {
            _samples.RemoveAt(0);
        }

        Invalidate();
    }

    public void Clear()
    {
        _samples.Clear();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);

        var rect = new Rectangle(46, 8, Math.Max(10, Width - 56), Math.Max(10, Height - 30));
        using var borderPen = new Pen(UiTheme.Border);
        g.DrawRectangle(borderPen, rect);

        var max = 1m;
        foreach (var (rx, tx) in _samples)
        {
            max = Math.Max(max, Math.Max(rx, tx));
        }

        max = RoundUpScale(max);

        // 目盛り
        using var gridPen = new Pen(Color.FromArgb(235, 238, 242));
        using var textBrush = new SolidBrush(UiTheme.SubText);
        for (var i = 0; i <= 4; i++)
        {
            var y = rect.Bottom - rect.Height * i / 4;
            g.DrawLine(gridPen, rect.Left, y, rect.Right, y);
            var label = (max * i / 4).ToString(max < 10m ? "N2" : "N0");
            g.DrawString(label, UiTheme.SubtitleFont, textBrush, 2, y - 8);
        }

        g.DrawString("Mbps", UiTheme.SubtitleFont, textBrush, 2, rect.Bottom + 6);

        if (_samples.Count < 2)
        {
            g.DrawString("測定を開始すると推移を表示します。", UiTheme.BaseFont, textBrush, rect.Left + 12, rect.Top + rect.Height / 2 - 8);
            DrawLegend(g, rect);
            return;
        }

        DrawSeries(g, rect, max, true);
        DrawSeries(g, rect, max, false);
        DrawLegend(g, rect);
    }

    private void DrawSeries(Graphics g, Rectangle rect, decimal max, bool receive)
    {
        var points = new PointF[_samples.Count];
        var step = (float)rect.Width / Math.Max(1, _capacity - 1);

        for (var i = 0; i < _samples.Count; i++)
        {
            var value = receive ? _samples[i].Rx : _samples[i].Tx;
            var ratio = max <= 0 ? 0f : (float)(value / max);
            points[i] = new PointF(
                rect.Left + i * step,
                rect.Bottom - ratio * rect.Height);
        }

        using var pen = new Pen(receive ? UiTheme.Accent : UiTheme.Good, 2f);
        g.DrawLines(pen, points);
    }

    private static void DrawLegend(Graphics g, Rectangle rect)
    {
        using var rxBrush = new SolidBrush(UiTheme.Accent);
        using var txBrush = new SolidBrush(UiTheme.Good);
        using var textBrush = new SolidBrush(UiTheme.SubText);

        g.FillRectangle(rxBrush, rect.Right - 150, rect.Top + 6, 12, 3);
        g.DrawString("受信", UiTheme.SubtitleFont, textBrush, rect.Right - 134, rect.Top);
        g.FillRectangle(txBrush, rect.Right - 80, rect.Top + 6, 12, 3);
        g.DrawString("送信", UiTheme.SubtitleFont, textBrush, rect.Right - 64, rect.Top);
    }

    /// <summary>縦軸の最大値を切りの良い値へ丸める。</summary>
    internal static decimal RoundUpScale(decimal value)
    {
        if (value <= 1m)
        {
            return 1m;
        }

        decimal[] steps = [1, 2, 5, 10, 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000];
        foreach (var step in steps)
        {
            if (value <= step)
            {
                return step;
            }
        }

        return Math.Ceiling(value / 10000m) * 10000m;
    }
}
