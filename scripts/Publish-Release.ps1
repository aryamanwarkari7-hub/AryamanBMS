<#
.SYNOPSIS
    Builds and packages a clean, IIS-ready release for AryamanBMS (Stage 1).

.DESCRIPTION
    1. Runs scripts\Test-Architecture.ps1
    2. Restores AryamanBMS.slnx and publishes AryamanBMS.csproj in Release mode
    3. Strips live-server-protected folders/files (App_Data, wwwroot\uploads,
       appsettings*.json, and web.config by default)
    4. Writes release-info.txt and creates a timestamped .zip archive
#>

[CmdletBinding()]
param(
    [string]$OutputRoot = (Join-Path $env:TEMP "AryamanBMS-Releases"),
    [string]$Runtime = "win-x64",
    [switch]$SkipArchitectureCheck,
    [switch]$SkipRestore,
    [switch]$IncludeWebConfig
)

$ErrorActionPreference = "Stop"

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$solutionPath = Join-Path $repositoryRoot "AryamanBMS.slnx"
$projectPath = Join-Path $repositoryRoot "AryamanBMS\AryamanBMS.csproj"
$archScript = Join-Path $PSScriptRoot "Test-Architecture.ps1"

if (-not (Test-Path -LiteralPath $projectPath)) {
    throw "Project file not found: $projectPath"
}

$timestamp = Get-Date -Format "yyyyMMdd-HHmmss"
$releaseName = "AryamanBMS-Release-$timestamp"
$stagingDir = Join-Path $OutputRoot $releaseName
$zipPath = Join-Path $OutputRoot "$releaseName.zip"

New-Item -ItemType Directory -Path $stagingDir -Force | Out-Null

if (-not $SkipArchitectureCheck) {
    Write-Host "[1/5] Running architecture dependency check..." -ForegroundColor Cyan
    & $archScript
    if ($LASTEXITCODE -ne 0) {
        throw "Architecture dependency check failed."
    }
}
else {
    Write-Host "[1/5] Skipping architecture check." -ForegroundColor Yellow
}

if (-not $SkipRestore) {
    Write-Host "[2/5] Restoring solution ($Runtime)..." -ForegroundColor Cyan
    dotnet restore $solutionPath -r $Runtime
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet restore failed with exit code $LASTEXITCODE."
    }
}
else {
    Write-Host "[2/5] Skipping restore." -ForegroundColor Yellow
}

Write-Host "[3/5] Publishing Release ($Runtime) to staging..." -ForegroundColor Cyan
dotnet publish $projectPath -c Release -r $Runtime --self-contained false --no-restore -o $stagingDir
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

Write-Host "[4/5] Removing protected live-server paths from staging..." -ForegroundColor Cyan
$protectedDirectories = @(
    "App_Data",
    "wwwroot\uploads"
)

foreach ($relDir in $protectedDirectories) {
    $fullDir = Join-Path $stagingDir $relDir
    if (Test-Path -LiteralPath $fullDir) {
        Remove-Item -LiteralPath $fullDir -Recurse -Force
        Write-Host "  Removed directory: $relDir" -ForegroundColor DarkGray
    }
}

$protectedFilePatterns = @(
    "appsettings*.json"
)
if (-not $IncludeWebConfig) {
    $protectedFilePatterns += "web.config"
}

foreach ($pattern in $protectedFilePatterns) {
    Get-ChildItem -Path $stagingDir -Filter $pattern -File -ErrorAction SilentlyContinue | ForEach-Object {
        Remove-Item -LiteralPath $_.FullName -Force
        Write-Host "  Removed file: $($_.Name)" -ForegroundColor DarkGray
    }
}

$gitBranch = ""
$gitCommit = ""
try {
    $gitBranch = (git -C $repositoryRoot rev-parse --abbrev-ref HEAD 2>$null).Trim()
    $gitCommit = (git -C $repositoryRoot rev-parse --short HEAD 2>$null).Trim()
}
catch {
    # Ignore if git metadata is unavailable
}

$manifestLines = @(
    "Release: $releaseName"
    "Created: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')"
    "Runtime: $Runtime"
    "Branch: $gitBranch"
    "Commit: $gitCommit"
)
Set-Content -LiteralPath (Join-Path $stagingDir "release-info.txt") -Value $manifestLines -Encoding UTF8

Write-Host "[5/5] Creating release archive..." -ForegroundColor Cyan
Compress-Archive -Path (Join-Path $stagingDir "*") -DestinationPath $zipPath -Force

$zipSizeMb = [Math]::Round((Get-Item -LiteralPath $zipPath).Length / 1MB, 2)

Write-Host ""
Write-Host "Publish staging completed successfully." -ForegroundColor Green
Write-Host "  Staging folder : $stagingDir"
Write-Host "  Release ZIP    : $zipPath ($zipSizeMb MB)"
Write-Host "  Protected      : App_Data, wwwroot\uploads, appsettings*.json$(if (-not $IncludeWebConfig) { ', web.config' })"
