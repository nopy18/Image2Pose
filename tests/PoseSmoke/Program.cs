using Image2Pose.Pose;
using System.Text.Json;

if (args.Length < 2) throw new ArgumentException("Usage: PoseSmoke IMAGE CONFIG_DIR [ACTOR_POSE_JSON]");
using var pipeline = new ImagePosePipeline();
var analysis = await pipeline.AnalyseAsync(args[0], false, args[1]);
var pose = analysis.Estimate;
if (pose.Landmarks.Count != WholeBody.Count) throw new Exception("Expected 133 keypoints.");
const float threshold = .25f;
var body = pose.Landmarks.Count(p => p.Index < 17 && p.IsUsable(threshold));
var feet = pose.Landmarks.Count(p => p.Index is >= 17 and < 23 && p.IsUsable(threshold));
var face = pose.Landmarks.Count(p => p.Index is >= 23 and < WholeBody.LeftHand && p.IsUsable(threshold));
var left = pose.Landmarks.Count(p => p.Index is >= WholeBody.LeftHand and < WholeBody.RightHand && p.IsUsable(threshold));
var right = pose.Landmarks.Count(p => p.Index >= WholeBody.RightHand && p.IsUsable(threshold));
Console.WriteLine($"Image {pose.ImageWidth}x{pose.ImageHeight}: body {body}/17; feet {feet}/6; face {face}/68; left hand {left}/21; right hand {right}/21 (score >= {threshold}).");
var handOnly=args.Contains("--hand-only");
if (!handOnly && body < 12) throw new Exception("Body landmark coverage is below smoke-test target.");
if (handOnly && Math.Max(left,right)<18) throw new Exception("Visible hand coverage is below smoke-test target.");
if (args.Contains("--known-reference"))
{
    // Approximate image-space landmarks read visually from the public MediaPipe test photograph.
    // More useful than merely counting high-scoring predictions; these are not formal annotations.
    var expected=new Dictionary<int,(float X,float Y)>
    {
        [5]=(543,320),[6]=(455,325),[7]=(625,326),[8]=(375,317),
        [9]=(695,314),[10]=(302,306),[11]=(520,465),[12]=(462,465),
        [13]=(606,547),[14]=(352,490),[15]=(708,616),[16]=(346,617)
    };
    foreach(var (index,xy) in expected)
    {
        var actual=pose.Point(index,threshold) ?? throw new Exception($"Missing reference landmark {index}");
        if (System.Numerics.Vector2.Distance(actual,new(xy.X,-xy.Y))>35)
            throw new Exception($"Reference landmark {index} deviates from visible joint by >35 px.");
    }
    if(left<18||right<18) throw new Exception("Reference hands were not detected.");
    Console.WriteLine("Visible body reference: 12/12 checked joints within 35 px of visually checked positions.");
}
File.WriteAllText(Path.Combine(args[1], "landmarks.json"), JsonSerializer.Serialize(pose, new JsonSerializerOptions { WriteIndented = true }));
File.WriteAllBytes(Path.Combine(args[1], "preview.rgba"), analysis.PreviewRgba);
Console.WriteLine($"Preview: {analysis.PreviewWidth}x{analysis.PreviewHeight}");

if (handOnly && args.Length >= 4 && File.Exists(args[2])) HandChecks.OpenHand(pose,File.ReadAllText(args[2]));
if (args.Length >= 3 && !handOnly)
{
    var baseJson=File.ReadAllText(args[2]);
    HandChecks.Gesture(baseJson);
    var result=BrioRetargeter.Generate(pose,baseJson,threshold,0,true);
    var upper=BrioRetargeter.Generate(pose,baseJson,threshold,0,true,true);
    var upperBones=System.Text.Json.Nodes.JsonNode.Parse(upper.Json)!["Bones"]!.AsObject();
    if (upperBones.Any(k => k.Key == "j_kosi" || k.Key.StartsWith("j_asi_")) || upper.FingerBones != result.FingerBones)
        throw new Exception("Upper-body mode changed the hips, legs or finger coverage.");
    var original=System.Text.Json.Nodes.JsonNode.Parse(baseJson)!["Bones"]!.AsObject();
    var fitted=System.Text.Json.Nodes.JsonNode.Parse(result.Json)!["Bones"]!.AsObject();
    if (result.AimedBones != fitted.Count || result.AimedBones < 16 || result.FingerBones < 4)
        throw new Exception($"Retarget coverage unexpectedly low: {result.AimedBones} ({result.FingerBones} fingers).");
    float[] Components(System.Text.Json.Nodes.JsonNode? n)=>n!.GetValue<string>().Split(',').Select(s=>float.Parse(s,System.Globalization.CultureInfo.InvariantCulture)).ToArray();
    System.Numerics.Vector3 Vec(System.Text.Json.Nodes.JsonNode? n)
    {
        var a=Components(n);return new(a[0],a[1],a[2]);
    }
    foreach (var (name,bone) in fitted)
    {
        var q=Components(bone!["Rotation"]);
        if (q.Any(x=>!float.IsFinite(x)) || Math.Abs(q.Sum(x=>x*x)-1)>.0001)
            throw new Exception($"Invalid quaternion for {name}");
        if (System.Numerics.Vector3.Distance(Vec(bone["Scale"]),Vec(original[name]!["Scale"]))>.00001)
            throw new Exception($"Scale changed for {name}");
        if (Components(bone["Position"]).Any(x=>!float.IsFinite(x)))
            throw new Exception($"Invalid position for {name}");
    }
    foreach(var side in new[]{"l","r"})
    foreach(var (a,b) in new[]{("j_ude_a","j_ude_b"),("j_ude_b","j_te"),("j_asi_a","j_asi_b"),("j_asi_b","j_asi_d")})
    {
        var aa=a+"_"+side;var bb=b+"_"+side;
        if(fitted[aa] is null||fitted[bb] is null) continue;
        var before=System.Numerics.Vector3.Distance(Vec(original[aa]!["Position"]),Vec(original[bb]!["Position"]));
        var after=System.Numerics.Vector3.Distance(Vec(fitted[aa]!["Position"]),Vec(fitted[bb]!["Position"]));
        if(Math.Abs(before-after)>.0001) throw new Exception($"Limb length changed for {aa}->{bb}.");
    }
    if (!BrioRetargeter.IsSameBaseline(baseJson,baseJson,result.Json)) throw new Exception("Matching baseline rejected.");
    var different=System.Text.Json.Nodes.JsonNode.Parse(baseJson)!;
    different["Bones"]!["j_ude_a_l"]!["Position"]="10, 10, 10";
    if (BrioRetargeter.IsSameBaseline(baseJson,different.ToJsonString(),result.Json)) throw new Exception("Changed baseline accepted.");
    foreach (var (a,b,from,to) in new[]
    {
        ("j_ude_a_l","j_ude_b_l",5,7),("j_ude_b_l","j_te_l",7,9),
        ("j_ude_a_r","j_ude_b_r",6,8),("j_ude_b_r","j_te_r",8,10),
        ("j_asi_a_l","j_asi_b_l",11,13),("j_asi_b_l","j_asi_d_l",13,15),
        ("j_asi_a_r","j_asi_b_r",12,14),("j_asi_b_r","j_asi_d_r",14,16)
    })
    {
        if (fitted[a] is null || fitted[b] is null || !pose.Point(from,threshold).HasValue || !pose.Point(to,threshold).HasValue) continue;
        var d=Vec(fitted[b]!["Position"])-Vec(fitted[a]!["Position"]);
        var actual=System.Numerics.Vector2.Normalize(new(d.X,d.Y));
        var expected=System.Numerics.Vector2.Normalize(pose.Point(to,threshold)!.Value-pose.Point(from,threshold)!.Value);
        if (System.Numerics.Vector2.Dot(actual,expected)<.95f)
            throw new Exception($"Retargeted projected direction disagrees with observed segment {a}->{b}.");
    }
    File.WriteAllText(Path.Combine(args[1],"generated.pose"),result.Json);
    Console.WriteLine($"Retarget: {result.AimedBones} normalized bone rotations, {result.FingerBones} finger bones; finite positions, preserved scales and tested limb lengths.");
    foreach(var w in result.Warnings) Console.WriteLine(w);
    try { BrioRetargeter.Generate(pose,"{\"Bones\":{}}",threshold,0,true); throw new Exception("Invalid skeleton accepted."); }
    catch(InvalidDataException) { Console.WriteLine("Invalid skeleton correctly rejected."); }

    var noFingers=BrioRetargeter.Generate(pose,baseJson,threshold,0,false);
    if(noFingers.FingerBones!=0) throw new Exception("Finger toggle not respected.");
    try
    {
        BrioRetargeter.Generate(pose with { Landmarks=Array.Empty<PoseLandmark>() },baseJson,threshold,0,true);
        throw new Exception("Empty landmarks accepted.");
    }
    catch(InvalidDataException) { Console.WriteLine("Empty landmarks correctly rejected."); }
}

// Check mirror orientation on the same input (the preview pixels and landmark coordinates
// must both flip; the network is not expected to be perfectly mirror-equivariant).
var mirrored=await pipeline.AnalyseAsync(args[0],true,args[1]);
if(!mirrored.Estimate.Mirrored) throw new Exception("Mirror flag not retained.");
for(var y=0;y<analysis.PreviewHeight;y+=17)
for(var x=0;x<analysis.PreviewWidth;x+=17)
for(var c=0;c<4;c++)
{
    var expected=analysis.PreviewRgba[(y*analysis.PreviewWidth+x)*4+c];
    var got=mirrored.PreviewRgba[(y*analysis.PreviewWidth+analysis.PreviewWidth-1-x)*4+c];
    if(Math.Abs(expected-got)>1) throw new Exception("Preview mirror mismatch.");
}
Console.WriteLine("Mirrored preview pixel test passed.");
if(args.Contains("--known-reference"))
{
    foreach(var (a,b) in new[]{(5,6),(7,8),(9,10),(11,12),(13,14),(15,16)})
    {
        var p=pose.Point(a,threshold) ?? throw new Exception("Missing original bilateral point.");
        var q=mirrored.Estimate.Point(b,threshold) ?? throw new Exception("Missing mirrored bilateral point.");
        if(System.Numerics.Vector2.Distance(new(pose.ImageWidth-p.X,p.Y),q)>45)
            throw new Exception($"Mirrored landmark mismatch for {a}/{b}.");
    }
    Console.WriteLine("Mirrored bilateral landmark check passed.");
}
var opposite=BrioRetargeter.FromTo(System.Numerics.Vector3.UnitX,-System.Numerics.Vector3.UnitX,180);
if(System.Numerics.Vector3.Distance(System.Numerics.Vector3.Transform(System.Numerics.Vector3.UnitX,opposite),-System.Numerics.Vector3.UnitX)>.0001)
    throw new Exception("Antiparallel quaternion regression.");

