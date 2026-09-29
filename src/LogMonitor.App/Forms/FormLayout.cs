namespace LogMonitor.App.Forms;

/// <summary>入力ダイアログのレイアウトを組み立てる補助。ラベル＋入力欄を縦に積む。</summary>
public sealed class FormLayout
{
    private readonly TableLayoutPanel _table;

    public FormLayout()
    {
        _table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            AutoScroll = true,
            Padding = new Padding(16, 12, 16, 12),
            BackColor = UiTheme.Surface,
        };
        _table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160F));
        _table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
    }

    public Control Control => _table;

    public FormLayout Add(string label, Control input, int height = 28)
    {
        var caption = new Label
        {
            Text = label,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = UiTheme.BaseFont,
            ForeColor = UiTheme.HeaderText,
            Margin = new Padding(0, 4, 8, 4),
        };

        input.Dock = DockStyle.Fill;
        input.Font = UiTheme.BaseFont;
        input.Margin = new Padding(0, 4, 0, 4);

        var row = _table.RowCount;
        _table.RowCount = row + 1;
        _table.RowStyles.Add(new RowStyle(SizeType.Absolute, height + 8));
        _table.Controls.Add(caption, 0, row);
        _table.Controls.Add(input, 1, row);
        return this;
    }

    /// <summary>説明文など、1 行まるごと使う要素を追加する。</summary>
    public FormLayout AddFullWidth(Control control, int height = 28)
    {
        control.Dock = DockStyle.Fill;
        control.Font = UiTheme.BaseFont;
        control.Margin = new Padding(0, 4, 0, 4);

        var row = _table.RowCount;
        _table.RowCount = row + 1;
        _table.RowStyles.Add(new RowStyle(SizeType.Absolute, height + 8));
        _table.Controls.Add(control, 0, row);
        _table.SetColumnSpan(control, 2);
        return this;
    }

    public FormLayout AddNote(string text)
        => AddFullWidth(new Label
        {
            Text = text,
            ForeColor = UiTheme.SubText,
            Font = UiTheme.SubtitleFont,
            TextAlign = ContentAlignment.MiddleLeft,
        }, 22);

    /// <summary>OK / キャンセルのボタン行を作る。</summary>
    public static Panel CreateButtonBar(Form owner, Func<bool> onOk, string okText = "保存")
    {
        var panel = new Panel { Dock = DockStyle.Bottom, Height = 52, BackColor = UiTheme.Background };

        var ok = UiTheme.CreateButton(okText, primary: true);
        var cancel = UiTheme.CreateButton("キャンセル");
        ok.Width = 120;
        cancel.Width = 120;

        ok.Click += (_, _) =>
        {
            if (onOk())
            {
                owner.DialogResult = DialogResult.OK;
                owner.Close();
            }
        };

        cancel.Click += (_, _) =>
        {
            owner.DialogResult = DialogResult.Cancel;
            owner.Close();
        };

        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(16, 10, 16, 10),
            BackColor = Color.Transparent,
        };
        flow.Controls.Add(ok);
        flow.Controls.Add(cancel);
        panel.Controls.Add(flow);

        owner.AcceptButton = ok;
        owner.CancelButton = cancel;
        return panel;
    }

    /// <summary>ダイアログの共通設定。</summary>
    public static void Prepare(Form form, string title, int width, int height)
    {
        form.Text = title;
        form.StartPosition = FormStartPosition.CenterParent;
        form.FormBorderStyle = FormBorderStyle.FixedDialog;
        form.MaximizeBox = false;
        form.MinimizeBox = false;
        form.ClientSize = new Size(width, height);
        form.BackColor = UiTheme.Surface;
        form.Font = UiTheme.BaseFont;
    }
}
