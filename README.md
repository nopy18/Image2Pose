# Image2Pose — Dalamud plugin starter (v0.1.0)

An offline-first FFXIV Dalamud plugin scaffold for turning a reference image into a Brio-compatible character pose.

Repository: https://github.com/nopy18/Image2Pose

## Current status

**This is not yet a working image-to-pose converter.** This is the initial plugin shell and local image-validation layer. The pose inference model, 2D-to-3D skeleton fitting, finger pose estimation, Brio bridge, and `.pose` serialization are not implemented. The UI reports this honestly and will not claim an image was converted.

## Design requirements

- One Dalamud plugin; no Python, Blender, OpenPose, or separate user-installed desktop application.
- Local processing only; reference images must not be uploaded.
- Full-body target: head, spine, clavicles, arms, wrists, fingers, hips, legs, feet, and actor orientation.
- Use a supported Brio API if available; otherwise generate a validated `.pose` file for Brio's importer. Never write game memory directly.
- Bundle the inference runtime and model with the plugin release, subject to redistribution licences.

## Build

Requires Windows x64, the .NET 10 SDK, Dalamud API 15 development environment, and Dalamud.NET.Sdk.

```powershell
.\scripts\Install-DotNet10.ps1
.\scripts\Build-Release.ps1
```

This repository contains source code, not an installable plugin release. It has not yet been compiled or tested in-game.

## Planned milestones

1. Bundle a redistributable ONNX pose model and ONNX Runtime for local CPU inference.
2. Reconstruct a 3D humanoid pose, exposing confidence and occlusion warnings. A single image cannot uniquely determine hidden-side depth.
3. Map estimated joints to FFXIV skeleton bones with proportion normalization and joint limits.
4. Verify Brio's supported API or `.pose` schema and implement a safe handoff.
5. Bundle licensed model/runtime assets and test on a clean Dalamud installation.

## Project layout

- `Image2Pose/Plugin.cs` — Dalamud entry point and `/image2pose` command.
- `Image2Pose/Windows/MainWindow.cs` — ImGui UI.
- `Image2Pose/Pose/PoseLandmark.cs` — normalized landmark data model.
- `Image2Pose/Pose/ImagePosePipeline.cs` — local image decode/validation boundary; inference TODO.

## Compatibility

Targets Dalamud API 15 / .NET 10. Verify against the Dalamud SDK version installed by the target user's launcher at build time.

## References

- https://dalamud.dev/plugin-development/getting-started/
- https://dalamud.dev/versions/v15/
- https://github.com/Etheirys/Brio
