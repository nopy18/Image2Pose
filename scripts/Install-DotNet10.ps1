[CmdletBinding()]
param([switch]$UserOnly)
$ErrorActionPreference = 'Stop'

Write-Host 'Installing the .NET 10 SDK (required to build Image2Pose)...' -ForegroundColor Cyan
if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
    throw 'winget was not found. Install/update App Installer, or use https://dotnet.microsoft.com/download/dotnet/10.0 and install the Windows x64 SDK.'
}
if ($UserOnly) {
    Write-Warning 'WinGet may request administrator approval for a machine-wide installation. For a per-user installation, use the official binary archive linked in the README.'
}
winget install --id Microsoft.DotNet.SDK.10 --exact --accept-package-agreements --accept-source-agreements
if ($LASTEXITCODE -ne 0) {
    throw "WinGet installation failed with exit code $LASTEXITCODE. Install the .NET 10 SDK manually from https://dotnet.microsoft.com/download/dotnet/10.0."
}
Write-Host 'Close and reopen PowerShell, then run: dotnet --info' -ForegroundColor Green
