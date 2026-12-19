using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Image2Pose.Pose;

/// <summary>
/// Image decoding/validation boundary. The actual pose model is deliberately injected later;
/// no model weights or inference runtime are bundled in this starter milestone.
/// </summary>
internal sealed class ImagePosePipeline
{
    public string LastError { get; private set; } = "";

    public PoseEstimate? Analyse(string path, float confidenceThreshold, bool mirror)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            LastError = "Image file not found. Enter a valid local image path.";
            return null;
        }

        using var image = Image.Load<Rgba32>(path);
        if (image.Width < 64 || image.Height < 64)
        {
            LastError = "Image is too small. Use an image at least 64 × 64 pixels.";
            return null;
        }

        LastError = $"Decoded {image.Width} × {image.Height}. No inference model is installed in this build.";
        return new PoseEstimate(Array.Empty<PoseLandmark>(), image.Width, image.Height);
    }
}
