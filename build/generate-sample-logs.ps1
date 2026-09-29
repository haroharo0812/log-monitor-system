<#
  動作確認用のログを sample-logs フォルダへ書き出す（エージェントの監視対象）。
  Windows PowerShell 5.1 / PowerShell 7 のどちらでも動くよう、書き込みは .NET API を使う。

    powershell -File build\generate-sample-logs.ps1                  # 通常のログを 10 行
    powershell -File build\generate-sample-logs.ps1 -Count 30
    powershell -File build\generate-sample-logs.ps1 -WithErrors      # ERROR 行を混ぜる
    powershell -File build\generate-sample-logs.ps1 -Scenario disk   # ディスク枯渇のログ
    powershell -File build\generate-sample-logs.ps1 -Reset           # ファイルを作り直す
#>
[CmdletBinding()]
param(
    [int]$Count = 10,
    [switch]$WithErrors,
    [ValidateSet('normal', 'disk', 'service', 'db', 'fatal')]
    [string]$Scenario = 'normal',
    [switch]$Reset,
    [int]$IntervalMs = 0
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$logDir = Join-Path $root 'sample-logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null

$utf8 = New-Object System.Text.UTF8Encoding($false)
$appLog   = Join-Path $logDir 'app.log'
$batchLog = Join-Path $logDir 'batch.log'
$sqlLog   = Join-Path $logDir 'sqlerror.log'
$webLog   = Join-Path $logDir 'web.log'
$allLogs  = @($appLog, $batchLog, $sqlLog, $webLog)

foreach ($f in $allLogs) {
    if ($Reset -or -not (Test-Path $f)) {
        [System.IO.File]::WriteAllText($f, '', $utf8)
    }
}
if ($Reset) { Write-Host "sample-logs を初期化しました。" -ForegroundColor Cyan }

function Write-Line([string]$path, [string]$line) {
    [System.IO.File]::AppendAllText($path, $line + "`r`n", $utf8)
    if ($IntervalMs -gt 0) { Start-Sleep -Milliseconds $IntervalMs }
}

function Stamp { (Get-Date).ToString('yyyy-MM-dd HH:mm:ss.fff') }

$infoMessages = @(
    '受注登録を開始しました order_id={0}',
    '在庫を引き当てました order_id={0} count=3',
    '請求データを作成しました invoice_id={0}',
    '検索条件を保存しました user=yamada',
    'セッションを更新しました user=suzuki'
)
$warnMessages = @(
    '応答に時間がかかっています elapsed=3200ms order_id={0}',
    'リトライします attempt=2 order_id={0}',
    '想定より多い件数を取得しました count=15000 order_id={0}'
)
$errorMessages = @(
    '受注登録に失敗しました order_id={0} SqlException: Timeout expired',
    '在庫引当でエラーが発生しました order_id={0}',
    'Unhandled exception: System.NullReferenceException at OrderService.Register() order_id={0}'
)

switch ($Scenario) {
    'disk' {
        Write-Line $sqlLog ("{0} [CRITICAL] Could not allocate space: disk full on drive E:" -f (Stamp))
        Write-Line $appLog ("{0} [ERROR] 一時ファイルの書き込みに失敗しました。空き容量が不足しています" -f (Stamp))
        Write-Host "ディスク枯渇シナリオのログを出力しました。" -ForegroundColor Yellow
    }
    'service' {
        Write-Line $webLog ("{0} [ERROR] Service W3SVC stopped unexpectedly" -f (Stamp))
        Write-Line $appLog ("{0} [ERROR] 連携サービスが異常終了しました" -f (Stamp))
        Write-Host "サービス停止シナリオのログを出力しました。" -ForegroundColor Yellow
    }
    'db' {
        1..3 | ForEach-Object {
            Write-Line $appLog ("{0} [ERROR] SqlException: Login failed for user 'app_user'. attempt={1}" -f (Stamp), $_)
        }
        Write-Host "DB 接続失敗シナリオのログを出力しました。" -ForegroundColor Yellow
    }
    'fatal' {
        Write-Line $appLog ("{0} [FATAL] アプリケーションを継続できません。プロセスを終了します" -f (Stamp))
        Write-Host "致命エラーシナリオのログを出力しました。" -ForegroundColor Red
    }
    default {
        for ($i = 1; $i -le $Count; $i++) {
            $id = Get-Random -Minimum 10000 -Maximum 99999

            if ($WithErrors -and ($i % 4 -eq 0)) {
                $message = $errorMessages[(Get-Random -Maximum $errorMessages.Count)] -f $id
                Write-Line $appLog ("{0} [ERROR] {1}" -f (Stamp), $message)
            }
            elseif ($i % 3 -eq 0) {
                $message = $warnMessages[(Get-Random -Maximum $warnMessages.Count)] -f $id
                Write-Line $appLog ("{0} [WARN] {1}" -f (Stamp), $message)
            }
            else {
                $message = $infoMessages[(Get-Random -Maximum $infoMessages.Count)] -f $id
                Write-Line $appLog ("{0} [INFO] {1}" -f (Stamp), $message)
            }
        }

        Write-Line $batchLog ("{0} [INFO] 夜間バッチを開始しました job=DAILY_CLOSE" -f (Stamp))
        Write-Line $batchLog ("{0} [INFO] 夜間バッチが完了しました job=DAILY_CLOSE elapsed=42s" -f (Stamp))
        Write-Host ("app.log に {0} 行を追記しました。" -f $Count) -ForegroundColor Cyan
    }
}

Write-Host ("出力先: {0}" -f $logDir)
