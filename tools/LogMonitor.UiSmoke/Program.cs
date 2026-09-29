using System.Drawing.Imaging;
using LogMonitor.App.Forms;
using LogMonitor.Core.Data;
using LogMonitor.Core.Services;

namespace LogMonitor.UiSmoke;

/// <summary>
/// 画面の起動確認とスクリーンショット取得を行う検証ツール。
///   dotnet run --project tools\LogMonitor.UiSmoke -- [出力フォルダ]
/// 全画面を実データで描画して PNG に保存し、例外が出たら終了コード 1 を返す。
/// ログ収集の待ち受けは行わない（本体アプリとポートが衝突しないようにするため）。
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        var outputDirectory = args.Length > 0
            ? args[0]
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
        Directory.CreateDirectory(outputDirectory);

        var log = new List<string>();
        var failed = false;
        AppServices? services = null;

        try
        {
            var config = AppConfig.Load();
            services = new AppServices(config);

            if (!services.Database.TryConnect(out var message))
            {
                Console.Error.WriteLine("DB接続に失敗: " + message);
                return 2;
            }

            log.Add("接続先: " + services.Database.DescribeTarget());

            using var main = new MainForm(services) { AutoStartCollector = false };
            main.StartPosition = FormStartPosition.Manual;
            main.Location = new Point(0, 0);
            main.Size = new Size(1600, 1000);
            main.Show();
            Pump();

            var views = new (string Key, string FileName)[]
            {
                ("dashboard", "01_dashboard"),
                ("network", "02_network_scan"),
                ("speed", "03_speed_trace"),
                ("sqlhealth", "04_sql_health"),
                ("collect", "05_log_collect"),
                ("alerts", "06_alerts"),
                ("settings", "07_settings"),
            };

            foreach (var (key, fileName) in views)
            {
                try
                {
                    main.NavigateTo(key);
                    Pump(6);
                    SaveBitmap(main, Path.Combine(outputDirectory, fileName + ".png"));
                    log.Add($"OK   {fileName} ({main.CurrentView?.ViewTitle})");
                }
                catch (Exception ex)
                {
                    failed = true;
                    log.Add($"NG   {fileName}: {ex}");
                }
            }

            // ---- 入力ダイアログ
            CaptureDialog(outputDirectory, "08_server_edit", log, ref failed,
                () => new ServerEditForm(services!, services!.Servers.GetServers().First()));

            CaptureDialog(outputDirectory, "09_log_source_edit", log, ref failed,
                () => new LogSourceEditForm(services!, services!.Servers.GetAllSources().First()));

            CaptureDialog(outputDirectory, "10_alert_rule_edit", log, ref failed,
                () => new AlertRuleEditForm(services!, services!.Alerts.GetRules().First()));

            CaptureDialog(outputDirectory, "11_known_host_list", log, ref failed,
                () => new KnownHostListForm(services!));

            main.Close();
            Pump();
        }
        catch (Exception ex)
        {
            failed = true;
            log.Add("FATAL " + ex);
        }
        finally
        {
            services?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        var logPath = Path.Combine(outputDirectory, "smoke-result.txt");
        File.WriteAllLines(logPath, log);
        foreach (var line in log)
        {
            Console.WriteLine(line);
        }

        return failed ? 1 : 0;
    }

    private static void CaptureDialog(string directory, string fileName, List<string> log, ref bool failed, Func<Form> factory)
    {
        try
        {
            using var form = factory();
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(40, 40);
            form.Show();
            Pump(6);
            SaveBitmap(form, Path.Combine(directory, fileName + ".png"));
            form.Close();
            Pump();
            log.Add($"OK   {fileName} ({form.Text})");
        }
        catch (Exception ex)
        {
            failed = true;
            log.Add($"NG   {fileName}: {ex}");
        }
    }

    /// <summary>描画が落ち着くまでメッセージを処理する。</summary>
    private static void Pump(int rounds = 3)
    {
        for (var i = 0; i < rounds; i++)
        {
            Application.DoEvents();
            Thread.Sleep(120);
        }
    }

    private static void SaveBitmap(Form form, string path)
    {
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(0, 0, form.Width, form.Height));
        bitmap.Save(path, ImageFormat.Png);
    }
}
