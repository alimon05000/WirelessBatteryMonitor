param(
    [switch]$SkipTests,
    [switch]$SkipInstaller
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

# Locate .NET 8 SDK
$dotnetCandidates = @(
    "$env:LOCALAPPDATA\dotnet-sdk8\dotnet.exe",
    (Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source)
) | Where-Object { $_ -and (Test-Path $_) }

$dotnet = $null
foreach ($cand in $dotnetCandidates) {
    $sdks = & $cand --list-sdks 2>$null
    if ($sdks -match "^8\.") {
        $dotnet = $cand
        break
    }
}
if (-not $dotnet) {
    throw ".NET 8 SDK not found. Install .NET 8 SDK first."
}
Write-Host "Using dotnet SDK: $dotnet" -ForegroundColor Cyan

# Ensure DOTNET_ROOT points to our .NET 8 SDK for the build process
$env:DOTNET_ROOT = Split-Path -Parent $dotnet

$sln = Join-Path $root "WirelessBatteryMonitor.sln"
$appProj = Join-Path $root "src\WirelessBatteryMonitor\WirelessBatteryMonitor.csproj"
$testProj = Join-Path $root "tests\WirelessBatteryMonitor.Tests\WirelessBatteryMonitor.Tests.csproj"
$publishDir = Join-Path $root "publish"
$distDir = Join-Path $root "dist"

Write-Host "`n[1/4] Building solution (Release)..." -ForegroundColor Green
& $dotnet build $sln -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

if (-not $SkipTests) {
    Write-Host "`n[2/4] Running unit tests..." -ForegroundColor Green
    & $dotnet test $testProj -c Release --no-build --nologo --verbosity normal
    if ($LASTEXITCODE -ne 0) { throw "Tests failed." }
}

Write-Host "`n[3/4] Publishing self-contained single-file EXE (win-x64)..." -ForegroundColor Green
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $distDir | Out-Null

& $dotnet publish $appProj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:PublishReadyToRun=false `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $publishDir `
    --nologo
if ($LASTEXITCODE -ne 0) { throw "Publish failed." }

$publishedExe = Join-Path $publishDir "WirelessBatteryMonitor.exe"
if (-not (Test-Path $publishedExe)) { throw "Published EXE not found at $publishedExe" }
Copy-Item $publishedExe (Join-Path $distDir "WirelessBatteryMonitor.exe") -Force
Write-Host "Standalone EXE ready: $(Join-Path $distDir 'WirelessBatteryMonitor.exe')" -ForegroundColor Cyan

if (-not $SkipInstaller) {
    Write-Host "`n[4/4] Building Windows installer with Inno Setup..." -ForegroundColor Green
    $isccCandidates = @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
        "C:\Program Files\Inno Setup 6\ISCC.exe"
    )
    $iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) { throw "Inno Setup 6 (ISCC.exe) not found." }

    $iss = Join-Path $root "installer\WirelessBatteryMonitor.iss"
    & $iscc $iss
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed." }
    Write-Host "Installer ready in: $distDir" -ForegroundColor Cyan
}

Write-Host "`nBuild completed successfully! Output files:" -ForegroundColor Green
Get-ChildItem $distDir | Select-Object Name, @{Name='SizeMB';Expression={[math]::Round($_.Length/1MB, 2)}}, LastWriteTime | Format-Table -AutoSize
