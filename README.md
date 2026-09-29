# ログ監視システム

社内ネットワークとサーバーの状態を 1 つの画面で確認するための監視ツールです。
C#（.NET 10 / Windows Forms）と SQL Server 2022 Express で構成し、ローカル環境だけで一通りの動作確認ができます。

| # | 機能 | 画面 |
|---|------|------|
| ① | 同一ネットワーク内の端末をスキャンして一覧表示 | ① 端末スキャン |
| ② | 送受信速度の測定と外部通信経路の表示 | ② 回線速度・経路 |
| ③ | SQL Server の正常性と負荷のスキャン | ③ SQL Server 診断 |
| ④ | 登録サーバーのリアルタイムログ収集（アプリ起動中のみ） | ④ ログ収集 |
| ⑤ | 異常判定に達したときのメール送信と Teams 通知 | ⑤ 異常検知・通知 |

## 構成

```
log-monitor-system/
├── src/
│   ├── LogMonitor.Core/     業務ロジック（スキャン・測定・診断・収集・判定・通知）
│   ├── LogMonitor.App/      Windows Forms 本体（監視コンソール兼コレクタ）
│   └── LogMonitor.Agent/    監視対象サーバーに入れる軽量エージェント
├── tests/LogMonitor.Tests/  単体・結合試験（xUnit）
├── tools/
│   ├── LogMonitor.Probe/     画面を開かずに ①②③ を実行する検証ツール
│   ├── LogMonitor.NotifySink/ ローカル検証用の SMTP / Teams Webhook 受信スタブ
│   └── LogMonitor.UiSmoke/   全画面のスクリーンショットを取得する検証ツール
├── db/                      スキーマとマスタ投入の SQL
├── build/                   構築・検証用の PowerShell スクリプト
├── docs/                    設計書・運用手順書
└── sample-logs/             動作確認用のログ出力先
```

監視アプリがログの受信側（コレクタ）を兼ねます。**アプリを起動している間だけ TCP 9701 で待ち受け**、
各サーバーのエージェントが接続してログを送ってきます。エージェント側から接続する方式のため、
監視対象サーバーで受信ポートを開ける必要はありません。

```
[監視対象サーバー]                     [監視端末]
 LogMonitor.Agent ──(TCP 9701/JSON)──▶ LogMonitor.App ──▶ SQL Server (LogMonitorDb)
   ログファイル追跡                        異常判定 ──▶ SMTP（メール）
   イベントログ追跡                                  └▶ Teams Webhook
```

## 動作環境

- Windows 10 / 11、Windows Server 2019 以降
- .NET 10 SDK（実行のみなら .NET 10 Desktop Runtime）
- SQL Server 2019 以降（Express Edition で確認済み）
- sqlcmd（SQL Server コマンドライン ユーティリティ）

## 導入手順

### 1. データベースを作る

```powershell
powershell -File build\setup-database.ps1
```

既定で `.\SQLEXPRESS` に `LogMonitorDb` を作り、マスタと初期の異常判定ルールを投入します。
接続先を変える場合は `-Server ".\MSSQL2022"`、デモデータを入れない場合は `-SkipDemoData` を指定します。

接続文字列は `src\LogMonitor.App\appsettings.json`、または環境変数 `LOGMONITOR_CONNECTION` で変更できます。

### 2. ビルドする

```powershell
dotnet build LogMonitor.slnx
```

### 3. 監視アプリを起動する

```powershell
dotnet run --project src\LogMonitor.App
```

起動と同時にログ収集の待ち受けが始まります（設定 `collector.auto_start` で変更可）。

### 4. エージェントを監視対象サーバーへ置く

1. ④ ログ収集画面でサーバーとログソースを登録する
2. 同画面の「エージェント設定を書き出す」で `agent.json` を作る
3. `src\LogMonitor.Agent\bin\...\` 一式と `agent.json` を対象サーバーへコピーする
4. 対象サーバーで `LogMonitor.Agent.exe` を実行する（`--check` で設定と接続だけ確認できます）

## ローカル動作検証

外部サービスにつながずに①〜⑤を通しで確認できます。

```powershell
powershell -File build\run-local-verification.ps1
```

検証内容: 単体試験 → DB 作成 → 受信スタブ起動 → 監視アプリ起動 → エージェント起動 →
ログ送信 → 異常検知 → メール／Teams 通知 → ①②③の実行 → 全画面のスクリーンショット。

受信したメールと Teams のカードは `build\received\` に保存されるので、中身を目視で確認できます。
画面のスクリーンショットは `build\screenshots\` に出力されます。

個別に実行する場合:

```powershell
powershell -File build\setup-test-database.ps1        # 試験用 DB
dotnet test tests\LogMonitor.Tests                    # 単体・結合試験
tools\LogMonitor.NotifySink\bin\Debug\net10.0\LogMonitor.NotifySink.exe   # 受信スタブ
tools\LogMonitor.Probe\bin\Debug\net10.0\LogMonitor.Probe.exe             # ①②③ の実行
powershell -File build\generate-sample-logs.ps1 -Count 20 -WithErrors     # 検証用ログ生成
powershell -File build\generate-sample-logs.ps1 -Scenario disk            # 異常シナリオ
```

## 通知先の設定

設定画面（設定・マスタ）で次の値を変更します。値は `m_setting` テーブルに保存されます。

| キー | 内容 | 既定値（ローカル検証用） |
|------|------|--------------------------|
| `mail.smtp_host` / `mail.smtp_port` | SMTP サーバー | 127.0.0.1 / 2525 |
| `mail.use_starttls` / `mail.use_ssl` | 暗号化方式 | false |
| `mail.to_address` | 既定の宛先（`;` 区切り） | ops-team@example.local |
| `teams.webhook_url` | Teams の Incoming Webhook / Workflows URL | http://127.0.0.1:8088/teams/webhook |
| `teams.card_format` | `adaptive`（Workflows）／`messagecard` | adaptive |
| `collector.port` | エージェント受信ポート | 9701 |
| `collector.shared_secret` | エージェント認証の共有シークレット | logmon-local-secret |

本番では `mail.smtp_host` を社内 SMTP に、`teams.webhook_url` を実際の Webhook URL に変更してください。
設定画面の「通知のテスト送信」で経路を確認できます。

## ドキュメント

- [設計書](docs/設計書.md)
- [運用手順書](docs/運用手順書.md)
