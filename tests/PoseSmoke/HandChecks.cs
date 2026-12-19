using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using Image2Pose.Pose;

internal static class HandChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static float[] Values(JsonObject rig, string bone, string key) =>
        rig[bone]![key]!.GetValue<string>().Split(',').Select(n => float.Parse(n,CultureInfo.InvariantCulture)).ToArray();
    private static Vector3 P(JsonObject rig,string bone) => new(Values(rig,bone,"Position"));
    private static Quaternion Q(JsonObject rig,string bone)
    {
        var q=Values(rig,bone,"Rotation");
        return Quaternion.Normalize(new(q[0],q[1],q[2],q[3]));
    }

    private static string StartCurled(string json, string side)
    {
        var doc=JsonNode.Parse(json)!;
        var rig=doc["Bones"]!.AsObject();
        foreach (var digit in new[] { "j_hito","j_naka","j_kusu","j_ko" })
        {
            string a=digit+"_a_"+side, b=digit+"_b_"+side;
            var curl=Quaternion.CreateFromAxisAngle(Vector3.UnitZ,-1.5f);
            var local=Vector3.Transform(P(rig,b)-P(rig,a),Quaternion.Inverse(Q(rig,a)));
            var first=Quaternion.Normalize(Q(rig,a)*curl);
            var second=Quaternion.Normalize(first*curl);
            var joint=P(rig,a)+Vector3.Transform(local,first);
            rig[a]!["Rotation"]=FormattableString.Invariant($"{first.X}, {first.Y}, {first.Z}, {first.W}");
            rig[b]!["Position"]=FormattableString.Invariant($"{joint.X}, {joint.Y}, {joint.Z}");
            rig[b]!["Rotation"]=FormattableString.Invariant($"{second.X}, {second.Y}, {second.Z}, {second.W}");
        }
        return doc.ToJsonString();
    }

    private static PoseEstimate VSign(bool mirror)
    {
        // A cropped upper body, sloping shoulders, one raised V and one off-frame hand.
        var points=new List<PoseLandmark>();
        void Put(int id,float x,float y) => points.Add(new(id,mirror ? 1-x/256 : x/256,y/450, .92f));
        void Pair(int id,float lx,float ly,float rx,float ry)
        {
            Put(mirror?id+1:id,lx,ly);
            Put(mirror?id:id+1,rx,ry);
        }
        Pair(1,182,106,151,95); Pair(5,215,225,65,189); Pair(7,231,366,19,321); Pair(9,223,444,36,201);
        (int X,int Y)[] hand=[
            (45,193), (52,182),(51,175),(39,173),(32,173),
            (47,160),(50,143),(52,127),(54,110),
            (37,159),(32,142),(26,125),(21,110),
            (28,163),(24,154),(26,164),(31,175),
            (19,168),(16,161),(18,171),(24,180)
        ];
        for(int i=0;i<hand.Length;i++) Put((mirror?91:112)+i,hand[i].X,hand[i].Y);
        int other=mirror?112:91;
        Put(other,223,441); Put(other+5,220,445); Put(other+8,53,105); Put(other+17,34,190);
        return new(points,256,450,mirror);
    }

    public static void Gesture(string baseJson)
    {
        foreach(var mirror in new[]{false,true})
        {
            var pose=VSign(mirror);
            var side=mirror?"l":"r";
            var other=mirror?"r":"l";
            int start=mirror ? 91 : 112;
            var hand=HandObservation.Read(pose,start,.15f) ?? throw new Exception("Visible hand lost");
            Check(HandObservation.Read(pose,mirror?112:91,.15f)==null,"Scattered hand was accepted");
            var (min,max)=hand.Crop(pose.ImageWidth,pose.ImageHeight);
            foreach(var p in pose.Landmarks.Where(p=>hand.Points.ContainsKey(p.Index)))
                Check(p.X>=min.X && p.X<=max.X && p.Y>=min.Y && p.Y<=max.Y,"Hand crop lost a joint");
            var moved=pose.MovePoint(start+8,new(.4f,.2f));
            Check(moved.Point(start+8,.15f)==new Vector2(102.4f,-90) &&
                moved.Point(start+8,.15f)!=pose.Point(start+8,.15f),"Manual point adjustment failed");
            Check(HandObservation.Read(pose.MovePoint(start,new(.5f,.1f)),start,.15f)==null,"Mismatched wrist accepted");
            var partial = pose with { Landmarks = pose.Landmarks.Where(p=>p.Index!=start+13).ToArray() };
            Check(HandObservation.Read(partial,start,.15f)!=null,"One obscured knuckle rejected a usable hand");

            var curled=StartCurled(baseJson,side);
            var original=JsonNode.Parse(curled)!["Bones"]!.AsObject();
            foreach (var yaw in new[]{0f,30f})
            {
                var result=BrioRetargeter.Generate(pose,curled,.15f,yaw,true);
                var rig=JsonNode.Parse(result.Json)!["Bones"]!.AsObject();
                Check(result.FingerBones==10 && !rig.ContainsKey("j_te_"+other),"Wrong hand fitted");
                Check(!rig.Any(k=>k.Key=="j_kosi" || k.Key.StartsWith("j_asi_")),"Cropped photo changed the lower body");
                var view=Quaternion.CreateFromAxisAngle(Vector3.UnitY,-yaw*MathF.PI/180);
                Vector2 Screen(Vector3 point) { var v=Vector3.Transform(point,view); return new(v.X,v.Y); }
                var shoulders=Screen(P(rig,"j_ude_a_l")-P(rig,"j_ude_a_r"));
                var expected=(pose.Point(5,.15f)-pose.Point(6,.15f))!.Value;
                Check(Vector2.Dot(Vector2.Normalize(shoulders),Vector2.Normalize(expected))>.998f,"Shoulder slope lost");
                var width=Screen(P(rig,"j_ko_a_"+side)-P(rig,"j_hito_a_"+side));
                Check(Vector2.Dot(width,Vector2.Normalize(hand.Across))>.048f,"Palm edge-on or flipped");
                var directions=new List<Vector2>();
                foreach (var (digit,offset) in new[]{("j_hito",5),("j_naka",9),("j_kusu",13),("j_ko",17)})
                {
                    string a=digit+"_a_"+side, b=digit+"_b_"+side;
                    var proximal=P(rig,b)-P(rig,a);
                    Check(Math.Abs(proximal.Length()-Vector3.Distance(P(original,b),P(original,a)))<.0001f,"Changed finger length");
                    Check(Vector3.Dot(Vector3.Normalize(proximal),Vector3.Transform(Vector3.UnitX,Q(rig,a)))>.999f,"Position/rotation mismatch");
                    var distal=Vector3.Transform(Vector3.UnitX,Q(rig,b));
                    if (offset>=13)
                    {
                        Check(Vector2.Dot(Screen(distal),Vector2.Normalize(hand.Forward)) < -.65f,"Folded digit extended");
                        continue;
                    }
                    var line=Vector2.Normalize((hand[offset+3]-hand[offset])!.Value);
                    var actual=Screen(Vector3.Normalize(proximal));
                    Check(Vector2.Dot(line,actual)>.99f && Vector2.Dot(line,Screen(distal))>.99f,"Extended finger still curled or misaligned");
                    directions.Add(actual);
                }
                Check(Vector2.Dot(directions[0],directions[1])<.96f,"V fingers collapsed together");
            }
        }
        Console.WriteLine("Raised V from curled fingers passed on both sides at 0 and 30 degrees, including shoulder slope, knuckle spread, bent digits, hand crops and omitted lower body.");
    }

    public static void OpenHand(PoseEstimate pose,string baseJson)
    {
        var result=BrioRetargeter.Generate(pose,baseJson,.25f,0,true,true);
        var rig=JsonNode.Parse(result.Json)!["Bones"]!.AsObject();
        Check(result.FingerBones==10 && !rig.ContainsKey("j_te_l") && !rig.ContainsKey("j_kosi"),"Open-hand selection failed");
        var hand=HandObservation.Read(pose,112,.25f)!;
        foreach(var (name,i) in new[]{("hito",5),("naka",9),("kusu",13),("ko",17)})
        {
            var d=Vector3.Normalize(P(rig,"j_"+name+"_b_r")-P(rig,"j_"+name+"_a_r"));
            var target=Vector2.Normalize((hand[i+3]-hand[i])!.Value);
            Check(Vector2.Dot(new Vector2(d.X,d.Y),target)>.98f,"Open hand projection error");
        }
        Console.WriteLine("Real open-hand photo passed projected finger directions and upper-body retargeting.");
    }
}
