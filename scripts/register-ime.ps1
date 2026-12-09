$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$dllPath = Join-Path $root "bin\TransImeTsf.dll"

if (-not (Test-Path $dllPath)) {
    throw "TransImeTsf.dll not found at $dllPath. Run scripts\build-all.ps1 first."
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)

if (-not $isAdmin) {
    Write-Host "Requesting Administrator elevation to register TransIME TSF DLL..." -ForegroundColor Yellow
    Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList @(
        "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`""
    )
    exit 0
}

Write-Host "Registering $dllPath via regsvr32..." -ForegroundColor Cyan
$proc = Start-Process regsvr32.exe -ArgumentList "/s", "`"$dllPath`"" -Wait -PassThru
if ($proc.ExitCode -ne 0) {
    throw "regsvr32 failed with exit code $($proc.ExitCode)"
}

Write-Host "TransIME registered successfully! Switch IME with Win+Space." -ForegroundColor Green
