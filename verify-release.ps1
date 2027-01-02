$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dist = Join-Path $root 'dist'
$version = '1.5.5'
$setup = Join-Path $dist "AXION-Setup-v$version-x64.exe"
$zip = Join-Path $dist "AXION-v$version-Portable-x64.zip"
$exe = Join-Path $root 'AXION.exe'
$sum = Get-Content -LiteralPath (Join-Path $dist 'SHA256SUMS.txt')
foreach ($file in @($setup, $zip, $exe)) {
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($sum -notcontains "$hash  $(Split-Path -Leaf $file)") { throw "SHA256 mismatch: $file" }
    if ($file.EndsWith('.exe') -and (Get-Item -LiteralPath $file).VersionInfo.ProductVersion -ne $version) {
        throw "Wrong version: $file"
    }
}
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($setup))
$files = @('AXION.exe','README.md','DISCLAIMER.md','LICENSE','docs\GUIDE.md','docs\overview.png','Assets\AXION.ico','Resources\PawnModules\AMDFamily17.bin','Resources\PawnModules\RyzenSMU.bin','Resources\PawnModules\IntelMSR.bin','Resources\PawnModules\COPYING')
foreach ($rel in $files) {
    $stream = $assembly.GetManifestResourceStream('AXION.Payload.' + (Split-Path -Leaf $rel))
    if (!$stream) { throw "Missing resource: $rel" }
    try {
        $got = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash
        $expected = (Get-FileHash -LiteralPath (Join-Path $root $rel) -Algorithm SHA256).Hash
        if ($got -ne $expected) { throw "Setup resource mismatch: $rel" }
    } finally { $stream.Dispose() }
}
$application = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($exe))
foreach ($prof in @('HP-8F06.json','HP-8D41.json','HP-8D3F.json','HP-8E35.json','HP-8E9A.json')) {
    $ps = $application.GetManifestResourceStream('AXION.Profiles.' + $prof)
    if (!$ps) { throw "Missing embedded profile: $prof" }
    try {
        if ((Get-FileHash -InputStream $ps -Algorithm SHA256).Hash -ne
            (Get-FileHash -LiteralPath (Join-Path $root ('Profiles\' + $prof)) -Algorithm SHA256).Hash) {
            throw "Embedded profile mismatch: $prof"
        }
    } finally { $ps.Dispose() }
}
$notice = $application.GetManifestResourceStream('AXION.Disclaimer')
if (!$notice) { throw 'Missing embedded disclaimer' }
try {
    if ((Get-FileHash -InputStream $notice -Algorithm SHA256).Hash -ne
        (Get-FileHash -LiteralPath (Join-Path $root 'DISCLAIMER.md') -Algorithm SHA256).Hash) {
        throw 'Application disclaimer mismatch'
    }
} finally { $notice.Dispose() }
Write-Host "PASS  $($files.Count) setup resources, embedded disclaimer, checksums and versions"
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
$portableMap = @{
    'AXION.exe' = 'AXION.exe'
    'README.md' = 'README.md'
    'DISCLAIMER.md' = 'DISCLAIMER.md'
    'LICENSE' = 'LICENSE'
    'docs\GUIDE.md' = 'docs\GUIDE.md'
    'docs\overview.png' = 'docs\overview.png'
    'Run-AXION-Admin.bat' = 'Run-AXION-Admin.bat'
    'Run-AXION-Sim.bat' = 'Run-AXION-Sim.bat'
    'modules\AMDFamily17.bin' = 'Resources\PawnModules\AMDFamily17.bin'
    'modules\RyzenSMU.bin' = 'Resources\PawnModules\RyzenSMU.bin'
    'modules\IntelMSR.bin' = 'Resources\PawnModules\IntelMSR.bin'
    'modules\COPYING' = 'Resources\PawnModules\COPYING'
}
try {
    $seen = @()
    foreach ($entry in $archive.Entries) {
        $rel = $entry.FullName.Replace('/', '\')
        if (-not $portableMap.ContainsKey($rel) -or $seen -contains $rel) { throw "Unexpected file: $rel" }
        $reader = $entry.Open()
        try { $got = (Get-FileHash -InputStream $reader -Algorithm SHA256).Hash }
        finally { $reader.Dispose() }
        $expected = (Get-FileHash -LiteralPath (Join-Path $root $portableMap[$rel]) -Algorithm SHA256).Hash
        if ($got -ne $expected) { throw "ZIP entry mismatch: $rel" }
        $seen += $rel
    }
    if ($seen.Count -ne $portableMap.Count) { throw 'Incomplete portable ZIP' }
} finally { $archive.Dispose() }
Write-Host "PASS  $($seen.Count) portable files"
foreach ($arg in @('--guard','--guard-test','--selftest')) {
    $p = Start-Process -FilePath $exe -ArgumentList $arg -WindowStyle Hidden -PassThru
    if (!$p.WaitForExit(60000)) { throw "Timeout: $arg" }
    $expected = if ($arg -eq '--selftest') { 0 } else { 10 }
    if ($p.ExitCode -ne $expected) { throw "$arg exit code $($p.ExitCode)" }
    Write-Host "PASS  $arg exit $expected"
}
# On real hardware the self-test detects the actual board; cover every supported one.
$runs = @{}
foreach ($board in @('8F06','8D41','8D3F','8E35','8E9A')) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo $exe, "--selftest --report-stdout --sim-board $board"
    $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true; $psi.StandardOutputEncoding = [Text.Encoding]::UTF8
    $p = [Diagnostics.Process]::Start($psi)
    $runs[$board] = @($p, $p.StandardOutput.ReadToEndAsync())
}
$failed = @()
foreach ($board in $runs.Keys) {
    $p = $runs[$board][0]
    if (!$p.WaitForExit(90000)) { $p.Kill(); $failed += "$board timeout"; continue }
    if ($p.ExitCode -ne 0) {
        $failed += $board
        $runs[$board][1].Result.Split("`n") | Where-Object { $_ -match '\[FAIL\]' } | ForEach-Object { Write-Host "$board $_" }
    } else { Write-Host "PASS  --selftest on $board" }
}
if ($failed.Count) { throw "Self-test failed: $($failed -join ', ')" }
Get-Content -LiteralPath (Join-Path $root 'selftest_report.txt') -Encoding UTF8 | Select-Object -Last 3
