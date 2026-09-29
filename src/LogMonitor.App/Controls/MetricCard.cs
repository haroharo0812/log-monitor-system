namespace LogMonitor.App.Controls;

/// <summary>ダッシュボードの数値カード。見出し・大きな数値・補足の 3 段構成。</summary>
public sealed class MetricCard : Panel
{
    private readonly Label _caption = new()
    {
        Dock = DockStyle.Top,
        Height = 20,
        Font = UiTheme.BoldFont,
        ForeColor = UiTheme.SubText,
    };

    private readonly Label _value = new()
    {
        Dock = DockStyle.Top,
        Height = 38,
        Font = UiTheme.MetricFont,
        ForeColor = UiTheme.HeaderText,
    };

    private readonly Label _note = new()
    {
        Dock = DockStyle.Fill,
        Font = UiTheme.SubtitleFont,
        ForeColor = UiTheme.SubText,
    };

    public MetricCard(string caption)
    {
        BackColor = UiTheme.Surface;
        Padding = new Padding(14, 10, 14, 10);
        Margin = new Padding(0, 0, 12, 12);
        Dock = DockStyle.Fill;

        _caption.Text = caption;
        Controls.Add(_note);
        Controls.Add(_value);
        Controls.Add(_caption);

        Paint += (sender, e) =>
        {
            if (sender is Control control)
            {
                using var pen = new Pen(UiTheme.Border);
                e.Graphics.DrawRectangle(pen, 0, 0, control.Width - 1, control.Height - 1);
            }
        };
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Caption
    {
        get => _caption.Text;
        set => _caption.Text = value;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Value
    {
        get => _value.Text;
        set => _value.Text = value;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color ValueColor
    {
        get => _value.ForeColor;
        set => _value.ForeColor = value;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Note
    {
        get => _note.Text;
        set => _note.Text = value;
    }

    public void Set(string value, string note, Color? color = null)
    {
        Value = value;
        Note = note;
        ValueColor = color ?? UiTheme.HeaderText;
    }
}
