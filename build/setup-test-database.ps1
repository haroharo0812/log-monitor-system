<#
  単体試験用データベース（LogMonitorDb_Test）を作成する。
  デモデータは入れず、スキーマとマスタ（重大度・設定値・OUI）だけを投入する。

    pwsh -File build\setup-test-database.ps1
#>
[CmdletBinding()]
param(
    [string]$Server = ".\SQLEXPRESS",
    [string]$DatabaseName = "LogMonitorDb_Test"
)

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'setup-database.ps1') -Server $Server -DatabaseName $DatabaseName -SkipDemoData
Write-Host ("試験用データベース {0} を準備しました。" -f $DatabaseName) -ForegroundColor Green
