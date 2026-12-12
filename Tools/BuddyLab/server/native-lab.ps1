$LabRoot = Split-Path -Parent $PSScriptRoot
$LabDistro = 'BuddyLab-AzerothCore'
$LabUbuntuUri = 'https://cloud-images.ubuntu.com/wsl/releases/noble/current/ubuntu-noble-wsl-amd64-wsl.rootfs.tar.gz'
$LabUbuntuSha256 = '8251e27ffff381a4af5f41dcb94d867de3e0d9774a9241908ab34555d99315ea'
$LabDisk = Join-Path $PSScriptRoot 'wsl-baseline'
$LabDownload = Join-Path $PSScriptRoot 'downloads'
$LabLog = Join-Path $LabRoot 'logs/server'

if ([IO.Path]::GetPathRoot($LabRoot) -ne 'E:\') {
    throw 'BuddyLab native server requires drive E:.'
}
$LabLinux = '/mnt/e/' + $LabRoot.Substring(3).Replace('\', '/')

function Get-LabDistro {
    $entries = Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Lxss' -ErrorAction SilentlyContinue
    $record = $entries | Get-ItemProperty | Where-Object DistributionName -eq $LabDistro
    if ($record -and $record.BasePath.Replace('\\?\', '') -ne $LabDisk) {
        throw "The name $LabDistro is already registered outside the expected E: directory."
    }
    $record
}

function Install-LabDistro {
    if (Get-LabDistro) { return }
    New-Item -ItemType Directory -Force -Path $LabDownload, $LabDisk, $LabLog | Out-Null
    $rootfs = Join-Path $LabDownload (Split-Path -Leaf $LabUbuntuUri)
    if (!(Test-Path -LiteralPath $rootfs) -or (Get-FileHash -LiteralPath $rootfs -Algorithm SHA256).Hash -ne $LabUbuntuSha256) {
        $partial = "$rootfs.partial"
        curl.exe --fail --silent --show-error --location --retry 2 --output $partial $LabUbuntuUri
        if ($LASTEXITCODE -or !(Test-Path -LiteralPath $partial) -or (Get-FileHash -LiteralPath $partial -Algorithm SHA256).Hash -ne $LabUbuntuSha256) {
            throw 'Canonical Ubuntu image download or SHA-256 validation failed.'
        }
        Move-Item -LiteralPath $partial -Destination $rootfs -Force
    }
    "$LabUbuntuSha256  $(Split-Path -Leaf $rootfs)" | Set-Content -LiteralPath (Join-Path $LabLog 'ubuntu-rootfs.sha256') -Encoding ascii
    wsl.exe --import $LabDistro $LabDisk $rootfs --version 2
    if ($LASTEXITCODE -or !(Get-LabDistro)) { throw 'WSL 2 import to E: failed.' }
}

function Invoke-LabWsl {
    param([Parameter(Mandatory)][string]$Script, [string[]]$LabArguments = @())
    if (!(Get-LabDistro)) { throw 'Run build-server.ps1 -Provision before using the baseline server.' }
    wsl.exe --distribution $LabDistro --user root --cd / --exec /bin/bash "$LabLinux/server/$Script" @LabArguments
    if ($LASTEXITCODE -ne 0) { throw "BuddyLab WSL command $Script exited $LASTEXITCODE." }
}
