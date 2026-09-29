using System.Text;
using System.Text.Json;
using LogMonitor.App.Forms;
using LogMonitor.Core.Data;
using LogMonitor.Core.Models;
using LogMonitor.Core.Services;

namespace LogMonitor.App.Views;

/// <summary>④ 登録サーバーのリアルタイムログ収集。</summary>
public sealed class LogCollectView : WorkspaceView
{
    private readonly Button _toggleButton = UiTheme.CreateButton("収集を開始", primary: true);
    private readonly Label _endpointLabel = new() { AutoSize = true, Padding = new Padding(0, 7, 0, 0), Font = UiTheme.BaseFont, ForeColor = UiTheme.SubText };
    private readonly Button _addServer = UiTheme.CreateButton("サーバー追加");
    private readonly Button _editServer = UiTheme.CreateButton("サーバー編集");
    private readonly Button _deleteServer = UiTheme.CreateButton("サーバー削除");
    private readonly Button _exportAgent = UiTheme.CreateButton("エージェント設定を書き出す");

    private readonly Button _addSource = UiTheme.CreateButton("ソース追加");
    private readonly Button _editSource = UiTheme.CreateButton("ソース編集");
    private readonly Button _deleteSource = UiTheme.CreateButton("ソース削除");

    private readonly DataGridView _serverGrid = UiTheme.CreateGrid();
    private readonly DataGridView _sourceGrid = UiTheme.CreateGrid();
    private readonly DataGridView _logGrid = UiTheme.CreateGrid();

    private readonly ComboBox _severityFilter = new() { Width = 100, DropDownStyle = ComboBoxStyle.DropDownList, Font = UiTheme.BaseFont };
    private readonly TextBox _keywordFilter = new() { Width = 150, Font = UiTheme.BaseFont };
    private readonly CheckBox _autoScroll = new() { Text = "自動スクロール", Checked = true, AutoSize = true, Font = UiTheme.BaseFont };
    private readonly Button _reloadLogs = UiTheme.CreateButton("再読み込み");
    private readonly Button _clearView = UiTheme.CreateButton("クリア");
    private readonly Label _logStatus = new() { Dock = DockStyle.Bottom, Height = 24, Font = UiTheme.SubtitleFont, ForeColor = UiTheme.SubText, Padding = new Padding(4, 4, 0, 0) };

    private readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 2000 };

    private List<TargetServer> _servers = [];
    private List<LogSource> _sources = [];

    /// <summary>画面に保持するログ行の上限（古い行から捨てる）。</summary>
    private const int MaxDisplayRows = 2000;

    public LogCollectView(AppServices services) : base(services)
    {
        BuildLayout();
        Services.Collector.LogsStored += OnLogsStored;
        Services.Collector.AgentConnected += OnAgentChanged;
        Services.Collector.AgentDisconnected += OnAgentChanged;
        _statusTimer.Tick += (_, _) => UpdateCollectorStatus();
        Disposed += (_, _) =>
        {
            Services.Collector.LogsStored -= OnLogsStored;
            Services.Collector.AgentConnected -= OnAgentChanged;
            Services.Collector.AgentDisconnected -= OnAgentChanged;
        };
    }

    public override string ViewTitle => "④ リアルタイムログ収集";

    public override string ViewDescription => "アプリ起動中のみ待ち受けを行い、各サーバーのエージェントから送られたログを取り込みます。";

    private void BuildLayout()
    {
        _toggleButton.Click += async (_, _) => await ToggleCollectorAsync();
        _addServer.Click += (_, _) => EditServer(new TargetServer { IsEnabled = true, CollectOnStartup = true });
        _editServer.Click += (_, _) => EditSelectedServer();
        _deleteServer.Click += (_, _) => DeleteSelectedServer();
        _exportAgent.Click += (_, _) => ExportAgentConfig();
        _addSource.Click += (_, _) => AddSource();
        _editSource.Click += (_, _) => EditSelectedSource();
        _deleteSource.Click += (_, _) => DeleteSelectedSource();
        _reloadLogs.Click += (_, _) => ReloadLogs();
        _clearView.Click += (_, _) => _logGrid.Rows.Clear();

        var toolbar = CreateToolbar(_toggleButton, _endpointLabel);
        var masterBar = CreateToolbar(_addServer, _editServer, _deleteServer, _exportAgent, _addSource, _editSource, _deleteSource);

        BuildServerGrid();
        BuildSourceGrid();
        BuildLogGrid();

        foreach (var item in Severity.List)
        {
            _severityFilter.Items.Add(item.Code);
        }

        _severityFilter.Items.Insert(0, "すべて");
        _severityFilter.SelectedIndex = 0;
        _keywordFilter.PlaceholderText = "本文のキーワード";

        var filterBar = CreateToolbar(
            new Label { Text = "下限重大度", AutoSize = true, Padding = new Padding(0, 7, 0, 0), Font = UiTheme.BaseFont },
            _severityFilter,
            _keywordFilter,
            _reloadLogs,
            _clearView,
            _autoScroll);

        var masterSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            BackColor = UiTheme.Background,
        };
        masterSplit.Panel1.Controls.Add(WrapGrid(_serverGrid, "監視対象サーバー"));
        masterSplit.Panel2.Controls.Add(WrapGrid(_sourceGrid, "ログソース（選択中のサーバー）"));
        ApplySplitRatio(masterSplit, 0.45);

        var logPanel = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Surface, Padding = new Padding(1) };
        logPanel.Controls.Add(_logGrid);
        logPanel.Controls.Add(_logStatus);
        logPanel.Controls.Add(filterBar);
        logPanel.Controls.Add(new Label
        {
            Text = "受信ログ（リアルタイム）",
            Dock = DockStyle.Top,
            Height = 26,
            Font = UiTheme.BoldFont,
            ForeColor = UiTheme.HeaderText,
            Padding = new Padding(8, 5, 0, 0),
        });

        var mainSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            BackColor = UiTheme.Background,
        };
        mainSplit.Panel1.Controls.Add(masterSplit);
        mainSplit.Panel2.Controls.Add(logPanel);
        ApplySplitRatio(mainSplit, 0.48);

        Controls.Add(mainSplit);
        Controls.Add(masterBar);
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

    private void BuildServerGrid()
    {
        _serverGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "code", HeaderText = "コード", FillWeight = 16 },
            new DataGridViewTextBoxColumn { Name = "name", HeaderText = "サーバー名", FillWeight = 24 },
            new DataGridViewTextBoxColumn { Name = "host", HeaderText = "ホスト", FillWeight = 18 },
            new DataGridViewTextBoxColumn { Name = "role", HeaderText = "役割", FillWeight = 16 },
            new DataGridViewTextBoxColumn { Name = "state", HeaderText = "収集", FillWeight = 12 },
            new DataGridViewTextBoxColumn { Name = "connection", HeaderText = "接続", FillWeight = 14 });

        _serverGrid.SelectionChanged += (_, _) => LoadSources();
        _serverGrid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
            {
                EditSelectedServer();
            }
        };
    }

    private void BuildSourceGrid()
    {
        _sourceGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "name", HeaderText = "ソース名", FillWeight = 18 },
            new DataGridViewTextBoxColumn { Name = "type", HeaderText = "種別", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "path", HeaderText = "パス／ログ名", FillWeight = 38 },
            new DataGridViewTextBoxColumn { Name = "severity", HeaderText = "下限", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "encoding", HeaderText = "文字コード", FillWeight = 12 },
            new DataGridViewTextBoxColumn { Name = "enabled", HeaderText = "収集", FillWeight = 10 });

        _sourceGrid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
            {
                EditSelectedSource();
            }
        };
    }

    private void BuildLogGrid()
    {
        _logGrid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "occurred", HeaderText = "発生日時", FillWeight = 16 },
            new DataGridViewTextBoxColumn { Name = "severity", HeaderText = "重大度", FillWeight = 9 },
            new DataGridViewTextBoxColumn { Name = "server", HeaderText = "サーバー", FillWeight = 14 },
            new DataGridViewTextBoxColumn { Name = "source", HeaderText = "ソース", FillWeight = 13 },
            new DataGridViewTextBoxColumn { Name = "message", HeaderText = "本文", FillWeight = 48 });
        UiTheme.ApplySeverityColoring(_logGrid, "severity");
        _logGrid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && _logGrid.Rows[e.RowIndex].Tag is LogEntry entry)
            {
                ShowLogDetail(entry);
            }
        };
    }

    public override void ActivateView()
    {
        LoadServers();
        ReloadLogs();
        UpdateCollectorStatus();
        _statusTimer.Start();
    }

    public override void DeactivateView() => _statusTimer.Stop();

    /* ---------------- コレクタ ---------------- */

    private async Task ToggleCollectorAsync()
    {
        _toggleButton.Enabled = false;
        try
        {
            if (Services.Collector.IsRunning)
            {
                await Services.Collector.StopAsync();
                Services.Diagnostics.WriteOperation("collector", "ログ収集の停止", null);
            }
            else
            {
                Services.Collector.Start();
                Services.Diagnostics.WriteOperation("collector", "ログ収集の開始", Services.Collector.Endpoint);
            }
        }
        catch (Exception ex)
        {
            ShowError("ログ収集の切り替えに失敗しました。", ex);
        }
        finally
        {
            _toggleButton.Enabled = true;
            UpdateCollectorStatus();
        }
    }

    private void UpdateCollectorStatus()
    {
        var status = Services.Collector.GetStatus();
        _toggleButton.Text = status.IsRunning ? "収集を停止" : "収集を開始";
        _endpointLabel.Text = status.IsRunning
            ? $"待ち受け {status.Endpoint}　接続 {status.AgentCount} 台　受信 {status.TotalReceived:N0} 行　開始 {status.StartedAt:HH:mm:ss}"
            : "停止中（このアプリを起動している間だけ収集します）";

        UpdateServerConnectionColumn();
    }

    private void UpdateServerConnectionColumn()
    {
        var connected = Services.Collector.Agents.Select(x => x.ServerId).Where(x => x is not null).ToHashSet();
        for (var i = 0; i < _serverGrid.Rows.Count && i < _servers.Count; i++)
        {
            var isConnected = connected.Contains(_servers[i].ServerId);
            _serverGrid.Rows[i].Cells["connection"].Value = isConnected ? "接続中" : "未接続";
            _serverGrid.Rows[i].Cells["connection"].Style.ForeColor = isConnected ? UiTheme.Good : UiTheme.SubText;
        }
    }

    private void OnAgentChanged(object? sender, ConnectedAgent agent) => RunOnUi(UpdateCollectorStatus);

    private void OnLogsStored(object? sender, IReadOnlyList<LogEntry> entries)
        => RunOnUi(() =>
        {
            var minRank = SelectedMinRank();
            var keyword = _keywordFilter.Text.Trim();

            foreach (var entry in entries)
            {
                if (entry.SeverityRank < minRank)
                {
                    continue;
                }

                if (keyword.Length > 0 && !entry.Message.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                AppendLogRow(entry);
            }

            TrimLogRows();
            if (_autoScroll.Checked && _logGrid.Rows.Count > 0)
            {
                _logGrid.FirstDisplayedScrollingRowIndex = _logGrid.Rows.Count - 1;
            }

            _logStatus.Text = $"表示 {_logGrid.Rows.Count:N0} 行　（最新受信 {DateTime.Now:HH:mm:ss}）";
        });

    private void AppendLogRow(LogEntry entry)
    {
        var index = _logGrid.Rows.Add(
            entry.OccurredAt.ToString("yyyy-MM-dd HH:mm:ss"),
            entry.SeverityCode,
            entry.ServerName ?? entry.HostName ?? "-",
            entry.SourceName ?? "-",
            entry.Message);
        _logGrid.Rows[index].Tag = entry;
    }

    private void TrimLogRows()
    {
        while (_logGrid.Rows.Count > MaxDisplayRows)
        {
            _logGrid.Rows.RemoveAt(0);
        }
    }

    private int SelectedMinRank()
    {
        var value = Convert.ToString(_severityFilter.SelectedItem);
        return string.IsNullOrEmpty(value) || value == "すべて" ? 0 : Severity.RankOf(value);
    }

    private void ReloadLogs()
    {
        try
        {
            var condition = new LogSearchCondition
            {
                MaxRows = 500,
                Keyword = string.IsNullOrWhiteSpace(_keywordFilter.Text) ? null : _keywordFilter.Text.Trim(),
                MinSeverity = _severityFilter.SelectedIndex <= 0 ? null : Convert.ToString(_severityFilter.SelectedItem),
                ServerId = SelectedServer()?.ServerId,
            };

            var entries = Services.Logs.Search(condition);
            entries.Reverse();

            _logGrid.Rows.Clear();
            foreach (var entry in entries)
            {
                AppendLogRow(entry);
            }

            if (_logGrid.Rows.Count > 0)
            {
                _logGrid.FirstDisplayedScrollingRowIndex = _logGrid.Rows.Count - 1;
            }

            _logStatus.Text = $"表示 {_logGrid.Rows.Count:N0} 行　（DB 全体 {Services.Logs.TotalCount():N0} 行）";
        }
        catch (Exception ex)
        {
            ShowError("ログの読み込みに失敗しました。", ex);
        }
    }

    private static void ShowLogDetail(LogEntry entry)
    {
        var text = new StringBuilder();
        text.AppendLine($"発生日時 : {entry.OccurredAt:yyyy-MM-dd HH:mm:ss.fff}");
        text.AppendLine($"受信日時 : {entry.ReceivedAt:yyyy-MM-dd HH:mm:ss.fff}");
        text.AppendLine($"重大度   : {entry.SeverityCode} ({Severity.NameOf(entry.SeverityCode)})");
        text.AppendLine($"サーバー : {entry.ServerName ?? entry.HostName ?? "-"}");
        text.AppendLine($"ソース   : {entry.SourceName ?? "-"}");
        text.AppendLine();
        text.AppendLine("本文:");
        text.AppendLine(entry.Message);
        text.AppendLine();
        text.AppendLine("元の行:");
        text.AppendLine(entry.RawLine ?? "-");

        MessageBox.Show(text.ToString(), $"ログ詳細 (log_id={entry.LogId})", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /* ---------------- マスタ操作 ---------------- */

    private void LoadServers()
    {
        try
        {
            var selectedId = SelectedServer()?.ServerId;
            _servers = Services.Servers.GetServers();
            _serverGrid.Rows.Clear();

            foreach (var server in _servers)
            {
                _serverGrid.Rows.Add(
                    server.ServerCode,
                    server.ServerName,
                    server.HostName,
                    server.RoleName ?? "-",
                    server.IsEnabled ? "対象" : "対象外",
                    "-");
            }

            if (selectedId is not null)
            {
                var index = _servers.FindIndex(x => x.ServerId == selectedId);
                if (index >= 0)
                {
                    _serverGrid.Rows[index].Selected = true;
                }
            }
            else if (_serverGrid.Rows.Count > 0)
            {
                _serverGrid.Rows[0].Selected = true;
            }

            UpdateServerConnectionColumn();
            LoadSources();
        }
        catch (Exception ex)
        {
            ShowError("監視対象サーバーの読み込みに失敗しました。", ex);
        }
    }

    private void LoadSources()
    {
        var server = SelectedServer();
        _sourceGrid.Rows.Clear();
        if (server is null)
        {
            _sources = [];
            return;
        }

        _sources = Services.Servers.GetSources(server.ServerId);
        foreach (var source in _sources)
        {
            _sourceGrid.Rows.Add(
                source.SourceName,
                source.SourceType,
                source.SourcePath,
                source.MinSeverity,
                source.EncodingName,
                source.IsEnabled ? "対象" : "対象外");
        }
    }

    private TargetServer? SelectedServer()
    {
        var index = _serverGrid.CurrentRow?.Index ?? -1;
        return index >= 0 && index < _servers.Count ? _servers[index] : null;
    }

    private LogSource? SelectedSource()
    {
        var index = _sourceGrid.CurrentRow?.Index ?? -1;
        return index >= 0 && index < _sources.Count ? _sources[index] : null;
    }

    private void EditServer(TargetServer server)
    {
        using var form = new ServerEditForm(Services, server);
        if (form.ShowDialog(this) == DialogResult.OK)
        {
            LoadServers();
        }
    }

    private void EditSelectedServer()
    {
        var server = SelectedServer();
        if (server is null)
        {
            ShowError("サーバーを一覧から選択してください。");
            return;
        }

        EditServer(server);
    }

    private void DeleteSelectedServer()
    {
        var server = SelectedServer();
        if (server is null)
        {
            ShowError("サーバーを一覧から選択してください。");
            return;
        }

        if (!Confirm($"「{server.ServerCode} {server.ServerName}」を削除します。"
                     + Environment.NewLine + "収集済みのログは監査のため残り、サーバーとの関連付けだけ外れます。"))
        {
            return;
        }

        try
        {
            Services.Servers.DeleteServer(server.ServerId);
            Services.Diagnostics.WriteOperation("master", "監視対象サーバーの削除", server.ServerCode);
            LoadServers();
        }
        catch (Exception ex)
        {
            ShowError("削除に失敗しました。", ex);
        }
    }

    private void AddSource()
    {
        var server = SelectedServer();
        if (server is null)
        {
            ShowError("先にサーバーを選択してください。");
            return;
        }

        using var form = new LogSourceEditForm(Services, new LogSource { ServerId = server.ServerId, IsEnabled = true });
        if (form.ShowDialog(this) == DialogResult.OK)
        {
            LoadSources();
        }
    }

    private void EditSelectedSource()
    {
        var source = SelectedSource();
        if (source is null)
        {
            ShowError("ログソースを一覧から選択してください。");
            return;
        }

        using var form = new LogSourceEditForm(Services, source);
        if (form.ShowDialog(this) == DialogResult.OK)
        {
            LoadSources();
        }
    }

    private void DeleteSelectedSource()
    {
        var source = SelectedSource();
        if (source is null)
        {
            ShowError("ログソースを一覧から選択してください。");
            return;
        }

        if (!Confirm($"ログソース「{source.SourceName}」を削除します。"))
        {
            return;
        }

        try
        {
            Services.Servers.DeleteSource(source.SourceId);
            Services.Diagnostics.WriteOperation("master", "ログソースの削除", source.SourceName);
            LoadSources();
        }
        catch (Exception ex)
        {
            ShowError("削除に失敗しました。", ex);
        }
    }

    /// <summary>選択中サーバーの登録内容から、エージェント配布用の agent.json を書き出す。</summary>
    private void ExportAgentConfig()
    {
        var server = SelectedServer();
        if (server is null)
        {
            ShowError("サーバーを一覧から選択してください。");
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Title = $"{server.ServerCode} のエージェント設定を保存",
            Filter = "JSON ファイル (*.json)|*.json",
            FileName = "agent.json",
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        try
        {
            var json = BuildAgentConfigJson(server, Services.Servers.GetSources(server.ServerId));
            File.WriteAllText(dialog.FileName, json, new UTF8Encoding(false));
            Services.Diagnostics.WriteOperation("master", "エージェント設定の書き出し", $"{server.ServerCode} → {dialog.FileName}");
            ShowInfo("エージェント設定を書き出しました。" + Environment.NewLine + dialog.FileName
                     + Environment.NewLine + Environment.NewLine
                     + "LogMonitor.Agent.exe と同じフォルダに置いて実行してください。");
        }
        catch (Exception ex)
        {
            ShowError("書き出しに失敗しました。", ex);
        }
    }

    /// <summary>agent.json の内容を組み立てる（単体試験対象）。</summary>
    internal string BuildAgentConfigJson(TargetServer server, List<LogSource> sources)
    {
        var host = Services.Settings.GetString(SettingKeys.CollectorBindAddress, "0.0.0.0");
        if (host is "0.0.0.0" or "::")
        {
            host = Environment.MachineName;
        }

        var config = new
        {
            collector = new
            {
                host,
                port = Services.Settings.GetInt(SettingKeys.CollectorPort, AgentProtocol.DefaultPort),
                secret = Services.Settings.GetString(SettingKeys.CollectorSharedSecret),
                reconnectSeconds = 5,
            },
            agent = new
            {
                name = server.ServerCode,
                heartbeatSeconds = 30,
                batchSize = 100,
                flushMs = 500,
                pollMs = 500,
            },
            sources = sources.Select(x => new
            {
                name = x.SourceName,
                type = x.SourceType,
                path = x.SourcePath,
                encoding = x.EncodingName,
                minSeverity = x.MinSeverity,
                readFromBeginning = x.ReadFromBeginning,
                enabled = x.IsEnabled,
            }).ToList(),
        };

        return JsonSerializer.Serialize(config, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
    }
}
