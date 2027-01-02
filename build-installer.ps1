param(
    [ValidateSet('1.5.4')][string]$Version = '1.5.4'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpfDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'

if (-not (Test-Path $csc)) {
    throw "未找到 .NET Framework 4.8 C# 编译器: $csc"
}

$mainExe = Join-Path $root 'AXION.exe'
$icoPath = Join-Path $root 'Assets\AXION.ico'
& (Join-Path $root 'build.ps1')
if ($LASTEXITCODE -ne 0) { throw '主程序编译失败' }

$distDir = Join-Path $root 'dist'
if (-not (Test-Path $distDir)) { New-Item -ItemType Directory -Path $distDir | Out-Null }

$setupExe = Join-Path $distDir "AXION-Setup-v$Version-x64.exe"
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
    "/resource:$mainExe,AXION.Payload.AXION.exe",
    "/resource:$icoPath,AXION.Payload.AXION.ico",
    "/resource:$(Join-Path $root 'README.md'),AXION.Payload.README.md",
    "/resource:$(Join-Path $root 'DISCLAIMER.md'),AXION.Payload.DISCLAIMER.md",
    "/resource:$(Join-Path $root 'LICENSE'),AXION.Payload.LICENSE",
    "/resource:$(Join-Path $root 'docs\GUIDE.md'),AXION.Payload.GUIDE.md",
    "/resource:$(Join-Path $root 'docs\overview.png'),AXION.Payload.overview.png",
    "/resource:$(Join-Path $root 'Resources\PawnModules\AMDFamily17.bin'),AXION.Payload.AMDFamily17.bin",
    "/resource:$(Join-Path $root 'Resources\PawnModules\RyzenSMU.bin'),AXION.Payload.RyzenSMU.bin",
    "/resource:$(Join-Path $root 'Resources\PawnModules\IntelMSR.bin'),AXION.Payload.IntelMSR.bin",
    "/resource:$(Join-Path $root 'Resources\PawnModules\COPYING'),AXION.Payload.COPYING",
    "/reference:$wpfDir\PresentationCore.dll",
    "/reference:$wpfDir\PresentationFramework.dll",
    "/reference:$wpfDir\WindowsBase.dll",
    '/reference:System.Xaml.dll',
    '/reference:System.Windows.Forms.dll',
    "/out:$setupExe",
    (Join-Path $root 'VersionInfo.cs'),
    (Join-Path $root 'Services\AutoStartTask.cs'),
    $setupSrc
)

Write-Host "正在构建单文件图形安装程序: $setupExe" -ForegroundColor Cyan
& $csc @argsList
if ($LASTEXITCODE -ne 0) {
    throw "安装程序编译失败，退出码: $LASTEXITCODE"
}

# 生成绿色便携 ZIP 包
$portableZip = Join-Path $distDir "AXION-v$Version-Portable-x64.zip"
$stageDir = Join-Path $distDir ('_portable_stage_' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path (Join-Path $stageDir 'docs') | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stageDir 'modules') | Out-Null

Copy-Item $mainExe $stageDir
Copy-Item (Join-Path $root 'Run-AXION-Admin.bat') $stageDir
Copy-Item (Join-Path $root 'Run-AXION-Sim.bat') $stageDir
Copy-Item (Join-Path $root 'README.md') $stageDir
Copy-Item (Join-Path $root 'DISCLAIMER.md') $stageDir
Copy-Item (Join-Path $root 'LICENSE') $stageDir
Copy-Item (Join-Path $root 'docs\GUIDE.md') (Join-Path $stageDir 'docs')
Copy-Item (Join-Path $root 'docs\overview.png') (Join-Path $stageDir 'docs')
foreach ($mf in @('AMDFamily17.bin', 'RyzenSMU.bin', 'IntelMSR.bin', 'COPYING')) {
    Copy-Item (Join-Path $root "Resources\PawnModules\$mf") (Join-Path $stageDir 'modules')
}

if (Test-Path $portableZip) { Remove-Item -Force $portableZip }
Compress-Archive -Path "$stageDir\*" -DestinationPath $portableZip -CompressionLevel Optimal
$resolved = (Resolve-Path -LiteralPath $stageDir).Path
if ((Split-Path -Parent $resolved) -ne (Resolve-Path -LiteralPath $distDir).Path -or (Split-Path -Leaf $resolved) -notmatch '^_portable_stage_[0-9a-f]{32}$' -or ((Get-Item -LiteralPath $resolved).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw '打包临时路径异常' }
Remove-Item -LiteralPath $resolved -Recurse -Force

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
