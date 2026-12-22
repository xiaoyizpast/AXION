param(
    [string]$Version = '1.0.0'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpfDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'

if (-not (Test-Path $csc)) {
    throw "未找到 .NET Framework 4.8 C# 编译器: $csc"
}

$mainExe = Join-Path $root 'Omen8F06Hub.exe'
$icoPath = Join-Path $root 'Assets\omen8f06.ico'
if (-not (Test-Path $mainExe) -or -not (Test-Path $icoPath)) {
    Write-Host '正在先编译主程序 Omen8F06Hub.exe...' -ForegroundColor Cyan
    powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'build.ps1')
    if ($LASTEXITCODE -ne 0) { throw "主程序编译失败" }
}

$distDir = Join-Path $root 'dist'
if (-not (Test-Path $distDir)) { New-Item -ItemType Directory -Path $distDir | Out-Null }

$setupExe = Join-Path $distDir "Omen8F06Hub-Setup-v$Version-x64.exe"
$setupSrc = Join-Path $root 'Installer\SetupProgram.cs'
$setupManifest = Join-Path $root 'Installer\installer.manifest'

$argsList = @(
    '/nologo',
    '/target:winexe',
    '/platform:x64',
    '/optimize+',
    '/warn:4',
    "/win32icon:$icoPath",
    "/win32manifest:$setupManifest",
    "/resource:$mainExe,Omen8F06Hub.Payload.Omen8F06Hub.exe",
    "/resource:$icoPath,Omen8F06Hub.Payload.omen8f06.ico",
    "/resource:$(Join-Path $root 'README.md'),Omen8F06Hub.Payload.README.md",
    "/resource:$(Join-Path $root 'DISCLAIMER.md'),Omen8F06Hub.Payload.DISCLAIMER.md",
    "/resource:$(Join-Path $root 'LICENSE'),Omen8F06Hub.Payload.LICENSE",
    "/resource:$(Join-Path $root 'docs\OGH_REMOVAL_GUIDE.md'),Omen8F06Hub.Payload.OGH_REMOVAL_GUIDE.md",
    "/resource:$(Join-Path $root 'scripts\OGH-Cleanup-Tool.ps1'),Omen8F06Hub.Payload.OGH-Cleanup-Tool.ps1",
    "/reference:$wpfDir\PresentationCore.dll",
    "/reference:$wpfDir\PresentationFramework.dll",
    "/reference:$wpfDir\WindowsBase.dll",
    '/reference:System.Xaml.dll',
    '/reference:System.Windows.Forms.dll',
    "/out:$setupExe",
    $setupSrc
)

Write-Host "正在构建单文件图形安装程序: $setupExe" -ForegroundColor Cyan
& $csc @argsList
if ($LASTEXITCODE -ne 0) {
    throw "安装程序编译失败，退出码: $LASTEXITCODE"
}

# 生成绿色便携 ZIP 包
$portableZip = Join-Path $distDir "Omen8F06Hub-v$Version-Portable-x64.zip"
$stageDir = Join-Path $distDir '_portable_stage'
if (Test-Path $stageDir) { Remove-Item -Recurse -Force $stageDir }
New-Item -ItemType Directory -Path (Join-Path $stageDir 'docs') | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stageDir 'scripts') | Out-Null

Copy-Item $mainExe $stageDir
Copy-Item (Join-Path $root 'Run-Omen8F06Hub-Admin.bat') $stageDir
Copy-Item (Join-Path $root 'Run-Omen8F06Hub-Sim.bat') $stageDir
Copy-Item (Join-Path $root 'README.md') $stageDir
Copy-Item (Join-Path $root 'DISCLAIMER.md') $stageDir
Copy-Item (Join-Path $root 'LICENSE') $stageDir
Copy-Item (Join-Path $root 'docs\OGH_REMOVAL_GUIDE.md') (Join-Path $stageDir 'docs')
Copy-Item (Join-Path $root 'scripts\OGH-Cleanup-Tool.ps1') (Join-Path $stageDir 'scripts')

if (Test-Path $portableZip) { Remove-Item -Force $portableZip }
Compress-Archive -Path "$stageDir\*" -DestinationPath $portableZip -CompressionLevel Optimal
Remove-Item -Recurse -Force $stageDir

# 输出 SHA256SUMS.txt
$hashLines = @()
foreach ($f in @($setupExe, $portableZip, $mainExe)) {
    $h = (Get-FileHash -Path $f -Algorithm SHA256).Hash.ToLowerInvariant()
    $hashLines += "$h  $(Split-Path -Leaf $f)"
}
$sumPath = Join-Path $distDir 'SHA256SUMS.txt'
[System.IO.File]::WriteAllLines($sumPath, $hashLines, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "打包成功:" -ForegroundColor Green
Write-Host "  安装程序: $setupExe ($([Math]::Round((Get-Item $setupExe).Length / 1KB, 1)) KB)" -ForegroundColor Green
Write-Host "  便携压缩: $portableZip ($([Math]::Round((Get-Item $portableZip).Length / 1KB, 1)) KB)" -ForegroundColor Green
Write-Host "  校验文件: $sumPath" -ForegroundColor Green
