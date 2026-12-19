# Image2Pose — offline-first Dalamud plugin

Image2Pose analyses a local reference image, visualizes whole-body landmarks, and generates an experimental pose for a humanoid Brio actor in GPose.

## v0.2.3 hand gestures and upper-body poses

The hand fit uses the wrist and knuckle line to orient the palm. It fits extended fingers independently of the actor's starting curl, estimates bent fingers from their visible reach and fits the thumb separately. The upper spine follows the slope of the shoulders.

- For a waist-up photo, enable **Upper body only (keep hips and legs)**. This also happens automatically if either hip is missing. Keep both shoulders visible.
- **Zoom into both hands** shows the joints accepted for each hand. A scattered set of points, a mismatched wrist or fewer than three non-thumb knuckles shows **Hand not tracked**. That hand is skipped during pose fitting.
- Turn on **Adjust landmarks** to see raw detections above the threshold and drag a point on the main image or hand close-up. Release to update it. **Reset adjustments** returns to the original detections. Adjusting a point preserves its score and clears any generated pose. Re-analyzing the image discards adjustments.
- Generate a fresh pose after edits. **Export landmarks JSON** includes the current point coordinates. A single photo leaves palm depth and hidden fingers ambiguous, so check the fit in GPose.

## Opening Image2Pose

Choose **Import image...** to browse for a local PNG, JPG, JPEG or BMP. Selecting a file starts analysis automatically, even outside GPose. Cancelling keeps your current image and overlay. You can also paste a path and click **Analyse image**.

Open or focus the plugin with `/image2pose` before or during GPose. It stays visible in GPose when the normal HUD is hidden. Close it with the window's X or `/image2pose close` for screenshots. Outside GPose the usual HUD behavior applies.

**Check Brio connection** at the top of the window shows a numbered, timestamped result and sends a Dalamud notification on every click. It checks the API version outside GPose and also looks for actors inside GPose. If Brio is still loading actors, Image2Pose retries once per second for up to five seconds. You can click again at any time. Leaving GPose clears actor selection, the generated pose and in-memory undo state. The reference image and on-disk backup remain available.

## Features

- **Whole-body local inference:** DWPose (COCO-WholeBody, 133 points: 17 body, 6 feet, 68 face, 21 per hand) via bundled ONNX Runtime. A two-pass single-person crop refinement improves framing.
- **Model:** the first analysis downloads the pinned 134 MB Apache-2.0 ONNX model, verifies SHA-256, and caches it under the plugin's config directory. Images never leave the PC. Subsequent analyses run offline.
- **Landmark overlay:** the exact decoded source pixels are displayed with body/foot and left/right hand connections, optional face points, adjustable score threshold, hand close-ups, and joint-name/score tooltips. Mirroring applies to the model input and displayed pixels consistently.
- **Brio fitting:** the plugin reads the selected actor's Brio API v2 or v3 pose JSON, derives normalized model-space quaternion rotations for pelvis, spine, neck/head, arm, leg, wrist/foot and individual finger bones, and retains target segment lengths and scale. Only supported mapped bones are included in the generated .pose data. A preview/export, explicit apply confirmation, changed-baseline check and pre-apply backup are provided.
- **Scope:** single-person, 2.5D fitting from visible 2D landmark directions, not a true 3D pose reconstruction. Unobservable depth and axial twist are approximately retained from the selected actor; face points are visualized, not mapped into individual facial expression bones. Low-score joints, coincident points, missing bones and inconsistent hand/wrist estimates are skipped. Clothing, tails, ears and weapon details are not synthesized.

## Use

1. Load Image2Pose in an API 15-compatible Dalamud installation and enable Brio (IPC API v2 or v3).
2. Open `/image2pose`, choose **Import image...** and select a photo of one person from head to toe, with visible hands and feet.
3. Inspect the overlay and hand close-ups. Adjust the landmark threshold until only reliable joints remain. Mirror the image and re-analyse if needed.
4. Enter GPose and freeze the target humanoid actor in a neutral T- or A-pose using Brio. Select **Check Brio connection**, choose the actor below the overlay, and set the view yaw if the reference is not frontal. Finger fitting is optional.
5. Select **Generate pose preview JSON**. Inspect/export the generated `.pose` file first; this does not change the actor.
6. Select **Apply experimental pose to selected actor**, confirm, and inspect the result in GPose. The original pose is saved before applying; **Restore pre-apply pose** requests a restore. The backup also remains in the plugin config directory as `image2pose-before-apply.pose`.

**Important:** Brio's IPC import is asynchronous. A success response means Brio accepted the request, not that the visual result is correct. Race/skeleton compatibility and live pose application still require testing in FFXIV. Do not treat this as a production-ready or fully automated 3D pose tool.

## Verification and build

The standalone C# smoke runner executes the same model, preprocessing and fitting code as the plugin. It checks 133-point output, body landmark accuracy against visually checked reference points, finger coverage, mirrored pixels/landmarks, normalized quaternions, projected limb directions, preserved limb lengths/scales, and invalid/changed skeleton rejection. The Windows CI workflow runs the smoke tests before packaging.

To build on Windows x64:

```powershell
.\scripts\Install-DotNet10.ps1
.\scripts\Test-Pose.ps1
.\scripts\Build-Release.ps1
```

See [BUILDING.md](BUILDING.md) for more. End users do not need to install .NET SDK, Python, or a separate inference application. Brio remains a required existing Dalamud plugin; first-use model download requires internet access.

## References

- [DWPose model](https://huggingface.co/yzd-v/DWPose/blob/1a7144101628d69ee7a3768d1ee3a094070dc388/dw-ll_ucoco_384.onnx)
- [DWPose ONNX preprocessing and decoding](https://github.com/IDEA-Research/DWPose/blob/3dca5db79d9f9ffdd378753ddf6ec66535aace88/ControlNet-v1-1-nightly/annotator/dwpose/onnxpose.py)
- [Brio IPC v3 actor endpoints](https://github.com/Etheirys/Brio.API/blob/85489a6d36637237330911ad6e25fdca05be4a24/Brio.API/IPC/Actor.cs)
- [Brio IPC v3 pose endpoints](https://github.com/Etheirys/Brio.API/blob/85489a6d36637237330911ad6e25fdca05be4a24/Brio.API/IPC/Posing.cs)
- [Brio IPC v2 API](https://github.com/Etheirys/Brio/blob/15e15fda5cd67a267aa33a9b3d4d2c53d80ea1a9/BrioAPI_V2.cs)
- [Brio pose schema](https://github.com/Etheirys/Brio/blob/15e15fda5cd67a267aa33a9b3d4d2c53d80ea1a9/Brio/Files/PoseFile.cs)
- [ONNX Runtime 1.32.0](https://www.nuget.org/packages/Microsoft.ML.OnnxRuntime/1.32.0)
