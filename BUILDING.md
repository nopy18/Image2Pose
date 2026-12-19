# Building and testing Image2Pose

## Requirements for contributors

- Windows 10/11 x64 and .NET 10 SDK
- Internet access for NuGet restore and the first model download
- Dalamud API 15-compatible development libraries
- Brio API v2 in GPose for live integration testing

The SDK is pinned through `global.json` and `Dalamud.NET.Sdk/15.0.0`. End users do not need a separate SDK or Python installation.

## Real-image smoke tests

```powershell
.\scripts\Install-DotNet10.ps1
.\scripts\Test-Pose.ps1
```

The test script downloads SHA-256-pinned public fixtures: a MediaPipe full-body photo, a DWPose example showing an open hand, and Brio's own T-pose JSON. These fixtures are fetched into a temporary directory and are not redistributed in the plugin. The test runner uses the same C# source as the plugin and automatically downloads/verifies the DWPose model if not cached.

To test another reference using the smoke runner:

```powershell
dotnet run --project tests/PoseSmoke/PoseSmoke.csproj -- "C:\path\reference.jpg" "$env:TEMP\Image2Pose-test"
```

The runner writes `landmarks.json` and `preview.rgba` in the supplied config directory and outputs group counts. Add a compatible Brio actor pose file as the third argument to also test model-space retargeting. It checks coverage suitable for the smoke references; a successful run is not a general accuracy benchmark.

## Build Release

```powershell
.\scripts\Build-Release.ps1
```

The script restores/builds the solution and collects the DalamudPackager `latest.zip` and DLL into `artifacts/`. CI runs both the Windows build and real-image/JSON smoke checks before uploading the package.

## Before broader release: GPose acceptance test

1. Extract the plugin package and load the DLL in a clean API 15-compatible Dalamud installation.
2. Enable Brio, enter GPose and analyze a single-person full-body reference with clearly visible fingers. Confirm overlays and mirror mode align with the image.
3. Select a frozen neutral humanoid actor. Generate and export a pose; verify the actor is unchanged before applying.
4. Apply with explicit confirmation. Check body orientation, wrist/foot rotation, finger bones, proportions and any race-specific issues. Ensure omitted facial/expression and equipment bones are not individually overwritten.
5. Verify restore via Brio and the saved backup. Repeat with low-quality images, hidden hands, and a non-humanoid actor (expected rejection).
6. Test offline after the cached model is present. Verify that missing/corrupt model files trigger the automatic checksum-verified download.

## Limits

The produced transforms are a 2.5D approximation from 2D projections, not true depth recovery. The development build has not been tested in a running FFXIV process. CI builds and offline fixture tests do not establish GPose runtime compatibility.
