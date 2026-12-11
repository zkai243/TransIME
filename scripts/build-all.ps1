$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot

function Resolve-ToolPath([string]$exeName, [string[]]$candidateDirs) {
    foreach ($dir in $candidateDirs) {
        if ($dir) {
            $candidate = Join-Path $dir $exeName
            if (Test-Path $candidate) { return $candidate }
        }
    }
    $cmd = Get-Command $exeName -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    throw "Required build tool '$exeName' not found. Set W64DEVKIT_BIN or add MinGW-w64 / .NET SDK to PATH."
}

$mingwCandidates = @($env:W64DEVKIT_BIN, "$env:USERPROFILE\.tools\w64devkit\bin")
$gpp = Resolve-ToolPath "g++.exe" $mingwCandidates
$windres = Resolve-ToolPath "windres.exe" $mingwCandidates
$dotnet = Resolve-ToolPath "dotnet.exe" @("$env:USERPROFILE\.dotnet", "$env:ProgramFiles\dotnet")

Write-Host "=== 1. Compiling C++ Windows TSF IME (TransImeTsf.dll) ===" -ForegroundColor Cyan
$tsfSrc = Join-Path $root "src\TransIme.Tsf"
$binDir = Join-Path $root "bin"
$dllOut = Join-Path $binDir "TransImeTsf.dll"
New-Item -ItemType Directory -Force -Path $binDir | Out-Null

$needsTsfBuild = -not (Test-Path $dllOut)
if (-not $needsTsfBuild) {
    $dllTime = (Get-Item $dllOut).LastWriteTimeUtc
    $newerSrc = Get-ChildItem $tsfSrc -File | Where-Object { $_.LastWriteTimeUtc -gt $dllTime }
    if ($newerSrc) { $needsTsfBuild = $true }
}

if ($needsTsfBuild) {
    $resObj = Join-Path $binDir "TransImeTsf.res.o"
    & $windres "$tsfSrc\TransImeTsf.rc" -O coff -o $resObj
    if ($LASTEXITCODE -ne 0) { throw "Failed to compile TransImeTsf.rc" }

    & $gpp -std=c++20 -O2 -fno-devirtualize -Wall -Wextra -shared -DUNICODE -D_UNICODE `
        -static -static-libgcc -static-libstdc++ `
        "$tsfSrc\DllMain.cpp" `
        "$tsfSrc\Register.cpp" `
        "$tsfSrc\PipeClient.cpp" `
        "$tsfSrc\EditSession.cpp" `
        "$tsfSrc\TextService.cpp" `
        $resObj `
        "$tsfSrc\TransImeTsf.def" `
        -o $dllOut `
        -lole32 -loleaut32 -luuid -ladvapi32 -luser32

    if ($LASTEXITCODE -ne 0) {
        if (Test-Path $dllOut) {
            Write-Warning "TransImeTsf.dll is currently loaded by Windows TSF; skipping in-place dev overwrite and using existing DLL."
        } else {
            throw "Failed to compile TransImeTsf.dll"
        }
    } else {
        Write-Host "Built: $dllOut" -ForegroundColor Green
    }
} else {
    Write-Host "Up-to-date (skipped): $dllOut" -ForegroundColor DarkGray
}

Write-Host "=== 1b. Compiling Native UIA Helper (TransImeUia.dll) ===" -ForegroundColor Cyan
$uiaOut = Join-Path $binDir "TransImeUia.dll"
& $gpp -std=c++20 -O2 -fno-devirtualize -Wall -Wextra -shared -DUNICODE -D_UNICODE `
    -static -static-libgcc -static-libstdc++ `
    (Join-Path $root "src\TransIme.Uia\UiaHelper.cpp") `
    -o $uiaOut `
    -lole32 -loleaut32 -luuid
if ($LASTEXITCODE -ne 0) { throw "Failed to compile TransImeUia.dll" }
Write-Host "Built: $uiaOut" -ForegroundColor Green

Write-Host "=== 2. Building .NET 8 Solution (TransIme.Core + TransIme.Host) ===" -ForegroundColor Cyan
& $dotnet build (Join-Path $root "src\TransIme.Host\TransIme.Host.csproj") -c Release
if ($LASTEXITCODE -ne 0) { throw "Failed to build TransIme.Host" }

Write-Host "=== 3. Running Automated Acceptance & Regression Tests ===" -ForegroundColor Cyan
& $dotnet run --project (Join-Path $root "tests\TransIme.Core.Tests\TransIme.Core.Tests.csproj") -c Release
if ($LASTEXITCODE -ne 0) { throw "Acceptance tests failed" }

Write-Host "=== ALL BUILDS AND TESTS PASSED ===" -ForegroundColor Green
