param(
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version = "1.2.0",
    [switch]$SkipTests,
    [switch]$Offline
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot "src\WattPulse\WattPulse.csproj"
$solutionPath = Join-Path $repoRoot "WattPulse.sln"
$issPath = Join-Path $repoRoot "installer\WattPulse.iss"
$distDir = Join-Path $repoRoot "dist"

function Find-InnoSetupCompiler {
    foreach ($path in @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "$env:USERPROFILE\AppData\Local\Programs\Inno Setup 6\ISCC.exe",
        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
        "C:\Program Files\Inno Setup 6\ISCC.exe"
    )) {
        if (Test-Path -LiteralPath $path) { return $path }
    }
    $command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }
    throw "Inno Setup 6 (ISCC.exe) was not found."
}

$iscc = Find-InnoSetupCompiler
$buildOptions = @("-c", "Release", "--disable-build-servers", "-m:1")
if ($Offline) {
    $cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$env:USERPROFILE\.nuget\packages" }
    $buildOptions += @("-p:RestoreSources=$cache", "-p:NuGetAudit=false")
}
if (-not $SkipTests) {
    dotnet test $solutionPath @buildOptions
    if ($LASTEXITCODE -ne 0) { throw "Tests failed." }
}

# Build both packages in a new, private subdirectory. Keep existing releases and
# any portable config.json in dist intact, including on a compiler failure.
[void][IO.Directory]::CreateDirectory($distDir)
$distDir = (Resolve-Path -LiteralPath $distDir).Path
$name = ".stage-" + [guid]::NewGuid().ToString("N")
$stage = (New-Item -Path (Join-Path $distDir $name) -ItemType Directory).FullName
$portable = Join-Path $stage "portable"
$installed = Join-Path $stage "installed"
$prefix = "WattPulse-v$Version-win-x64"
$publish = $buildOptions + @("-r", "win-x64", "--self-contained", "true",
    "-p:Version=$Version", "-p:DebugType=None", "-p:DebugSymbols=false")
try {
    dotnet publish $projectPath @publish -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $portable
    if ($LASTEXITCODE -ne 0) { throw "Portable publish failed." }
    Copy-Item -LiteralPath (Join-Path $portable "WattPulse.exe") -Destination (Join-Path $stage "$prefix-portable.exe")

    dotnet publish $projectPath @publish -p:PublishSingleFile=false -o $installed
    if ($LASTEXITCODE -ne 0) { throw "Installed publish failed." }
    Set-Content -LiteralPath (Join-Path $installed "WattPulse.installed") -Value $Version -Encoding Ascii
    $innoSucceeded = $false
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        & $iscc /Qp "/DAppVersion=$Version" "/DPublishDir=$installed" "/DOutputDir=$stage" $issPath
        if ($LASTEXITCODE -eq 0) {
            $innoSucceeded = $true
            break
        }
        Write-Warning "Inno Setup attempt $attempt failed (often transient antivirus lock); retrying in 2s..."
        Start-Sleep -Seconds 2
    }
    if (-not $innoSucceeded) { throw "Inno Setup compilation failed after 3 attempts." }

    $artifacts = @("$prefix-portable.exe", "$prefix-setup.exe")
    $sums = foreach ($item in $artifacts) {
        $fullPath = Join-Path $stage $item
        $info = Get-Item -LiteralPath $fullPath
        if ($info.Length -lt 1MB -or $info.VersionInfo.FileVersion -notlike "$Version.*") {
            throw "Unexpected file version or size for $item"
        }
        $hash = Get-FileHash -LiteralPath $fullPath -Algorithm SHA256
        "$($hash.Hash.ToLowerInvariant())  $item"
    }
    foreach ($item in $artifacts) {
        Copy-Item -LiteralPath (Join-Path $stage $item) -Destination (Join-Path $distDir $item) -Force
    }
    Set-Content -LiteralPath (Join-Path $distDir "SHA256SUMS.txt") -Value $sums -Encoding Ascii
    Write-Output $sums
}
finally {
    $target = (Resolve-Path -LiteralPath $stage).Path
    if ((Split-Path -Parent $target) -ne $distDir -or (Split-Path -Leaf $target) -ne $name -or
        ((Get-Item -LiteralPath $target -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected staging directory. Cleanup aborted."
    }
    Remove-Item -LiteralPath $target -Recurse -Force
}
