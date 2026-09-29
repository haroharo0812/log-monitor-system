using LogMonitor.Core.Models;
using LogMonitor.Core.Services;
using MatchTypes = LogMonitor.Core.Models.MatchType;

namespace LogMonitor.App.Forms;

/// <summary>異常判定ルールの登録・編集。</summary>
public sealed class AlertRuleEditForm : Form
{
    private readonly AppServices _services;
    private readonly AlertRule _rule;
    private readonly List<TargetServer> _servers;
    private readonly List<LogSource> _sources;

    private readonly TextBox _name = new();
    private readonly ComboBox _server = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _source = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _matchType = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _pattern = new();
    private readonly ComboBox _minSeverity = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown _threshold = new() { Minimum = 1, Maximum = 100000, Value = 1 };
    private readonly NumericUpDown _window = new() { Minimum = 1, Maximum = 86400, Value = 60 };
    private readonly NumericUpDown _cooldown = new() { Minimum = 0, Maximum = 86400, Value = 300 };
    private readonly ComboBox _alertSeverity = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox _notifyMail = new() { Text = "メールで通知する", AutoSize = false };
    private readonly CheckBox _notifyTeams = new() { Text = "Teams へ通知する", AutoSize = false };
    private readonly TextBox _mailTo = new();
    private readonly CheckBox _enabled = new() { Text = "このルールを有効にする", AutoSize = false };
    private readonly NumericUpDown _sortNo = new() { Minimum = 0, Maximum = 9999, Value = 0 };
    private readonly TextBox _note = new() { Multiline = true };

    public AlertRuleEditForm(AppServices services, AlertRule rule)
    {
        _services = services;
        _rule = rule;
        _servers = services.Servers.GetServers();
        _sources = services.Servers.GetAllSources();

        FormLayout.Prepare(this, rule.RuleId > 0 ? "異常判定ルールの編集" : "異常判定ルールの登録", 640, 660);

        BuildChoices();
        LoadValues();

        var layout = new FormLayout()
            .Add("ルール名", _name)
            .Add("対象サーバー", _server)
            .Add("対象ログソース", _source)
            .Add("判定方式", _matchType)
            .Add("パターン", _pattern)
            .Add("下限重大度", _minSeverity)
            .Add("しきい値件数", _threshold)
            .Add("判定期間（秒）", _window)
            .Add("再通知抑止（秒）", _cooldown)
            .Add("アラート重大度", _alertSeverity)
            .Add("通知先", _notifyMail)
            .Add("", _notifyTeams)
            .Add("メール宛先（個別）", _mailTo)
            .Add("表示順", _sortNo)
            .Add("状態", _enabled)
            .Add("備考", _note, 60)
            .AddNote("キーワードは ; 区切りで複数指定でき、いずれかに一致したら該当とみなします。")
            .AddNote("メール宛先を空欄にすると、設定画面の既定の宛先へ送信します。");

        Controls.Add(layout.Control);
        Controls.Add(FormLayout.CreateButtonBar(this, Save));

        _matchType.SelectedIndexChanged += (_, _) => UpdateEnabledState();
        UpdateEnabledState();
    }

    private void BuildChoices()
    {
        _server.Items.Add("（すべてのサーバー）");
        foreach (var server in _servers)
        {
            _server.Items.Add($"{server.ServerCode} {server.ServerName}");
        }

        _source.Items.Add("（すべてのログソース）");
        foreach (var source in _sources)
        {
            var server = _servers.FirstOrDefault(x => x.ServerId == source.ServerId);
            _source.Items.Add($"{server?.ServerCode ?? "?"} / {source.SourceName}");
        }

        foreach (var type in MatchTypes.All)
        {
            _matchType.Items.Add(MatchTypes.DisplayName(type));
        }

        _minSeverity.Items.Add("（指定しない）");
        foreach (var item in Severity.List)
        {
            _minSeverity.Items.Add(item.Code);
            _alertSeverity.Items.Add(item.Code);
        }
    }

    private void LoadValues()
    {
        _name.Text = _rule.RuleName;
        _server.SelectedIndex = _rule.ServerId is null ? 0 : Math.Max(0, _servers.FindIndex(x => x.ServerId == _rule.ServerId) + 1);
        _source.SelectedIndex = _rule.SourceId is null ? 0 : Math.Max(0, _sources.FindIndex(x => x.SourceId == _rule.SourceId) + 1);
        _matchType.SelectedIndex = Math.Max(0, Array.IndexOf(MatchTypes.All, _rule.MatchTypeCode));
        _pattern.Text = _rule.Pattern ?? string.Empty;
        _minSeverity.SelectedItem = _rule.MinSeverity;
        if (_minSeverity.SelectedIndex < 0)
        {
            _minSeverity.SelectedIndex = 0;
        }

        _threshold.Value = Math.Clamp(_rule.ThresholdCount, 1, 100000);
        _window.Value = Math.Clamp(_rule.WindowSeconds, 1, 86400);
        _cooldown.Value = Math.Clamp(_rule.CooldownSeconds, 0, 86400);
        _alertSeverity.SelectedItem = _rule.AlertSeverity;
        if (_alertSeverity.SelectedIndex < 0)
        {
            _alertSeverity.SelectedItem = Severity.Error;
        }

        _notifyMail.Checked = _rule.NotifyMail;
        _notifyTeams.Checked = _rule.NotifyTeams;
        _mailTo.Text = _rule.MailTo ?? string.Empty;
        _enabled.Checked = _rule.IsEnabled;
        _sortNo.Value = Math.Clamp(_rule.SortNo, 0, 9999);
        _note.Text = _rule.Note ?? string.Empty;
    }

    private void UpdateEnabledState()
    {
        var type = SelectedMatchType();
        _pattern.Enabled = type is MatchTypes.Keyword or MatchTypes.Regex;
        _threshold.Enabled = type == MatchTypes.Count || type == MatchTypes.Keyword || type == MatchTypes.Regex;
    }

    private string SelectedMatchType()
    {
        var index = Math.Max(0, _matchType.SelectedIndex);
        return MatchTypes.All[Math.Min(index, MatchTypes.All.Length - 1)];
    }

    private bool Save()
    {
        _rule.RuleName = _name.Text.Trim();
        _rule.ServerId = _server.SelectedIndex <= 0 ? null : _servers[_server.SelectedIndex - 1].ServerId;
        _rule.SourceId = _source.SelectedIndex <= 0 ? null : _sources[_source.SelectedIndex - 1].SourceId;
        _rule.MatchTypeCode = SelectedMatchType();
        _rule.Pattern = string.IsNullOrWhiteSpace(_pattern.Text) ? null : _pattern.Text.Trim();
        _rule.MinSeverity = _minSeverity.SelectedIndex <= 0 ? null : Convert.ToString(_minSeverity.SelectedItem);
        _rule.ThresholdCount = (int)_threshold.Value;
        _rule.WindowSeconds = (int)_window.Value;
        _rule.CooldownSeconds = (int)_cooldown.Value;
        _rule.AlertSeverity = Convert.ToString(_alertSeverity.SelectedItem) ?? Severity.Error;
        _rule.NotifyMail = _notifyMail.Checked;
        _rule.NotifyTeams = _notifyTeams.Checked;
        _rule.MailTo = string.IsNullOrWhiteSpace(_mailTo.Text) ? null : _mailTo.Text.Trim();
        _rule.IsEnabled = _enabled.Checked;
        _rule.SortNo = (int)_sortNo.Value;
        _rule.Note = string.IsNullOrWhiteSpace(_note.Text) ? null : _note.Text.Trim();

        var errors = _rule.Validate();
        if (errors.Count > 0)
        {
            MessageBox.Show(string.Join(Environment.NewLine, errors), "入力確認", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        try
        {
            _services.Alerts.SaveRule(_rule);
            _services.AlertEngine.ReloadRules();
            _services.Diagnostics.WriteOperation("alert", "異常判定ルールの保存", _rule.RuleName);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("保存に失敗しました。" + Environment.NewLine + ex.Message, "エラー", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }
}
