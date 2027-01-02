$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpfDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'

if (-not (Test-Path $csc)) {
    throw "未找到 .NET Framework 4.8 C# 编译器: $csc"
}

# AXION folded A with a separate illuminated core, rendered at each Windows icon size.
$assetsDir = Join-Path $root 'Assets'
if (-not (Test-Path $assetsDir)) { New-Item -ItemType Directory -Path $assetsDir | Out-Null }
$icoPath = Join-Path $assetsDir 'AXION.ico'

Add-Type -AssemblyName System.Drawing
function New-AxionPngBytes([int]$sz) {
    $bmp = New-Object System.Drawing.Bitmap($sz, $sz)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.ScaleTransform([single]($sz/64.0), [single]($sz/64.0))
    $box = [System.Drawing.RectangleF]::new(0,0,64,64)
    $path = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $path.AddArc(1,1,26,26,180,90)
    $path.AddArc(37,1,26,26,270,90)
    $path.AddArc(37,37,26,26,0,90)
    $path.AddArc(1,37,26,26,90,90)
    $path.CloseFigure()
    $baseBrush = [System.Drawing.Drawing2D.LinearGradientBrush]::new($box, [System.Drawing.Color]::FromArgb(44,45,54), [System.Drawing.Color]::FromArgb(10,11,14), [single]65)
    $g.FillPath($baseBrush, $path)
    $baseBrush.Dispose()
    $path.Dispose()

    function New-AxionPolygon([int[]]$coords) {
        for ($p=0; $p -lt $coords.Count; $p+=2) {
            [System.Drawing.Point]::new($coords[$p], $coords[$p+1])
        }
    }
    $br = [System.Drawing.Drawing2D.LinearGradientBrush]::new(
        [System.Drawing.Point]::new(35,4),[System.Drawing.Point]::new(5,59),
        [System.Drawing.Color]::FromArgb(255,178,95), [System.Drawing.Color]::FromArgb(255,51,51))
    $dark = [System.Drawing.Drawing2D.LinearGradientBrush]::new(
        [System.Drawing.Point]::new(30,4),[System.Drawing.Point]::new(51,61),
        [System.Drawing.Color]::FromArgb(255,100,63), [System.Drawing.Color]::FromArgb(233,13,55))
    $g.FillPolygon($dark,[System.Drawing.Point[]](New-AxionPolygon @(27,10,37,10,59,53,46,53,32,25)))
    $g.FillPolygon([System.Drawing.Brushes]::Firebrick,[System.Drawing.Point[]](New-AxionPolygon @(27,10,37,10,40,16,35,31,32,25)))
    $g.FillPolygon($br,[System.Drawing.Point[]](New-AxionPolygon @(5,53,27,10,37,10,18,53)))
    if ($sz -ge 32) {
        $glint=[System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(104,255,217,168))
        $g.FillPolygon($glint,[System.Drawing.Point[]](New-AxionPolygon @(5,53,27,10,37,10,28,13)))
        $glint.Dispose()
    }
    $g.FillPolygon($br,[System.Drawing.Point[]](New-AxionPolygon @(32,35,39,43,32,51,25,43)))
    $g.FillPolygon([System.Drawing.Brushes]::Coral,[System.Drawing.Point[]](New-AxionPolygon @(32,35,39,43,25,43)))
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $ms.ToArray()
    $ms.Dispose(); $dark.Dispose(); $br.Dispose(); $g.Dispose(); $bmp.Dispose()
    return ,$bytes
}

$sizes = @(16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
$imgs = @()
foreach ($s in $sizes) { $imgs += ,(New-AxionPngBytes $s) }
[System.IO.File]::WriteAllBytes((Join-Path $assetsDir "mark.png"), $imgs[-1])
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
$outExe = Join-Path $root 'AXION.exe'

$argsList = @(
    '/nologo',
    '/target:winexe',
    '/platform:x64',
    '/optimize+',
    '/warn:4',
    "/resource:$root\DISCLAIMER.md,AXION.Disclaimer",
    "/resource:$root\Profiles\HP-8F06.json,AXION.Profiles.HP-8F06.json",
    "/resource:$root\Profiles\HP-8D41.json,AXION.Profiles.HP-8D41.json",
    "/resource:$root\Profiles\HP-8D3F.json,AXION.Profiles.HP-8D3F.json",
    "/resource:$root\Profiles\HP-8E35.json,AXION.Profiles.HP-8E35.json",
    "/resource:$root\Profiles\HP-8E9A.json,AXION.Profiles.HP-8E9A.json",
    "/resource:$assetsDir\mark.png,AXION.Mark.png",
    "/resource:$icoPath,AXION.Mark.ico",
    "/win32icon:$icoPath",
    "/win32manifest:$manifest",
    "/resource:$root\Themes\Graphite.png,AXION.Themes.Graphite.png"
    "/resource:$themeXaml,AXION.Themes.DarkTheme.xaml",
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
$pawnSrc = Join-Path $root 'Resources\PawnModules'
if (Test-Path $pawnSrc) {
    $modDst = Join-Path $root 'modules'
    if (-not (Test-Path $modDst)) { New-Item -ItemType Directory -Path $modDst | Out-Null }
    foreach ($mf in @('AMDFamily17.bin', 'RyzenSMU.bin', 'IntelMSR.bin', 'COPYING')) {
        $sf = Join-Path $pawnSrc $mf
        if (Test-Path $sf) { Copy-Item -LiteralPath $sf -Destination (Join-Path $modDst $mf) -Force }
    }
}
Write-Host "编译成功: $outExe" -ForegroundColor Green
