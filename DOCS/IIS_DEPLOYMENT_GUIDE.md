# AryamanBMS IIS Deployment Guide

This guide explains how the automated **2-stage release and IIS deployment** scripts work, why live uploads and server secrets stay protected, and how to run deployments safely on Windows IIS.

---

## 1. Deployment Architecture

```text
Stage 1: scripts\Publish-Release.ps1 (Build & Package)
  ├─ 1. Run scripts\Test-Architecture.ps1 (layer dependency check)
  ├─ 2. dotnet restore AryamanBMS.slnx -r win-x64
  ├─ 3. dotnet publish AryamanBMS.csproj -c Release -r win-x64 --self-contained false
  ├─ 4. Strip protected live paths from staging (App_Data, wwwroot\uploads, appsettings*.json, web.config)
  └─ 5. Write release-info.txt + create AryamanBMS-Release-<timestamp>.zip
          │
          ▼
Stage 2: scripts\Deploy-IIS.ps1 (Run on IIS Server as Administrator)
  ├─ 1. Resolve release (.zip or staging folder) & validate AryamanBMS.dll
  ├─ 2. Back up live IIS folder (including App_Data, uploads, and configs)
  ├─ 3. Stop IIS AppPool (optional) & drop app_offline.htm
  ├─ 4. robocopy /MIR with /XD (App_Data, uploads, documents) & /XF (appsettings*.json, web.config, app_offline.htm)
  └─ 5. Remove app_offline.htm, start AppPool, & run optional HTTP smoke test
```

---

## 2. What Stays Protected (Why Profile Photos & Docs Never Disappear)

`AccountController` stores new profile photos under `App_Data\ProfilePhotos` and falls back to legacy photos under `wwwroot\uploads\profile-photos`. Other modules store confidential employee, company, and financial files under `App_Data` and generated letters under `wwwroot\documents`.

Both scripts protect these paths at **two levels**:

1. **Staging (`Publish-Release.ps1`)** deletes these from the release output before zipping:
   * Directories: `App_Data`, `wwwroot\uploads`
   * Files: `appsettings*.json`, `web.config` *(unless `-IncludeWebConfig` is passed)*
2. **Sync (`Deploy-IIS.ps1`)** runs `robocopy /MIR` with explicit exclusions:
   * Excluded directories (`/XD`): `App_Data`, `uploads`, `documents`, `logs`
   * Excluded files (`/XF`): `appsettings*.json`, `web.config`, `app_offline.htm`

As a result, live uploads, profile photos, production connection strings, and IIS `web.config` settings on the server are **never overwritten or deleted** during a deployment.

---

## 3. Stage 1 — Build & Package (`scripts/Publish-Release.ps1`)

Run from the repository root on your build machine (or on the IIS server if building locally):

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Publish-Release.ps1
```

### Parameters

| Parameter | Default | Purpose |
| --- | --- | --- |
| `-OutputRoot` | `%TEMP%\AryamanBMS-Releases` | Folder where the staging directory and `.zip` archive are created. |
| `-Runtime` | `win-x64` | Target runtime identifier for `dotnet restore` and `dotnet publish`. |
| `-SkipArchitectureCheck` | `$false` | Skips `scripts\Test-Architecture.ps1` (not recommended for production). |
| `-SkipRestore` | `$false` | Skips `dotnet restore` if `win-x64` assets are already restored. |
| `-IncludeWebConfig` | `$false` | Keeps the generated `web.config` in the package (use only for a brand-new IIS site). |

### Output

* Staging folder: `<OutputRoot>\AryamanBMS-Release-yyyyMMdd-HHmmss\` (contains `release-info.txt` with branch and commit hash)
* Release archive: `<OutputRoot>\AryamanBMS-Release-yyyyMMdd-HHmmss.zip`

---

## 4. Stage 2 — Deploy to IIS (`scripts/Deploy-IIS.ps1`)

> **Where to run:** Execute on the **Windows IIS server** in **PowerShell as Administrator** (required to stop/start the IIS Application Pool and write to IIS directories).

If you built on a separate machine, copy `AryamanBMS-Release-*.zip` and `scripts\Deploy-IIS.ps1` to the IIS server first.

### Step A: Dry-Run Preview (Recommended Before First Deploy)

Simulates `robocopy /MIR /L` without modifying any files, stopping IIS, or creating a backup:

```powershell
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass

C:\AryamanBMS\Deploy-IIS.ps1 `
  -ZipPath "C:\AryamanBMS\AryamanBMS-Release-<timestamp>.zip" `
  -TargetPath "C:\AryamanBMS\Publish" `
  -DryRun
```

### Step B: Actual Deployment

```powershell
C:\AryamanBMS\Deploy-IIS.ps1 `
  -ZipPath "C:\AryamanBMS\AryamanBMS-Release-<timestamp>.zip" `
  -TargetPath "C:\AryamanBMS\Publish" `
  -AppPoolName "AryamanBMS_AppPool" `
  -SmokeTestUrl "http://103.159.85.226:8080/localhost/Account/Login"
```

*(If you ran `Publish-Release.ps1` on the same machine, you can omit `-ZipPath` — `Deploy-IIS.ps1` automatically selects the newest `AryamanBMS-Release-*.zip` in `%TEMP%\AryamanBMS-Releases`.)*

### Parameters

| Parameter | Default | Purpose |
| --- | --- | --- |
| `-SourcePath` | *(none)* | Path to an already-extracted staging folder (mutually exclusive with `-ZipPath`). |
| `-ZipPath` | *(auto-latest)* | Path to `AryamanBMS-Release-*.zip`. If omitted, uses latest ZIP in `%TEMP%\AryamanBMS-Releases`. |
| `-TargetPath` | `C:\AryamanBMS\Publish` | Live IIS physical directory (e.g., `D:\CODING\ARYAMAN\AryamanBMS-Main\Publish`). |
| `-AppPoolName` | *(none)* | IIS Application Pool name to stop before sync and start after sync. |
| `-BackupRoot` | `<TargetParent>\Backups` | Directory where timestamped live backups are saved. |
| `-SmokeTestUrl` | *(none)* | Optional URL checked via `Invoke-WebRequest` after bringing the site back online. |
| `-SkipBackup` | `$false` | Skips the pre-deploy live folder backup (not recommended). |
| `-AllowCreateTarget` | `$false` | Allows creating `-TargetPath` if it does not exist yet (for first-time setup). |
| `-DryRun` | `$false` | Previews `robocopy` changes without touching IIS or live files. |

---

## 5. Post-Deploy Verification & Rollback

### Verification Checklist
1. Open the site and verify `/Account/Login` loads.
2. Sign in and check an existing employee profile photo and an uploaded document.
3. Upload and download one test document or verify SignalR notifications.
4. Keep the pre-deploy backup until all checks pass; periodically prune older backup folders to manage disk space.

### Rollback
If a deployment fails or behaves unexpectedly:
1. Stop the IIS Application Pool (`Stop-WebAppPool -Name "AryamanBMS_AppPool"`).
2. Restore the live folder from `<BackupRoot>\AryamanBMS-Backup-yyyyMMdd-HHmmss`.
3. Start the IIS Application Pool (`Start-WebAppPool -Name "AryamanBMS_AppPool"`).

*(Always back up MySQL separately before deploying releases that include database schema changes.)*
