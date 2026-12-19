# Building Image2Pose on Windows

## Requirements

- Windows 10/11 x64
- .NET 10 SDK (not just the runtime)
- Internet access for the first NuGet restore
- Dalamud API 15-compatible game/Dalamud installation for in-game testing

The project pins .NET 10 through `global.json` and uses `Dalamud.NET.Sdk/15.0.0`. The Dalamud SDK includes the API-matched DalamudPackager; do not add a second separately-versioned packager reference.

## Install the SDK

Run from PowerShell in the repository folder:

```powershell
.\scripts\Install-DotNet10.ps1
```

If WinGet is unavailable, install the Windows x64 SDK from https://dotnet.microsoft.com/download/dotnet/10.0. Close and reopen PowerShell, then verify with `dotnet --info`.

## Build Release

```powershell
.\scripts\Build-Release.ps1
```

The script restores and builds the solution, then collects the DalamudPackager `latest.zip` and DLL into `artifacts/`. The build has not yet been verified on a Windows runner.

## Before a public/testing release

1. Confirm the package contains `Image2Pose.dll`, generated manifest, and all required managed dependencies/assets.
2. Test installation and loading on a clean Dalamud API 15 setup.
3. Verify model/runtime redistribution licences before bundling inference assets.
4. Do not advertise the current build as image-to-pose functional: inference, 3D reconstruction, and Brio handoff remain TODOs.

GitHub Actions workflow `.github/workflows/build.yml` restores and builds on Windows and uploads a CI artifact. It does not publish a Dalamud repository feed or claim in-game testing succeeded.
