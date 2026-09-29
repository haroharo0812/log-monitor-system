using System.Text;
using LogMonitor.Core.Services;

namespace LogMonitor.Agent;

/// <summary>
/// 監視対象サーバーに入れる軽量エージェント。
/// 指定されたログファイル／イベントログの追記を監視し、コレクタ（監視アプリ）へ送る。
///
/// 使い方:
///   LogMonitor.Agent.exe                          … 実行フォルダの agent.json を使う
///   LogMonitor.Agent.exe --config D:\agent.json   … 設定ファイルを指定
///   LogMonitor.Agent.exe --name SRV-APP01 --host 192.168.1.20 --port 9701
///   LogMonitor.Agent.exe --check                  … 設定と接続の確認だけ行って終了
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        var options = CommandLineOptions.Parse(args);
        if (options.ShowHelp)
        {
            PrintUsage();
            return 0;
        }

        AgentConfig config;
        try
        {
            config = AgentConfig.Load(options.ConfigPath ?? Path.Combine(AppContext.BaseDirectory, "agent.json"));
            options.ApplyTo(config);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("設定の読み込みに失敗しました: " + ex.Message);
            return 2;
        }

        var errors = config.Validate();
        if (errors.Count > 0)
        {
            Console.Error.WriteLine("設定に問題があります:");
            foreach (var error in errors)
            {
                Console.Error.WriteLine("  - " + error);
            }

            return 3;
        }

        WriteInfo($"ログ監視エージェント {AgentClient.AgentVersion}");
        WriteInfo($"サーバーコード : {config.Agent.Name}");
        WriteInfo($"コレクタ       : {config.Collector.Host}:{config.Collector.Port}");
        WriteInfo($"ログソース     : {config.Sources.Count(x => x.Enabled)} 件");

        var runner = new AgentRunner(config);
        runner.Log += (_, message) => WriteInfo(message);

        if (options.CheckOnly)
        {
            return await runner.CheckAsync().ConfigureAwait(false) ? 0 : 4;
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            WriteInfo("停止要求を受け付けました。");
            cts.Cancel();
        };

        try
        {
            await runner.RunAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 正常終了
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("異常終了: " + ex);
            return 1;
        }

        WriteInfo("エージェントを終了しました。");
        return 0;
    }

    private static void WriteInfo(string message)
        => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {message}");

    private static void PrintUsage()
    {
        Console.WriteLine("""
            ログ監視エージェント

            使い方:
              LogMonitor.Agent.exe [オプション]

            オプション:
              --config <path>   設定ファイル（既定: 実行フォルダの agent.json）
              --name <code>     サーバーコード（agent.json の agent.name を上書き）
              --host <host>     コレクタのホスト名／IP
              --port <port>     コレクタのポート
              --secret <text>   共有シークレット
              --from-beginning  起動時にログの先頭から読む
              --check           設定と接続の確認だけ行って終了する
              --help            この説明を表示する
            """);
    }
}

/// <summary>コマンドライン引数。</summary>
internal sealed class CommandLineOptions
{
    public string? ConfigPath { get; private set; }
    public string? Name { get; private set; }
    public string? Host { get; private set; }
    public int? Port { get; private set; }
    public string? Secret { get; private set; }
    public bool FromBeginning { get; private set; }
    public bool CheckOnly { get; private set; }
    public bool ShowHelp { get; private set; }

    public static CommandLineOptions Parse(string[] args)
    {
        var options = new CommandLineOptions();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i].ToLowerInvariant();
            string? Next() => i + 1 < args.Length ? args[++i] : null;

            switch (arg)
            {
                case "--config":
                    options.ConfigPath = Next();
                    break;
                case "--name":
                    options.Name = Next();
                    break;
                case "--host":
                    options.Host = Next();
                    break;
                case "--port":
                    if (int.TryParse(Next(), out var port))
                    {
                        options.Port = port;
                    }

                    break;
                case "--secret":
                    options.Secret = Next();
                    break;
                case "--from-beginning":
                    options.FromBeginning = true;
                    break;
                case "--check":
                    options.CheckOnly = true;
                    break;
                case "--help":
                case "-h":
                case "/?":
                    options.ShowHelp = true;
                    break;
            }
        }

        return options;
    }

    public void ApplyTo(AgentConfig config)
    {
        if (!string.IsNullOrWhiteSpace(Name))
        {
            config.Agent.Name = Name!;
        }

        if (!string.IsNullOrWhiteSpace(Host))
        {
            config.Collector.Host = Host!;
        }

        if (Port is not null)
        {
            config.Collector.Port = Port.Value;
        }

        if (!string.IsNullOrWhiteSpace(Secret))
        {
            config.Collector.Secret = Secret;
        }

        if (FromBeginning)
        {
            foreach (var source in config.Sources)
            {
                source.ReadFromBeginning = true;
            }
        }
    }
}
