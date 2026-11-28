param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$Run,
    [switch]$Package
)

$ErrorActionPreference = "Stop"

$outDir = Join-Path $PSScriptRoot "RaDrive.WinUI\bin\x64\$Configuration\net8.0-windows10.0.19041.0\win-x64"
$publishDir = Join-Path $outDir "publish"
$exe = if ($Package) { Join-Path $publishDir "RaDrive.exe" } else { Join-Path $outDir "RaDrive.exe" }

$running = Get-Process -Name "RaDrive" -ErrorAction SilentlyContinue
if ($running) {
    $running | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 400
}

$proj = Join-Path $PSScriptRoot "RaDrive.WinUI\RaDrive.csproj"
if ($Package) {
    dotnet publish $proj -c $Configuration -r win-x64 --self-contained true -p:Platform=x64 -p:WindowsAppSDKSelfContained=true
} else {
    dotnet build $proj -c $Configuration -p:Platform=x64
}
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Host "Build succeeded -> $exe" -ForegroundColor Green

if ($Package) {
    if ($Configuration -ne "Release") {
        throw "Packaging requires -Configuration Release."
    }

    $isccCandidates = @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
        "C:\Program Files\Inno Setup 6\ISCC.exe"
    )
    $iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) {
        $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
        if ($cmd) { $iscc = $cmd.Source }
    }
    if (-not $iscc) {
        throw "Inno Setup 6 (ISCC.exe) was not found. Install it with: winget install JRSoftware.InnoSetup"
    }

    $propsContent = Get-Content (Join-Path $PSScriptRoot "Directory.Build.props") -Raw
    if ($propsContent -match '<Version>([^<]+)</Version>') {
        $version = $Matches[1].Trim()
    } else {
        throw "Could not determine <Version> from Directory.Build.props."
    }

    $distDir = Join-Path $PSScriptRoot "dist"
    New-Item -ItemType Directory -Force -Path $distDir | Out-Null

    $iss = Join-Path $PSScriptRoot "installer\RaDrive.iss"
    & $iscc "/DMyAppVersion=$version" $iss
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }

    $setupExe = Join-Path $distDir "RaDrive-Setup-$version-x64.exe"
    $portableZip = Join-Path $distDir "RaDrive-Portable-$version-x64.zip"
    if (Test-Path $portableZip) { Remove-Item -Force $portableZip }

    $stageDir = Join-Path $distDir "portable-stage"
    if (Test-Path $stageDir) { Remove-Item -Recurse -Force $stageDir }
    New-Item -ItemType Directory -Force -Path $stageDir | Out-Null
    Copy-Item -Path "$publishDir\*" -Destination $stageDir -Recurse -Force
    $engineSrc = Join-Path $PSScriptRoot "RaDrive.WinUI\engine"
    if (Test-Path $engineSrc) {
        New-Item -ItemType Directory -Force -Path (Join-Path $stageDir "engine") | Out-Null
        Copy-Item -Path "$engineSrc\*" -Destination (Join-Path $stageDir "engine") -Force
    }
    Copy-Item -Path (Join-Path $PSScriptRoot "README.md") -Destination $stageDir -Force
    Copy-Item -Path (Join-Path $PSScriptRoot "LICENSE") -Destination $stageDir -Force

    Compress-Archive -Path "$stageDir\*" -DestinationPath $portableZip -CompressionLevel Optimal
    Remove-Item -Recurse -Force $stageDir

    $hash = (Get-FileHash -Path $setupExe -Algorithm SHA256).Hash
    $zipHash = (Get-FileHash -Path $portableZip -Algorithm SHA256).Hash
    $shaFile = Join-Path $distDir "SHA256SUMS.txt"
    @(
        "$hash  RaDrive-Setup-$version-x64.exe"
        "$zipHash  RaDrive-Portable-$version-x64.zip"
    ) | Set-Content -Path $shaFile -Encoding ascii

    Write-Host "Installer built -> $setupExe" -ForegroundColor Green
    Write-Host "Portable zip   -> $portableZip" -ForegroundColor Green
    Write-Host "Setup SHA256:    $hash" -ForegroundColor Cyan
    Write-Host "Portable SHA256: $zipHash" -ForegroundColor Cyan
}

if ($Run) {
    Start-Process -FilePath $exe
}
