using LogMonitor.Core.Models;
using LogMonitor.Core.Services;

namespace LogMonitor.App.Forms;

/// <summary>既知端末（棚卸し済み端末）の登録・編集。</summary>
public sealed class KnownHostEditForm : Form
{
    private readonly AppServices _services;
    private readonly KnownHost _host;

    private readonly TextBox _label = new();
    private readonly TextBox _mac = new();
    private readonly TextBox _ip = new();
    private readonly TextBox _owner = new();
    private readonly ComboBox _deviceType = new() { DropDownStyle = ComboBoxStyle.DropDown };
    private readonly CheckBox _approved = new() { Text = "許可済み端末として扱う", AutoSize = false };
    private readonly TextBox _note = new() { Multiline = true };

    public KnownHostEditForm(AppServices services, KnownHost host)
    {
        _services = services;
        _host = host;

        FormLayout.Prepare(this, host.KnownHostId > 0 ? "既知端末の編集" : "既知端末の登録", 560, 420);

        _deviceType.Items.AddRange(["PC", "Server", "Router", "Switch", "Printer", "NAS", "AP", "IoT", "Mobile", "その他"]);
        _label.Text = host.HostLabel;
        _mac.Text = host.MacAddress ?? string.Empty;
        _ip.Text = host.IpAddress ?? string.Empty;
        _owner.Text = host.OwnerName ?? string.Empty;
        _deviceType.Text = host.DeviceType;
        _approved.Checked = host.IsApproved;
        _note.Text = host.Note ?? string.Empty;

        var layout = new FormLayout()
            .Add("表示名", _label)
            .Add("MAC アドレス", _mac)
            .Add("IP アドレス", _ip)
            .Add("管理部署・利用者", _owner)
            .Add("機器種別", _deviceType)
            .Add("区分", _approved)
            .Add("備考", _note, 80)
            .AddNote("MAC アドレスを登録しておくと、IP が変わっても同じ端末として照合できます。");

        Controls.Add(layout.Control);
        Controls.Add(FormLayout.CreateButtonBar(this, Save));
    }

    private bool Save()
    {
        if (string.IsNullOrWhiteSpace(_label.Text))
        {
            MessageBox.Show("表示名を入力してください。", "入力確認", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        if (string.IsNullOrWhiteSpace(_mac.Text) && string.IsNullOrWhiteSpace(_ip.Text))
        {
            MessageBox.Show("MAC アドレスまたは IP アドレスのいずれかを入力してください。", "入力確認", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        _host.HostLabel = _label.Text.Trim();
        _host.MacAddress = string.IsNullOrWhiteSpace(_mac.Text) ? null : _mac.Text.Trim();
        _host.IpAddress = string.IsNullOrWhiteSpace(_ip.Text) ? null : _ip.Text.Trim();
        _host.OwnerName = string.IsNullOrWhiteSpace(_owner.Text) ? null : _owner.Text.Trim();
        _host.DeviceType = string.IsNullOrWhiteSpace(_deviceType.Text) ? "PC" : _deviceType.Text.Trim();
        _host.IsApproved = _approved.Checked;
        _host.Note = string.IsNullOrWhiteSpace(_note.Text) ? null : _note.Text.Trim();

        try
        {
            _services.Network.SaveKnownHost(_host);
            _services.Diagnostics.WriteOperation("master", "既知端末の保存", _host.HostLabel);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("保存に失敗しました。" + Environment.NewLine + ex.Message, "エラー", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
    }
}

/// <summary>既知端末マスタの一覧。</summary>
public sealed class KnownHostListForm : Form
{
    private readonly AppServices _services;
    private readonly DataGridView _grid = UiTheme.CreateGrid();
    private List<KnownHost> _hosts = [];

    public KnownHostListForm(AppServices services)
    {
        _services = services;

        Text = "既知端末マスタ";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(900, 520);
        BackColor = UiTheme.Background;
        Font = UiTheme.BaseFont;
        MinimizeBox = false;

        _grid.Columns.AddRange(
            new DataGridViewTextBoxColumn { Name = "label", HeaderText = "表示名", FillWeight = 22 },
            new DataGridViewTextBoxColumn { Name = "mac", HeaderText = "MAC アドレス", FillWeight = 16 },
            new DataGridViewTextBoxColumn { Name = "ip", HeaderText = "IP アドレス", FillWeight = 14 },
            new DataGridViewTextBoxColumn { Name = "type", HeaderText = "種別", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "owner", HeaderText = "管理部署・利用者", FillWeight = 18 },
            new DataGridViewTextBoxColumn { Name = "approved", HeaderText = "区分", FillWeight = 10 },
            new DataGridViewTextBoxColumn { Name = "note", HeaderText = "備考", FillWeight = 20 });
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0)
            {
                Edit();
            }
        };

        var add = UiTheme.CreateButton("新規登録", primary: true);
        var edit = UiTheme.CreateButton("編集");
        var delete = UiTheme.CreateButton("削除");
        var close = UiTheme.CreateButton("閉じる");

        add.Click += (_, _) => Add();
        edit.Click += (_, _) => Edit();
        delete.Click += (_, _) => Delete();
        close.Click += (_, _) => Close();

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 44,
            Padding = new Padding(8, 7, 8, 7),
            BackColor = UiTheme.Background,
        };
        toolbar.Controls.AddRange([add, edit, delete, close]);

        var panel = new Panel { Dock = DockStyle.Fill, BackColor = UiTheme.Surface, Padding = new Padding(8) };
        panel.Controls.Add(_grid);

        Controls.Add(panel);
        Controls.Add(toolbar);

        Load += (_, _) => Reload();
    }

    private void Reload()
    {
        _hosts = _services.Network.GetKnownHosts();
        _grid.Rows.Clear();
        foreach (var host in _hosts)
        {
            _grid.Rows.Add(
                host.HostLabel,
                host.MacAddress ?? "-",
                host.IpAddress ?? "-",
                host.DeviceType,
                host.OwnerName ?? "-",
                host.IsApproved ? "許可" : "要確認",
                host.Note ?? "-");
        }
    }

    private void Add()
    {
        using var form = new KnownHostEditForm(_services, new KnownHost());
        if (form.ShowDialog(this) == DialogResult.OK)
        {
            Reload();
        }
    }

    private void Edit()
    {
        var host = Selected();
        if (host is null)
        {
            return;
        }

        using var form = new KnownHostEditForm(_services, host);
        if (form.ShowDialog(this) == DialogResult.OK)
        {
            Reload();
        }
    }

    private void Delete()
    {
        var host = Selected();
        if (host is null)
        {
            return;
        }

        if (MessageBox.Show($"「{host.HostLabel}」を削除します。よろしいですか。", "確認",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
        {
            return;
        }

        try
        {
            _services.Network.DeleteKnownHost(host.KnownHostId);
            _services.Diagnostics.WriteOperation("master", "既知端末の削除", host.HostLabel);
            Reload();
        }
        catch (Exception ex)
        {
            MessageBox.Show("削除に失敗しました。" + Environment.NewLine + ex.Message, "エラー", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private KnownHost? Selected()
    {
        var index = _grid.CurrentRow?.Index ?? -1;
        if (index < 0 || index >= _hosts.Count)
        {
            MessageBox.Show("対象を一覧から選択してください。", "確認", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return null;
        }

        return _hosts[index];
    }
}
