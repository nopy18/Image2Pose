using System.Numerics;

namespace Image2Pose.Pose;

// COCO-WholeBody indexes: 17 body, 6 feet, 68 face, 21 per hand.
public sealed record PoseLandmark(int Index, float X, float Y, float Confidence)
{
    public bool IsUsable(float minimum) => float.IsFinite(X) && float.IsFinite(Y) &&
        float.IsFinite(Confidence) && Confidence >= minimum && X >= 0 && X <= 1 && Y >= 0 && Y <= 1;
}

public sealed record PoseEstimate(IReadOnlyList<PoseLandmark> Landmarks, int ImageWidth, int ImageHeight, bool Mirrored)
{
    public PoseEstimate MovePoint(int index, Vector2 uv)
    {
        if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y)) return this;
        uv = Vector2.Clamp(uv, Vector2.Zero, Vector2.One);
        return this with
        {
            Landmarks = Landmarks.Select(p => p.Index == index ? p with { X = uv.X, Y = uv.Y } : p).ToArray()
        };
    }

    public Vector2? Point(int index, float threshold)
    {
        var p = Landmarks.FirstOrDefault(x => x.Index == index);
        return p is not null && p.IsUsable(threshold)
            ? new Vector2(p.X * ImageWidth, -p.Y * ImageHeight) : null;
    }
}

internal sealed record PoseAnalysis(PoseEstimate Estimate, byte[] PreviewRgba, int PreviewWidth, int PreviewHeight);

public static class WholeBody
{
    public const int Count = 133;
    public const int LeftHand = 91;
    public const int RightHand = 112;
    public static readonly (int A, int B)[] BodyEdges =
    [
        (0,1),(0,2),(1,3),(2,4),(5,6),(5,7),(7,9),(6,8),(8,10),
        (5,11),(6,12),(11,12),(11,13),(13,15),(12,14),(14,16),
        (15,17),(15,18),(15,19),(17,18),(16,20),(16,21),(16,22),(20,21)
    ];

    public static IEnumerable<(int A, int B)> HandEdges(int start)
    {
        for (var finger = 0; finger < 5; finger++)
        {
            var first = start + 1 + finger * 4;
            yield return (start, first);
            for (var j = 0; j < 3; j++) yield return (first + j, first + j + 1);
        }
    }

    public static string Name(int index)
    {
        string[] body = ["nose","left eye","right eye","left ear","right ear","left shoulder","right shoulder",
            "left elbow","right elbow","left wrist","right wrist","left hip","right hip","left knee","right knee",
            "left ankle","right ankle","left big toe","left small toe","left heel","right big toe","right small toe","right heel"];
        if (index < 23) return body[index];
        if (index < LeftHand) return $"face {index - 23 + 1}";
        var side = index < RightHand ? "left" : "right";
        var local = index - (index < RightHand ? LeftHand : RightHand);
        if (local == 0) return $"{side} hand wrist";
        string[] fingers = ["thumb","index","middle","ring","pinky"];
        return $"{side} {fingers[(local - 1) / 4]} {(local - 1) % 4 + 1}";
    }
}
