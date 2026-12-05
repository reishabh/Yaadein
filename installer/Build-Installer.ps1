[CmdletBinding()]
param(
    [string]$Version = "1.0.0",
    [ValidateSet("win-x64")]
    [string]$Runtime = "win-x64",
    [switch]$InstallInnoSetup
)

$ErrorActionPreference = "Stop"
$projectRoot = Split-Path -Parent $PSScriptRoot
$projectFile = Join-Path $projectRoot "Yaadein.csproj"
$publishDir = Join-Path $projectRoot "artifacts\publish\$Runtime"
$outputDir = Join-Path $projectRoot "artifacts\installer"
$scriptFile = Join-Path $PSScriptRoot "Yaadein.iss"

function Find-InnoCompiler {
    $compilerCommand = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
    if ($compilerCommand) { return $compilerCommand.Source }

    $candidates = [System.Collections.Generic.List[string]]::new()
    if ($env:INNO_SETUP_HOME) { $candidates.Add((Join-Path $env:INNO_SETUP_HOME "ISCC.exe")) }
    if (${env:ProgramFiles(x86)}) { $candidates.Add((Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe")) }
    if ($env:ProgramFiles) { $candidates.Add((Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe")) }
    if ($env:LOCALAPPDATA) { $candidates.Add((Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe")) }

    $uninstallKeys = @(
        "HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*",
        "HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*",
        "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*"
    )
    $installLocations = Get-ItemProperty $uninstallKeys -ErrorAction SilentlyContinue |
        Where-Object { $_.DisplayName -like "*Inno Setup*" -and $_.InstallLocation } |
        Select-Object -ExpandProperty InstallLocation
    foreach ($location in $installLocations) { $candidates.Add((Join-Path $location "ISCC.exe")) }

    return $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}

$compiler = Find-InnoCompiler
if (-not $compiler) {
    $winget = Get-Command "winget.exe" -ErrorAction SilentlyContinue
    if ($InstallInnoSetup -and $winget) {
        Write-Host "Installing Inno Setup 6 with winget..."
        & $winget.Source install --id JRSoftware.InnoSetup --exact --force --accept-source-agreements --accept-package-agreements
        if ($LASTEXITCODE -ne 0) { throw "Inno Setup installation failed with exit code $LASTEXITCODE." }
        $compiler = Find-InnoCompiler
    }
}

if (-not $compiler) {
    if (Get-Command "winget.exe" -ErrorAction SilentlyContinue) {
        throw "Inno Setup's compiler (ISCC.exe) was not found. Run .\installer\Build-Installer.ps1 -InstallInnoSetup, or install Inno Setup 6 from https://jrsoftware.org/isinfo.php."
    }
    throw "Inno Setup's compiler (ISCC.exe) was not found and winget is unavailable. Install Inno Setup 6 from https://jrsoftware.org/isinfo.php, then run this script again."
}

New-Item -ItemType Directory -Path $publishDir -Force | Out-Null
New-Item -ItemType Directory -Path $outputDir -Force | Out-Null

Write-Host "Publishing Yaadein as a self-contained $Runtime application..."
& dotnet publish $projectFile --configuration Release --runtime $Runtime --self-contained true `
    -p:Version=$Version -p:PublishSingleFile=false -p:IncludeNativeLibrariesForSelfExtract=true -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE." }

Write-Host "Building the Yaadein setup executable..."
& $compiler "/DAppVersion=$Version" "/DPublishDir=$publishDir" "/DOutputDir=$outputDir" $scriptFile
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed with exit code $LASTEXITCODE." }

$installer = Join-Path $outputDir "Yaadein-Setup-$Version.exe"
Write-Host "Installer created: $installer"
