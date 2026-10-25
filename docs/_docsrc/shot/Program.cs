using System.Drawing.Imaging;
using LogMonitor.App.Forms;
using LogMonitor.Core.Data;
using LogMonitor.Core.Models;
using LogMonitor.Core.Services;

// 撮影専用 (LOGMONITOR_CONNECTION で撮影用 DB を指す)。ボタン操作は行わず、画面とタブの表示だけを撮る。
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var outDir = args[0];
        Directory.CreateDirectory(outDir);
        var services = new AppServices(AppConfig.Load());
        if (!services.Database.TryConnect(out var msg)) { Console.Error.WriteLine(msg); return 2; }
        Console.WriteLine(services.Database.DescribeTarget());
        using var main = new MainForm(services) { AutoStartCollector = false };
        main.StartPosition = FormStartPosition.Manual;
        main.Location = new Point(0, 0);
        main.Size = new Size(1600, 1000);
        main.Show();
        Pump(8);
        var views = new (string Key, string File)[]
        {
            ("dashboard", "01_dashboard"), ("network", "02_network_scan"), ("speed", "03_speed_trace"),
            ("sqlhealth", "04_sql_health"), ("collect", "05_log_collect"), ("alerts", "06_alerts"), ("settings", "07_settings"),
        };
        foreach (var (key, file) in views)
        {
            main.NavigateTo(key);
            Pump(8);
            Save(main, Path.Combine(outDir, file + ".png"));
            var tab = Find<TabControl>(main);
            if (tab is not null)
            {
                for (var i = 1; i < tab.TabPages.Count; i++)
                {
                    tab.SelectedIndex = i;
                    Pump(6);
                    Save(main, Path.Combine(outDir, $"{file}_{i + 1}.png"));
                }
                tab.SelectedIndex = 0;
            }
        }
        Dialog(outDir, "08_server_edit", () => new ServerEditForm(services, services.Servers.GetServers().First()));
        Dialog(outDir, "09_log_source_edit", () => new LogSourceEditForm(services, services.Servers.GetAllSources().First()));
        Dialog(outDir, "10_alert_rule_edit", () => new AlertRuleEditForm(services, services.Alerts.GetRules().First()));
        Dialog(outDir, "11_known_host_list", () => new KnownHostListForm(services));
        Dialog(outDir, "12_known_host_edit", () => new KnownHostEditForm(services, services.Network.GetKnownHosts().First()));
        main.Close();
        Pump();
        return 0;
    }

    private static T? Find<T>(Control root) where T : Control
    {
        foreach (Control c in root.Controls)
        {
            if (c is T t && c.Visible) return t;
            var r = Find<T>(c);
            if (r is not null) return r;
        }
        return null;
    }

    private static void Dialog(string dir, string name, Func<Form> make)
    {
        using var f = make();
        f.StartPosition = FormStartPosition.Manual;
        f.Location = new Point(40, 40);
        f.Show();
        Pump(6);
        Save(f, Path.Combine(dir, name + ".png"));
        f.Close();
        Pump();
    }

    private static void Pump(int n = 3)
    {
        for (var i = 0; i < n; i++) { Application.DoEvents(); Thread.Sleep(150); }
    }

    private static void Save(Form f, string path)
    {
        using var b = new Bitmap(f.Width, f.Height);
        f.DrawToBitmap(b, new Rectangle(0, 0, f.Width, f.Height));
        b.Save(path, ImageFormat.Png);
        Console.WriteLine("saved " + path);
    }
}
