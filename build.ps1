$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpfDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'

if (-not (Test-Path $csc)) {
    throw "未找到 .NET Framework 4.8 C# 编译器: $csc"
}

# 生成高清晰度 OMEN 暗影绯红菱形多尺寸 ICO 并嵌入 EXE（确保任务栏与 Win11 托盘始终展示清晰图标）
$assetsDir = Join-Path $root 'Assets'
if (-not (Test-Path $assetsDir)) { New-Item -ItemType Directory -Path $assetsDir | Out-Null }
$icoPath = Join-Path $assetsDir 'omen8f06.ico'

Add-Type -AssemblyName System.Drawing
function New-OmenPngBytes([int]$sz) {
    $bmp = New-Object System.Drawing.Bitmap($sz, $sz)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)
    $pad = [Math]::Max(1, [int]($sz * 0.06))
    $mid = $sz / 2.0
    $outer = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF($mid, $pad)),
        (New-Object System.Drawing.PointF(($sz - $pad), $mid)),
        (New-Object System.Drawing.PointF($mid, ($sz - $pad))),
        (New-Object System.Drawing.PointF($pad, $mid))
    )
    $br = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF(0, 0)),
        (New-Object System.Drawing.PointF($sz, $sz)),
        [System.Drawing.Color]::FromArgb(255, 244, 63, 94),
        [System.Drawing.Color]::FromArgb(255, 190, 18, 60)
    )
    $g.FillPolygon($br, $outer)
    $inPad = $sz * 0.28
    $inner = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF($mid, $inPad)),
        (New-Object System.Drawing.PointF(($sz - $inPad), $mid)),
        (New-Object System.Drawing.PointF($mid, ($sz - $inPad))),
        (New-Object System.Drawing.PointF($inPad, $mid))
    )
    $dark = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 12, 15, 22))
    $g.FillPolygon($dark, $inner)
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $ms.ToArray()
    $ms.Dispose(); $dark.Dispose(); $br.Dispose(); $g.Dispose(); $bmp.Dispose()
    return ,$bytes
}

$sizes = @(16, 32, 48, 64)
$imgs = @()
foreach ($s in $sizes) { $imgs += ,(New-OmenPngBytes $s) }
$fs = [System.IO.File]::Create($icoPath)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]; $data = $imgs[$i]
    $bw.Write([byte]($sz -band 0xFF))
    $bw.Write([byte]($sz -band 0xFF))
    $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$data.Length)
    $bw.Write([uint32]$offset)
    $offset += $data.Length
}
foreach ($data in $imgs) { $bw.Write($data) }
$bw.Flush(); $bw.Dispose(); $fs.Dispose()

$sources = Get-ChildItem -Path $root -Filter '*.cs' -Recurse |
    Where-Object { $_.FullName -notmatch '[\\/]Installer[\\/]' } |
    Sort-Object FullName |
    ForEach-Object { $_.FullName }
$themeXaml = Join-Path $root 'Themes\DarkTheme.xaml'
$manifest = Join-Path $root 'app.manifest'
$outExe = Join-Path $root 'Omen8F06Hub.exe'

$argsList = @(
    '/nologo',
    '/target:winexe',
    '/platform:x64',
    '/optimize+',
    '/warn:4',
    "/win32icon:$icoPath",
    "/win32manifest:$manifest",
    "/resource:$themeXaml,Omen8F06Hub.Themes.DarkTheme.xaml",
    "/reference:$wpfDir\PresentationCore.dll",
    "/reference:$wpfDir\PresentationFramework.dll",
    "/reference:$wpfDir\WindowsBase.dll",
    '/reference:System.Xaml.dll',
    '/reference:System.Management.dll',
    '/reference:System.ServiceProcess.dll',
    '/reference:System.Web.Extensions.dll',
    '/reference:System.Windows.Forms.dll',
    '/reference:System.Drawing.dll',
    "/out:$outExe"
) + $sources

Write-Host "正在编译 $($sources.Count) 个 C# 源文件 (嵌入多尺寸 ICO)..." -ForegroundColor Cyan
& $csc @argsList
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}
Write-Host "编译成功: $outExe" -ForegroundColor Green
