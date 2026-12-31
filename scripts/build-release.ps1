param(
    [string]$Version = "1.1.0",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot "src\WattPulse\WattPulse.csproj"
$solutionPath = Join-Path $repoRoot "WattPulse.sln"
$issPath = Join-Path $repoRoot "installer\WattPulse.iss"
$distDir = Join-Path $repoRoot "dist"
$stagingPortable = Join-Path $distDir "staging\portable"
$stagingInstalled = Join-Path $distDir "staging\installed"

function Find-InnoSetupCompiler {
    $candidates = @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
        "C:\Program Files\Inno Setup 6\ISCC.exe"
    )
    foreach ($path in $candidates) {
        if (Test-Path $path) {
            return $path
        }
    }
    $cmd = Get-Command iscc -ErrorAction SilentlyContinue
    if ($cmd) {
        return $cmd.Source
    }
    throw "Inno Setup 6 (ISCC.exe) was not found. Install Inno Setup 6 and retry."
}

Write-Host "=== WattPulse Release Builder v$Version ===" -ForegroundColor Cyan

# Ensure no running WattPulse instance locks binaries.
$running = Get-Process WattPulse -ErrorAction SilentlyContinue
if ($running) {
    Write-Host "Stopping running WattPulse process..." -ForegroundColor Yellow
    Stop-Process -Name WattPulse -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 500
}

if (-not $SkipTests) {
    Write-Host "`n[1/4] Running Release build & unit tests..." -ForegroundColor Cyan
    dotnet test $solutionPath -c Release
    if ($LASTEXITCODE -ne 0) { throw "Tests failed." }
}

# Clean output directories
if (Test-Path $distDir) {
    Remove-Item -Recurse -Force $distDir
}
New-Item -ItemType Directory -Force -Path $stagingPortable, $stagingInstalled | Out-Null

# 2. Publish Portable Single-File Self-Contained win-x64 EXE
Write-Host "`n[2/4] Publishing Portable single-file win-x64 executable..." -ForegroundColor Cyan
dotnet publish $projectPath `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:Version=$Version `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $stagingPortable
if ($LASTEXITCODE -ne 0) { throw "Portable publish failed." }

$portableExe = Join-Path $distDir "WattPulse-v$Version-win-x64-portable.exe"
Copy-Item -Force (Join-Path $stagingPortable "WattPulse.exe") $portableExe

# 3. Publish Installed Self-Contained win-x64 folder + Compile Inno Setup Installer
Write-Host "`n[3/4] Publishing self-contained win-x64 files for installer..." -ForegroundColor Cyan
dotnet publish $projectPath `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:Version=$Version `
    -p:PublishSingleFile=false `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $stagingInstalled
if ($LASTEXITCODE -ne 0) { throw "Installer staging publish failed." }

$iscc = Find-InnoSetupCompiler
Write-Host "`n[4/4] Building Windows installer with Inno Setup ($iscc)..." -ForegroundColor Cyan
$innoSucceeded = $false
for ($attempt = 1; $attempt -le 3; $attempt++) {
    & $iscc "/DAppVersion=$Version" "/DPublishDir=$stagingInstalled" "/DOutputDir=$distDir" $issPath
    if ($LASTEXITCODE -eq 0) {
        $innoSucceeded = $true
        break
    }
    Write-Host "Inno Setup attempt $attempt failed (often transient antivirus file lock); retrying in 2s..." -ForegroundColor Yellow
    Start-Sleep -Seconds 2
}
if (-not $innoSucceeded) { throw "Inno Setup compilation failed after 3 attempts." }

$setupExe = Join-Path $distDir "WattPulse-v$Version-win-x64-setup.exe"

# Remove staging folders so dist/ stays clean with release artifacts only
Remove-Item -Recurse -Force (Join-Path $distDir "staging")

# Generate SHA-256 checksums
$checksumFile = Join-Path $distDir "SHA256SUMS.txt"
$hashes = @($portableExe, $setupExe) | ForEach-Object {
    $h = Get-FileHash -Algorithm SHA256 -Path $_
    "$($h.Hash.ToLowerInvariant())  $(Split-Path -Leaf $_)"
}
Set-Content -Path $checksumFile -Value $hashes -Encoding UTF8

Write-Host "`n=== Release artifacts ready ===" -ForegroundColor Green
Get-ChildItem $distDir -File | Select-Object Name, @{Name="SizeMB";Expression={[math]::Round($_.Length / 1MB, 2)}} | Format-Table -AutoSize
Get-Content $checksumFile
