using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using StbImageNext;
using System.Security.Cryptography;

namespace Image2Pose.Pose;

/// <summary>
/// Local MoveNet SinglePose Lightning inference. The ONNX model is downloaded once,
/// hash-verified, cached under the plugin config directory, and then used offline.
/// </summary>
internal sealed class ImagePosePipeline : IDisposable
{
    private const int InputSize = 192;
    private const string ModelFileName = "movenet-lightning-int8.onnx";
    private const string ModelUrl = "https://huggingface.co/Xenova/movenet-singlepose-lightning/resolve/main/onnx/model_quantized.onnx";
    private const string ModelSha256 = "5021097f4e9a4be612f2feb1d7d998f4a07b2ab3dbee0e8717e059c00315587f";

    private static readonly HttpClient Http = new();
    private InferenceSession? session;
    private string? loadedModelPath;

    public string LastError { get; private set; } = "";

    public async Task<PoseEstimate?> AnalyseAsync(
        string path,
        float confidenceThreshold,
        bool mirror,
        string pluginConfigDirectory)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            LastError = "Image file not found. Enter a valid local image path.";
            return null;
        }

        try
        {
            using var imageStream = File.OpenRead(path);
            using var image = ImageResult.FromStream(imageStream, ColorComponents.RedGreenBlueAlpha);
            if (image.Width < 64 || image.Height < 64)
            {
                LastError = "Image is too small. Use an image at least 64 × 64 pixels.";
                return null;
            }

            var modelPath = await EnsureModelAsync(pluginConfigDirectory);
            EnsureSession(modelPath);

            var scale = Math.Min((float)InputSize / image.Width, (float)InputSize / image.Height);
            var padX = (InputSize - image.Width * scale) / 2f;
            var padY = (InputSize - image.Height * scale) / 2f;

            var inputName = session!.InputMetadata.Keys.First();
            var inputMetadata = session.InputMetadata[inputName];
            var inputDimensions = inputMetadata.Dimensions;
            var channelsFirst = inputDimensions.Length == 4 && inputDimensions[1] == 3;
            var tensorShape = channelsFirst
                ? new[] { 1, 3, InputSize, InputSize }
                : new[] { 1, InputSize, InputSize, 3 };
            var input = new DenseTensor<float>(tensorShape);

            for (var y = 0; y < InputSize; y++)
            {
                for (var x = 0; x < InputSize; x++)
                {
                    var sourceX = (x + 0.5f - padX) / scale - 0.5f;
                    var sourceY = (y + 0.5f - padY) / scale - 0.5f;
                    var red = SampleChannel(image, sourceX, sourceY, 0);
                    var green = SampleChannel(image, sourceX, sourceY, 1);
                    var blue = SampleChannel(image, sourceX, sourceY, 2);

                    if (channelsFirst)
                    {
                        input[0, 0, y, x] = red;
                        input[0, 1, y, x] = green;
                        input[0, 2, y, x] = blue;
                    }
                    else
                    {
                        input[0, y, x, 0] = red;
                        input[0, y, x, 1] = green;
                        input[0, y, x, 2] = blue;
                    }
                }
            }
            using var results = session.Run(new[] { NamedOnnxValue.CreateFromTensor(inputName, input) });
            var output = results.First().AsTensor<float>();

            var validOutput = output.Rank == 4
                ? output.Dimensions[2] == 17 && output.Dimensions[3] == 3
                : output.Rank == 3 && output.Dimensions[1] == 17 && output.Dimensions[2] == 3;
            if (!validOutput)
            {
                LastError = $"Unexpected MoveNet output shape: [{string.Join(", ", output.Dimensions.ToArray())}].";
                return null;
            }

            var landmarks = new List<PoseLandmark>(17);
            for (var i = 0; i < 17; i++)
            {
                var y = ReadOutput(output, i, 0);
                var x = ReadOutput(output, i, 1);
                var confidence = ReadOutput(output, i, 2);
                if (confidence < confidenceThreshold)
                    continue;

                var imageX = ((x * InputSize) - padX) / (image.Width * scale);
                var imageY = ((y * InputSize) - padY) / (image.Height * scale);
                var kind = (LandmarkKind)i;

                if (mirror)
                {
                    imageX = 1f - imageX;
                    kind = MirrorKind(kind);
                }

                landmarks.Add(new PoseLandmark(kind, imageX, imageY, 0f, confidence));
            }

            LastError = $"Detected {landmarks.Count}/17 body landmarks with MoveNet Lightning.";
            return new PoseEstimate(landmarks, image.Width, image.Height);
        }
        catch (Exception ex)
        {
            LastError = $"Pose inference failed: {ex.Message}";
            return null;
        }
    }

    private static float SampleChannel(ImageResult image, float x, float y, int channel)
    {
        if (x < 0f || y < 0f || x > image.Width - 1 || y > image.Height - 1)
            return 0f;

        var x0 = (int)MathF.Floor(x);
        var y0 = (int)MathF.Floor(y);
        var x1 = Math.Min(x0 + 1, image.Width - 1);
        var y1 = Math.Min(y0 + 1, image.Height - 1);
        var fx = x - x0;
        var fy = y - y0;

        float Pixel(int px, int py) => image.Data[((py * image.Width + px) * 4) + channel];
        var top = Pixel(x0, y0) + (Pixel(x1, y0) - Pixel(x0, y0)) * fx;
        var bottom = Pixel(x0, y1) + (Pixel(x1, y1) - Pixel(x0, y1)) * fx;
        return top + (bottom - top) * fy;
    }

    private static float ReadOutput(Tensor<float> output, int landmarkIndex, int componentIndex) =>
        output.Rank == 4
            ? output[0, 0, landmarkIndex, componentIndex]
            : output[0, landmarkIndex, componentIndex];

    private static LandmarkKind MirrorKind(LandmarkKind kind) => kind switch
    {
        LandmarkKind.LeftEye => LandmarkKind.RightEye,
        LandmarkKind.RightEye => LandmarkKind.LeftEye,
        LandmarkKind.LeftEar => LandmarkKind.RightEar,
        LandmarkKind.RightEar => LandmarkKind.LeftEar,
        LandmarkKind.LeftShoulder => LandmarkKind.RightShoulder,
        LandmarkKind.RightShoulder => LandmarkKind.LeftShoulder,
        LandmarkKind.LeftElbow => LandmarkKind.RightElbow,
        LandmarkKind.RightElbow => LandmarkKind.LeftElbow,
        LandmarkKind.LeftWrist => LandmarkKind.RightWrist,
        LandmarkKind.RightWrist => LandmarkKind.LeftWrist,
        LandmarkKind.LeftHip => LandmarkKind.RightHip,
        LandmarkKind.RightHip => LandmarkKind.LeftHip,
        LandmarkKind.LeftKnee => LandmarkKind.RightKnee,
        LandmarkKind.RightKnee => LandmarkKind.LeftKnee,
        LandmarkKind.LeftAnkle => LandmarkKind.RightAnkle,
        LandmarkKind.RightAnkle => LandmarkKind.LeftAnkle,
        _ => kind
    };

    private void EnsureSession(string modelPath)
    {
        if (session is not null && string.Equals(loadedModelPath, modelPath, StringComparison.OrdinalIgnoreCase))
            return;

        session?.Dispose();
        session = new InferenceSession(modelPath);
        loadedModelPath = modelPath;

        var input = session.InputMetadata.Values.First();
        if (input.ElementType != typeof(float) || input.Dimensions.Length != 4)
            throw new InvalidDataException("The installed MoveNet ONNX model has an unsupported input tensor.");

        var dimensions = input.Dimensions;
        if ((dimensions[1] > 0 && dimensions[1] != 3 && dimensions[1] != InputSize) ||
            (dimensions[2] > 0 && dimensions[2] != InputSize) ||
            (dimensions[3] > 0 && dimensions[3] != InputSize && dimensions[3] != 3))
            throw new InvalidDataException($"Unexpected MoveNet input shape: [{string.Join(", ", dimensions)}].");
    }

    private static async Task<string> EnsureModelAsync(string pluginConfigDirectory)
    {
        var modelDirectory = Path.Combine(pluginConfigDirectory, "models");
        Directory.CreateDirectory(modelDirectory);
        var modelPath = Path.Combine(modelDirectory, ModelFileName);

        if (File.Exists(modelPath) && await HasExpectedHashAsync(modelPath))
            return modelPath;

        if (File.Exists(modelPath))
            File.Delete(modelPath);

        var temporaryPath = modelPath + ".download";
        try
        {
            using var response = await Http.GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            await using (var source = await response.Content.ReadAsStreamAsync())
            await using (var destination = File.Create(temporaryPath))
                await source.CopyToAsync(destination);

            if (!await HasExpectedHashAsync(temporaryPath))
                throw new InvalidDataException("Downloaded pose model failed SHA-256 verification.");

            File.Move(temporaryPath, modelPath, true);
            return modelPath;
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static async Task<bool> HasExpectedHashAsync(string path)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream);
        return Convert.ToHexString(hash).Equals(ModelSha256, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        session?.Dispose();
        session = null;
    }
}
