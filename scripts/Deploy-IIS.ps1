<#
.SYNOPSIS
    Safely deploys a staged AryamanBMS release to a Windows IIS folder (Stage 2).

.DESCRIPTION
    1. Resolves the release source (staging folder, .zip archive, or latest ZIP in %TEMP%\AryamanBMS-Releases)
    2. Backs up the live IIS folder (including App_Data, uploads, and configs)
    3. Stops the IIS AppPool (if -AppPoolName is provided) and places app_offline.htm
    4. Mirrors application files with robocopy while excluding:
       - Directories: App_Data, uploads, documents
       - Files: appsettings*.json, web.config, app_offline.htm
    5. Removes app_offline.htm, starts the AppPool, and optionally smoke-tests a URL

.EXAMPLE
    .\scripts\Deploy-IIS.ps1 -TargetPath "C:\AryamanBMS\Publish" -AppPoolName "AryamanBMS" -DryRun
#>

[CmdletBinding()]
param(
    [string]$SourcePath,
    [string]$ZipPath,
    [string]$TargetPath = "C:\AryamanBMS\Publish",
    [string]$AppPoolName,
    [string]$BackupRoot,
    [string]$SmokeTestUrl,
    [switch]$SkipBackup,
    [switch]$AllowCreateTarget,
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"

$robocopyExe = Join-Path $env:SystemRoot "System32\robocopy.exe"
if (-not (Test-Path -LiteralPath $robocopyExe)) {
    $robocopyExe = "robocopy"
}

$tempExtractDir = $null
$appOfflinePath = Join-Path $TargetPath "app_offline.htm"
$stoppedAppPool = $false
$hasWebAdmin = $false

function Wait-AppPoolState {
    param(
        [string]$Name,
        [string]$DesiredState,
        [int]$TimeoutSeconds = 20
    )

    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $state = (Get-WebAppPoolState -Name $Name).Value
        if ($state -eq $DesiredState) {
            return
        }
        Start-Sleep -Milliseconds 500
    }
    throw "Timed out waiting for AppPool '$Name' to reach '$DesiredState'."
}

try {
    Write-Host "[1/5] Resolving release source and target..." -ForegroundColor Cyan

    if (-not [string]::IsNullOrWhiteSpace($SourcePath) -and -not [string]::IsNullOrWhiteSpace($ZipPath)) {
        throw "Specify either -SourcePath or -ZipPath, not both."
    }

    if ([string]::IsNullOrWhiteSpace($SourcePath) -and [string]::IsNullOrWhiteSpace($ZipPath)) {
        $defaultReleaseDir = Join-Path $env:TEMP "AryamanBMS-Releases"
        $latestZip = Get-ChildItem -Path $defaultReleaseDir -Filter "AryamanBMS-Release-*.zip" -File -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending |
            Select-Object -First 1

        if (-not $latestZip) {
            throw "No -SourcePath or -ZipPath was provided, and no AryamanBMS-Release-*.zip was found in $defaultReleaseDir."
        }
        $ZipPath = $latestZip.FullName
        Write-Host "  Using latest release ZIP: $ZipPath" -ForegroundColor DarkGray
    }

    if (-not [string]::IsNullOrWhiteSpace($ZipPath)) {
        if (-not (Test-Path -LiteralPath $ZipPath)) {
            throw "Release ZIP not found: $ZipPath"
        }
        $tempExtractDir = Join-Path $env:TEMP ("AryamanBMS-Deploy-" + (Get-Date -Format "yyyyMMdd-HHmmss"))
        Expand-Archive -LiteralPath $ZipPath -DestinationPath $tempExtractDir -Force
        $SourcePath = $tempExtractDir
    }

    if (-not (Test-Path -LiteralPath $SourcePath)) {
        throw "Source staging folder not found: $SourcePath"
    }

    $dllCheck = Join-Path $SourcePath "AryamanBMS.dll"
    if (-not (Test-Path -LiteralPath $dllCheck)) {
        throw "Invalid release folder ($SourcePath): AryamanBMS.dll not found."
    }

    if (-not (Test-Path -LiteralPath $TargetPath)) {
        if ($AllowCreateTarget -and -not $DryRun) {
            New-Item -ItemType Directory -Path $TargetPath -Force | Out-Null
            Write-Host "  Created target directory: $TargetPath" -ForegroundColor Yellow
        }
        else {
            throw "Target IIS folder not found: $TargetPath (pass -AllowCreateTarget for a fresh deploy)."
        }
    }

    if ([string]::IsNullOrWhiteSpace($BackupRoot)) {
        $BackupRoot = Join-Path (Split-Path -Parent $TargetPath) "Backups"
    }

    # [2/5] Backup live IIS folder (including App_Data, uploads, and configs)
    if ($SkipBackup -or $DryRun) {
        Write-Host "[2/5] Skipping backup$(if ($DryRun) { ' (DryRun)' })." -ForegroundColor Yellow
    }
    else {
        Write-Host "[2/5] Backing up live IIS folder..." -ForegroundColor Cyan
        New-Item -ItemType Directory -Path $BackupRoot -Force | Out-Null
        $backupDir = Join-Path $BackupRoot ("AryamanBMS-Backup-" + (Get-Date -Format "yyyyMMdd-HHmmss"))
        $backupLog = Join-Path $BackupRoot "last-backup-robocopy.log"

        & $robocopyExe $TargetPath $backupDir /E /R:2 /W:2 /NP /NDL /NFL /LOG:$backupLog | Out-Null
        if ($LASTEXITCODE -ge 8) {
            throw "Backup failed (robocopy exit code $LASTEXITCODE). Check $backupLog."
        }
        Write-Host "  Backup saved: $backupDir" -ForegroundColor Green
    }

    # [3/5] Stop AppPool & put app offline
    if ($DryRun) {
        Write-Host "[3/5] Skipping AppPool stop / app_offline.htm (DryRun)." -ForegroundColor Yellow
    }
    else {
        Write-Host "[3/5] Taking site offline..." -ForegroundColor Cyan
        if (-not [string]::IsNullOrWhiteSpace($AppPoolName)) {
            Import-Module WebAdministration -ErrorAction SilentlyContinue
            $hasWebAdmin = $null -ne (Get-Module WebAdministration)

            if ($hasWebAdmin) {
                $poolState = (Get-WebAppPoolState -Name $AppPoolName).Value
                if ($poolState -ne "Stopped") {
                    Stop-WebAppPool -Name $AppPoolName
                    Wait-AppPoolState -Name $AppPoolName -DesiredState "Stopped"
                    $stoppedAppPool = $true
                    Write-Host "  Stopped AppPool: $AppPoolName" -ForegroundColor DarkGray
                }
            }
            else {
                Write-Host "  WebAdministration module not available; relying on app_offline.htm." -ForegroundColor Yellow
            }
        }

        $offlineHtml = "<!doctype html><html><body style='font-family:sans-serif;padding:40px;'><h2>Updating AryamanBMS</h2><p>Deployment in progress. Please refresh in a few seconds.</p></body></html>"
        Set-Content -LiteralPath $appOfflinePath -Value $offlineHtml -Encoding UTF8
        Start-Sleep -Seconds 2
    }

    # [4/5] Sync release files while preserving live App_Data, uploads, documents, and configs
    Write-Host "[4/5] Syncing release files to $TargetPath..." -ForegroundColor Cyan
    $robocopyArgs = @(
        $SourcePath,
        $TargetPath,
        "/MIR",
        "/R:3",
        "/W:2",
        "/NP",
        "/NDL",
        "/XD", "App_Data", "uploads", "documents", "logs",
        "/XF", "appsettings*.json", "web.config", "app_offline.htm"
    )
    if ($DryRun) {
        $robocopyArgs += "/L"
        Write-Host "  (DryRun preview - no files will be modified)" -ForegroundColor Yellow
    }

    & $robocopyExe @robocopyArgs
    if ($LASTEXITCODE -ge 8) {
        throw "File sync failed (robocopy exit code $LASTEXITCODE). Live backup is preserved."
    }

    # [5/5] Bring site back online & optional smoke test
    if ($DryRun) {
        Write-Host "[5/5] DryRun complete. No changes were made." -ForegroundColor Green
    }
    else {
        Write-Host "[5/5] Bringing site back online..." -ForegroundColor Cyan
        if (Test-Path -LiteralPath $appOfflinePath) {
            Remove-Item -LiteralPath $appOfflinePath -Force
        }

        if ($stoppedAppPool -and $hasWebAdmin) {
            Start-WebAppPool -Name $AppPoolName
            Wait-AppPoolState -Name $AppPoolName -DesiredState "Started"
            $stoppedAppPool = $false
            Write-Host "  Started AppPool: $AppPoolName" -ForegroundColor DarkGray
        }

        if (-not [string]::IsNullOrWhiteSpace($SmokeTestUrl)) {
            Write-Host "  Smoke-testing $SmokeTestUrl..." -ForegroundColor Cyan
            $response = Invoke-WebRequest -Uri $SmokeTestUrl -UseBasicParsing -TimeoutSec 20
            Write-Host "  Smoke test HTTP $($response.StatusCode)" -ForegroundColor Green
        }

        Write-Host ""
        Write-Host "IIS deployment completed successfully." -ForegroundColor Green
        Write-Host "  Target: $TargetPath"
    }
}
catch {
    Write-Host ""
    Write-Host "Deployment failed: $($_.Exception.Message)" -ForegroundColor Red
    if ($stoppedAppPool -and $hasWebAdmin -and -not $DryRun) {
        Write-Host "  Note: AppPool '$AppPoolName' remains stopped. Review error/backup before starting." -ForegroundColor Yellow
    }
    exit 1
}
finally {
    if ($tempExtractDir -and (Test-Path -LiteralPath $tempExtractDir)) {
        Remove-Item -LiteralPath $tempExtractDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
