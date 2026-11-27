# AryamanBMS Publish Statements

Run all commands from the repository root:

```powershell
cd D:\CODING\ARYAMAN\ARYAMAN-BMS\AryamanBMS
```

## 1. Pre-Publish Validation & Release Build

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\Test-Architecture.ps1
dotnet restore .\AryamanBMS.slnx
dotnet build .\AryamanBMS.slnx --no-restore -c Release
```

## 2. Publish Commands (IIS / Windows `win-x64`)

### Publish to `D:\CODING\ARYAMAN\AryamanBMS-Main\Publish`

```powershell
dotnet publish .\AryamanBMS\AryamanBMS.csproj -c Release -r win-x64 --self-contained false -o "D:\CODING\ARYAMAN\AryamanBMS-Main\Publish"
```

### Publish to Repository `.\Publish`

```powershell
dotnet publish .\AryamanBMS\AryamanBMS.csproj -c Release -r win-x64 --self-contained false -o .\Publish
```

### Publish Using MSBuild Profile (`FolderProfile`)

```powershell
dotnet publish .\AryamanBMS\AryamanBMS.csproj -c Release -p:PublishProfile=FolderProfile
```

> Note: `dotnet publish` writes to `AryamanBMS\bin\Release\net8.0\win-x64\publish\` unless `-o <path>` is specified.

## 3. Key Paths

| Item | Path |
| --- | --- |
| Repository root | `D:\CODING\ARYAMAN\ARYAMAN-BMS\AryamanBMS` |
| Solution | `AryamanBMS.slnx` |
| Web project | `AryamanBMS\AryamanBMS.csproj` |
| Architecture guard | `scripts\Test-Architecture.ps1` |
| Release build output | `AryamanBMS\bin\Release\net8.0\` |
| Active publish target | `D:\CODING\ARYAMAN\AryamanBMS-Main\Publish` |
| Publish profiles | `AryamanBMS\Properties\PublishProfiles\` |

## 4. IIS Deployment Checklist

1. Back up the production database and current IIS application folder.
2. Apply any pending database scripts and verify the schema.
3. Ensure production environment variables / IIS secrets are set (`ConnectionStrings__DefaultConnection`, `SeedAdmin__UserName`, `SeedAdmin__Email`, `SeedAdmin__Password`) and do not rely on development values in `appsettings.json`.
4. Publish or copy the updated files to the IIS target directory (`D:\CODING\ARYAMAN\AryamanBMS-Main\Publish`).
5. Recycle/restart the IIS Application Pool.
6. Smoke-test login, roles, attendance, leave, calendar, salary, projects, documents, and SignalR notifications.
