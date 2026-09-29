using LogMonitor.App.Forms;
using LogMonitor.Core.Data;
using LogMonitor.Core.Services;

namespace LogMonitor.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => ShowFatal(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ShowFatal(e.ExceptionObject as Exception);

        var config = AppConfig.Load();
        var services = new AppServices(config);

        if (!services.Database.TryConnect(out var message))
        {
            MessageBox.Show(
                "データベースに接続できません。" + Environment.NewLine + Environment.NewLine
                + message + Environment.NewLine + Environment.NewLine
                + "接続先: " + config.ConnectionString + Environment.NewLine
                + "設定元: " + config.SourceDescription + Environment.NewLine + Environment.NewLine
                + "build\\setup-database.ps1 を実行してデータベースを作成してください。",
                "ログ監視システム", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        try
        {
            Application.Run(new MainForm(services));
        }
        finally
        {
            services.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static void ShowFatal(Exception? ex)
    {
        if (ex is null)
        {
            return;
        }

        MessageBox.Show(
            "予期しないエラーが発生しました。" + Environment.NewLine + Environment.NewLine + ex.Message,
            "ログ監視システム", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
