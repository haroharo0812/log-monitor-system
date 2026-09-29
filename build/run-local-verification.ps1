<#
  ローカル動作検証（①〜⑤の通し確認）

    powershell -File build\run-local-verification.ps1

  実行内容:
    1. ソリューションのビルドと単体試験
    2. データベースの作り直し（LogMonitorDb / LogMonitorDb_Test）
    3. 受信スタブ（SMTP 2525 / HTTP 8088）を起動
    4. 監視アプリ（コレクタ）を起動 ― 起動と同時に TCP 9701 で待ち受ける
    5. エージェントを起動し、sample-logs を追記して実際にログを流す
    6. 正常系ログ → 収集、ERROR ログ → アラート → メール／Teams 通知 を確認
    7. 端末スキャン・速度測定・経路・SQL 診断の実行結果を確認
    8. 後片付け（プロセス停止）

  ※ 監視アプリはウィンドウが開きます。検証中は閉じないでください。
#>
[CmdletBinding()]
param(
    [string]$Server = ".\SQLEXPRESS",
    [string]$DatabaseName = "LogMonitorDb",
    [switch]$SkipBuild,
    [switch]$KeepRunning
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$utf8 = New-Object System.Text.UTF8Encoding($false)
$results = New-Object System.Collections.Generic.List[object]
$processes = @{}

function Add-Result([string]$id, [string]$name, [bool]$ok, [string]$detail) {
    $results.Add([pscustomobject]@{ Id = $id; Name = $name; Ok = $ok; Detail = $detail })
    $mark = if ($ok) { 'OK  ' } else { 'NG  ' }
    $color = if ($ok) { 'Green' } else { 'Red' }
    Write-Host ("{0} {1,-4} {2} : {3}" -f $mark, $id, $name, $detail) -ForegroundColor $color
}

function Invoke-Scalar([string]$sql, [string]$database = $DatabaseName) {
    $out = & sqlcmd -S $Server -E -C -d $database -h -1 -W -Q "SET NOCOUNT ON; $sql" 2>&1
    if ($LASTEXITCODE -ne 0) { throw ("SQL 実行に失敗: {0}" -f ($out -join "`n")) }
    return ($out | Where-Object { $_ -ne '' } | Select-Object -First 1)
}

function Stop-Tracked {
    foreach ($key in $processes.Keys) {
        $p = $processes[$key]
        if ($p -and -not $p.HasExited) {
            try {
                Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
                Write-Host ("停止: {0} (PID {1})" -f $key, $p.Id) -ForegroundColor DarkGray
            } catch { }
        }
    }
}

try {
    Write-Host "== ログ監視システム ローカル動作検証 ==" -ForegroundColor Cyan
    Write-Host ""

    # ---------- 1. ビルドと単体試験 ----------
    if (-not $SkipBuild) {
        Write-Host "[1/8] ビルドと単体試験" -ForegroundColor Cyan
        & dotnet build (Join-Path $root 'LogMonitor.slnx') -v q --nologo | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "ビルドに失敗しました。" }

        & (Join-Path $PSScriptRoot 'setup-test-database.ps1') -Server $Server | Out-Null
        $testOutput = & dotnet test (Join-Path $root 'tests\LogMonitor.Tests\LogMonitor.Tests.csproj') --nologo -v q 2>&1
        $summary = ($testOutput | Where-Object { $_ -match '合格:|Passed!' } | Select-Object -Last 1)
        Add-Result 'T1' '単体試験' ($LASTEXITCODE -eq 0) ("{0}" -f $summary)
    }

    # ---------- 2. データベース ----------
    Write-Host "[2/8] データベースの作成" -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot 'setup-database.ps1') -Server $Server -DatabaseName $DatabaseName | Out-Null
    $tableCount = Invoke-Scalar "SELECT COUNT(*) FROM sys.tables;"
    Add-Result 'DB1' 'スキーマ作成' ([int]$tableCount -ge 18) ("テーブル {0} 個" -f $tableCount)
    $ruleCount = Invoke-Scalar "SELECT COUNT(*) FROM dbo.m_alert_rule;"
    Add-Result 'DB2' '初期ルール投入' ([int]$ruleCount -ge 6) ("異常判定ルール {0} 件" -f $ruleCount)

    # ---------- 3. 受信スタブ ----------
    Write-Host "[3/8] 受信スタブ（SMTP / Teams Webhook）の起動" -ForegroundColor Cyan
    $sinkDir = Join-Path $root 'build\received'
    if (Test-Path $sinkDir) { Remove-Item $sinkDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $sinkDir | Out-Null

    $sinkExe = Join-Path $root 'tools\LogMonitor.NotifySink\bin\Debug\net10.0\LogMonitor.NotifySink.exe'
    $processes['sink'] = Start-Process -FilePath $sinkExe -ArgumentList @('--out', $sinkDir) -PassThru -WindowStyle Minimized
    Start-Sleep -Seconds 2
    Add-Result 'N0' '受信スタブ起動' (-not $processes['sink'].HasExited) ("PID {0} / SMTP 2525 / HTTP 8088" -f $processes['sink'].Id)

    # ---------- 4. 監視アプリ ----------
    Write-Host "[4/8] 監視アプリ（コレクタ）の起動" -ForegroundColor Cyan
    $appExe = Join-Path $root 'src\LogMonitor.App\bin\Debug\net10.0-windows\LogMonitor.App.exe'
    $processes['app'] = Start-Process -FilePath $appExe -PassThru
    Start-Sleep -Seconds 6

    $listening = (Get-NetTCPConnection -State Listen -LocalPort 9701 -ErrorAction SilentlyContinue) -ne $null
    Add-Result 'C1' 'コレクタ待ち受け（起動時のみ）' $listening "TCP 9701 で待ち受け"

    # ---------- 5. エージェント ----------
    Write-Host "[5/8] エージェントの起動とログ送信" -ForegroundColor Cyan
    $logDir = Join-Path $root 'sample-logs'
    & (Join-Path $PSScriptRoot 'generate-sample-logs.ps1') -Reset -Count 3 | Out-Null

    $agentDir = Join-Path $root 'src\LogMonitor.Agent\bin\Debug\net10.0-windows'
    $agentConfig = @{
        collector = @{ host = '127.0.0.1'; port = 9701; secret = 'logmon-local-secret'; reconnectSeconds = 3 }
        agent     = @{ name = 'SRV-APP01'; heartbeatSeconds = 10; batchSize = 100; flushMs = 300; pollMs = 300 }
        sources   = @(
            @{ name = 'application'; type = 'file'; path = (Join-Path $logDir 'app.log');   encoding = 'utf-8'; minSeverity = 'TRACE'; readFromBeginning = $false; enabled = $true },
            @{ name = 'batch-job';   type = 'file'; path = (Join-Path $logDir 'batch.log'); encoding = 'utf-8'; minSeverity = 'INFO';  readFromBeginning = $false; enabled = $true }
        )
    }
    $agentConfigPath = Join-Path $agentDir 'agent.json'
    [System.IO.File]::WriteAllText($agentConfigPath, ($agentConfig | ConvertTo-Json -Depth 5), $utf8)

    $agentExe = Join-Path $agentDir 'LogMonitor.Agent.exe'
    $processes['agent'] = Start-Process -FilePath $agentExe -PassThru -WindowStyle Minimized
    Start-Sleep -Seconds 4

    $sessionCount = Invoke-Scalar "SELECT COUNT(*) FROM dbo.t_agent_session WHERE agent_name = N'SRV-APP01';"
    Add-Result 'C2' 'エージェント接続' ([int]$sessionCount -ge 1) ("接続セッション {0} 件" -f $sessionCount)

    # 正常系のログを流す
    & (Join-Path $PSScriptRoot 'generate-sample-logs.ps1') -Count 12 | Out-Null
    Start-Sleep -Seconds 4

    $logCount = Invoke-Scalar "SELECT COUNT(*) FROM dbo.t_log_entry;"
    Add-Result 'C3' 'リアルタイム収集' ([int]$logCount -ge 10) ("収集したログ {0} 行" -f $logCount)

    $linked = Invoke-Scalar "SELECT COUNT(*) FROM dbo.t_log_entry e INNER JOIN dbo.m_log_source s ON s.source_id = e.source_id WHERE s.source_name = N'application';"
    Add-Result 'C4' 'ログソースの紐づけ' ([int]$linked -ge 1) ("application に紐づく行 {0} 件" -f $linked)

    $severityCount = Invoke-Scalar "SELECT COUNT(DISTINCT severity_code) FROM dbo.t_log_entry;"
    Add-Result 'C5' '重大度の自動判定' ([int]$severityCount -ge 2) ("判定された重大度 {0} 種類" -f $severityCount)

    # ---------- 6. 異常検知と通知 ----------
    Write-Host "[6/8] 異常検知とメール／Teams 通知" -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot 'generate-sample-logs.ps1') -Scenario fatal | Out-Null
    Start-Sleep -Seconds 6
    & (Join-Path $PSScriptRoot 'generate-sample-logs.ps1') -Count 8 -WithErrors | Out-Null
    Start-Sleep -Seconds 8

    $alertCount = Invoke-Scalar "SELECT COUNT(*) FROM dbo.t_alert;"
    Add-Result 'A1' 'アラート発生' ([int]$alertCount -ge 1) ("アラート {0} 件" -f $alertCount)

    $mailSent = Invoke-Scalar "SELECT COUNT(*) FROM dbo.t_notification WHERE channel = N'mail' AND status = N'sent';"
    Add-Result 'A2' 'メール送信' ([int]$mailSent -ge 1) ("送信成功 {0} 件" -f $mailSent)

    $teamsSent = Invoke-Scalar "SELECT COUNT(*) FROM dbo.t_notification WHERE channel = N'teams' AND status = N'sent';"
    Add-Result 'A3' 'Teams 通知' ([int]$teamsSent -ge 1) ("送信成功 {0} 件" -f $teamsSent)

    $failed = Invoke-Scalar "SELECT COUNT(*) FROM dbo.t_notification WHERE status = N'failed';"
    Add-Result 'A4' '通知の失敗なし' ([int]$failed -eq 0) ("失敗 {0} 件" -f $failed)

    $eml = @(Get-ChildItem $sinkDir -Filter 'mail_*.eml' -ErrorAction SilentlyContinue)
    Add-Result 'A5' '受信スタブのメール受信' ($eml.Count -ge 1) ("{0} 通受信" -f $eml.Count)

    $teamsJson = @(Get-ChildItem $sinkDir -Filter 'teams_*.json' -ErrorAction SilentlyContinue)
    Add-Result 'A6' '受信スタブの Teams 受信' ($teamsJson.Count -ge 1) ("{0} 件受信" -f $teamsJson.Count)

    if ($eml.Count -ge 1) {
        $decoded = Get-ChildItem $sinkDir -Filter 'mail_*.txt' | Select-Object -First 1
        $body = if ($decoded) { [System.IO.File]::ReadAllText($decoded.FullName) } else { '' }
        Add-Result 'A7' 'メール本文に該当ログを含む' ($body -match '該当ログ') ("本文 {0} 文字" -f $body.Length)
    }

    if ($teamsJson.Count -ge 1) {
        $card = [System.IO.File]::ReadAllText($teamsJson[0].FullName)
        Add-Result 'A8' 'Teams カードの形式' ($card -match 'AdaptiveCard') ("{0} バイト" -f $card.Length)
    }

    $cooldown = Invoke-Scalar "SELECT COUNT(*) FROM dbo.t_alert WHERE rule_name = N'致命エラー（即時エスカレーション）';"
    Add-Result 'A9' '再通知抑止（クールダウン）' ([int]$cooldown -le 2) ("同一ルールのアラート {0} 件" -f $cooldown)

    # ---------- 7. ①②③の機能確認 ----------
    Write-Host "[7/8] 端末スキャン・速度測定・経路・SQL 診断" -ForegroundColor Cyan
    $probeExe = Join-Path $root 'tools\LogMonitor.Probe\bin\Debug\net10.0\LogMonitor.Probe.exe'
    if (Test-Path $probeExe) {
        & $probeExe | ForEach-Object { Write-Host ("     {0}" -f $_) -ForegroundColor DarkGray }
        $probeOk = $LASTEXITCODE -eq 0
    } else {
        $probeOk = $false
    }
    Add-Result 'P0' '診断ツールの実行' $probeOk "LogMonitor.Probe"

    $scanHosts = Invoke-Scalar "SELECT ISNULL(SUM(alive_count), 0) FROM dbo.t_network_scan WHERE status = N'completed';"
    Add-Result 'S1' '① 端末スキャン' ([int]$scanHosts -ge 1) ("検出した端末 {0} 台" -f $scanHosts)

    $speedCount = Invoke-Scalar "SELECT COUNT(*) FROM dbo.t_speed_test WHERE status <> N'failed';"
    Add-Result 'S2' '② 速度測定' ([int]$speedCount -ge 2) ("測定 {0} 件" -f $speedCount)

    $hopCount = Invoke-Scalar "SELECT COUNT(*) FROM dbo.t_trace_hop;"
    Add-Result 'S3' '② 経路の取得' ([int]$hopCount -ge 1) ("ホップ {0} 件" -f $hopCount)

    $healthScore = Invoke-Scalar "SELECT TOP 1 health_score FROM dbo.t_sql_health ORDER BY check_id DESC;"
    Add-Result 'S4' '③ SQL Server 診断' (($healthScore -ne $null) -and ([int]$healthScore -ge 0)) ("健全性スコア {0}" -f $healthScore)

    $dbStat = Invoke-Scalar "SELECT COUNT(*) FROM dbo.t_sql_database_stat;"
    Add-Result 'S5' '③ データベース明細' ([int]$dbStat -ge 4) ("{0} データベース分" -f $dbStat)

    $waitStat = Invoke-Scalar "SELECT COUNT(*) FROM dbo.t_sql_wait_stat;"
    Add-Result 'S6' '③ 待ち事象の取得' ([int]$waitStat -ge 1) ("{0} 件" -f $waitStat)

    # ---------- 8. 画面キャプチャ ----------
    Write-Host "[8/8] 画面の描画確認（スクリーンショット）" -ForegroundColor Cyan
    $smokeExe = Join-Path $root 'tools\LogMonitor.UiSmoke\bin\Debug\net10.0-windows\LogMonitor.UiSmoke.exe'
    $shotDir = Join-Path $root 'build\screenshots'
    & $smokeExe $shotDir | Out-Null
    $smokeOk = $LASTEXITCODE -eq 0
    $shots = @(Get-ChildItem $shotDir -Filter '*.png' -ErrorAction SilentlyContinue)
    Add-Result 'U1' '全画面の描画' ($smokeOk -and $shots.Count -ge 11) ("PNG {0} 枚" -f $shots.Count)
}
finally {
    if (-not $KeepRunning) {
        Write-Host ""
        Write-Host "後片付け" -ForegroundColor Cyan
        Stop-Tracked
    }
}

Write-Host ""
Write-Host "== 検証結果 ==" -ForegroundColor Cyan
$ok = @($results | Where-Object { $_.Ok }).Count
$ng = @($results | Where-Object { -not $_.Ok }).Count
$results | Format-Table -AutoSize @{ L = 'ID'; E = { $_.Id } }, @{ L = '判定'; E = { if ($_.Ok) { 'OK' } else { 'NG' } } }, @{ L = '項目'; E = { $_.Name } }, @{ L = '内容'; E = { $_.Detail } }
Write-Host ("合計 {0} 項目  合格 {1}  不合格 {2}" -f $results.Count, $ok, $ng) -ForegroundColor ($(if ($ng -eq 0) { 'Green' } else { 'Red' }))

if ($ng -gt 0) { exit 1 }
