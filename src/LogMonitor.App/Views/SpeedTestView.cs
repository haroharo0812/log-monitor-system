using LogMonitor.App.Controls;
using LogMonitor.Core.Data;
using LogMonitor.Core.Models;
using LogMonitor.Core.Services;

namespace LogMonitor.App.Views;

/// <summary>② ネットワーク送受信速度の測定と外部通信経路の表示。</summary>
public sealed class SpeedTestView : WorkspaceView
{
    private readonly ComboBox _nicBox = new() { Width = 260, DropDownStyle = ComboBoxStyle.DropDownList, Font = UiTheme.BaseFont };
    private readonly Button _monitorButton = UiTheme.CreateButton("実測モニタ開始", primary: true);
    private readonly Button _latencyButton = UiTheme.CreateButton("遅延・損失測定");
    private readonly Button _loopbackButton = UiTheme.CreateButton("ループバック測定");
    private readonly Button _httpButton = UiTheme.CreateButton("HTTP スループット");
    private readonly TextBox _targetBox = new() { Width = 220, Font = UiTheme.BaseFont };
    private readonly Button _traceButton = UiTheme.CreateButton("経路を表示");
    private readonly ThroughputChart _chart = new() { Dock = DockStyle.Fill, Height = 200 };
    private readonly Label _liveLabel = new() { Dock = DockStyle.Top, Height = 26, Font = UiTheme.BoldFont, ForeColor = UiTheme.HeaderText, Padding = new Padding(4, 4, 0, 0) };
    private readonly Label _pathLabel = new() { Dock = DockStyle.Top, Height = 26, Font = UiTheme.BaseFont, ForeColor = UiTheme.SubText, Padding = new Padding(4, 4, 0, 0) };
    private readonly DataGridView _hopGrid = UiTheme.CreateGrid();
    private readonly DataGridView _historyGrid = UiTheme.CreateGrid();
    private readonly System.Windows.Forms.Timer _monitorTimer = new() { Interval = 1000 };

    private bool _monitoring;
    private CancellationTokenSource? _cts;

    public SpeedTestView(AppServices services) : base(services)
    {
        BuildLayout();
        _monitorTimer.Tick += async (_, _) => await SampleNicAsync();
    }

    public override string ViewTitle => "② 回線速度・通信経路";

    public override string ViewDescription => "NIC の実効スループット、遅延・ジッタ・損失、外部への通信経路を測定します。";

    private void BuildLayout()
    {
        _monitorButton.Click += (_, _) => ToggleMonitor();
        _latencyButton.Click += async (_, _) => await RunLatencyAsync();
        _loopbackButton.Click += async (_, _) => await RunLoopbackAsync();
        _httpButton.Click += async (_, _) => await RunHttpAsync();
        _traceButton.Click += async (_, _) => await RunTraceAsync();

        var toolbar = CreateToolbar(
            new Label { Text = "NIC", AutoSize = true, Padding = new Padding(0, 7, 0, 0), Font = UiTheme.BaseFont },
            _nicBox,
            _monitorButton,
            _latencyButton,
            _loopbackButton,
            _httpButton);

        var traceBar = CreateToolbar(
            new Label { Text = "経路の宛先", AutoSize = true, Padding = new Padding(0, 7, 0, 0), Font = UiTheme.BaseFont },
            _targetBox,
            _traceButton);

        BuildHopGrid();
        BuildHistoryGrid();

        var chartPanel = new Panel { Dock = DockStyle.Top, Height = 220, BackColor = UiTheme.Surface, Padding = new Padding(1) };
        chartPanel.Controls.Add(_chart);
        chartPanel.Controls.Add(_liveLabel);

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            BackColor = UiTheme.Background,
        };

        var hopPanel = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Surface, Padding = new Padding(1) };
        hopPanel.Controls.Add(_hopGrid);
        hopPanel.Controls.Add(_pathLabel);
        hopPanel.Controls.Add(new Label
        {
            Text = "外部通信経路（traceroute）",
            Dock = DockStyle.Top,
            Height = 26,
            Font = UiTheme.BoldFont,
            ForeColor = UiTheme.HeaderText,
            Padding = new Padding(8, 5, 0, 0),
        });

        var historyPanel = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Surface, Padding = new Padding(1) };
        historyPanel.Controls.Add(_historyGrid);
        historyPanel.Controls.Add(new Label
        {
            Text = "測定履歴",
            Dock = DockStyle.Top,
            Height = 26,
            Font = UiTheme.BoldFont,
            ForeColor = UiTheme.HeaderText,
            Padding = new Padding(8, 5, 0, 0),
        });

        split.Panel1.Controls.Add(hopPanel);
        split.Panel2.Controls.Add(historyPanel);
        ApplySplitRatio(split, 0.55);

        Controls.Add(split);
        Controls.Add(chartPanel);
        Controls.Add(traceBar);
        Controls.Add(toolbar);
    }

    private void BuildHopGrid()
    {
        _hopGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "hop", HeaderText = "#", FillWeight = 6 },
            new DataGridViewTextBoxColumn { Name = "ip", HeaderText = "IP アドレス", FillWeight = 18 },
            new DataGridViewTextBoxColumn { Name = "host", HeaderText = "ホスト名", FillWeight = 36 },
            new DataGridViewTextBoxColumn { Name = "rtt", HeaderText = "応答(ms)", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "zone", HeaderText = "区間", FillWeight = 16 },
            new DataGridViewTextBoxColumn { Name = "status", HeaderText = "状態", FillWeight = 14 });
    }

    private void BuildHistoryGrid()
    {
        _historyGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "at", HeaderText = "測定日時", FillWeight = 16 },
            new DataGridViewTextBoxColumn { Name = "mode", HeaderText = "種別", FillWeight = 16 },
            new DataGridViewTextBoxColumn { Name = "target", HeaderText = "対象", FillWeight = 18 },
            new DataGridViewTextBoxColumn { Name = "down", HeaderText = "下り(Mbps)", FillWeight = 11 },
            new DataGridViewTextBoxColumn { Name = "up", HeaderText = "上り(Mbps)", FillWeight = 11 },
            new DataGridViewTextBoxColumn { Name = "latency", HeaderText = "遅延(ms)", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "jitter", HeaderText = "ジッタ(ms)", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "loss", HeaderText = "損失(%)", FillWeight = 8 },
            new DataGridViewTextBoxColumn { Name = "message", HeaderText = "メッセージ", FillWeight = 24 });
    }

    public override void ActivateView()
    {
        if (_nicBox.Items.Count == 0)
        {
            LoadNics();
            _targetBox.Text = Services.Settings.GetString(SettingKeys.SpeedTraceTarget, "www.microsoft.com");
        }

        LoadHistory();
    }

    public override void DeactivateView()
    {
        if (_monitoring)
        {
            ToggleMonitor();
        }

        _cts?.Cancel();
    }

    private void LoadNics()
    {
        _nicBox.Items.Add("（既定のアダプター）");
        foreach (var subnet in Services.Scanner.GetLocalSubnets())
        {
            var name = subnet.InterfaceName;
            if (!_nicBox.Items.Contains(name))
            {
                _nicBox.Items.Add(name);
            }
        }

        _nicBox.SelectedIndex = 0;
    }

    private string? SelectedNic() => _nicBox.SelectedIndex <= 0 ? null : Convert.ToString(_nicBox.SelectedItem);

    private void ToggleMonitor()
    {
        _monitoring = !_monitoring;
        _monitorButton.Text = _monitoring ? "実測モニタ停止" : "実測モニタ開始";

        if (_monitoring)
        {
            _chart.Clear();
            _monitorTimer.Start();
        }
        else
        {
            _monitorTimer.Stop();
        }
    }

    private async Task SampleNicAsync()
    {
        try
        {
            var throughput = await SpeedTestService.MeasureNicAsync(SelectedNic(), 900);
            if (throughput is null)
            {
                _liveLabel.Text = "有効なネットワークアダプターが見つかりません。";
                return;
            }

            _chart.AddSample(throughput.RxMbps, throughput.TxMbps);
            var utilization = throughput.UtilizationPct is { } pct ? $"／使用率 {pct:N2}%" : string.Empty;
            _liveLabel.Text = $"{throughput.InterfaceName}　受信 {throughput.RxMbps:N3} Mbps　送信 {throughput.TxMbps:N3} Mbps"
                              + $"　リンク {throughput.LinkSpeedMbps:N0} Mbps{utilization}";
        }
        catch (Exception ex)
        {
            _monitorTimer.Stop();
            _monitoring = false;
            _monitorButton.Text = "実測モニタ開始";
            ShowError("NIC の実測に失敗しました。", ex);
        }
    }

    private async Task RunLatencyAsync()
    {
        var target = Services.Settings.GetString(SettingKeys.SpeedPingTarget, "8.8.8.8");
        await RunMeasurementAsync(
            $"{target} への遅延・ジッタ・損失を測定しています…",
            ct => Services.SpeedTest.RunLatencyTestAsync(target, 10, 1000, ct));
    }

    private async Task RunLoopbackAsync()
        => await RunMeasurementAsync(
            "ループバックでスループットを測定しています…",
            ct => Services.SpeedTest.RunLoopbackTestAsync(64, ct));

    private async Task RunHttpAsync()
    {
        var download = Services.Settings.GetString(SettingKeys.SpeedHttpDownloadUrl);
        var upload = Services.Settings.GetString(SettingKeys.SpeedHttpUploadUrl);
        if (string.IsNullOrWhiteSpace(download) && string.IsNullOrWhiteSpace(upload))
        {
            ShowError("設定画面で speed.http_download_url / speed.http_upload_url を指定してください。");
            return;
        }

        await RunMeasurementAsync(
            "HTTP でスループットを測定しています…",
            ct => Services.SpeedTest.RunHttpTestAsync(download, upload, 8, ct));
    }

    private async Task RunMeasurementAsync(string message, Func<CancellationToken, Task<SpeedTestResult>> action)
    {
        SetBusy(true, message);
        _cts = new CancellationTokenSource();

        try
        {
            var result = await action(_cts.Token);
            LoadHistory();
            _liveLabel.Text = $"{result.TargetLabel}：{result.Message}";
            Services.Diagnostics.WriteOperation("speed", result.TargetLabel, result.Message);

            if (result.Status == "failed")
            {
                ShowError("測定に失敗しました。" + Environment.NewLine + result.Message);
            }
        }
        catch (OperationCanceledException)
        {
            _liveLabel.Text = "測定を中止しました。";
        }
        catch (Exception ex)
        {
            ShowError("測定に失敗しました。", ex);
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            SetBusy(false, string.Empty);
        }
    }

    private async Task RunTraceAsync()
    {
        var target = _targetBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(target))
        {
            ShowError("経路を調べる宛先を入力してください。");
            return;
        }

        SetBusy(true, $"{target} までの経路を調べています…");
        _hopGrid.Rows.Clear();
        _pathLabel.Text = string.Empty;
        _cts = new CancellationTokenSource();

        var progress = new Progress<TraceHop>(hop => RunOnUi(() => AddHopRow(hop)));

        try
        {
            var trace = await Services.TraceRoute.TraceAsync(target, 30, 2000, true, progress, _cts.Token);
            _hopGrid.Rows.Clear();
            foreach (var hop in trace.Hops)
            {
                AddHopRow(hop);
            }

            _pathLabel.Text = $"{trace.TargetHost}（{trace.ResolvedIp}）: {TraceRouteService.DescribePath(trace)}";
            Services.Diagnostics.WriteOperation("trace", "経路表示", $"{trace.TargetHost} / {trace.HopCount} ホップ / 到達={trace.Reached}");
            LoadHistory();
        }
        catch (OperationCanceledException)
        {
            _pathLabel.Text = "経路の測定を中止しました。";
        }
        catch (Exception ex)
        {
            ShowError("経路の測定に失敗しました。", ex);
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            SetBusy(false, string.Empty);
        }
    }

    private void AddHopRow(TraceHop hop)
    {
        var index = _hopGrid.Rows.Add(
            hop.HopNo.ToString(),
            hop.IpAddress ?? "*",
            hop.HostName ?? "-",
            hop.RttMs?.ToString() ?? "-",
            NetworkUtil.ZoneDisplayName(hop.NetworkZone),
            HopStatusDisplay(hop.Status));

        _hopGrid.Rows[index].DefaultCellStyle.ForeColor = hop.NetworkZone switch
        {
            "private" or "local" => UiTheme.Good,
            "public" => UiTheme.Accent,
            "cgnat" => UiTheme.Warn,
            _ => UiTheme.SubText,
        };
    }

    internal static string HopStatusDisplay(string status) => status switch
    {
        "ok" => "中継",
        "reached" => "到達",
        "timeout" => "応答なし",
        "error" => "エラー",
        _ => status,
    };

    private void LoadHistory()
    {
        try
        {
            _historyGrid.Rows.Clear();
            foreach (var result in Services.SpeedTest.RecentResults(100))
            {
                _historyGrid.Rows.Add(
                    result.MeasuredAt.ToString("yyyy-MM-dd HH:mm:ss"),
                    ModeDisplay(result.TestMode),
                    result.TargetHost ?? result.TargetLabel,
                    result.DownloadMbps?.ToString("N2") ?? "-",
                    result.UploadMbps?.ToString("N2") ?? "-",
                    result.LatencyAvgMs?.ToString("N1") ?? "-",
                    result.JitterMs?.ToString("N1") ?? "-",
                    result.PacketLossPct?.ToString("N0") ?? "-",
                    result.Message ?? "-");
            }
        }
        catch (Exception ex)
        {
            ShowError("測定履歴の読み込みに失敗しました。", ex);
        }
    }

    internal static string ModeDisplay(string mode) => mode switch
    {
        SpeedTestMode.Nic => "NIC 実測",
        SpeedTestMode.Loopback => "ループバック",
        SpeedTestMode.Http => "HTTP",
        SpeedTestMode.Latency => "遅延・損失",
        _ => mode,
    };

    private void SetBusy(bool busy, string message)
    {
        _latencyButton.Enabled = !busy;
        _loopbackButton.Enabled = !busy;
        _httpButton.Enabled = !busy;
        _traceButton.Enabled = !busy;
        Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
        if (!string.IsNullOrEmpty(message))
        {
            _liveLabel.Text = message;
        }
    }
}
