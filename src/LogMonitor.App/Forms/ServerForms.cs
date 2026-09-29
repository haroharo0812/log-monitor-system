using LogMonitor.Core.Models;
using LogMonitor.Core.Services;

namespace LogMonitor.App.Forms;

/// <summary>監視対象サーバーの登録・編集。</summary>
public sealed class ServerEditForm : Form
{
    private readonly AppServices _services;
    private readonly TargetServer _server;

    private readonly TextBox _code = new();
    private readonly TextBox _name = new();
    private readonly TextBox _host = new();
    private readonly TextBox _ip = new();
    private readonly ComboBox _osType = new() { DropDownStyle = ComboBoxStyle.DropDown };
    private readonly TextBox _role = new();
    private readonly CheckBox _enabled = new() { Text = "監視対象にする", AutoSize = false };
    private readonly CheckBox _startup = new() { Text = "アプリ起動時に収集する", AutoSize = false };
    private readonly TextBox _note = new() { Multiline = true };

    public ServerEditForm(AppServices services, TargetServer server)
    {
        _services = services;
        _server = server;

        FormLayout.Prepare(this, server.ServerId > 0 ? "監視対象サーバーの編集" : "監視対象サーバーの登録", 580, 430);

        _osType.Items.AddRange(["Windows", "Linux", "その他"]);
        _code.Text = server.ServerCode;
        _name.Text = server.ServerName;
        _host.Text = server.HostName;
        _ip.Text = server.IpAddress ?? string.Empty;
        _osType.Text = server.OsType;
        _role.Text = server.RoleName ?? string.Empty;
        _enabled.Checked = server.IsEnabled;
        _startup.Checked = server.CollectOnStartup;
        _note.Text = server.Note ?? string.Empty;

        var layout = new FormLayout()
            .Add("サーバーコード", _code)
            .Add("サーバー名", _name)
            .Add("ホスト名", _host)
            .Add("IP アドレス", _ip)
            .Add("OS", _osType)
            .Add("役割", _role)
            .Add("収集", _enabled)
            .Add("", _startup)
            .Add("備考", _note, 70)
            .AddNote("サーバーコードはエージェント側 agent.json の agent.name と一致させてください。");

        Controls.Add(layout.Control);
        Controls.Add(FormLayout.CreateButtonBar(this, Save));
    }

    private bool Save()
    {
        if (string.IsNullOrWhiteSpace(_code.Text) || string.IsNullOrWhiteSpace(_name.Text) || string.IsNullOrWhiteSpace(_host.Text))
        {
            MessageBox.Show("サーバーコード・サーバー名・ホスト名は必須です。", "入力確認", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        _server.ServerCode = _code.Text.Trim();
        _server.ServerName = _name.Text.Trim();
        _server.HostName = _host.Text.Trim();
        _server.IpAddress = string.IsNullOrWhiteSpace(_ip.Text) ? null : _ip.Text.Trim();
        _server.OsType = string.IsNullOrWhiteSpace(_osType.Text) ? "Windows" : _osType.Text.Trim();
        _server.RoleName = string.IsNullOrWhiteSpace(_role.Text) ? null : _role.Text.Trim();
        _server.IsEnabled = _enabled.Checked;
        _server.CollectOnStartup = _startup.Checked;
        _server.Note = string.IsNullOrWhiteSpace(_note.Text) ? null : _note.Text.Trim();

        try
        {
            _services.Servers.SaveServer(_server);
            _services.Diagnostics.WriteOperation("master", "監視対象サーバーの保存", _server.ServerCode);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("保存に失敗しました。" + Environment.NewLine + ex.Message, "エラー", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }
}

/// <summary>ログソースの登録・編集。</summary>
public sealed class LogSourceEditForm : Form
{
    private readonly AppServices _services;
    private readonly LogSource _source;

    private readonly TextBox _name = new();
    private readonly ComboBox _type = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _path = new();
    private readonly ComboBox _encoding = new() { DropDownStyle = ComboBoxStyle.DropDown };
    private readonly ComboBox _minSeverity = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox _fromBeginning = new() { Text = "起動時にファイルの先頭から読む", AutoSize = false };
    private readonly CheckBox _enabled = new() { Text = "収集する", AutoSize = false };
    private readonly TextBox _note = new() { Multiline = true };

    public LogSourceEditForm(AppServices services, LogSource source)
    {
        _services = services;
        _source = source;

        FormLayout.Prepare(this, source.SourceId > 0 ? "ログソースの編集" : "ログソースの登録", 620, 430);

        _type.Items.AddRange(["file", "eventlog"]);
        _encoding.Items.AddRange(["utf-8", "shift_jis", "utf-16"]);
        foreach (var item in Severity.List)
        {
            _minSeverity.Items.Add(item.Code);
        }

        _name.Text = source.SourceName;
        _type.SelectedItem = source.SourceType;
        _path.Text = source.SourcePath;
        _encoding.Text = source.EncodingName;
        _minSeverity.SelectedItem = source.MinSeverity;
        _fromBeginning.Checked = source.ReadFromBeginning;
        _enabled.Checked = source.IsEnabled;
        _note.Text = source.Note ?? string.Empty;

        if (_type.SelectedIndex < 0)
        {
            _type.SelectedIndex = 0;
        }

        if (_minSeverity.SelectedIndex < 0)
        {
            _minSeverity.SelectedItem = Severity.Debug;
        }

        var layout = new FormLayout()
            .Add("ソース名", _name)
            .Add("種別", _type)
            .Add("パス／ログ名", _path)
            .Add("文字コード", _encoding)
            .Add("取り込む下限重大度", _minSeverity)
            .Add("読み出し位置", _fromBeginning)
            .Add("収集", _enabled)
            .Add("備考", _note, 60)
            .AddNote("種別が file の場合はログファイルのパス、eventlog の場合は System / Application などのログ名を指定します。");

        Controls.Add(layout.Control);
        Controls.Add(FormLayout.CreateButtonBar(this, Save));
    }

    private bool Save()
    {
        if (string.IsNullOrWhiteSpace(_name.Text) || string.IsNullOrWhiteSpace(_path.Text))
        {
            MessageBox.Show("ソース名とパスは必須です。", "入力確認", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        _source.SourceName = _name.Text.Trim();
        _source.SourceType = Convert.ToString(_type.SelectedItem) ?? LogSource.TypeFile;
        _source.SourcePath = _path.Text.Trim();
        _source.EncodingName = string.IsNullOrWhiteSpace(_encoding.Text) ? "utf-8" : _encoding.Text.Trim();
        _source.MinSeverity = Convert.ToString(_minSeverity.SelectedItem) ?? Severity.Debug;
        _source.ReadFromBeginning = _fromBeginning.Checked;
        _source.IsEnabled = _enabled.Checked;
        _source.Note = string.IsNullOrWhiteSpace(_note.Text) ? null : _note.Text.Trim();

        try
        {
            _services.Servers.SaveSource(_source);
            _services.Diagnostics.WriteOperation("master", "ログソースの保存", _source.SourceName);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("保存に失敗しました。" + Environment.NewLine + ex.Message, "エラー", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }
}
