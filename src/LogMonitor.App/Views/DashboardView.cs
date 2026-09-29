using LogMonitor.App.Controls;
using LogMonitor.Core.Data;
using LogMonitor.Core.Models;
using LogMonitor.Core.Services;

namespace LogMonitor.App.Views;

/// <summary>全体の状況を 1 画面にまとめたダッシュボード。</summary>
public sealed class DashboardView : WorkspaceView
{
    private readonly Action<string> _navigate;
    private readonly MetricCard _collectorCard = new("④ ログ収集");
    private readonly MetricCard _alertCard = new("⑤ 未対応アラート");
    private readonly MetricCard _sqlCard = new("③ SQL Server 健全性");
    private readonly MetricCard _logCard = new("直近 24 時間のログ");
    private readonly MetricCard _scanCard = new("① 最新の端末スキャン");
    private readonly MetricCard _speedCard = new("② 最新の回線測定");
    private readonly DataGridView _alertGrid = UiTheme.CreateGrid();
    private readonly DataGridView _serverGrid = UiTheme.CreateGrid();
    private readonly System.Windows.Forms.Timer _timer = new();

    public DashboardView(AppServices services, Action<string> navigate) : base(services)
    {
        _navigate = navigate;
        BuildLayout();

        _timer.Interval = Math.Max(5, Services.Settings.GetInt(SettingKeys.AppDashboardRefreshSec, 15)) * 1000;
        _timer.Tick += (_, _) => Reload();
    }

    public override string ViewTitle => "ダッシュボード";

    public override string ViewDescription => "監視の全体状況。各カードをクリックすると詳細画面へ移動します。";

    private void BuildLayout()
    {
        var cards = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 230,
            ColumnCount = 3,
            RowCount = 2,
            BackColor = Color.Transparent,
        };
        cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.34F));
        cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33F));
        cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33F));
        cards.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
        cards.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));

        cards.Controls.Add(Clickable(_collectorCard, "collect"), 0, 0);
        cards.Controls.Add(Clickable(_alertCard, "alerts"), 1, 0);
        cards.Controls.Add(Clickable(_sqlCard, "sqlhealth"), 2, 0);
        cards.Controls.Add(Clickable(_logCard, "collect"), 0, 1);
        cards.Controls.Add(Clickable(_scanCard, "network"), 1, 1);
        cards.Controls.Add(Clickable(_speedCard, "speed"), 2, 1);

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterDistance = 320,
            BackColor = UiTheme.Background,
        };

        var alertPanel = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Surface, Padding = new Padding(1) };
        alertPanel.Controls.Add(_alertGrid);
        alertPanel.Controls.Add(new Label
        {
            Text = "直近のアラート",
            Dock = DockStyle.Top,
            Height = 26,
            Font = UiTheme.BoldFont,
            ForeColor = UiTheme.HeaderText,
            Padding = new Padding(8, 5, 0, 0),
        });

        var serverPanel = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Surface, Padding = new Padding(1) };
        serverPanel.Controls.Add(_serverGrid);
        serverPanel.Controls.Add(new Label
        {
            Text = "監視対象サーバーの収集状況",
            Dock = DockStyle.Top,
            Height = 26,
            Font = UiTheme.BoldFont,
            ForeColor = UiTheme.HeaderText,
            Padding = new Padding(8, 5, 0, 0),
        });

        split.Panel1.Controls.Add(alertPanel);
        split.Panel2.Controls.Add(serverPanel);

        var refresh = UiTheme.CreateButton("再読み込み");
        refresh.Click += (_, _) => Reload();

        BuildAlertGrid();
        BuildServerGrid();

        Controls.Add(split);
        Controls.Add(cards);
        Controls.Add(CreateToolbar(refresh));
    }

    private Control Clickable(MetricCard card, string navigationKey)
    {
        void Handler(object? sender, EventArgs e) => _navigate(navigationKey);

        card.Cursor = Cursors.Hand;
        card.Click += Handler;
        foreach (Control child in card.Controls)
        {
            child.Cursor = Cursors.Hand;
            child.Click += Handler;
        }

        return card;
    }

    private void BuildAlertGrid()
    {
        _alertGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "raised_at", HeaderText = "発生日時", FillWeight = 16 },
            new DataGridViewTextBoxColumn { Name = "severity", HeaderText = "重大度", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "rule", HeaderText = "ルール", FillWeight = 22 },
            new DataGridViewTextBoxColumn { Name = "server", HeaderText = "対象", FillWeight = 14 },
            new DataGridViewTextBoxColumn { Name = "title", HeaderText = "内容", FillWeight = 28 },
            new DataGridViewTextBoxColumn { Name = "status", HeaderText = "状態", FillWeight = 10 });
        UiTheme.ApplySeverityColoring(_alertGrid, "severity");
        _alertGrid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
            {
                _navigate("alerts");
            }
        };
    }

    private void BuildServerGrid()
    {
        _serverGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "code", HeaderText = "コード", FillWeight = 12 },
            new DataGridViewTextBoxColumn { Name = "name", HeaderText = "サーバー名", FillWeight = 20 },
            new DataGridViewTextBoxColumn { Name = "role", HeaderText = "役割", FillWeight = 14 },
            new DataGridViewTextBoxColumn { Name = "sources", HeaderText = "ログソース", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "connection", HeaderText = "接続", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "logs", HeaderText = "収集件数", FillWeight = 12 },
            new DataGridViewTextBoxColumn { Name = "last", HeaderText = "最終受信", FillWeight = 22 });
    }

    public override void ActivateView()
    {
        Reload();
        _timer.Start();
    }

    public override void DeactivateView() => _timer.Stop();

    private void Reload()
    {
        try
        {
            var status = Services.Collector.GetStatus();
            _collectorCard.Set(
                status.IsRunning ? $"{status.AgentCount} 台" : "停止中",
                status.IsRunning
                    ? $"待ち受け {status.Endpoint}／受信 {status.TotalReceived:N0} 行"
                    : "ログ収集画面から開始できます",
                status.IsRunning ? UiTheme.Good : UiTheme.SubText);

            var openAlerts = Services.Alerts.CountOpenAlerts();
            var alerts = Services.Alerts.SearchAlerts(new AlertSearchCondition { MaxRows = 50 });
            _alertCard.Set(
                $"{openAlerts} 件",
                alerts.Count == 0 ? "アラートはありません" : $"最新: {alerts[0].RaisedAt:MM/dd HH:mm} {alerts[0].Title}",
                openAlerts == 0 ? UiTheme.Good : UiTheme.Danger);

            var health = Services.SqlHealth.RecentChecks(1).FirstOrDefault();
            _sqlCard.Set(
                health is null ? "未測定" : $"{health.HealthScore} 点",
                health is null
                    ? "SQL Server 診断画面から実行してください"
                    : $"{SqlHealthService.HealthLevelDisplay(health.HealthLevel)}／{health.MeasuredAt:MM/dd HH:mm} {health.InstanceName}",
                health is null ? UiTheme.SubText : UiTheme.HealthColor(health.HealthLevel));

            var counts = Services.Logs.CountBySeverity(24);
            var total = counts.Sum(x => x.Count);
            var serious = counts.Where(x => Severity.RankOf(x.SeverityCode) >= Severity.RankOf(Severity.Error)).Sum(x => x.Count);
            _logCard.Set(
                $"{total:N0} 行",
                total == 0 ? "受信したログはありません" : $"うち ERROR 以上 {serious:N0} 行",
                serious > 0 ? UiTheme.Danger : UiTheme.HeaderText);

            var scan = Services.Network.RecentScans(1).FirstOrDefault();
            _scanCard.Set(
                scan is null ? "未実施" : $"{scan.AliveCount} 台",
                scan is null
                    ? "端末スキャン画面から実行してください"
                    : $"{scan.SubnetCidr}／未登録 {scan.NewHostCount} 台／{scan.StartedAt:MM/dd HH:mm}",
                scan is { NewHostCount: > 0 } ? UiTheme.Warn : UiTheme.HeaderText);

            var speed = Services.SpeedTest.RecentResults(1).FirstOrDefault();
            _speedCard.Set(
                speed?.DownloadMbps is null ? "未測定" : $"{speed.DownloadMbps:N1} Mbps",
                speed is null
                    ? "回線速度・経路画面から実行してください"
                    : $"{speed.TargetLabel}／{speed.MeasuredAt:MM/dd HH:mm}",
                UiTheme.HeaderText);

            _alertGrid.Rows.Clear();
            foreach (var alert in alerts.Take(30))
            {
                _alertGrid.Rows.Add(
                    alert.RaisedAt.ToString("MM/dd HH:mm:ss"),
                    alert.SeverityCode,
                    alert.RuleName,
                    alert.ServerName ?? "-",
                    alert.Title,
                    AlertStatusDisplay(alert.Status));
            }

            var connected = Services.Collector.Agents.Select(x => x.ServerId).Where(x => x is not null).ToHashSet();
            _serverGrid.Rows.Clear();
            foreach (var server in Services.Servers.GetServerStatuses())
            {
                server.IsConnected = connected.Contains(server.ServerId);
                _serverGrid.Rows.Add(
                    server.ServerCode,
                    server.ServerName,
                    server.RoleName ?? "-",
                    $"{server.EnabledSourceCount} 件",
                    server.ConnectionDisplay,
                    $"{server.LogCount:N0}",
                    server.LastLogAt?.ToString("yyyy-MM-dd HH:mm:ss") ?? "-");
            }
        }
        catch (Exception ex)
        {
            _timer.Stop();
            ShowError("ダッシュボードの読み込みに失敗しました。", ex);
        }
    }

    internal static string AlertStatusDisplay(string status) => status switch
    {
        "open" => "未対応",
        "ack" => "確認済",
        "closed" => "対応済",
        _ => status,
    };
}
