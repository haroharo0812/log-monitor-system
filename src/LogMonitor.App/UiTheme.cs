using LogMonitor.Core.Models;

namespace LogMonitor.App;

/// <summary>画面全体で使う配色・書式・共通部品の生成。</summary>
public static class UiTheme
{
    public static readonly Color Background = Color.FromArgb(245, 247, 250);
    public static readonly Color Surface = Color.White;
    public static readonly Color NavBackground = Color.FromArgb(31, 41, 55);
    public static readonly Color NavHover = Color.FromArgb(55, 65, 81);
    public static readonly Color NavSelected = Color.FromArgb(37, 99, 235);
    public static readonly Color NavText = Color.FromArgb(229, 231, 235);
    public static readonly Color HeaderText = Color.FromArgb(17, 24, 39);
    public static readonly Color SubText = Color.FromArgb(107, 114, 128);
    public static readonly Color Border = Color.FromArgb(209, 213, 219);
    public static readonly Color Accent = Color.FromArgb(37, 99, 235);
    public static readonly Color Good = Color.FromArgb(22, 128, 61);
    public static readonly Color Warn = Color.FromArgb(202, 138, 4);
    public static readonly Color Danger = Color.FromArgb(185, 28, 28);
    public static readonly Color GridAlternate = Color.FromArgb(249, 250, 251);

    public static readonly Font BaseFont = new("Yu Gothic UI", 9F);
    public static readonly Font BoldFont = new("Yu Gothic UI", 9F, FontStyle.Bold);
    public static readonly Font TitleFont = new("Yu Gothic UI", 14F, FontStyle.Bold);
    public static readonly Font SubtitleFont = new("Yu Gothic UI", 9F);
    public static readonly Font MetricFont = new("Yu Gothic UI", 20F, FontStyle.Bold);
    public static readonly Font MonospaceFont = new("Consolas", 9F);

    /// <summary>一覧の見た目を揃える。</summary>
    public static DataGridView CreateGrid()
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            ReadOnly = true,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            RowHeadersVisible = false,
            BackgroundColor = Surface,
            BorderStyle = BorderStyle.None,
            EnableHeadersVisualStyles = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            ColumnHeadersHeight = 30,
            Font = BaseFont,
        };

        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(243, 244, 246);
        grid.ColumnHeadersDefaultCellStyle.ForeColor = HeaderText;
        grid.ColumnHeadersDefaultCellStyle.Font = BoldFont;
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 6, 0);
        grid.DefaultCellStyle.Padding = new Padding(6, 2, 6, 2);
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(219, 234, 254);
        grid.DefaultCellStyle.SelectionForeColor = HeaderText;
        grid.AlternatingRowsDefaultCellStyle.BackColor = GridAlternate;
        grid.RowTemplate.Height = 26;
        return grid;
    }

    public static Button CreateButton(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = false,
            Height = 30,
            Width = Math.Max(96, TextRenderer.MeasureText(text, BaseFont).Width + 28),
            FlatStyle = FlatStyle.Flat,
            Font = BaseFont,
            BackColor = primary ? Accent : Surface,
            ForeColor = primary ? Color.White : HeaderText,
            Cursor = Cursors.Hand,
            Margin = new Padding(0, 0, 8, 0),
        };

        button.FlatAppearance.BorderColor = primary ? Accent : Border;
        button.FlatAppearance.BorderSize = 1;
        return button;
    }

    public static Label CreateTitle(string text) => new()
    {
        Text = text,
        Font = TitleFont,
        ForeColor = HeaderText,
        AutoSize = true,
    };

    public static Label CreateCaption(string text) => new()
    {
        Text = text,
        Font = SubtitleFont,
        ForeColor = SubText,
        AutoSize = true,
    };

    /// <summary>枠付きの白いパネル（カード）。</summary>
    public static Panel CreateCard(string? title = null)
    {
        var panel = new Panel
        {
            BackColor = Surface,
            Padding = new Padding(12),
            Margin = new Padding(0, 0, 12, 12),
        };
        panel.Paint += (sender, e) =>
        {
            if (sender is Control control)
            {
                using var pen = new Pen(Border);
                e.Graphics.DrawRectangle(pen, 0, 0, control.Width - 1, control.Height - 1);
            }
        };

        if (!string.IsNullOrEmpty(title))
        {
            var label = new Label
            {
                Text = title,
                Font = BoldFont,
                ForeColor = SubText,
                Dock = DockStyle.Top,
                Height = 22,
            };
            panel.Controls.Add(label);
        }

        return panel;
    }

    /// <summary>重大度に対応する文字色。</summary>
    public static Color SeverityColor(string? severityCode)
    {
        var hex = Severity.ColorOf(severityCode);
        try
        {
            return ColorTranslator.FromHtml(hex);
        }
        catch (Exception)
        {
            return HeaderText;
        }
    }

    /// <summary>健全性レベルに対応する色。</summary>
    public static Color HealthColor(string? level) => level switch
    {
        "good" => Good,
        "notice" => Color.FromArgb(13, 148, 136),
        "warn" => Warn,
        "critical" or "down" => Danger,
        _ => SubText,
    };

    /// <summary>重大度列を色付けする共通ハンドラ。</summary>
    public static void ApplySeverityColoring(DataGridView grid, string severityColumnName)
    {
        grid.CellFormatting += (sender, e) =>
        {
            if (e.RowIndex < 0 || grid.Columns[e.ColumnIndex].Name != severityColumnName)
            {
                return;
            }

            var code = Convert.ToString(grid.Rows[e.RowIndex].Cells[severityColumnName].Value);
            e.CellStyle!.ForeColor = SeverityColor(code);
            e.CellStyle.Font = BoldFont;
        };
    }
}
