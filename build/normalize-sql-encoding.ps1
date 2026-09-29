<#
  db フォルダ配下の .sql を「UTF-8 BOM 付き + CRLF」に正規化する。
  sqlcmd は BOM が無い UTF-8 ファイルを読むと、全角文字を含む行コメント(--)や
  文字列が直後の行まで巻き込まれて壊れることがあるため、この正規化を必ず通す。
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$utf8Bom = New-Object System.Text.UTF8Encoding($true)
foreach ($f in Get-ChildItem (Join-Path $root 'db') -Filter *.sql -Recurse) {
    $raw  = [System.IO.File]::ReadAllBytes($f.FullName)
    $text = [System.Text.Encoding]::UTF8.GetString($raw).TrimStart([char]0xFEFF)
    $text = ($text -replace "`r`n", "`n") -replace "`n", "`r`n"
    [System.IO.File]::WriteAllText($f.FullName, $text, $utf8Bom)
    Write-Output ("normalized: {0}" -f $f.Name)
}
