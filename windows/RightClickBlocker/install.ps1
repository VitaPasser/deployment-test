# Script when lauch windows and launch by SYSTEM.
# RcBlock.exe should place in a same folder like this script.
$ErrorActionPreference = 'Stop'
$dir = Join-Path $env:ProgramFiles 'RcBlock'
$exe = Join-Path $dir 'RcBlock.exe'
$src = Join-Path $PSScriptRoot 'RcBlock.exe'

New-Item -ItemType Directory -Path $dir -Force | Out-Null

if (-not (Test-Path $exe) -or (Get-FileHash $src).Hash -ne (Get-FileHash $exe).Hash) {
    if (Get-Service RcBlock -ErrorAction SilentlyContinue) {
        Stop-Service RcBlock -Force
        Start-Sleep -Seconds 3
    }
    Copy-Item $src $exe -Force
}

if (-not (Get-Service RcBlock -ErrorAction SilentlyContinue)) {
    New-Service -Name RcBlock -BinaryPathName "`"$exe`"" -StartupType Automatic | Out-Null
}
sc.exe failure RcBlock reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null
Set-Service RcBlock -StartupType Automatic
Start-Service RcBlock