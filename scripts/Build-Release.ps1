[CmdletBinding()]
param([switch]$Clean)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $root 'Image2Pose.sln'
$projectDir = Join-Path $root 'Image2Pose'
$artifactDir = Join-Path $root 'artifacts'

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnet) { throw 'dotnet was not found. Run .\scripts\Install-DotNet10.ps1, then reopen PowerShell.' }
$info = dotnet --list-sdks
if ($LASTEXITCODE -ne 0 -or -not ($info -match '^10\.')) {
    throw ".NET 10 SDK is required. Installed SDKs:`n$info"
}
if ($Clean) {
    dotnet clean $solution -c Release -p:Platform=x64
    if ($LASTEXITCODE -ne 0) { throw 'dotnet clean failed.' }
}
dotnet restore $solution
if ($LASTEXITCODE -ne 0) { throw 'NuGet restore failed.' }
dotnet build $solution -c Release --no-restore -p:Platform=x64
if ($LASTEXITCODE -ne 0) { throw 'Release build failed.' }

$package = Get-ChildItem $projectDir -Recurse -File -Filter 'latest.zip' |
    Where-Object { $_.FullName -match '[\\/]Release[\\/]' } |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $package) { throw 'DalamudPackager did not produce latest.zip. Check the build output and ensure the SDK restore succeeded.' }
$dll = Get-ChildItem $projectDir -Recurse -File -Filter 'Image2Pose.dll' |
    Where-Object { $_.FullName -match '[\\/]Release[\\/]' } | Select-Object -First 1
if (-not $dll) { throw 'Release Image2Pose.dll was not found.' }
if (Test-Path $artifactDir) { Remove-Item $artifactDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $artifactDir | Out-Null
Copy-Item $package.FullName (Join-Path $artifactDir 'Image2Pose-latest.zip')
Copy-Item $dll.FullName (Join-Path $artifactDir 'Image2Pose.dll')
Write-Host 'Build and packaging completed.' -ForegroundColor Green
Get-ChildItem $artifactDir | Select-Object Name, Length | Format-Table
Write-Warning 'Development scaffold only: inference, reconstruction, Brio handoff, and in-game tests are not complete.'
