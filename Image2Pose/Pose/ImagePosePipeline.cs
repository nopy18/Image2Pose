using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using StbImageNext;
using System.Security.Cryptography;

namespace Image2Pose.Pose;

/// <summary>Local DWPose ONNX inference for a single, well-framed person.</summary>
internal sealed class ImagePosePipeline : IDisposable
{
    public const int InputWidth = 288;
    public const int InputHeight = 384;
    public const string ModelFileName = "dw-ll_ucoco_384.onnx";
    public const string ModelUrl = "https://huggingface.co/yzd-v/DWPose/resolve/1a7144101628d69ee7a3768d1ee3a094070dc388/dw-ll_ucoco_384.onnx";
    public const string ModelSha256 = "724f4ff2439ed61afb86fb8a1951ec39c6220682803b4a8bd4f598cd913b1843";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private static readonly float[] Mean = [123.675f, 116.28f, 103.53f];
    private static readonly float[] Std = [58.395f, 57.12f, 57.375f];
    private readonly SemaphoreSlim gate = new(1);
    private InferenceSession? session;
    private bool disposed;

    public async Task<PoseAnalysis> AnalyseAsync(string path, bool mirror, string configDirectory, CancellationToken cancellation = default)
    {
        await gate.WaitAsync(cancellation);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!File.Exists(path)) throw new FileNotFoundException("Choose an existing local PNG, JPEG or BMP image.");
            if (new FileInfo(path).Length > 64L * 1024 * 1024) throw new InvalidDataException("Image file exceeds 64 MB.");
            using var stream = File.OpenRead(path);
            var image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
            if (image.Width < 64 || image.Height < 64 || (long)image.Width * image.Height > 40_000_000)
                throw new InvalidDataException("Image must be at least 64 × 64 and no more than 40 megapixels.");
            cancellation.ThrowIfCancellationRequested();

            if (session is null)
            {
                var modelPath = await EnsureModelAsync(configDirectory, cancellation);
                using var options = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
                session = new InferenceSession(modelPath, options);
            }
            var landmarks = Infer(image, mirror, 0, 0, image.Width, image.Height, cancellation);
            // Refine around the first pass's confident body/feet. This improves wide photos
            // without guessing a second person or requiring a separate detector download.
            var body = landmarks.Where(p => p.Index < 23 && p.IsUsable(.30f)).ToArray();
            if (body.Length >= 8 && body.Count(p => p.Index is 5 or 6 or 11 or 12) >= 3)
            {
                var minX = body.Min(p => p.X) * image.Width;
                var maxX = body.Max(p => p.X) * image.Width;
                var minY = body.Min(p => p.Y) * image.Height;
                var maxY = body.Max(p => p.Y) * image.Height;
                var w = Math.Max(maxX - minX, image.Width * .15f);
                var h = Math.Max(maxY - minY, image.Height * .15f);
                var margin = Math.Max(w,h) * .12f;
                var refined = Infer(image, mirror, (minX+maxX-w)/2-margin,
                    (minY+maxY-h)/2-margin, w+2*margin, h+2*margin, cancellation);
                float Quality(List<PoseLandmark> p) => p.Where(x => x.Index < 23)
                    .Sum(x => x.IsUsable(.25f) ? x.Confidence : 0);
                if (Quality(refined) >= Quality(landmarks) * .9f) landmarks = refined;
            }
            cancellation.ThrowIfCancellationRequested();
            // Render the exact decoded pixels (not a second file decode with different EXIF handling).
            var previewScale = Math.Min(1f, 1024f / Math.Max(image.Width, image.Height));
            var pw = Math.Max(1, (int)MathF.Round(image.Width * previewScale));
            var ph = Math.Max(1, (int)MathF.Round(image.Height * previewScale));
            var preview = new byte[pw * ph * 4];
            for (var y = 0; y < ph; y++)
            for (var x = 0; x < pw; x++)
            {
                var sx = (x + .5f) * image.Width / pw - .5f;
                if (mirror) sx = image.Width - 1 - sx;
                var sy = (y + .5f) * image.Height / ph - .5f;
                for (var c = 0; c < 4; c++)
                    preview[(y * pw + x) * 4 + c] = (byte)Math.Clamp(Sample(image, sx, sy, c), 0, 255);
            }

            return new(new(landmarks, image.Width, image.Height, mirror), preview, pw, ph);
        }
        finally { gate.Release(); }
    }

    private List<PoseLandmark> Infer(ImageResult image, bool mirror, float bx, float by, float bw, float bh, CancellationToken cancellation)
    {
        var scale = 1.25f * Math.Max(bw / InputWidth, bh / InputHeight);
        var originX = bx + (bw - InputWidth * scale) / 2f;
        var originY = by + (bh - InputHeight * scale) / 2f;
        var input = new DenseTensor<float>([1, 3, InputHeight, InputWidth]);
        for (var y = 0; y < InputHeight; y++)
        for (var x = 0; x < InputWidth; x++)
        {
            var sx = originX + x * scale;
            if (mirror) sx = image.Width - 1 - sx;
            var sy = originY + y * scale;
            for (var c = 0; c < 3; c++)
                input[0,c,y,x] = (Sample(image, sx, sy, c) - Mean[c]) / Std[c];
        }
        cancellation.ThrowIfCancellationRequested();
        using var output = session!.Run(new[] { NamedOnnxValue.CreateFromTensor("input", input) });
        var xScores = output.Single(v => v.Name == "simcc_x").AsTensor<float>();
        var yScores = output.Single(v => v.Name == "simcc_y").AsTensor<float>();
        if (xScores.Rank != 3 || yScores.Rank != 3 ||
            xScores.Dimensions[0] != 1 || yScores.Dimensions[0] != 1 ||
            xScores.Dimensions[1] != WholeBody.Count || yScores.Dimensions[1] != WholeBody.Count ||
            xScores.Dimensions[2] != InputWidth * 2 || yScores.Dimensions[2] != InputHeight * 2)
            throw new InvalidDataException("Unexpected DWPose SimCC output dimensions.");
        var landmarks = new List<PoseLandmark>(WholeBody.Count);
        for (var i = 0; i < WholeBody.Count; i++)
        {
            var (x, sx) = Peak(xScores, i);
            var (y, sy) = Peak(yScores, i);
            var confidence = Math.Clamp(Math.Min(sx, sy), 0f, 1f);
            landmarks.Add(new(i, (originX + x * .5f * scale) / image.Width,
                (originY + y * .5f * scale) / image.Height, confidence));
        }
        return landmarks;
    }

    private static (float Index, float Score) Peak(Tensor<float> t, int joint)
    {
        var index = 0;
        var maximum = float.NegativeInfinity;
        for (var j = 0; j < t.Dimensions[2]; j++)
        {
            var v = t[0,joint,j];
            if (float.IsFinite(v) && v > maximum) { maximum = v; index = j; }
        }
        // Estimate the peak between SimCC bins. A one-bin jump can noticeably change
        // the angle of a short finger segment in a full-body image.
        if (joint >= WholeBody.LeftHand && index > 0 && index + 1 < t.Dimensions[2])
        {
            var left = t[0,joint,index-1];
            var right = t[0,joint,index+1];
            var curvature = 2*maximum - left - right;
            if (float.IsFinite(curvature) && curvature > 1e-6f && maximum > left && maximum > right)
                return (index + Math.Clamp(.5f*(right-left)/curvature, -.5f, .5f), maximum);
        }
        return (index, float.IsFinite(maximum) ? maximum : 0f);
    }

    private static float Sample(ImageResult image, float x, float y, int channel)
    {
        var x0 = (int)MathF.Floor(x);
        var y0 = (int)MathF.Floor(y);
        var fx = x - x0;
        var fy = y - y0;
        float Pixel(int px, int py) => px >= 0 && px < image.Width && py >= 0 && py < image.Height
            ? image.Data[(py * image.Width + px) * 4 + channel] : 0f;
        var top = Pixel(x0,y0) * (1-fx) + Pixel(x0+1,y0) * fx;
        var bottom = Pixel(x0,y0+1) * (1-fx) + Pixel(x0+1,y0+1) * fx;
        return top * (1-fy) + bottom * fy;
    }

    private static async Task<string> EnsureModelAsync(string configDirectory, CancellationToken cancellation)
    {
        var directory = Path.Combine(configDirectory, "models");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, ModelFileName);
        if (File.Exists(path) && await ValidHash(path, cancellation)) return path;
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".download";
        try
        {
            using var response = await Http.GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead, cancellation);
            response.EnsureSuccessStatusCode();
            await using (var source = await response.Content.ReadAsStreamAsync(cancellation))
            await using (var destination = File.Create(temporary))
                await source.CopyToAsync(destination, cancellation);
            if (!await ValidHash(temporary, cancellation))
                throw new InvalidDataException("DWPose model failed SHA-256 verification.");
            File.Move(temporary, path, true);
            return path;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static async Task<bool> ValidHash(string path, CancellationToken cancellation)
    {
        await using var file = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(file, cancellation);
        return Convert.ToHexString(hash).Equals(ModelSha256, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        // ONNX Run is synchronous, so wait for any in-flight inference before disposing its session.
        gate.Wait();
        try { disposed = true; session?.Dispose(); session = null; }
        finally { gate.Release(); }
    }
}
