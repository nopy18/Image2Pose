using System.Numerics;

namespace Image2Pose.Pose;

internal static partial class BrioRetargeter
{
    private static readonly string[] Digits = ["j_oya", "j_hito", "j_naka", "j_kusu", "j_ko"];

    // Match two axes. A wrist-to-knuckles swing alone leaves an arbitrary roll, sometimes
    // putting all four fingers on top of one another when the source actor had a fist.
    private static bool FitHand(HandObservation hand, bool left, Quaternion yaw, bool fingers,
        IReadOnlyDictionary<string, Bone> rig, Bone inherited, Action<string,Bone,bool> emit)
    {
        var suffix = left ? "_l" : "_r";
        string Root(int f) => Digits[f] + "_a" + suffix;
        var name = "j_te" + suffix;
        var wrist = rig[name];
        var roots = Enumerable.Range(1,4).Where(f => hand[1+4*f].HasValue).ToArray();
        if (roots.Any(f => !rig.ContainsKey(Root(f)))) return false;
        var axis = roots.Aggregate(Vector3.Zero,(sum,f) => sum + (rig[Root(f)].P-wrist.P)) / roots.Length;
        var across = rig[Root(hand.LastKnuckle)].P - rig[Root(hand.FirstKnuckle)].P;
        if (axis.LengthSquared() < 1e-8f || across.LengthSquared() < 1e-8f) return false;
        var prior = Quaternion.Normalize(inherited.Q * Quaternion.Inverse(wrist.Q));
        var aim = Vector3.Normalize(Vector3.Transform(axis, prior));
        var screen = Vector2.Normalize(hand.Forward);
        var lateral = new Vector2(-screen.Y, screen.X);
        var width = Vector2.Dot(hand.Across,lateral) / hand.Forward.Length() * axis.Length() / across.Length();
        // A broad knuckle line is evidence of a face-on hand. At edge-on angles its
        // depth sign is ambiguous, so keep the side closest to the captured hand.
        width = Math.Clamp(width, -1, 1);
        var depth = Math.Clamp(Vector3.Transform(aim,Quaternion.Inverse(yaw)).Z, -.45f, .45f)
            * (1 - Math.Abs(width));
        var forward = Vector3.Transform(new Vector3(screen * MathF.Sqrt(1-depth*depth), depth), yaw);
        var swing = FromTo(aim, forward, 180);
        var projected = Vector3.Transform(across, swing * prior);
        projected -= Vector3.Dot(forward,projected)*forward;
        if (projected.LengthSquared() < 1e-8f) return false;
        projected = Vector3.Normalize(projected);
        var horizontal = Vector3.Transform(new Vector3(lateral,0),yaw);
        var normal = Vector3.Cross(forward, horizontal);
        var targetWidth = horizontal * width + normal * MathF.CopySign(MathF.Sqrt(1-width*width), Vector3.Dot(projected,normal));
        var roll = MathF.Atan2(Vector3.Dot(forward,Vector3.Cross(projected,targetWidth)), Vector3.Dot(projected,targetWidth));
        var rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(forward,roll)*swing*inherited.Q);
        var palm = inherited with { Q = rotation };
        emit(name,palm,false);
        if (!fingers) return true;

        var handDelta = Quaternion.Normalize(rotation * Quaternion.Inverse(wrist.Q));
        // On Brio's humanoid skeleton the fingers flex toward the thumb pad.
        var inward = Vector3.Normalize(Vector3.Cross(forward, targetWidth)) * (left ? -1 : 1);
        var neutral = rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitX, left ? MathF.PI/2 : -MathF.PI/2);
        for (int f = 0; f < Digits.Length; f++)
        {
            string a = Root(f), b = Digits[f] + "_b" + suffix;
            if (!rig.TryGetValue(a, out var root) || !rig.TryGetValue(b, out var end)) continue;
            var link = end.P-root.P;
            if (link.LengthSquared() < 1e-8f) continue;
            int offset = 1 + 4*f;
            // Thumb base -> IP -> tip, other digits MCP -> PIP -> tip.
            if (hand[offset] is not { } mcp || hand[offset + (f == 0 ? 2 : 1)] is not { } pip) continue;
            var tip = hand[offset + 3];
            var first = pip-mcp;
            var last = tip-pip;
            if (first.LengthSquared() < 1f) continue;
            var proximal = Vector2.Normalize(first);
            Vector2? distal = last.HasValue && last.Value.LengthSquared() >= 1f ? Vector2.Normalize(last.Value) : null;
            float curl = 0f;
            if (distal.HasValue && tip.HasValue && f != 0)
            {
                var reach = Vector2.Dot(tip.Value-mcp, screen) / hand.Forward.Length();
                var bend = Vector2.Dot(proximal, distal.Value);
                if (bend > .88f && reach > .3f)
                {
                    // Use the whole line to suppress pixel noise while preserving the V
                    // between different fingers. Keep the small bend of each separate joint.
                    var line = Vector2.Normalize(tip.Value-mcp);
                    proximal = Vector2.Normalize(Vector2.Lerp(proximal,line,.65f));
                    distal = Vector2.Normalize(Vector2.Lerp(distal.Value,line,.65f));
                }
                else if (Vector2.Dot(distal.Value,screen) < .15f || bend < .25f)
                {
                    curl = Math.Clamp((.32f-reach)/.36f,0,1);
                }
            }

            Vector3 Target(Vector2 direction, float flexion)
            {
                var planar = Vector3.Transform(new Vector3(direction,0),yaw);
                if (curl <= 0) return planar;
                var bent = forward * MathF.Cos(flexion) + inward * MathF.Sin(flexion);
                var mix = Vector3.Lerp(planar, bent, curl);
                return mix.LengthSquared() < 1e-6f ? bent : Vector3.Normalize(mix);
            }
            // Fit against the actor's actual segment length. Start a non-thumb digit in
            // the palm frame so the old pose's curl cannot shorten an extended finger.
            var localLink = Vector3.Transform(link,Quaternion.Inverse(root.Q));
            var start = f == 0 ? handDelta*root.Q : neutral;
            var direction = Target(proximal, 1.28f);
            var qa = Quaternion.Normalize(FromTo(Vector3.Transform(localLink,start),direction,180) * start);
            var pa = palm.P + Vector3.Transform(root.P-wrist.P, handDelta);
            emit(a, root with { P = pa, Q = qa }, true);
            if (!distal.HasValue) continue;
            var qb = Quaternion.Normalize(FromTo(direction,Target(distal.Value,2.83f),110) * qa);
            emit(b, end with { P = pa + Vector3.Transform(localLink,qa), Q = qb }, true);
        }
        return true;
    }
}
