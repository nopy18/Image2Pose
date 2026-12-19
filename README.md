# Image2Pose — offline-first Dalamud plugin

Image2Pose analyses a local reference image and is being built to transfer the resulting pose to a Brio actor.

## Current implementation

- **Local inference:** MoveNet SinglePose Lightning runs through ONNX Runtime on the user's PC.
- **Model handling:** the first analysis downloads a quantized ONNX model into the plugin's config folder and verifies its SHA-256 hash. The cached model is then used offline.
- **Current landmarks:** 17 COCO body landmarks (head, shoulders, elbows, wrists, hips, knees and ankles).
- **Brio connection:** checks Brio IPC API v2, lists Brio actors, and includes a guarded JSON pose-import call.
- **Debug export:** detected landmarks can be exported to `last-landmarks.json` in the plugin config directory.

The model is MoveNet SinglePose Lightning, an Apache-2.0 ONNX export. It estimates 2D body keypoints; it does **not** estimate finger joints or a complete 3D skeleton. Model source and checksum are pinned in `ImagePosePipeline.cs`.

## Still to implement

1. Upgrade the recognizer to a whole-body model (133 landmarks including hands, fingers, face and feet). RTMW is the current candidate; it needs a person detector/crop stage and its ONNX preprocessing/output decoder.
2. Reconstruct a plausible 3D skeleton from 2D landmarks, with confidence-aware handling of occluded joints. A single photo cannot uniquely reveal hidden-side depth.
3. Fit the result to FFXIV/Brio bone names and local bone rotations, preserving the target actor's proportions and avoiding invalid transforms.
4. Enable the Apply-to-Brio action only after the generated pose JSON has been validated against Brio's current pose schema.
5. Test the full flow in GPose on a clean Windows x64 installation.

Image2Pose uses Brio's documented IPC rather than writing game memory or calling private internals. Applying a generated pose is not enabled yet.

## Build

Requires Windows x64, .NET 10 SDK, Dalamud API 15 development environment, and Dalamud.NET.Sdk.

```powershell
.\scripts\Install-DotNet10.ps1
.\scripts\Build-Release.ps1
```

## Privacy and model download

Reference images are decoded and processed locally; they are not uploaded. The only network request is the initial download of the ONNX model from Hugging Face. The download is SHA-256 checked and cached locally for later offline use.

## References

- Brio repository and IPC API: https://github.com/Etheirys/Brio
- Brio IPC v2 API source: https://github.com/Etheirys/Brio/blob/main/BrioAPI_V2.cs
- MoveNet ONNX model: https://huggingface.co/Xenova/movenet-singlepose-lightning
- MoveNet model card: https://storage.googleapis.com/movenet/MoveNet.SinglePose%20Model%20Card.pdf
- ONNX Runtime: https://www.nuget.org/packages/Microsoft.ML.OnnxRuntime
