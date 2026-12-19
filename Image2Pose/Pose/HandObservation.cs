using System.Numerics;

namespace Image2Pose.Pose;

/// <summary>One spatially coherent hand. All distances use source pixels, with +Y up.</summary>
internal sealed record HandObservation(int Start, IReadOnlyDictionary<int, Vector2> Points,
    Vector2 Forward, Vector2 Across, int FirstKnuckle, int LastKnuckle)
{
    public Vector2? this[int offset] => Points.TryGetValue(Start + offset, out var point) ? point : null;

    public static HandObservation? Read(PoseEstimate pose, int start, float threshold)
    {
        var body = start == WholeBody.LeftHand ? 9 : 10;
        if (pose.Point(body, threshold) is not { } anchor || pose.Point(start, threshold) is not { } wrist)
            return null;

        // Require a cluster of knuckles attached to this wrist. The model can place a few
        // low-score points on the opposite hand or face when this hand is out of frame.
        var knuckles = new List<(int Finger, Vector2 Point, float Distance)>();
        for (int f = 1; f <= 4; f++)
            if (pose.Point(start + 1 + 4*f, threshold) is { } p)
                knuckles.Add((f, p, Vector2.Distance(p, wrist)));
        if (knuckles.Count < 3) return null;
        var distances = knuckles.Select(k => k.Distance).Order().ToArray();
        float radius = (distances[1] + distances[distances.Length - 2]) * .5f;
        if (radius < 4 || radius > Math.Max(pose.ImageWidth, pose.ImageHeight) * .42f) return null;
        var arm = pose.Point(body - 2, threshold);
        var armLength = arm.HasValue ? Vector2.Distance(arm.Value, anchor) : 0;
        var tolerance = Math.Max(4f, Math.Min(.75f * radius, Math.Max(.20f * armLength, .55f * radius)));
        if (Vector2.Distance(anchor, wrist) > tolerance) return null;
        knuckles.RemoveAll(k => k.Distance < .4f*radius || k.Distance > 1.65f*radius);
        if (knuckles.Count < 3) return null;
        var center = knuckles.Aggregate(Vector2.Zero, (sum,k) => sum + k.Point) / knuckles.Count;
        var forward = center - wrist;
        if (forward.Length() < .55f * radius || knuckles.Any(k => Vector2.Distance(k.Point, center) > .92f*radius))
            return null;

        var points = new Dictionary<int, Vector2> { [start] = wrist };
        for (int f = 0; f <= 4; f++)
        {
            if (f > 0 && !knuckles.Any(k => k.Finger == f)) continue;
            int first = start + 1 + f*4;
            Vector2? previous = null;
            for (int j = 0; j < 4; j++)
            {
                if (pose.Point(first+j, threshold) is not { } p) continue;
                if (Vector2.Distance(p,wrist) > radius * 2.8f ||
                    (j == 0 && f == 0 && Vector2.Distance(p,wrist) > 1.1f * radius) ||
                    (previous.HasValue && Vector2.Distance(previous.Value,p) > radius * 1.2f)) break;
                points[first+j] = p;
                previous = p;
            }
        }
        var firstKnuckle = knuckles[0];
        var lastKnuckle = knuckles[^1];
        return new(start, points, forward, lastKnuckle.Point - firstKnuckle.Point,
            firstKnuckle.Finger, lastKnuckle.Finger);
    }

    // UVs may describe a rectangle near a narrow image boundary. Preserve all accepted
    // points instead of clamping a square and drawing out-of-bounds labels over the UI.
    public (Vector2 Min, Vector2 Max) Crop(int width, int height)
    {
        var min = new Vector2(Points.Values.Min(p => p.X), -Points.Values.Max(p => p.Y));
        var max = new Vector2(Points.Values.Max(p => p.X), -Points.Values.Min(p => p.Y));
        var frame = new Vector2(width, height);
        var extent = max-min;
        var side = Math.Max(32, Math.Max(extent.X,extent.Y)*1.35f);
        var size = Vector2.Min(frame, new Vector2(side));
        var origin = Vector2.Clamp((min+max-size)*.5f, Vector2.Zero, frame-size);
        return (origin/frame, (origin+size)/frame);
    }
}
