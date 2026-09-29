using System.Text;
using LogMonitor.Core.Data;
using LogMonitor.Core.Services;

namespace LogMonitor.App.Views;

/// <summary>設定値（m_setting）の編集と、運用履歴の確認。</summary>
public sealed class SettingsView : WorkspaceView
{
    private readonly DataGridView _settingGrid = new()
    {
        Dock = DockStyle.Fill,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        SelectionMode = DataGridViewSelectionMode.CellSelect,
        RowHeadersVisible = false,
        BackgroundColor = UiTheme.Surface,
        BorderStyle = BorderStyle.None,
        EnableHeadersVisualStyles = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        Font = UiTheme.BaseFont,
    };

    private readonly DataGridView _sessionGrid = UiTheme.CreateGrid();
    private readonly DataGridView _operationGrid = UiTheme.CreateGrid();
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 24, Font = UiTheme.SubtitleFont, ForeColor = UiTheme.SubText, Padding = new Padding(4, 4, 0, 0) };

    public SettingsView(AppServices services) : base(services)
    {
        BuildLayout();
    }

    public override string ViewTitle => "設定・マスタ";

    public override string ViewDescription => "通知先・しきい値・収集ポートなどの設定値と、エージェント接続／操作の履歴を確認します。";

    private void BuildLayout()
    {
        BuildSettingGrid();
        BuildHistoryGrids();

        var save = UiTheme.CreateButton("設定を保存", primary: true);
        var reload = UiTheme.CreateButton("読み直す");
        var testMail = UiTheme.CreateButton("通知のテスト送信");
        var purge = UiTheme.CreateButton("保持期間を過ぎたログを削除");

        save.Click += (_, _) => SaveSettings();
        reload.Click += (_, _) => LoadSettings();
        testMail.Click += async (_, _) => await SendTestAsync();
        purge.Click += (_, _) => PurgeLogs();

        var tabs = new TabControl { Dock = DockStyle.Fill, Font = UiTheme.BaseFont };

        var settingPage = new TabPage("設定値") { BackColor = UiTheme.Surface, Padding = new Padding(6) };
        settingPage.Controls.Add(_settingGrid);
        settingPage.Controls.Add(_status);
        settingPage.Controls.Add(CreateToolbar(save, reload, testMail, purge));

        var sessionPage = new TabPage("エージェント接続履歴") { BackColor = UiTheme.Surface, Padding = new Padding(6) };
        sessionPage.Controls.Add(_sessionGrid);

        var operationPage = new TabPage("操作履歴") { BackColor = UiTheme.Surface, Padding = new Padding(6) };
        operationPage.Controls.Add(_operationGrid);

        tabs.TabPages.Add(settingPage);
        tabs.TabPages.Add(sessionPage);
        tabs.TabPages.Add(operationPage);

        Controls.Add(tabs);
    }

    private void BuildSettingGrid()
    {
        _settingGrid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(243, 244, 246);
        _settingGrid.ColumnHeadersDefaultCellStyle.Font = UiTheme.BoldFont;
        _settingGrid.AlternatingRowsDefaultCellStyle.BackColor = UiTheme.GridAlternate;
        _settingGrid.RowTemplate.Height = 26;

        _settingGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "category", HeaderText = "区分", FillWeight = 10, ReadOnly = true },
            new DataGridViewTextBoxColumn { Name = "key", HeaderText = "設定キー", FillWeight = 22, ReadOnly = true },
            new DataGridViewTextBoxColumn { Name = "value", HeaderText = "設定値", FillWeight = 30, ReadOnly = false },
            new DataGridViewTextBoxColumn { Name = "description", HeaderText = "説明", FillWeight = 32, ReadOnly = true },
            new DataGridViewTextBoxColumn { Name = "updated", HeaderText = "更新日時", FillWeight = 14, ReadOnly = true });
    }

    private void BuildHistoryGrids()
    {
        _sessionGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "connected", HeaderText = "接続日時", FillWeight = 16 },
            new DataGridViewTextBoxColumn { Name = "agent", HeaderText = "エージェント", FillWeight = 16 },
            new DataGridViewTextBoxColumn { Name = "version", HeaderText = "版", FillWeight = 8 },
            new DataGridViewTextBoxColumn { Name = "endpoint", HeaderText = "接続元", FillWeight = 16 },
            new DataGridViewTextBoxColumn { Name = "lines", HeaderText = "受信行数", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "disconnected", HeaderText = "切断日時", FillWeight = 16 },
            new DataGridViewTextBoxColumn { Name = "status", HeaderText = "状態", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "message", HeaderText = "メッセージ", FillWeight = 18 });

        _operationGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "at", HeaderText = "日時", FillWeight = 14 },
            new DataGridViewTextBoxColumn { Name = "category", HeaderText = "区分", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "operation", HeaderText = "操作", FillWeight = 22 },
            new DataGridViewTextBoxColumn { Name = "detail", HeaderText = "内容", FillWeight = 38 },
            new DataGridViewTextBoxColumn { Name = "result", HeaderText = "結果", FillWeight = 8 },
            new DataGridViewTextBoxColumn { Name = "user", HeaderText = "実行者", FillWeight = 12 });
    }

    public override void ActivateView()
    {
        LoadSettings();
        LoadHistories();
    }

    private void LoadSettings()
    {
        try
        {
            Services.Settings.Reload();
            _settingGrid.Rows.Clear();

            foreach (var item in Services.Settings.All())
            {
                var index = _settingGrid.Rows.Add(
                    item.Category,
                    item.Key,
                    item.Value,
                    item.Description ?? "-",
                    item.UpdatedAt.ToString("yyyy-MM-dd HH:mm"));

                if (item.IsSecret)
                {
                    _settingGrid.Rows[index].Cells["value"].Style.ForeColor = UiTheme.Warn;
                }
            }

            _status.Text = $"{_settingGrid.Rows.Count} 件の設定値。値を書き換えて「設定を保存」を押してください。";
        }
        catch (Exception ex)
        {
            ShowError("設定の読み込みに失敗しました。", ex);
        }
    }

    private void SaveSettings()
    {
        try
        {
            _settingGrid.EndEdit();

            var changes = new List<KeyValuePair<string, string>>();
            foreach (DataGridViewRow row in _settingGrid.Rows)
            {
                var key = Convert.ToString(row.Cells["key"].Value) ?? string.Empty;
                var value = Convert.ToString(row.Cells["value"].Value) ?? string.Empty;
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                if (!string.Equals(Services.Settings.GetString(key), value, StringComparison.Ordinal))
                {
                    changes.Add(new KeyValuePair<string, string>(key, value));
                }
            }

            if (changes.Count == 0)
            {
                _status.Text = "変更はありません。";
                return;
            }

            Services.Settings.SetMany(changes);
            Services.Diagnostics.WriteOperation("settings", "設定値の保存", string.Join(", ", changes.Select(x => x.Key)));
            LoadSettings();
            _status.Text = $"{changes.Count} 件の設定を保存しました。収集ポートを変更した場合はログ収集を再開始してください。";
        }
        catch (Exception ex)
        {
            ShowError("設定の保存に失敗しました。", ex);
        }
    }

    private async Task SendTestAsync()
    {
        if (!Confirm("現在の設定でメールと Teams へテスト通知を送信します。よろしいですか。"))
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
                text.AppendLine($"  {(result.Channel == "teams" ? "Teams" : "メール")}: "
                                + (result.Success ? $"成功（{result.Destination}）" : $"失敗 － {result.Error}"));
            }

            ShowInfo(text.ToString());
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

    private void PurgeLogs()
    {
        var days = Services.Settings.GetInt(SettingKeys.AppLogRetentionDays, 30);
        if (days <= 0)
        {
            ShowInfo("app.log_retention_days が 0 以下のため、ログは無期限で保持されます。");
            return;
        }

        if (!Confirm($"{days} 日より前に受信したログを削除します。よろしいですか。"))
        {
            return;
        }

        try
        {
            var deleted = Services.Logs.PurgeOlderThan(days);
            Services.Diagnostics.WriteOperation("settings", "古いログの削除", $"{days} 日以前 / {deleted} 行");
            ShowInfo($"{deleted:N0} 行を削除しました。");
        }
        catch (Exception ex)
        {
            ShowError("削除に失敗しました。", ex);
        }
    }

    private void LoadHistories()
    {
        try
        {
            _sessionGrid.Rows.Clear();
            foreach (var session in Services.Servers.RecentSessions(100))
            {
                _sessionGrid.Rows.Add(
                    session.ConnectedAt.ToString("yyyy-MM-dd HH:mm:ss"),
                    session.AgentName,
                    session.AgentVersion ?? "-",
                    session.RemoteEndpoint ?? "-",
                    session.ReceivedLines.ToString("N0"),
                    session.DisconnectedAt?.ToString("yyyy-MM-dd HH:mm:ss") ?? "接続中",
                    SessionStatusDisplay(session.Status),
                    session.Message ?? "-");
            }

            _operationGrid.Rows.Clear();
            foreach (var operation in Services.Diagnostics.RecentOperations(200))
            {
                _operationGrid.Rows.Add(
                    operation.OccurredAt.ToString("yyyy-MM-dd HH:mm:ss"),
                    operation.Category,
                    operation.Operation,
                    operation.Detail ?? "-",
                    operation.Result,
                    operation.UserName ?? "-");
            }
        }
        catch (Exception ex)
        {
            ShowError("履歴の読み込みに失敗しました。", ex);
        }
    }

    internal static string SessionStatusDisplay(string status) => status switch
    {
        "connected" => "接続中",
        "closed" => "切断",
        "error" => "異常切断",
        "aborted" => "強制切断",
        "rejected" => "接続拒否",
        _ => status,
    };
}
