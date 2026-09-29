using System.Text;
using LogMonitor.App.Forms;
using LogMonitor.Core.Models;
using LogMonitor.Core.Services;
using MatchTypes = LogMonitor.Core.Models.MatchType;

namespace LogMonitor.App.Views;

/// <summary>⑤ 異常判定ルールの管理と、アラート・通知の履歴。</summary>
public sealed class AlertView : WorkspaceView
{
    private readonly DataGridView _ruleGrid = UiTheme.CreateGrid();
    private readonly DataGridView _alertGrid = UiTheme.CreateGrid();
    private readonly DataGridView _notificationGrid = UiTheme.CreateGrid();
    private readonly TextBox _alertDetail = new()
    {
        Dock = DockStyle.Fill,
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Vertical,
        Font = UiTheme.MonospaceFont,
        BackColor = UiTheme.Surface,
        BorderStyle = BorderStyle.None,
    };

    private readonly ComboBox _statusFilter = new() { Width = 130, DropDownStyle = ComboBoxStyle.DropDownList, Font = UiTheme.BaseFont };

    private List<AlertRule> _rules = [];
    private List<Alert> _alerts = [];

    public AlertView(AppServices services) : base(services)
    {
        BuildLayout();
        Services.AlertEngine.AlertRaised += OnAlertRaised;
        Disposed += (_, _) => Services.AlertEngine.AlertRaised -= OnAlertRaised;
    }

    public override string ViewTitle => "⑤ 異常検知・通知";

    public override string ViewDescription => "ログの異常判定ルールを設定し、検知したアラートとメール／Teams 通知の結果を確認します。";

    private void BuildLayout()
    {
        var tabs = new TabControl { Dock = DockStyle.Fill, Font = UiTheme.BaseFont };
        tabs.TabPages.Add(BuildRuleTab());
        tabs.TabPages.Add(BuildAlertTab());
        tabs.TabPages.Add(BuildNotificationTab());
        Controls.Add(tabs);
    }

    /* ---------------- ルール ---------------- */

    private TabPage BuildRuleTab()
    {
        var page = new TabPage("異常判定ルール") { BackColor = UiTheme.Surface, Padding = new Padding(6) };

        _ruleGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "name", HeaderText = "ルール名", FillWeight = 20 },
            new DataGridViewTextBoxColumn { Name = "scope", HeaderText = "対象", FillWeight = 14 },
            new DataGridViewTextBoxColumn { Name = "condition", HeaderText = "判定条件", FillWeight = 30 },
            new DataGridViewTextBoxColumn { Name = "window", HeaderText = "期間/抑止", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "severity", HeaderText = "重大度", FillWeight = 8 },
            new DataGridViewTextBoxColumn { Name = "notify", HeaderText = "通知先", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "enabled", HeaderText = "状態", FillWeight = 8 });
        UiTheme.ApplySeverityColoring(_ruleGrid, "severity");
        _ruleGrid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
            {
                EditRule();
            }
        };

        var add = UiTheme.CreateButton("ルール追加", primary: true);
        var edit = UiTheme.CreateButton("編集");
        var toggle = UiTheme.CreateButton("有効/無効");
        var delete = UiTheme.CreateButton("削除");
        var test = UiTheme.CreateButton("直近ログで判定テスト");
        var notifyTest = UiTheme.CreateButton("通知のテスト送信");

        add.Click += (_, _) => AddRule();
        edit.Click += (_, _) => EditRule();
        toggle.Click += (_, _) => ToggleRule();
        delete.Click += (_, _) => DeleteRule();
        test.Click += (_, _) => TestRule();
        notifyTest.Click += async (_, _) => await SendTestNotificationAsync();

        page.Controls.Add(_ruleGrid);
        page.Controls.Add(CreateToolbar(add, edit, toggle, delete, test, notifyTest));
        return page;
    }

    private void LoadRules()
    {
        try
        {
            _rules = Services.Alerts.GetRules();
            _ruleGrid.Rows.Clear();
            foreach (var rule in _rules)
            {
                var notify = new List<string>();
                if (rule.NotifyMail)
                {
                    notify.Add("メール");
                }

                if (rule.NotifyTeams)
                {
                    notify.Add("Teams");
                }

                _ruleGrid.Rows.Add(
                    rule.RuleName,
                    DescribeScope(rule),
                    rule.ConditionDisplay,
                    $"{rule.WindowSeconds}s / {rule.CooldownSeconds}s",
                    rule.AlertSeverity,
                    notify.Count == 0 ? "-" : string.Join("・", notify),
                    rule.IsEnabled ? "有効" : "無効");

                if (!rule.IsEnabled)
                {
                    _ruleGrid.Rows[^1].DefaultCellStyle.ForeColor = UiTheme.SubText;
                }
            }
        }
        catch (Exception ex)
        {
            ShowError("ルールの読み込みに失敗しました。", ex);
        }
    }

    private string DescribeScope(AlertRule rule)
    {
        if (rule.SourceId is > 0)
        {
            var source = Services.Servers.GetAllSources().FirstOrDefault(x => x.SourceId == rule.SourceId);
            return source is null ? "（ソース指定）" : source.SourceName;
        }

        if (rule.ServerId is > 0)
        {
            var server = Services.Servers.GetServer(rule.ServerId.Value);
            return server?.ServerCode ?? "（サーバー指定）";
        }

        return "全サーバー";
    }

    private AlertRule? SelectedRule()
    {
        var index = _ruleGrid.CurrentRow?.Index ?? -1;
        if (index < 0 || index >= _rules.Count)
        {
            ShowError("ルールを一覧から選択してください。");
            return null;
        }

        return _rules[index];
    }

    private void AddRule()
    {
        var rule = new AlertRule
        {
            MatchTypeCode = MatchTypes.Severity,
            MinSeverity = Severity.Error,
            AlertSeverity = Severity.Error,
            IsEnabled = true,
            SortNo = (_rules.Count + 1) * 10,
        };

        using var form = new AlertRuleEditForm(Services, rule);
        if (form.ShowDialog(this) == DialogResult.OK)
        {
            LoadRules();
        }
    }

    private void EditRule()
    {
        var rule = SelectedRule();
        if (rule is null)
        {
            return;
        }

        using var form = new AlertRuleEditForm(Services, rule);
        if (form.ShowDialog(this) == DialogResult.OK)
        {
            LoadRules();
        }
    }

    private void ToggleRule()
    {
        var rule = SelectedRule();
        if (rule is null)
        {
            return;
        }

        try
        {
            Services.Alerts.SetRuleEnabled(rule.RuleId, !rule.IsEnabled);
            Services.AlertEngine.ReloadRules();
            Services.Diagnostics.WriteOperation("alert", "ルールの有効/無効切り替え", $"{rule.RuleName} → {(!rule.IsEnabled ? "有効" : "無効")}");
            LoadRules();
        }
        catch (Exception ex)
        {
            ShowError("切り替えに失敗しました。", ex);
        }
    }

    private void DeleteRule()
    {
        var rule = SelectedRule();
        if (rule is null)
        {
            return;
        }

        if (!Confirm($"ルール「{rule.RuleName}」を削除します。よろしいですか。"))
        {
            return;
        }

        try
        {
            Services.Alerts.DeleteRule(rule.RuleId);
            Services.AlertEngine.ReloadRules();
            Services.Diagnostics.WriteOperation("alert", "ルールの削除", rule.RuleName);
            LoadRules();
        }
        catch (Exception ex)
        {
            ShowError("削除に失敗しました。", ex);
        }
    }

    /// <summary>直近のログにルールを当てて、何件が該当するかを確認する（通知はしない）。</summary>
    private void TestRule()
    {
        var rule = SelectedRule();
        if (rule is null)
        {
            return;
        }

        try
        {
            var entries = Services.Logs.Search(new LogSearchCondition { MaxRows = 1000 });
            var matched = AlertEngine.TestRule(rule, entries);

            var text = new StringBuilder();
            text.AppendLine($"直近 {entries.Count} 件のログに対して「{rule.RuleName}」を判定しました。");
            text.AppendLine();
            text.AppendLine($"判定条件 : {rule.ConditionDisplay}");
            text.AppendLine($"該当件数 : {matched.Count} 件");
            text.AppendLine($"しきい値 : {rule.ThresholdCount} 件 / {rule.WindowSeconds} 秒");
            text.AppendLine();

            foreach (var entry in matched.Take(10))
            {
                text.AppendLine($"[{entry.OccurredAt:MM/dd HH:mm:ss}] {entry.SeverityCode} {entry.SourceName}: {entry.Message}");
            }

            if (matched.Count > 10)
            {
                text.AppendLine($"… 他 {matched.Count - 10} 件");
            }

            MessageBox.Show(text.ToString(), "判定テスト", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            ShowError("判定テストに失敗しました。", ex);
        }
    }

    private async Task SendTestNotificationAsync()
    {
        if (!Confirm("設定されているメール／Teams の宛先へテスト通知を送信します。よろしいですか。"))
        {
            return;
        }

        Cursor = Cursors.WaitCursor;
        try
        {
            var results = await Services.Notifications.SendTestAsync();
            var text = new StringBuilder("テスト送信の結果:" + Environment.NewLine);
            foreach (var result in results)
            {
                text.AppendLine($"  {(result.Channel == NotificationRecord.ChannelTeams ? "Teams" : "メール")}: "
                                + (result.Success ? $"成功（{result.Destination}）" : $"失敗 － {result.Error}"));
            }

            ShowInfo(text.ToString());
            LoadAlerts();
            LoadNotifications();
        }
        catch (Exception ex)
        {
            ShowError("テスト送信に失敗しました。", ex);
        }
        finally
        {
            Cursor = Cursors.Default;
        }
    }

    /* ---------------- アラート ---------------- */

    private TabPage BuildAlertTab()
    {
        var page = new TabPage("アラート履歴") { BackColor = UiTheme.Surface, Padding = new Padding(6) };

        _alertGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "raised", HeaderText = "発生日時", FillWeight = 15 },
            new DataGridViewTextBoxColumn { Name = "severity", HeaderText = "重大度", FillWeight = 8 },
            new DataGridViewTextBoxColumn { Name = "rule", HeaderText = "ルール", FillWeight = 20 },
            new DataGridViewTextBoxColumn { Name = "server", HeaderText = "対象", FillWeight = 12 },
            new DataGridViewTextBoxColumn { Name = "title", HeaderText = "内容", FillWeight = 26 },
            new DataGridViewTextBoxColumn { Name = "count", HeaderText = "件数", FillWeight = 7 },
            new DataGridViewTextBoxColumn { Name = "notify", HeaderText = "通知", FillWeight = 12 },
            new DataGridViewTextBoxColumn { Name = "status", HeaderText = "状態", FillWeight = 10 });
        UiTheme.ApplySeverityColoring(_alertGrid, "severity");
        _alertGrid.SelectionChanged += (_, _) => ShowAlertDetail();

        _statusFilter.Items.AddRange(["すべて", "未対応", "確認済", "対応済"]);
        _statusFilter.SelectedIndex = 0;
        _statusFilter.SelectedIndexChanged += (_, _) => LoadAlerts();

        var ack = UiTheme.CreateButton("確認済にする");
        var close = UiTheme.CreateButton("対応済にする");
        var reload = UiTheme.CreateButton("再読み込み");
        ack.Click += (_, _) => UpdateAlertStatus("ack");
        close.Click += (_, _) => UpdateAlertStatus("closed");
        reload.Click += (_, _) => LoadAlerts();

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            BackColor = UiTheme.Surface,
        };
        split.Panel1.Controls.Add(_alertGrid);

        var detailPanel = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Surface, Padding = new Padding(6) };
        detailPanel.Controls.Add(_alertDetail);
        detailPanel.Controls.Add(new Label
        {
            Text = "アラートの詳細と通知結果",
            Dock = DockStyle.Top,
            Height = 24,
            Font = UiTheme.BoldFont,
            ForeColor = UiTheme.HeaderText,
        });
        split.Panel2.Controls.Add(detailPanel);
        ApplySplitRatio(split, 0.55);

        page.Controls.Add(split);
        page.Controls.Add(CreateToolbar(
            new Label { Text = "状態", AutoSize = true, Padding = new Padding(0, 7, 0, 0), Font = UiTheme.BaseFont },
            _statusFilter, ack, close, reload));
        return page;
    }

    private void LoadAlerts()
    {
        try
        {
            var status = _statusFilter.SelectedIndex switch
            {
                1 => "open",
                2 => "ack",
                3 => "closed",
                _ => null,
            };

            _alerts = Services.Alerts.SearchAlerts(new AlertSearchCondition { Status = status, MaxRows = 300 });
            _alertGrid.Rows.Clear();

            foreach (var alert in _alerts)
            {
                var notifications = Services.Alerts.GetNotifications(alert.AlertId);
                var sent = notifications.Count(x => x.Status == "sent");
                var failed = notifications.Count(x => x.Status == "failed");
                var notifyText = notifications.Count == 0 ? "-" : $"成功 {sent} / 失敗 {failed}";

                var index = _alertGrid.Rows.Add(
                    alert.RaisedAt.ToString("yyyy-MM-dd HH:mm:ss"),
                    alert.SeverityCode,
                    alert.RuleName,
                    alert.ServerName ?? "-",
                    alert.Title,
                    alert.MatchedCount.ToString(),
                    notifyText,
                    DashboardView.AlertStatusDisplay(alert.Status));

                if (failed > 0)
                {
                    _alertGrid.Rows[index].Cells["notify"].Style.ForeColor = UiTheme.Danger;
                }
            }

            ShowAlertDetail();
        }
        catch (Exception ex)
        {
            ShowError("アラート履歴の読み込みに失敗しました。", ex);
        }
    }

    private void ShowAlertDetail()
    {
        var index = _alertGrid.CurrentRow?.Index ?? -1;
        if (index < 0 || index >= _alerts.Count)
        {
            _alertDetail.Text = string.Empty;
            return;
        }

        try
        {
            var alert = Services.Alerts.GetAlert(_alerts[index].AlertId);
            if (alert is null)
            {
                return;
            }

            var text = new StringBuilder();
            text.AppendLine($"アラート番号 : {alert.AlertId}");
            text.AppendLine($"発生日時     : {alert.RaisedAt:yyyy-MM-dd HH:mm:ss}");
            text.AppendLine($"重大度       : {alert.SeverityCode} ({Severity.NameOf(alert.SeverityCode)})");
            text.AppendLine($"ルール       : {alert.RuleName}");
            text.AppendLine($"対象         : {alert.ServerName ?? "（全サーバー）"}");
            text.AppendLine($"該当件数     : {alert.MatchedCount} 件 / {alert.WindowSeconds} 秒");
            text.AppendLine($"状態         : {DashboardView.AlertStatusDisplay(alert.Status)}");
            if (alert.AcknowledgedAt is not null)
            {
                text.AppendLine($"確認         : {alert.AcknowledgedAt:yyyy-MM-dd HH:mm:ss} {alert.AcknowledgedBy}");
            }

            text.AppendLine();
            text.AppendLine("--- 詳細 ---");
            text.AppendLine(alert.Detail ?? "-");
            text.AppendLine();
            text.AppendLine("--- 通知結果 ---");
            if (alert.Notifications.Count == 0)
            {
                text.AppendLine("通知記録はありません。");
            }
            else
            {
                foreach (var notification in alert.Notifications)
                {
                    text.AppendLine($"[{notification.ChannelDisplay}] {NotificationStatusDisplay(notification.Status)}"
                                    + $"　試行 {notification.AttemptCount} 回　宛先 {notification.Destination ?? "-"}");
                    if (!string.IsNullOrWhiteSpace(notification.ErrorMessage))
                    {
                        text.AppendLine($"    エラー: {notification.ErrorMessage}");
                    }
                }
            }

            _alertDetail.Text = text.ToString();
        }
        catch (Exception ex)
        {
            _alertDetail.Text = "詳細の取得に失敗しました: " + ex.Message;
        }
    }

    private void UpdateAlertStatus(string status)
    {
        var index = _alertGrid.CurrentRow?.Index ?? -1;
        if (index < 0 || index >= _alerts.Count)
        {
            ShowError("アラートを一覧から選択してください。");
            return;
        }

        try
        {
            Services.Alerts.UpdateAlertStatus(_alerts[index].AlertId, status, Environment.UserName, null);
            Services.Diagnostics.WriteOperation("alert", "アラート状態の更新", $"alert_id={_alerts[index].AlertId} → {status}");
            LoadAlerts();
        }
        catch (Exception ex)
        {
            ShowError("状態の更新に失敗しました。", ex);
        }
    }

    private void OnAlertRaised(object? sender, Alert alert) => RunOnUi(() =>
    {
        if (Visible)
        {
            LoadAlerts();
            LoadNotifications();
        }
    });

    /* ---------------- 通知履歴 ---------------- */

    private TabPage BuildNotificationTab()
    {
        var page = new TabPage("通知履歴") { BackColor = UiTheme.Surface, Padding = new Padding(6) };

        _notificationGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "created", HeaderText = "日時", FillWeight = 14 },
            new DataGridViewTextBoxColumn { Name = "channel", HeaderText = "経路", FillWeight = 8 },
            new DataGridViewTextBoxColumn { Name = "destination", HeaderText = "宛先", FillWeight = 24 },
            new DataGridViewTextBoxColumn { Name = "subject", HeaderText = "件名", FillWeight = 28 },
            new DataGridViewTextBoxColumn { Name = "status", HeaderText = "結果", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "attempts", HeaderText = "試行", FillWeight = 6 },
            new DataGridViewTextBoxColumn { Name = "error", HeaderText = "エラー", FillWeight = 24 });

        var reload = UiTheme.CreateButton("再読み込み");
        reload.Click += (_, _) => LoadNotifications();

        page.Controls.Add(_notificationGrid);
        page.Controls.Add(CreateToolbar(reload));
        return page;
    }

    private void LoadNotifications()
    {
        try
        {
            _notificationGrid.Rows.Clear();
            foreach (var notification in Services.Alerts.RecentNotifications(200))
            {
                var index = _notificationGrid.Rows.Add(
                    (notification.SentAt ?? notification.CreatedAt).ToString("yyyy-MM-dd HH:mm:ss"),
                    notification.ChannelDisplay,
                    notification.Destination ?? "-",
                    notification.Subject ?? "-",
                    NotificationStatusDisplay(notification.Status),
                    notification.AttemptCount.ToString(),
                    notification.ErrorMessage ?? "-");

                _notificationGrid.Rows[index].Cells["status"].Style.ForeColor = notification.Status switch
                {
                    "sent" => UiTheme.Good,
                    "failed" => UiTheme.Danger,
                    _ => UiTheme.SubText,
                };
            }
        }
        catch (Exception ex)
        {
            ShowError("通知履歴の読み込みに失敗しました。", ex);
        }
    }

    internal static string NotificationStatusDisplay(string status) => status switch
    {
        "sent" => "送信成功",
        "failed" => "送信失敗",
        "skipped" => "送信対象外",
        "pending" => "送信待ち",
        _ => status,
    };

    public override void ActivateView()
    {
        LoadRules();
        LoadAlerts();
        LoadNotifications();
    }
}
