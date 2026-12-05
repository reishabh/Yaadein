# Yaadein installer

This folder contains the Windows installer project. The build produces a self-contained x64 application and wraps it in a Windows setup wizard. Users do not need to install the .NET runtime separately.

## Build the setup executable

1. Install the .NET 8 SDK.
2. Open PowerShell in the repository root and run:

   ```powershell
   .\installer\Build-Installer.ps1 -InstallInnoSetup
   ```

If Inno Setup 6 is missing, the script installs it using `winget`. You can also install Inno Setup manually from https://jrsoftware.org/isinfo.php and run the script without `-InstallInnoSetup`. The output is `artifacts\installer\Yaadein-Setup-1.0.0.exe`. The wizard installs Yaadein under Program Files, creates a Start Menu shortcut, and offers an optional desktop shortcut. To change the version, pass `-Version`, for example `-Version 1.0.1`.

`Build-Installer.ps1` invokes `dotnet publish` with `--self-contained true`, then compiles `Yaadein.iss` with Inno Setup's `ISCC.exe`.
