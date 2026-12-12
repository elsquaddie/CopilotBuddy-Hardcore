[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/native-lab.ps1"
$result = Invoke-LabWsl -Script 'observe-playerbots.sh'
$observation = ($result -join "`n") | ConvertFrom-Json
$folder = Join-Path $LabRoot 'datasets/server-observations'
New-Item -ItemType Directory -Force -Path $folder | Out-Null
$out = Join-Path $folder ("playerbots-{0}.json" -f (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
$observation | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $out -Encoding utf8
$observation | ConvertTo-Json -Depth 8
