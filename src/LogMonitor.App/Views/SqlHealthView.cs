using LogMonitor.App.Controls;
using LogMonitor.Core.Models;
using LogMonitor.Core.Services;

namespace LogMonitor.App.Views;

/// <summary>③ SQL Server の正常性と負荷のスキャン。</summary>
public sealed class SqlHealthView : WorkspaceView
{
    private readonly Button _runButton = UiTheme.CreateButton("診断を実行", primary: true);
    private readonly CheckBox _autoRun = new() { Text = "5 分ごとに自動実行", AutoSize = true, Font = UiTheme.BaseFont };
    private readonly Label _targetLabel = new() { AutoSize = true, Padding = new Padding(0, 7, 0, 0), Font = UiTheme.BaseFont, ForeColor = UiTheme.SubText };

    private readonly MetricCard _scoreCard = new("健全性スコア");
    private readonly MetricCard _cpuCard = new("CPU 使用率");
    private readonly MetricCard _memoryCard = new("Page Life Expectancy");
    private readonly MetricCard _connectionCard = new("接続・要求");
    private readonly MetricCard _blockCard = new("ブロッキング");
    private readonly MetricCard _sizeCard = new("データ量");

    private readonly ListBox _findings = new() { Dock = DockStyle.Fill, Font = UiTheme.BaseFont, BorderStyle = BorderStyle.None, IntegralHeight = false };
    private readonly DataGridView _databaseGrid = UiTheme.CreateGrid();
    private readonly DataGridView _waitGrid = UiTheme.CreateGrid();
    private readonly DataGridView _queryGrid = UiTheme.CreateGrid();
    private readonly DataGridView _historyGrid = UiTheme.CreateGrid();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 5 * 60 * 1000 };

    public SqlHealthView(AppServices services) : base(services)
    {
        BuildLayout();
        _timer.Tick += async (_, _) => await RunCheckAsync(silent: true);
    }

    public override string ViewTitle => "③ SQL Server 正常性・負荷";

    public override string ViewDescription => "DMV とパフォーマンスカウンタから、稼働状態・負荷・待ち事象・高負荷クエリを収集します。";

    private void BuildLayout()
    {
        _runButton.Click += async (_, _) => await RunCheckAsync(silent: false);
        _autoRun.CheckedChanged += (_, _) =>
        {
            if (_autoRun.Checked)
            {
                _timer.Start();
            }
            else
            {
                _timer.Stop();
            }
        };

        var toolbar = CreateToolbar(_runButton, _autoRun, _targetLabel);

        var cards = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 120,
            ColumnCount = 6,
            RowCount = 1,
            BackColor = Color.Transparent,
        };
        for (var i = 0; i < 6; i++)
        {
            cards.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 6));
        }

        cards.Controls.Add(_scoreCard, 0, 0);
        cards.Controls.Add(_cpuCard, 1, 0);
        cards.Controls.Add(_memoryCard, 2, 0);
        cards.Controls.Add(_connectionCard, 3, 0);
        cards.Controls.Add(_blockCard, 4, 0);
        cards.Controls.Add(_sizeCard, 5, 0);

        BuildGrids();

        var tabs = new TabControl { Dock = DockStyle.Fill, Font = UiTheme.BaseFont };
        tabs.TabPages.Add(CreateTab("データベース", _databaseGrid));
        tabs.TabPages.Add(CreateTab("待ち事象", _waitGrid));
        tabs.TabPages.Add(CreateTab("高負荷クエリ", _queryGrid));
        tabs.TabPages.Add(CreateTab("診断履歴", _historyGrid));

        var findingPanel = new Panel { Dock = DockStyle.Top, Height = 110, BackColor = UiTheme.Surface, Padding = new Padding(1) };
        findingPanel.Controls.Add(_findings);
        findingPanel.Controls.Add(new Label
        {
            Text = "しきい値の判定結果",
            Dock = DockStyle.Top,
            Height = 26,
            Font = UiTheme.BoldFont,
            ForeColor = UiTheme.HeaderText,
            Padding = new Padding(8, 5, 0, 0),
        });

        Controls.Add(tabs);
        Controls.Add(findingPanel);
        Controls.Add(cards);
        Controls.Add(toolbar);
    }

    private static TabPage CreateTab(string title, Control content)
    {
        var page = new TabPage(title) { BackColor = UiTheme.Surface, Padding = new Padding(4) };
        page.Controls.Add(content);
        return page;
    }

    private void BuildGrids()
    {
        _databaseGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "name", HeaderText = "データベース", FillWeight = 20 },
            new DataGridViewTextBoxColumn { Name = "state", HeaderText = "状態", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "recovery", HeaderText = "復旧モデル", FillWeight = 12 },
            new DataGridViewTextBoxColumn { Name = "data", HeaderText = "データ(MB)", FillWeight = 11 },
            new DataGridViewTextBoxColumn { Name = "log", HeaderText = "ログ(MB)", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "logused", HeaderText = "ログ使用率", FillWeight = 11 },
            new DataGridViewTextBoxColumn { Name = "full", HeaderText = "最終フルバックアップ", FillWeight = 16 },
            new DataGridViewTextBoxColumn { Name = "compat", HeaderText = "互換", FillWeight = 8 });

        _waitGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "type", HeaderText = "待ちの種類", FillWeight = 30 },
            new DataGridViewTextBoxColumn { Name = "time", HeaderText = "待ち時間(ms)", FillWeight = 18 },
            new DataGridViewTextBoxColumn { Name = "tasks", HeaderText = "待ち回数", FillWeight = 16 },
            new DataGridViewTextBoxColumn { Name = "signal", HeaderText = "シグナル待ち(ms)", FillWeight = 18 },
            new DataGridViewTextBoxColumn { Name = "pct", HeaderText = "割合(%)", FillWeight = 12 });

        _queryGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "rank", HeaderText = "順位", FillWeight = 6 },
            new DataGridViewTextBoxColumn { Name = "db", HeaderText = "DB", FillWeight = 12 },
            new DataGridViewTextBoxColumn { Name = "exec", HeaderText = "実行回数", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "worker", HeaderText = "CPU 合計(ms)", FillWeight = 13 },
            new DataGridViewTextBoxColumn { Name = "avg", HeaderText = "平均時間(ms)", FillWeight = 13 },
            new DataGridViewTextBoxColumn { Name = "reads", HeaderText = "論理読み取り", FillWeight = 13 },
            new DataGridViewTextBoxColumn { Name = "text", HeaderText = "クエリ", FillWeight = 33 });

        _historyGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "at", HeaderText = "実施日時", FillWeight = 16 },
            new DataGridViewTextBoxColumn { Name = "instance", HeaderText = "インスタンス", FillWeight = 20 },
            new DataGridViewTextBoxColumn { Name = "score", HeaderText = "スコア", FillWeight = 8 },
            new DataGridViewTextBoxColumn { Name = "level", HeaderText = "判定", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "cpu", HeaderText = "CPU(%)", FillWeight = 8 },
            new DataGridViewTextBoxColumn { Name = "conn", HeaderText = "接続", FillWeight = 8 },
            new DataGridViewTextBoxColumn { Name = "message", HeaderText = "所見", FillWeight = 30 });

        _historyGrid.SelectionChanged += (_, _) =>
        {
            if (_historyGrid.CurrentRow?.Tag is int checkId)
            {
                var snapshot = Services.SqlHealth.GetCheck(checkId);
                if (snapshot is not null)
                {
                    ShowSnapshot(snapshot, updateHistory: false);
                }
            }
        };
    }

    public override void ActivateView()
    {
        _targetLabel.Text = "診断対象: " + DescribeTarget();
        LoadHistory();

        var latest = Services.SqlHealth.RecentChecks(1).FirstOrDefault();
        if (latest is not null)
        {
            var full = Services.SqlHealth.GetCheck(latest.CheckId);
            if (full is not null)
            {
                ShowSnapshot(full, updateHistory: false);
            }
        }
    }

    public override void DeactivateView() => _timer.Stop();

    private string DescribeTarget()
    {
        try
        {
            var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(Services.SqlTargetConnectionString);
            return string.IsNullOrWhiteSpace(builder.DataSource) ? "(未設定)" : builder.DataSource;
        }
        catch (Exception)
        {
            return "(設定を確認してください)";
        }
    }

    private async Task RunCheckAsync(bool silent)
    {
        _runButton.Enabled = false;
        Cursor = Cursors.WaitCursor;

        try
        {
            var connectionString = Services.SqlTargetConnectionString;
            var thresholds = Services.BuildThresholds();
            var snapshot = await Task.Run(() => Services.SqlHealth.Check(connectionString, thresholds));

            ShowSnapshot(snapshot, updateHistory: true);
            Services.Diagnostics.WriteOperation("sqlhealth", "SQL Server 診断",
                $"{snapshot.InstanceName} / スコア {snapshot.HealthScore} / {snapshot.HealthLevel}");

            if (!silent && !snapshot.IsOnline)
            {
                ShowError("SQL Server へ接続できませんでした。" + Environment.NewLine + snapshot.Message);
            }
        }
        catch (Exception ex)
        {
            if (!silent)
            {
                ShowError("診断の実行に失敗しました。", ex);
            }
        }
        finally
        {
            _runButton.Enabled = true;
            Cursor = Cursors.Default;
        }
    }

    private void ShowSnapshot(SqlHealthSnapshot snapshot, bool updateHistory)
    {
        _scoreCard.Set(
            $"{snapshot.HealthScore} 点",
            $"{SqlHealthService.HealthLevelDisplay(snapshot.HealthLevel)}／{snapshot.MeasuredAt:MM/dd HH:mm:ss}",
            UiTheme.HealthColor(snapshot.HealthLevel));

        _cpuCard.Set(
            snapshot.CpuUsagePct is null ? "-" : $"{snapshot.CpuUsagePct:N0}%",
            $"稼働 {snapshot.UptimeDisplay}",
            snapshot.CpuUsagePct >= 80 ? UiTheme.Danger : UiTheme.HeaderText);

        _memoryCard.Set(
            snapshot.PageLifeExpectancy is null ? "-" : $"{snapshot.PageLifeExpectancy:N0} 秒",
            snapshot.BufferCacheHitRatio is null ? "-" : $"キャッシュヒット率 {snapshot.BufferCacheHitRatio:N2}%",
            snapshot.PageLifeExpectancy is < 300 ? UiTheme.Warn : UiTheme.HeaderText);

        _connectionCard.Set(
            $"{snapshot.UserConnections?.ToString() ?? "-"} 接続",
            $"実行中 {snapshot.ActiveRequests?.ToString() ?? "-"} 件／{snapshot.BatchRequestsPerSec?.ToString("N0") ?? "-"} バッチ/秒",
            UiTheme.HeaderText);

        _blockCard.Set(
            $"{snapshot.BlockedSessions?.ToString() ?? "-"} 件",
            $"最長 {snapshot.LongestBlockingSec?.ToString() ?? "-"} 秒／デッドロック {snapshot.DeadlockCount?.ToString("N0") ?? "-"}",
            snapshot.BlockedSessions is > 0 ? UiTheme.Danger : UiTheme.Good);

        _sizeCard.Set(
            snapshot.TotalDataSizeMb is null ? "-" : $"{snapshot.TotalDataSizeMb:N0} MB",
            $"{snapshot.Databases.Count} データベース／tempdb {snapshot.TempdbUsedMb?.ToString("N0") ?? "-"} MB",
            UiTheme.HeaderText);

        _findings.Items.Clear();
        if (snapshot.Findings.Count == 0)
        {
            _findings.Items.Add("しきい値を超えた項目はありません。");
        }
        else
        {
            foreach (var finding in snapshot.Findings)
            {
                _findings.Items.Add("・" + finding);
            }
        }

        _databaseGrid.Rows.Clear();
        foreach (var db in snapshot.Databases)
        {
            _databaseGrid.Rows.Add(
                db.DatabaseName,
                db.StateDesc,
                db.RecoveryModel ?? "-",
                db.DataSizeMb?.ToString("N1") ?? "-",
                db.LogSizeMb?.ToString("N1") ?? "-",
                db.LogUsedPct is null ? "-" : $"{db.LogUsedPct:N1}%",
                db.LastFullBackup?.ToString("yyyy-MM-dd HH:mm") ?? "未取得",
                db.CompatibilityLevel?.ToString() ?? "-");
        }

        _waitGrid.Rows.Clear();
        foreach (var wait in snapshot.Waits)
        {
            _waitGrid.Rows.Add(
                wait.WaitType,
                wait.WaitTimeMs.ToString("N0"),
                wait.WaitingTasks.ToString("N0"),
                wait.SignalWaitMs.ToString("N0"),
                wait.PctOfTotal.ToString("N2"));
        }

        _queryGrid.Rows.Clear();
        foreach (var query in snapshot.TopQueries)
        {
            _queryGrid.Rows.Add(
                query.RankNo.ToString(),
                query.DatabaseName ?? "-",
                query.ExecutionCount.ToString("N0"),
                query.TotalWorkerMs.ToString("N0"),
                query.AvgElapsedMs.ToString("N1"),
                query.TotalLogicalReads.ToString("N0"),
                query.QueryText ?? "-");
        }

        if (updateHistory)
        {
            LoadHistory();
        }
    }

    private void LoadHistory()
    {
        try
        {
            _historyGrid.Rows.Clear();
            foreach (var snapshot in Services.SqlHealth.RecentChecks(50))
            {
                var index = _historyGrid.Rows.Add(
                    snapshot.MeasuredAt.ToString("yyyy-MM-dd HH:mm:ss"),
                    snapshot.InstanceName,
                    snapshot.HealthScore.ToString(),
                    SqlHealthService.HealthLevelDisplay(snapshot.HealthLevel),
                    snapshot.CpuUsagePct?.ToString("N0") ?? "-",
                    snapshot.UserConnections?.ToString() ?? "-",
                    snapshot.Message ?? "-");
                _historyGrid.Rows[index].Tag = snapshot.CheckId;
                _historyGrid.Rows[index].Cells["level"].Style.ForeColor = UiTheme.HealthColor(snapshot.HealthLevel);
            }
        }
        catch (Exception ex)
        {
            ShowError("診断履歴の読み込みに失敗しました。", ex);
        }
    }
}
