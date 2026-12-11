# Construit Lanppart Vocal : version portable (publish\ + zip) et installateur (dist\).
# Usage : powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

$version = ([xml](Get-Content LanppartVocal.csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
Write-Host "Lanppart Vocal $version"

if (Test-Path publish) { Remove-Item publish -Recurse -Force }
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
if ($LASTEXITCODE) { throw "dotnet publish a échoué" }
Remove-Item publish\*.xml -ErrorAction SilentlyContinue
Copy-Item distrib\* publish\

New-Item -ItemType Directory -Force dist | Out-Null
Compress-Archive -Path publish\* -DestinationPath "dist\LanppartVocal-$version-portable.zip" -Force

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 introuvable (winget install JRSoftware.InnoSetup)" }
& $iscc /Qp "/DAppVersion=$version" installer\LanppartVocal.iss
if ($LASTEXITCODE) { throw "Inno Setup a échoué" }

Get-ChildItem dist | Format-Table Name, @{n='Mo';e={[math]::Round($_.Length/1MB,1)}}
