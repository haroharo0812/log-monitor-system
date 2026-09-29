<#
  ログ監視システム  データベース構築スクリプト

  使い方:
    pwsh -File build\setup-database.ps1                            # 既定 (.\SQLEXPRESS / LogMonitorDb)
    pwsh -File build\setup-database.ps1 -Server ".\MSSQL2022"      # 接続先を変更
    pwsh -File build\setup-database.ps1 -DatabaseName LogMonitorDb_Test -SkipDemoData

  処理内容:
    1. db\*.sql を UTF-8 BOM + CRLF に正規化する（sqlcmd の文字コード対策）
    2. 01_schema.sql      … データベース・テーブル・ビューを作成
    3. 02_seed_master.sql … マスタ（重大度・設定値・OUI）を投入
    4. 03_seed_demo.sql   … 動作確認用の監視対象・ルールを投入
#>
[CmdletBinding()]
param(
    [string]$Server = ".\SQLEXPRESS",
    [string]$DatabaseName = "LogMonitorDb",
    [switch]$SkipDemoData
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dbDir = Join-Path $root 'db'

if (-not (Get-Command sqlcmd -ErrorAction SilentlyContinue)) {
    throw "sqlcmd が見つかりません。SQL Server コマンドライン ユーティリティをインストールしてください。"
}

Write-Host "[1/4] SQL ファイルの文字コードを正規化します" -ForegroundColor Cyan
& (Join-Path $PSScriptRoot 'normalize-sql-encoding.ps1') | Out-Null

$scripts = @('01_schema.sql', '02_seed_master.sql')
if (-not $SkipDemoData) { $scripts += '03_seed_demo.sql' }

$step = 2
foreach ($script in $scripts) {
    $path = Join-Path $dbDir $script
    Write-Host ("[{0}/4] {1} を実行します（{2} / {3}）" -f $step, $script, $Server, $DatabaseName) -ForegroundColor Cyan

    # スクリプト内の :setvar より -v が優先されないため、一時コピーの :setvar 行を書き換えて実行する
    $temp = Join-Path ([System.IO.Path]::GetTempPath()) ("logmonitor_{0}" -f $script)
    $text = [System.IO.File]::ReadAllText($path)
    $text = [regex]::Replace($text, '(?m)^:setvar DbName .*$', (':setvar DbName "{0}"' -f $DatabaseName))
    [System.IO.File]::WriteAllText($temp, $text, (New-Object System.Text.UTF8Encoding($true)))

    sqlcmd -S $Server -E -C -b -i $temp
    if ($LASTEXITCODE -ne 0) {
        Remove-Item $temp -Force -ErrorAction SilentlyContinue
        throw "$script の実行に失敗しました（終了コード $LASTEXITCODE）。"
    }

    Remove-Item $temp -Force -ErrorAction SilentlyContinue
    $step++
}

Write-Host ""
Write-Host "データベースの準備が完了しました。" -ForegroundColor Green
Write-Host ("接続先: {0} / {1}" -f $Server, $DatabaseName)
