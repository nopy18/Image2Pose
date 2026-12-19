using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Image2Pose.Pose;

internal sealed record RetargetResult(string Json, int AimedBones, int FingerBones, IReadOnlyList<string> Warnings);

/// <summary>
/// Retargets visible image directions onto a captured humanoid Brio model-space skeleton.
/// This is intentionally a 2.5D swing fit: twist and unobserved depth are not inferred.
/// </summary>
internal static class BrioRetargeter
{
    private readonly record struct Bone(Vector3 P, Quaternion Q, Vector3 S);
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static RetargetResult Generate(PoseEstimate pose, string actorPoseJson, float threshold,
        float viewYawDegrees, bool fingers)
    {
        if (!float.IsFinite(threshold) || threshold < .05f || threshold > 1 ||
            !float.IsFinite(viewYawDegrees) || pose.ImageWidth <= 0 || pose.ImageHeight <= 0)
            throw new ArgumentException("Invalid fitting parameters.");
        var document = JsonNode.Parse(actorPoseJson) as JsonObject ??
            throw new InvalidDataException("Brio export is not a JSON object.");
        if (document["Bones"] is not JsonObject input)
            throw new InvalidDataException("Brio export has no Bones object.");

        var original = new Dictionary<string, Bone>(StringComparer.Ordinal);
        foreach (var (name, value) in input)
        {
            if (value is not JsonObject b) continue;
            try
            {
                var p = ReadVector(b["Position"]);
                var q = ReadQuaternion(b["Rotation"]);
                var s = ReadVector(b["Scale"]);
                if (q.LengthSquared() is > .5f and < 1.5f && s.X > 0 && s.Y > 0 && s.Z > 0)
                    original[name] = new(p, Quaternion.Normalize(q), s);
            }
            catch (Exception ex) when (ex is FormatException or InvalidDataException or InvalidOperationException or OverflowException) { }
        }

        string[] essential = ["j_kosi","j_sebo_a","j_kubi","j_ude_a_l","j_ude_a_r",
            "j_ude_b_l","j_ude_b_r","j_te_l","j_te_r","j_asi_a_l","j_asi_a_r","j_asi_b_l","j_asi_b_r","j_asi_d_l","j_asi_d_r"];
        if (essential.Any(b => !original.ContainsKey(b)))
            throw new InvalidDataException("Selected actor does not export a supported humanoid skeleton.");
        if (new[] { 5,6,11,12 }.Count(i => pose.Point(i,threshold).HasValue) < 4)
            throw new InvalidDataException("Need both shoulders and hips with sufficient landmark scores. Use a clearer full-body reference.");

        var state = new Dictionary<string, Bone>(StringComparer.Ordinal);
        var output = new JsonObject();
        var warnings = new List<string>();
        var aimed = 0;
        var fingerCount = 0;
        var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, viewYawDegrees * MathF.PI / 180f);
        var inverseYaw = Quaternion.Inverse(yaw);

        Vector2? Point(int i) => pose.Point(i, threshold);
        Vector2? Mean(params int[] ids)
        {
            var points = ids.Select(Point).ToArray();
            if (points.Any(p => !p.HasValue)) return null;
            return points.Aggregate(Vector2.Zero, (sum,p) => sum+p!.Value) / ids.Length;
        }
        Vector2? Difference(Vector2? from, Vector2? to) => from.HasValue && to.HasValue ? to.Value-from.Value : null;
        Vector2? Direction(int a,int b) => Difference(Point(a),Point(b));

        // Reconstruct each mapped bone relative to its nearest mapped ancestor, preserving
        // the actor's original lengths, offsets, scale and local orientation before the new swing.
        Bone Inherit(string name, string? parent)
        {
            var b = original[name];
            if (parent is null || !state.TryGetValue(parent, out var dest) || !original.TryGetValue(parent, out var src))
                return b;
            var delta = Quaternion.Normalize(dest.Q * Quaternion.Inverse(src.Q));
            return b with
            {
                P = dest.P + Vector3.Transform(b.P - src.P, delta),
                Q = Quaternion.Normalize(delta * b.Q)
            };
        }

        bool Aim(string name, string? parent, Vector3? baseline, Vector2? imageDirection, float maxAngle = 175f, bool finger = false)
        {
            if (!original.ContainsKey(name)) { warnings.Add($"Missing bone {name}"); return false; }
            var current = Inherit(name,parent);
            state[name] = current;
            if (!baseline.HasValue || !imageDirection.HasValue ||
                baseline.Value.LengthSquared() < 1e-8f ||
                imageDirection.Value.LengthSquared() < (finger ? 2.25f : 16f))
                return false;

            // Preserve the existing component pointing into/out of the image plane rather
            // than claiming to recover it from a single photo. Align only the visible swing.
            var deltaParent = Quaternion.Normalize(current.Q * Quaternion.Inverse(original[name].Q));
            var currentAim = Vector3.Normalize(Vector3.Transform(baseline.Value, deltaParent));
            var cameraAim = Vector3.Transform(currentAim, inverseYaw);
            var planar = Vector2.Normalize(imageDirection.Value);
            var depth = Math.Clamp(cameraAim.Z, -.92f, .92f);
            var radial = MathF.Sqrt(1f-depth*depth);
            var desired = Vector3.Transform(new Vector3(planar*radial,depth),yaw);
            var swing = FromTo(currentAim,desired,maxAngle);
            var target = current with { Q = Quaternion.Normalize(swing*current.Q) };
            state[name] = target;
            output[name] = WriteBone(target);
            aimed++;
            if (finger) fingerCount++;
            return true;
        }

        Vector3? Span(string a,string b) =>
            original.TryGetValue(a,out var x) && original.TryGetValue(b,out var y) ? y.P-x.P : null;

        // Pelvic roll and torso lean, without moving the actor/root or scaling bones.
        Aim("j_kosi",null,Span("j_asi_a_r","j_asi_a_l"),Direction(12,11),45);
        Aim("j_sebo_a","j_kosi",Span("j_sebo_a","j_kubi"),
            Difference(Mean(11,12),Mean(5,6)),65);
        Aim("j_kubi","j_sebo_a",Span("j_kubi","j_kao"),
            Difference(Mean(5,6),Mean(1,2)),40);

        // Head roll: preserve yaw/pitch from the actor because side-view facial depth is ambiguous.
        if (original.ContainsKey("j_kao") && original.ContainsKey("j_f_eye_l") && original.ContainsKey("j_f_eye_r"))
            Aim("j_kao","j_kubi",Span("j_f_eye_r","j_f_eye_l"),Direction(2,1),30);

        foreach (var left in new[] { true,false })
        {
            var side = left ? "l" : "r";
            var shoulder = left ? 5 : 6;
            var elbow = left ? 7 : 8;
            var wrist = left ? 9 : 10;
            var hip = left ? 11 : 12;
            var knee = left ? 13 : 14;
            var ankle = left ? 15 : 16;
            var toe = left ? 17 : 20;
            var heel = left ? 19 : 22;
            var hand = left ? WholeBody.LeftHand : WholeBody.RightHand;
            string B(string stem) => stem+"_"+side;
            var collar = B("j_sako");
            var upper = B("j_ude_a");
            var fore = B("j_ude_b");
            var palm = B("j_te");
            var thigh = B("j_asi_a");
            var shin = B("j_asi_b");
            var foot = B("j_asi_d");

            // Clavicle position/orientation follows torso; keep its natural shoulder offset.
            if (original.ContainsKey(collar)) state[collar] = Inherit(collar,"j_sebo_a");
            var armParent = state.ContainsKey(collar) ? collar : "j_sebo_a";
            Aim(upper,armParent,Span(upper,fore),Direction(shoulder,elbow));
            Aim(fore,upper,Span(fore,palm),Direction(elbow,wrist));
            var palmDirection = Difference(Point(hand) ?? Point(wrist),Mean(hand+5,hand+9,hand+13,hand+17));
            // Two independent wrist/hand estimates must agree before hand fitting.
            var bodyWrist = Point(wrist);
            var handWrist = Point(hand);
            var consistentHand = bodyWrist.HasValue && handWrist.HasValue &&
                Vector2.Distance(bodyWrist.Value,handWrist.Value) < Math.Max(12f, .15f * Vector2.Distance(Point(elbow) ?? bodyWrist.Value,bodyWrist.Value));
            Aim(palm,fore,Span(palm,B("j_naka_a")),consistentHand ? palmDirection : null,100);
            Aim(thigh,"j_kosi",Span(thigh,shin),Direction(hip,knee));
            Aim(shin,thigh,Span(shin,foot),Direction(knee,ankle));
            Aim(foot,shin,Span(foot,B("j_asi_e")),Direction(heel,toe),75);

            if (!fingers || !consistentHand) continue;
            string[] stems = ["j_oya","j_hito","j_naka","j_kusu","j_ko"];
            for (var f = 0; f < stems.Length; f++)
            {
                var a = B(stems[f]+"_a");
                var b = B(stems[f]+"_b");
                var i = hand+1+f*4;
                var link = Span(a,b);
                if (!Aim(a,palm,link,Direction(i,i+1),90,true)) continue;
                // FFXIV exposes two deforming bones per digit. Fit the remaining two
                // observed joints as one distal segment, retaining the actor's local twist.
                Vector3? terminal = null;
                if (link.HasValue && original.TryGetValue(a,out var root) && original.TryGetValue(b,out var tip))
                    terminal = Vector3.Transform(link.Value,Quaternion.Normalize(tip.Q*Quaternion.Inverse(root.Q)));
                Aim(b,a,terminal,Direction(i+1,i+3),100,true);
            }
        }

        if (aimed < 8) throw new InvalidDataException("Too few valid bone directions to generate a safe preview.");
        if (fingerCount == 0 && fingers) warnings.Add("No reliable finger segments; existing finger pose retained.");
        document["Bones"] = output;
        // IPC imports all transform components but not the model transform. Only send
        // mapped bones; unmapped descendants inherit instead of being pulled back to rest.
        foreach (var key in new[] {"MainHand","OffHand","Prop","Ornament"}) document[key] = new JsonObject();
        return new(document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),aimed,fingerCount,warnings);
    }

    /// <summary>Compare relevant body/hand transforms, ignoring animated hair and equipment
    /// and harmless serialization jitter. Refit if the selected actor moves materially.</summary>
    public static bool IsSameBaseline(string before, string now, string generated)
    {
        try
        {
            var a = JsonNode.Parse(before)?["Bones"]?.AsObject();
            var b = JsonNode.Parse(now)?["Bones"]?.AsObject();
            var g = JsonNode.Parse(generated)?["Bones"]?.AsObject();
            if (a is null || b is null || g is null) return false;
            foreach (var (key, _) in g)
            {
                var old = a[key]; var fresh = b[key];
                if (old is null || fresh is null ||
                    Vector3.Distance(ReadVector(old["Position"]),ReadVector(fresh["Position"])) > .003f ||
                    Vector3.Distance(ReadVector(old["Scale"]),ReadVector(fresh["Scale"])) > .001f)
                    return false;
                var qa = ReadQuaternion(old["Rotation"]);
                var qb = ReadQuaternion(fresh["Rotation"]);
                if (qa.LengthSquared() < .5f || qb.LengthSquared() < .5f ||
                    Math.Abs(Quaternion.Dot(Quaternion.Normalize(qa),Quaternion.Normalize(qb))) < .9999f)
                    return false;
            }
            return true;
        }
        catch { return false; }
    }

    internal static Quaternion FromTo(Vector3 from, Vector3 to, float maximumDegrees)
    {
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);
        var dot = Math.Clamp(Vector3.Dot(from,to),-1f,1f);
        if (dot > .999999f) return Quaternion.Identity;
        var axis = Vector3.Cross(from,to);
        if (axis.LengthSquared() < 1e-8f)
            axis = Vector3.Cross(from,Math.Abs(from.X)<.8f ? Vector3.UnitX : Vector3.UnitY);
        var angle = Math.Min(MathF.Acos(dot),maximumDegrees*MathF.PI/180f);
        return Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis),angle));
    }

    private static float[] ReadComponents(JsonNode? node,int count)
    {
        if (node is not JsonValue value || !value.TryGetValue<string>(out var str))
            throw new InvalidDataException("Brio transform must be a comma-separated string.");
        var parts = str.Split(',',StringSplitOptions.TrimEntries);
        if (parts.Length != count) throw new InvalidDataException("Invalid Brio transform component count.");
        var result = parts.Select(x=>float.Parse(x,NumberStyles.Float,Invariant)).ToArray();
        if (result.Any(x => !float.IsFinite(x) || Math.Abs(x)>10000))
            throw new InvalidDataException("Invalid Brio transform value.");
        return result;
    }

    private static Vector3 ReadVector(JsonNode? node)
    {
        var v=ReadComponents(node,3); return new(v[0],v[1],v[2]);
    }
    private static Quaternion ReadQuaternion(JsonNode? node)
    {
        var v=ReadComponents(node,4); return new(v[0],v[1],v[2],v[3]);
    }
    private static string Format(params float[] values)
    {
        if(values.Any(x=>!float.IsFinite(x))) throw new InvalidDataException("Non-finite generated bone transform.");
        return string.Join(", ",values.Select(v=>v.ToString("R",Invariant)));
    }
    private static JsonObject WriteBone(Bone b) => new()
    {
        ["Position"]=Format(b.P.X,b.P.Y,b.P.Z),
        ["Rotation"]=Format(b.Q.X,b.Q.Y,b.Q.Z,b.Q.W),
        ["Scale"]=Format(b.S.X,b.S.Y,b.S.Z)
    };
}
