$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dllPath = Join-Path $root "bin\TransImeTsf.dll"

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)

if (-not $isAdmin) {
    Write-Host "Requesting Administrator elevation to unregister TransIME TSF DLL..." -ForegroundColor Yellow
    Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList @(
        "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`""
    )
    exit 0
}

if (Test-Path $dllPath) {
    Write-Host "Unregistering $dllPath via regsvr32 /u..." -ForegroundColor Cyan
    Start-Process regsvr32.exe -ArgumentList "/u", "/s", "`"$dllPath`"" -Wait
}

Write-Host "TransIME unregistered cleanly." -ForegroundColor Green
