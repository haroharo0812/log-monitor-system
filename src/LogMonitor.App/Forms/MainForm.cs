using LogMonitor.App.Views;
using LogMonitor.Core.Data;
using LogMonitor.Core.Services;

namespace LogMonitor.App.Forms;

/// <summary>
/// メイン画面。左のメニューで各機能に切り替える。
/// ログ収集（コレクタ）はこの画面が開いている間だけ動作する。
/// </summary>
public sealed class MainForm : Form
{
    private readonly AppServices _services;
    private readonly Panel _content = new() { Dock = DockStyle.Fill, BackColor = UiTheme.Background };
    private readonly Panel _navigation = new() { Dock = DockStyle.Left, Width = 216, BackColor = UiTheme.NavBackground };
    private readonly Label _title = new() { Font = UiTheme.TitleFont, ForeColor = UiTheme.HeaderText, AutoSize = true, Location = new Point(18, 12) };
    private readonly Label _description = new() { Font = UiTheme.SubtitleFont, ForeColor = UiTheme.SubText, AutoSize = true, Location = new Point(20, 40) };
    private readonly StatusStrip _status = new();
    private readonly ToolStripStatusLabel _collectorStatus = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripStatusLabel _dbStatus = new();
    private readonly Dictionary<string, WorkspaceView> _views = [];
    private readonly Dictionary<string, Button> _navButtons = [];
    private readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 2000 };

    private WorkspaceView? _current;

    public MainForm(AppServices services)
    {
        _services = services;

        Text = $"ログ監視システム － {services.OrganizationName}";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(1180, 760);
        Size = new Size(1500, 950);
        BackColor = UiTheme.Background;
        Font = UiTheme.BaseFont;

        BuildLayout();
        BuildNavigation();

        _statusTimer.Tick += (_, _) => UpdateStatusBar();
        Load += OnLoad;
        FormClosing += OnFormClosing;
    }

    /// <summary>現在表示している画面（検証ツールから参照する）。</summary>
    public WorkspaceView? CurrentView => _current;

    /// <summary>
    /// 起動時にログ収集を自動開始するか。
    /// 画面キャプチャ用の検証ツールでは、実行中のアプリとポートが衝突しないよう false にする。
    /// </summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool AutoStartCollector { get; set; } = true;

    private void BuildLayout()
    {
        var header = new Panel { Dock = DockStyle.Top, Height = 68, BackColor = UiTheme.Surface };
        header.Controls.Add(_title);
        header.Controls.Add(_description);
        header.Paint += (sender, e) =>
        {
            if (sender is Control control)
            {
                using var pen = new Pen(UiTheme.Border);
                e.Graphics.DrawLine(pen, 0, control.Height - 1, control.Width, control.Height - 1);
            }
        };

        _status.BackColor = UiTheme.Surface;
        _status.SizingGrip = false;
        _status.Items.Add(_collectorStatus);
        _status.Items.Add(_dbStatus);

        var container = new Panel { Dock = DockStyle.Fill };
        container.Controls.Add(_content);
        container.Controls.Add(header);

        Controls.Add(container);
        Controls.Add(_status);
        Controls.Add(_navigation);
    }

    private void BuildNavigation()
    {
        var brand = new Label
        {
            Text = "ログ監視システム",
            Dock = DockStyle.Top,
            Height = 68,
            ForeColor = Color.White,
            Font = new Font("Yu Gothic UI", 12F, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleCenter,
        };

        var items = new (string Key, string Text)[]
        {
            ("dashboard", "　ダッシュボード"),
            ("network", "　① 端末スキャン"),
            ("speed", "　② 回線速度・経路"),
            ("sqlhealth", "　③ SQL Server 診断"),
            ("collect", "　④ ログ収集"),
            ("alerts", "　⑤ 異常検知・通知"),
            ("settings", "　設定・マスタ"),
        };

        // 上から順に積むため逆順で追加する
        foreach (var (key, text) in items.Reverse())
        {
            var button = new Button
            {
                Text = text,
                Dock = DockStyle.Top,
                Height = 44,
                FlatStyle = FlatStyle.Flat,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = UiTheme.NavText,
                BackColor = UiTheme.NavBackground,
                Font = UiTheme.BaseFont,
                Cursor = Cursors.Hand,
                Tag = key,
            };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = UiTheme.NavHover;
            button.Click += (_, _) => NavigateTo(key);

            _navButtons[key] = button;
            _navigation.Controls.Add(button);
        }

        _navigation.Controls.Add(brand);
    }

    private void OnLoad(object? sender, EventArgs e)
    {
        _dbStatus.Text = "DB: " + _services.Database.DescribeTarget();

        _services.Collector.StatusMessage += OnCollectorStatusMessage;

        // 「起動時のみ収集する」方式のため、アプリ起動と同時にコレクタを立ち上げる
        if (AutoStartCollector && _services.Settings.GetBool(SettingKeys.CollectorAutoStart, true))
        {
            try
            {
                _services.Collector.Start();
                _services.Diagnostics.WriteOperation("collector", "アプリ起動時の自動開始", _services.Collector.Endpoint);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "ログ収集の待ち受けを開始できませんでした。" + Environment.NewLine + ex.Message,
                    "ログ監視システム", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        _statusTimer.Start();
        NavigateTo("dashboard");
        UpdateStatusBar();
    }

    private async void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        _statusTimer.Stop();
        _services.Collector.StatusMessage -= OnCollectorStatusMessage;

        try
        {
            await _services.Collector.StopAsync();
        }
        catch (Exception)
        {
            // 終了処理の失敗で閉じられなくならないようにする
        }
    }

    private void OnCollectorStatusMessage(object? sender, string message)
    {
        if (IsDisposed)
        {
            return;
        }

        try
        {
            BeginInvoke(UpdateStatusBar);
        }
        catch (Exception)
        {
            // 閉じた後の通知は無視する
        }
    }

    /// <summary>指定したキーの画面へ切り替える。</summary>
    public void NavigateTo(string key)
    {
        if (!_views.TryGetValue(key, out var view))
        {
            view = CreateView(key);
            _views[key] = view;
        }

        if (ReferenceEquals(_current, view))
        {
            return;
        }

        _current?.DeactivateView();

        _content.SuspendLayout();
        _content.Controls.Clear();
        _content.Controls.Add(view);
        _content.ResumeLayout();

        _current = view;
        _title.Text = view.ViewTitle;
        _description.Text = view.ViewDescription;

        foreach (var pair in _navButtons)
        {
            pair.Value.BackColor = pair.Key == key ? UiTheme.NavSelected : UiTheme.NavBackground;
        }

        view.ActivateView();
    }

    private WorkspaceView CreateView(string key) => key switch
    {
        "dashboard" => new DashboardView(_services, NavigateTo),
        "network" => new NetworkScanView(_services),
        "speed" => new SpeedTestView(_services),
        "sqlhealth" => new SqlHealthView(_services),
        "collect" => new LogCollectView(_services),
        "alerts" => new AlertView(_services),
        "settings" => new SettingsView(_services),
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "未知の画面です。"),
    };

    private void UpdateStatusBar()
    {
        var status = _services.Collector.GetStatus();
        _collectorStatus.Text = status.IsRunning
            ? $"ログ収集: 待ち受け中 {status.Endpoint} ／ 接続エージェント {status.AgentCount} 台 ／ 受信 {status.TotalReceived:N0} 行"
            : "ログ収集: 停止中";
        _collectorStatus.ForeColor = status.IsRunning ? UiTheme.Good : UiTheme.SubText;
    }
}
