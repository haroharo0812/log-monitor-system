using LogMonitor.App.Forms;
using LogMonitor.Core.Data;
using LogMonitor.Core.Models;
using LogMonitor.Core.Services;

namespace LogMonitor.App.Views;

/// <summary>① 同一ネットワーク内の端末スキャン。</summary>
public sealed class NetworkScanView : WorkspaceView
{
    private readonly ComboBox _subnetBox = new() { Width = 300, DropDownStyle = ComboBoxStyle.DropDown, Font = UiTheme.BaseFont };
    private readonly TextBox _portBox = new() { Width = 220, Font = UiTheme.BaseFont };
    private readonly CheckBox _resolveNames = new() { Text = "逆引き", Checked = true, AutoSize = true, Font = UiTheme.BaseFont };
    private readonly Button _scanButton = UiTheme.CreateButton("スキャン開始", primary: true);
    private readonly Button _cancelButton = UiTheme.CreateButton("中止");
    private readonly Button _registerButton = UiTheme.CreateButton("既知端末に登録");
    private readonly Button _knownButton = UiTheme.CreateButton("既知端末マスタ");
    private readonly ProgressBar _progress = new() { Dock = DockStyle.Top, Height = 6, Style = ProgressBarStyle.Continuous };
    private readonly Label _summary = new() { Dock = DockStyle.Top, Height = 24, Font = UiTheme.BaseFont, ForeColor = UiTheme.SubText, Padding = new Padding(2, 4, 0, 0) };
    private readonly DataGridView _hostGrid = UiTheme.CreateGrid();
    private readonly DataGridView _historyGrid = UiTheme.CreateGrid();

    private List<NetworkHost> _hosts = [];
    private CancellationTokenSource? _cts;

    public NetworkScanView(AppServices services) : base(services)
    {
        BuildLayout();
    }

    public override string ViewTitle => "① 端末スキャン";

    public override string ViewDescription => "同一ネットワーク内の端末を ICMP と ARP テーブルで検出し、既知端末マスタと突き合わせます。";

    private void BuildLayout()
    {
        _scanButton.Click += async (_, _) => await RunScanAsync();
        _cancelButton.Click += (_, _) => _cts?.Cancel();
        _cancelButton.Enabled = false;
        _registerButton.Click += (_, _) => RegisterSelected();
        _knownButton.Click += (_, _) => OpenKnownHosts();

        var toolbar = CreateToolbar(
            new Label { Text = "対象サブネット", AutoSize = true, Padding = new Padding(0, 7, 0, 0), Font = UiTheme.BaseFont },
            _subnetBox,
            new Label { Text = "ポート", AutoSize = true, Padding = new Padding(0, 7, 0, 0), Font = UiTheme.BaseFont },
            _portBox,
            _resolveNames,
            _scanButton,
            _cancelButton,
            _registerButton,
            _knownButton);

        BuildHostGrid();
        BuildHistoryGrid();

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            BackColor = UiTheme.Background,
        };
        split.Panel1.Controls.Add(WrapGrid(_hostGrid, "検出した端末"));
        split.Panel2.Controls.Add(WrapGrid(_historyGrid, "スキャン履歴（行を選ぶとその結果を表示）"));
        ApplySplitRatio(split, 0.62);

        Controls.Add(split);
        Controls.Add(_summary);
        Controls.Add(_progress);
        Controls.Add(toolbar);
    }

    private static Panel WrapGrid(Control grid, string title)
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Surface, Padding = new Padding(1) };
        panel.Controls.Add(grid);
        panel.Controls.Add(new Label
        {
            Text = title,
            Dock = DockStyle.Top,
            Height = 26,
            Font = UiTheme.BoldFont,
            ForeColor = UiTheme.HeaderText,
            Padding = new Padding(8, 5, 0, 0),
        });
        return panel;
    }

    private void BuildHostGrid()
    {
        _hostGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "ip", HeaderText = "IP アドレス", FillWeight = 14 },
            new DataGridViewTextBoxColumn { Name = "mac", HeaderText = "MAC アドレス", FillWeight = 14 },
            new DataGridViewTextBoxColumn { Name = "host", HeaderText = "ホスト名", FillWeight = 20 },
            new DataGridViewTextBoxColumn { Name = "vendor", HeaderText = "ベンダ", FillWeight = 14 },
            new DataGridViewTextBoxColumn { Name = "rtt", HeaderText = "応答(ms)", FillWeight = 8 },
            new DataGridViewTextBoxColumn { Name = "ports", HeaderText = "開放ポート", FillWeight = 14 },
            new DataGridViewTextBoxColumn { Name = "method", HeaderText = "検出", FillWeight = 8 },
            new DataGridViewTextBoxColumn { Name = "state", HeaderText = "区分", FillWeight = 10 });

        _hostGrid.CellFormatting += (_, e) =>
        {
            if (e.RowIndex < 0 || e.RowIndex >= _hosts.Count)
            {
                return;
            }

            var host = _hosts[e.RowIndex];
            if (host.IsSelf)
            {
                e.CellStyle!.ForeColor = UiTheme.Accent;
            }
            else if (host.IsUnregistered)
            {
                e.CellStyle!.ForeColor = UiTheme.Danger;
            }
        };
    }

    private void BuildHistoryGrid()
    {
        _historyGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "started", HeaderText = "実施日時", FillWeight = 18 },
            new DataGridViewTextBoxColumn { Name = "subnet", HeaderText = "対象", FillWeight = 16 },
            new DataGridViewTextBoxColumn { Name = "alive", HeaderText = "検出", FillWeight = 8 },
            new DataGridViewTextBoxColumn { Name = "unknown", HeaderText = "未登録", FillWeight = 8 },
            new DataGridViewTextBoxColumn { Name = "duration", HeaderText = "所要", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "status", HeaderText = "状態", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "message", HeaderText = "メッセージ", FillWeight = 30 });

        _historyGrid.SelectionChanged += (_, _) =>
        {
            if (_historyGrid.CurrentRow?.Tag is int scanId)
            {
                LoadScan(scanId);
            }
        };
    }

    public override void ActivateView()
    {
        if (_subnetBox.Items.Count == 0)
        {
            LoadSubnets();
            _portBox.Text = Services.Settings.GetString(SettingKeys.ScanDefaultPorts);
        }

        LoadHistory();
    }

    private void LoadSubnets()
    {
        try
        {
            var subnets = Services.Scanner.GetLocalSubnets();
            foreach (var subnet in subnets)
            {
                _subnetBox.Items.Add(subnet.Display);
            }

            if (subnets.Count > 0)
            {
                _subnetBox.SelectedIndex = 0;
            }
            else
            {
                _subnetBox.Text = "192.168.1.0/24";
            }
        }
        catch (Exception ex)
        {
            ShowError("ネットワーク情報の取得に失敗しました。", ex);
        }
    }

    /// <summary>コンボボックスの表示文字列から CIDR だけを取り出す。</summary>
    internal static string ExtractCidr(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var value = text.Trim();
        var space = value.IndexOf(' ');
        return space > 0 ? value[..space] : value;
    }

    private async Task RunScanAsync()
    {
        var cidr = ExtractCidr(_subnetBox.Text);
        if (!NetworkUtil.TryParseCidr(cidr, out _, out _))
        {
            ShowError($"対象サブネットの書式が正しくありません（例: 192.168.1.0/24）。入力値: {cidr}");
            return;
        }

        var options = Services.BuildScanOptions(cidr);
        options.Ports = NetworkScanOptions.ParsePorts(_portBox.Text);
        options.ResolveHostNames = _resolveNames.Checked;

        _cts = new CancellationTokenSource();
        _scanButton.Enabled = false;
        _cancelButton.Enabled = true;
        _progress.Value = 0;
        _summary.Text = "スキャンを開始しました…";
        _hostGrid.Rows.Clear();
        _hosts = [];

        var progress = new Progress<ScanProgress>(p => RunOnUi(() =>
        {
            _progress.Value = Math.Min(100, p.Percent);
            _summary.Text = $"{p.Done:N0}/{p.Total:N0} 件確認　検出 {p.FoundCount} 台　（{p.CurrentAddress}）";
        }));

        try
        {
            var scan = await Task.Run(() => Services.Scanner.ScanAsync(options, progress, _cts.Token), _cts.Token);
            _hosts = scan.Hosts;
            ShowHosts(scan);
            Services.Diagnostics.WriteOperation("scan", "端末スキャン", $"{scan.SubnetCidr} / 検出 {scan.AliveCount} 台 / 未登録 {scan.NewHostCount} 台");
            LoadHistory();
        }
        catch (OperationCanceledException)
        {
            _summary.Text = "スキャンを中止しました。";
        }
        catch (Exception ex)
        {
            _summary.Text = "スキャンに失敗しました。";
            ShowError("スキャンに失敗しました。", ex);
        }
        finally
        {
            _progress.Value = 0;
            _scanButton.Enabled = true;
            _cancelButton.Enabled = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void ShowHosts(NetworkScan scan)
    {
        _hostGrid.Rows.Clear();
        foreach (var host in scan.Hosts)
        {
            _hostGrid.Rows.Add(
                host.IpAddress,
                host.MacAddress ?? "-",
                host.HostName ?? "-",
                host.VendorName ?? "-",
                host.RttMs?.ToString() ?? "-",
                host.OpenPorts ?? "-",
                host.DiscoveryMethod,
                host.IsSelf ? "自端末" : host.IsKnown ? "登録済" : "未登録");
        }

        _summary.Text = $"{scan.SubnetCidr}：{scan.AliveCount} 台を検出（未登録 {scan.NewHostCount} 台）／所要 {scan.DurationMs / 1000.0:N1} 秒";
    }

    private void LoadHistory()
    {
        try
        {
            _historyGrid.Rows.Clear();
            foreach (var scan in Services.Network.RecentScans(50))
            {
                var index = _historyGrid.Rows.Add(
                    scan.StartedAt.ToString("yyyy-MM-dd HH:mm:ss"),
                    scan.SubnetCidr,
                    scan.AliveCount.ToString(),
                    scan.NewHostCount.ToString(),
                    $"{scan.DurationMs / 1000.0:N1} 秒",
                    StatusDisplay(scan.Status),
                    scan.Message ?? "-");
                _historyGrid.Rows[index].Tag = scan.ScanId;
            }

            // 行追加時の選択変更は Tag を設定する前に起きるため、最新のスキャン結果は明示的に読み込む
            if (_hostGrid.Rows.Count == 0 && _historyGrid.Rows.Count > 0 && _historyGrid.Rows[0].Tag is int latestScanId)
            {
                _historyGrid.Rows[0].Selected = true;
                LoadScan(latestScanId);
            }
        }
        catch (Exception ex)
        {
            ShowError("スキャン履歴の読み込みに失敗しました。", ex);
        }
    }

    private void LoadScan(int scanId)
    {
        try
        {
            var scan = Services.Network.GetScan(scanId);
            if (scan is null)
            {
                return;
            }

            _hosts = scan.Hosts;
            ShowHosts(scan);
        }
        catch (Exception ex)
        {
            ShowError("スキャン結果の読み込みに失敗しました。", ex);
        }
    }

    private void RegisterSelected()
    {
        if (_hostGrid.CurrentRow is null || _hostGrid.CurrentRow.Index >= _hosts.Count)
        {
            ShowError("登録する端末を一覧から選択してください。");
            return;
        }

        var host = _hosts[_hostGrid.CurrentRow.Index];
        var known = new KnownHost
        {
            MacAddress = host.MacAddress,
            IpAddress = host.IpAddress,
            HostLabel = host.HostName ?? host.IpAddress,
            DeviceType = "PC",
        };

        using var form = new KnownHostEditForm(Services, known);
        if (form.ShowDialog(this) == DialogResult.OK)
        {
            ShowInfo("既知端末マスタに登録しました。次回のスキャンから「登録済」として扱われます。");
            if (_historyGrid.CurrentRow?.Tag is int scanId)
            {
                LoadScan(scanId);
            }
        }
    }

    private void OpenKnownHosts()
    {
        using var form = new KnownHostListForm(Services);
        form.ShowDialog(this);
    }

    internal static string StatusDisplay(string status) => status switch
    {
        "completed" => "完了",
        "running" => "実行中",
        "canceled" => "中止",
        "failed" => "失敗",
        _ => status,
    };
}
