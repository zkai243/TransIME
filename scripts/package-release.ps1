param(
    [string]$Version = "v1.0.0",
    [switch]$Lite
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$version = if ($Version.StartsWith("v")) { $Version } else { "v$Version" }
$verNum = $version.TrimStart("v")
$editionSuffix = if ($Lite) { "-Lite" } else { "" }
$releaseRoot = Join-Path $root "release"
$pkgName = "TransIME-$version$editionSuffix-win-x64"
$pkgDir = Join-Path $releaseRoot $pkgName
$zipPath = Join-Path $releaseRoot "$pkgName.zip"

function Resolve-ToolPath([string]$exeName, [string[]]$candidateDirs) {
    foreach ($dir in $candidateDirs) {
        if ($dir) {
            $candidate = Join-Path $dir $exeName
            if (Test-Path $candidate) { return $candidate }
        }
    }
    $cmd = Get-Command $exeName -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    throw "Required tool '$exeName' not found."
}

function Resolve-PythonSitePackages {
    if ($env:TRANSIME_PY_SITEPACKAGES -and (Test-Path $env:TRANSIME_PY_SITEPACKAGES)) {
        return $env:TRANSIME_PY_SITEPACKAGES
    }
    $pyCmd = Get-Command python -ErrorAction SilentlyContinue
    if ($pyCmd) {
        $detected = & $pyCmd.Source -c "import site; paths=[p for p in site.getsitepackages() if 'site-packages' in p]; print(paths[0] if paths else '')" 2>$null
        if ($detected -and (Test-Path $detected.Trim())) {
            return $detected.Trim()
        }
    }
    $localPy = Get-ChildItem "$env:LOCALAPPDATA\Programs\Python\Python*\Lib\site-packages" -Directory -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1
    if ($localPy) { return $localPy.FullName }
    throw "Could not locate Python site-packages containing ctranslate2 and sentencepiece. Set TRANSIME_PY_SITEPACKAGES."
}

$mingwCandidates = @($env:W64DEVKIT_BIN, "$env:USERPROFILE\.tools\w64devkit\bin")
$gpp = Resolve-ToolPath "g++.exe" $mingwCandidates
$windres = Resolve-ToolPath "windres.exe" $mingwCandidates
$dotnet = Resolve-ToolPath "dotnet.exe" @("$env:USERPROFILE\.dotnet", "$env:ProgramFiles\dotnet")

Write-Host "=== 1. Cleaning target release directory ($pkgName) ===" -ForegroundColor Cyan
Stop-Process -Name "TransIme.Host" -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300
if (Test-Path $pkgDir) { Remove-Item -Path $pkgDir -Recurse -Force -ErrorAction SilentlyContinue }
if (Test-Path $zipPath) { Remove-Item -Path $zipPath -Force -ErrorAction SilentlyContinue }
New-Item -ItemType Directory -Force -Path $pkgDir | Out-Null

Write-Host "=== 2. Building Release Native UIA + .NET Host ===" -ForegroundColor Cyan
$binDir = Join-Path $root "bin"
New-Item -ItemType Directory -Force -Path $binDir | Out-Null
& $gpp -std=c++20 -O2 -s -fno-devirtualize -Wall -Wextra -shared -DUNICODE -D_UNICODE `
    -static -static-libgcc -static-libstdc++ `
    (Join-Path $root "src\TransIme.Uia\UiaHelper.cpp") `
    -o (Join-Path $binDir "TransImeUia.dll") `
    -lole32 -loleaut32 -luuid
if ($LASTEXITCODE -ne 0) { throw "Failed to compile TransImeUia.dll" }

$buildArgs = @((Join-Path $root "src\TransIme.Host\TransIme.Host.csproj"), "-c", "Release")
if ($verNum -match '^\d+\.\d+\.\d+$') {
    $buildArgs += @("-p:Version=$verNum", "-p:AssemblyVersion=$verNum.0", "-p:FileVersion=$verNum.0")
}
& $dotnet build @buildArgs
if ($LASTEXITCODE -ne 0) { throw "Build failed" }

$hostOut = Join-Path $root "src\TransIme.Host\bin\Release\net8.0-windows10.0.19041.0"
Copy-Item "$hostOut\*" -Destination $pkgDir -Recurse -Force
Copy-Item (Join-Path $binDir "TransImeUia.dll") -Destination (Join-Path $pkgDir "TransImeUia.dll") -Force

# Compile fresh TransImeTsf.dll directly into the release folder (never blocked by locked dev DLL!)
$tsfSrc = Join-Path $root "src\TransIme.Tsf"
$resObj = Join-Path $env:TEMP "TransImeTsf.release.res.o"
& $windres "$tsfSrc\TransImeTsf.rc" -O coff -o $resObj
if ($LASTEXITCODE -ne 0) { throw "Failed to compile TransImeTsf.rc for release" }
& $gpp -std=c++20 -O2 -s -fno-devirtualize -Wall -Wextra -shared -DUNICODE -D_UNICODE `
    -static -static-libgcc -static-libstdc++ `
    "$tsfSrc\DllMain.cpp" `
    "$tsfSrc\Register.cpp" `
    "$tsfSrc\PipeClient.cpp" `
    "$tsfSrc\EditSession.cpp" `
    "$tsfSrc\TextService.cpp" `
    $resObj `
    "$tsfSrc\TransImeTsf.def" `
    -o (Join-Path $pkgDir "TransImeTsf.dll") `
    -lole32 -loleaut32 -luuid -ladvapi32 -luser32
if ($LASTEXITCODE -ne 0) { throw "Failed to compile TransImeTsf.dll for release" }
Remove-Item $resObj -Force -ErrorAction SilentlyContinue

Copy-Item (Join-Path $root "LICENSE") -Destination $pkgDir -Force
Copy-Item (Join-Path $root "THIRD_PARTY_NOTICES.md") -Destination $pkgDir -Force

# Remove PDB debug symbols to keep release lean
Get-ChildItem $pkgDir -Filter "*.pdb" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue

if ($Lite) {
    Write-Host "=== Lite Edition: stripping bundled offline NMT models (available for on-demand download in-app) ===" -ForegroundColor Yellow
    $nmtModelsInPkg = Join-Path $pkgDir "nmt-models"
    if (Test-Path $nmtModelsInPkg) { Remove-Item $nmtModelsInPkg -Recurse -Force }
}

Write-Host "=== 3. Bundling Slimmed Portable Python + CTranslate2 + SentencePiece ===" -ForegroundColor Cyan
$srcSite = Resolve-PythonSitePackages
Write-Host "Using Python site-packages: $srcSite"

# Match embedded Python major.minor version to the discovered site-packages
$pyVerTag = "3.14.0"
if ($srcSite -match "Python(\d)(\d+)") {
    $maj = $Matches[1]
    $min = $Matches[2]
    $pyVerTag = "$maj.$min.0"
}
$pyEmbedZip = Join-Path $env:TEMP "python-$pyVerTag-embed-amd64.zip"
if (-not (Test-Path $pyEmbedZip)) {
    curl.exe -L -sS "https://www.python.org/ftp/python/$pyVerTag/python-$pyVerTag-embed-amd64.zip" -o $pyEmbedZip
}

$pyEmbedDir = Join-Path $pkgDir "python-embed"
New-Item -ItemType Directory -Force -Path $pyEmbedDir | Out-Null
tar.exe -xf $pyEmbedZip -C $pyEmbedDir

# Strip unused OpenSSL / SQLite / XML / compression / GUI binaries from embedded Python (offline NMT uses pure stdio)
$unusedEmbedFiles = @(
    "pythonw.exe",
    "libcrypto-*.dll",
    "libssl-*.dll",
    "sqlite3.dll",
    "libexpat.dll",
    "_ssl.pyd",
    "_hashlib.pyd",
    "_sqlite3.pyd",
    "_decimal.pyd",
    "pyexpat.pyd",
    "_elementtree.pyd",
    "_bz2.pyd",
    "_lzma.pyd",
    "_socket.pyd",
    "select.pyd",
    "winsound.pyd"
)
foreach ($pattern in $unusedEmbedFiles) {
    Get-ChildItem $pyEmbedDir -Filter $pattern -File -ErrorAction SilentlyContinue | Remove-Item -Force
}

# Enable site-packages in python*._pth
$pthFile = Get-ChildItem $pyEmbedDir -Filter "python*._pth" | Select-Object -First 1
if ($pthFile) {
    $pthContent = (Get-Content $pthFile.FullName) -replace '^#import site', 'import site'
    $pthContent += "Lib\site-packages"
    Set-Content -Path $pthFile.FullName -Value $pthContent -Encoding ASCII
}

$dstSite = Join-Path $pyEmbedDir "Lib\site-packages"
New-Item -ItemType Directory -Force -Path $dstSite | Out-Null

# Only copy strictly required offline NMT runtime packages (excludes ~52 MB of unused numpy / yaml!)
$pyPkgs = @(
    "ctranslate2",
    "sentencepiece",
    "sentencepiece.libs"
)
foreach ($p in $pyPkgs) {
    $srcPath = Join-Path $srcSite $p
    if (Test-Path $srcPath) {
        Copy-Item $srcPath -Destination $dstSite -Recurse -Force
    }
}

# Strip offline model training/conversion subpackages, C++ headers/libs, typing stubs, and bytecode caches
$convertersDir = Join-Path $dstSite "ctranslate2\converters"
if (Test-Path $convertersDir) { Remove-Item $convertersDir -Recurse -Force }
$ct2IncludeDir = Join-Path $dstSite "ctranslate2\include"
if (Test-Path $ct2IncludeDir) { Remove-Item $ct2IncludeDir -Recurse -Force }
Get-ChildItem $dstSite -Include "*.lib","*.h","*.hpp","*.pyi","*.pdb" -File -Recurse -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
Get-ChildItem $dstSite -Filter "__pycache__" -Directory -Recurse | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "=== 4. Creating End-User Install / Launch / Uninstall Scripts & Guide ===" -ForegroundColor Cyan

$installPs1 = @'
$ErrorActionPreference = "Stop"
$dir = $PSScriptRoot
$dll = Join-Path $dir "TransImeTsf.dll"
$hostExe = Join-Path $dir "TransIme.Host.exe"

if (-not (Test-Path $dll)) {
    Write-Host "错误：未找到 TransImeTsf.dll，请先完整解压压缩包再运行。" -ForegroundColor Red
    Read-Host "按回车键退出"
    exit 1
}

function Test-DotNet8DesktopRuntime {
    $candidates = @(
        "$env:ProgramFiles\dotnet\shared\Microsoft.WindowsDesktop.App",
        "$env:USERPROFILE\.dotnet\shared\Microsoft.WindowsDesktop.App"
    )
    foreach ($c in $candidates) {
        if ((Test-Path $c) -and (Get-ChildItem $c -Directory -Filter "8.*" -ErrorAction SilentlyContinue)) {
            return $true
        }
    }
    if (Get-Command dotnet -ErrorAction SilentlyContinue) {
        $list = & dotnet --list-runtimes 2>$null
        if ($list -match "Microsoft\.WindowsDesktop\.App 8\.") { return $true }
    }
    return $false
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)

if (-not $isAdmin) {
    if (-not (Test-DotNet8DesktopRuntime)) {
        Write-Host "未检测到 .NET 8 桌面运行时 (Desktop Runtime x64)。" -ForegroundColor Yellow
        if (Get-Command winget -ErrorAction SilentlyContinue) {
            Write-Host "正在尝试通过 winget 自动安装 Microsoft.DotNet.DesktopRuntime.8 ..." -ForegroundColor Cyan
            winget install --id Microsoft.DotNet.DesktopRuntime.8 --accept-package-agreements --accept-source-agreements
        } else {
            Write-Host "请从微软官网安装 .NET 8 Desktop Runtime (x64)：https://dotnet.microsoft.com/download/dotnet/8.0" -ForegroundColor Yellow
            Start-Process "https://dotnet.microsoft.com/download/dotnet/8.0"
            Read-Host "安装完成后按回车继续"
        }
    }

    Write-Host "正在请求管理员权限以注册 TransIME 系统输入法..." -ForegroundColor Cyan
    $p = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -ArgumentList @(
        "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`"", "-Elevated"
    )
    if ($p.ExitCode -ne 0) {
        Write-Host "管理员注册未完成（可能取消了 UAC 确认）。" -ForegroundColor Yellow
        Read-Host "按回车键退出"
        exit $p.ExitCode
    }
    Write-Host "输入法注册成功！正在启动 TransIME 后台..." -ForegroundColor Green
    Start-Process -FilePath $hostExe -WorkingDirectory $dir
    Start-Sleep -Seconds 2
    exit 0
}

Write-Host "正在注册系统输入法组件: $dll" -ForegroundColor Cyan
$reg = Start-Process regsvr32.exe -ArgumentList "/s", "`"$dll`"" -Wait -PassThru
if ($reg.ExitCode -ne 0) {
    Write-Host "regsvr32 注册失败，退出码: $($reg.ExitCode)" -ForegroundColor Red
    Read-Host "按回车键退出"
    exit $reg.ExitCode
}

if ($args -notcontains "-Elevated") {
    Write-Host "输入法注册成功！正在启动 TransIME 后台..." -ForegroundColor Green
    Start-Process -FilePath $hostExe -WorkingDirectory $dir
    Start-Sleep -Seconds 2
}
exit 0
'@
Set-Content -Path (Join-Path $pkgDir "install.ps1") -Value $installPs1 -Encoding UTF8

$uninstallPs1 = @'
$ErrorActionPreference = "Continue"
$dir = $PSScriptRoot
$dll = Join-Path $dir "TransImeTsf.dll"

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)

if (-not $isAdmin) {
    Write-Host "正在停止 TransIME 后台并清理开机启动项..." -ForegroundColor Cyan
    Stop-Process -Name "TransIme.Host" -Force -ErrorAction SilentlyContinue
    Remove-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "TransIME" -ErrorAction SilentlyContinue
    Write-Host "正在请求管理员权限以卸载 TransIME 系统输入法..." -ForegroundColor Cyan
    Start-Process powershell.exe -Verb RunAs -Wait -ArgumentList @(
        "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`""
    )
    Write-Host "TransIME 已卸载并恢复系统原输入法状态。您现在可以直接删除本文件夹。" -ForegroundColor Green
    Read-Host "按回车键退出"
    exit 0
}

Stop-Process -Name "TransIme.Host" -Force -ErrorAction SilentlyContinue
if (Test-Path $dll) {
    Start-Process regsvr32.exe -ArgumentList "/u", "/s", "`"$dll`"" -Wait
}
exit 0
'@
Set-Content -Path (Join-Path $pkgDir "uninstall.ps1") -Value $uninstallPs1 -Encoding UTF8

# Pure ASCII, ZERO-BOM .bat wrappers (100% compatible with cmd.exe on all Chinese/English Windows PCs)
$ascii = [System.Text.Encoding]::ASCII
$installBat = "@echo off`r`npowershell -NoProfile -ExecutionPolicy Bypass -File `"%~dp0install.ps1`"`r`n"
[System.IO.File]::WriteAllText((Join-Path $pkgDir "1-安装输入法并启动.bat"), $installBat, $ascii)

$startBat = "@echo off`r`nstart `"`" `"%~dp0TransIme.Host.exe`"`r`n"
[System.IO.File]::WriteAllText((Join-Path $pkgDir "2-启动TransIME.bat"), $startBat, $ascii)

$uninstallBat = "@echo off`r`npowershell -NoProfile -ExecutionPolicy Bypass -File `"%~dp0uninstall.ps1`"`r`n"
[System.IO.File]::WriteAllText((Join-Path $pkgDir "3-卸载输入法.bat"), $uninstallBat, $ascii)

$guideTxt = @"
============================================================
TransIME $version — Windows 中文整句译英输入法与英汉划词工具
============================================================

【快速上手】
1. 将本压缩包解压到固定目录（建议如 D:\Tools\TransIME，解压后不要随意移动目录）。
2. 双击运行「1-安装输入法并启动.bat」（会弹出一次管理员 UAC 确认以注册系统输入法）。
3. 日常使用双击「2-启动TransIME.bat」，或在控制台勾选「开机自动启动」静默常驻托盘。
   * 若目标电脑未安装 .NET 8 桌面运行时，请前往微软官网安装 .NET 8 Desktop Runtime (x64)。
   * 本包已内置精简版便携 Python + CTranslate2 离线翻译模型，无需安装 Python，无需 API Key 开箱即可离线使用。

【核心操作】
1. 中文整句译英（正式系统输入法）：
   - 按 Win + Space 切换至「TransIME 中文译英输入法」
   - 正常拼音/小鹤双拼打字与选词（中文暂留在草稿区，不会提前进入目标应用）
   - 按 Tab 或 Ctrl + Enter 触发翻译，显示英文预览
   - 按 Enter 确认将英文一次性上屏；按 Shift + Enter（可自定义）直接输出纯中文；按 Esc 取消并保留中文草稿
   - 单击 Shift 或按 Ctrl + Space 切换「英文直出模式」（密码框自动静默旁路）

2. 英文划词译中（全局快捷键）：
   - 在记事本 / Edge / Chrome / Word / VS Code / 微信等软件中选中英文
   - 按 Ctrl + Shift + D（可自定义）或 Ctrl + Alt + T 弹出不抢焦点中文浮窗
   - 单个单词优先命中内置 ECDICT 词典（57,841 词条，毫秒级响应）；长句或段落自动分句调用本地离线 NMT 或云端 API

3. 翻译通道切换（控制台「翻译通道」页）：
   - 本地离线翻译（默认开箱启用，内置免 API，纯 CPU 约 60–80ms/句，完全断网可用）
   - Azure 翻译 API (v3) / OpenAI 兼容 API / 本机 Ollama（双通道密钥经 Windows DPAPI 独立加密保存）

4. 拼音方案与词库：
   - 支持一键热切换「简体全拼」与「小鹤双拼（简体）」
   - 支持导入自定义 Rime .dict.yaml / .txt 词库

【隐私与卸载】
- 密码输入框（传统 Win32 密码框与现代浏览器/软件 InputScope 密码框）自动旁路保护隐私。
- 仅在用户主动触发翻译时处理草稿或选区；默认日志不记录原文与译文，且自动限额轮转。
- 卸载：双击运行「3-卸载输入法.bat」即可干净注销输入法、清除开机自启并恢复系统原状。
"@
Set-Content -Path (Join-Path $pkgDir "使用说明.txt") -Value $guideTxt -Encoding UTF8

if ($Lite) {
    Write-Host "=== 5. Smoke-Testing Lite Portable Python Runtime (ctranslate2 + sentencepiece import) ===" -ForegroundColor Cyan
    $liteCheck = & (Join-Path $pyEmbedDir "python.exe") -c "import ctranslate2, sentencepiece; print('LITE_NMT_RUNTIME_OK')"
    Write-Host "Lite runtime check: $liteCheck" -ForegroundColor Green
    if (($liteCheck | Out-String) -notmatch 'LITE_NMT_RUNTIME_OK') {
        throw "Lite portable Python NMT runtime smoke test failed!"
    }
} else {
    Write-Host "=== 5. Smoke-Testing Slimmed Portable Python Offline NMT (ZH->EN + EN->ZH) ===" -ForegroundColor Cyan
    $prevOutEnc = $OutputEncoding
    $OutputEncoding = [System.Text.UTF8Encoding]::new($false)
    $testInput = @(
        '{"id":1,"dir":"zh2en","text":"你好，欢迎使用离线翻译输入法。"}',
        '{"id":2,"dir":"en2zh","text":"Welcome to Windows 11 Pro and OpenAI API v3."}'
    ) -join "`n"
    $nmtOut = $testInput | & (Join-Path $pyEmbedDir "python.exe") -u (Join-Path $pkgDir "nmt\nmt_worker.py") (Join-Path $pkgDir "nmt-models")
    $OutputEncoding = $prevOutEnc
    Write-Host "Portable NMT smoke test output:`n$nmtOut" -ForegroundColor Green
    if (($nmtOut | Out-String) -notmatch '"id": 2, "ok": true') {
        throw "Bundled slimmed portable Python NMT smoke test failed!"
    }
}

Write-Host "=== 6. Compressing Release ZIP ($zipPath) ===" -ForegroundColor Cyan
Compress-Archive -Path $pkgDir -DestinationPath $zipPath -CompressionLevel Optimal -Force

$zipInfo = Get-Item $zipPath
Write-Host "=== PACKAGING COMPLETE ===" -ForegroundColor Green
Write-Host "Folder : $pkgDir"
Write-Host "Archive: $zipPath ($([math]::Round($zipInfo.Length / 1MB, 1)) MB)"
