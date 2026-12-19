using Dalamud.Interface.Windowing;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Game.ClientState.Objects.Types;
using Image2Pose.Pose;
using Image2Pose.Brio;
using System.Numerics;
using System.Text.Json;

namespace Image2Pose.Windows;

internal sealed class MainWindow : Window, IDisposable
{
    private readonly IPluginLog log;
    private readonly ITextureProvider textures;
    private readonly INotificationManager notifications;
    private readonly FileDialogManager imageDialog = new();
    private string? firstFolder = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
    private readonly ImagePosePipeline pipeline = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly BrioBridge brio;
    private readonly string configDir;
    private IReadOnlyList<BrioActor> actors = [];
    private const int MaxActorRetries = 5;
    private long? nextActorCheck;
    private int retriesLeft;
    private int manualChecks;
    private int selectedActor;
    private string connectionStatus = "";
    private string brioStatus = "";
    private string imagePath = "";
    private string analysedPath = "";
    private string status = "Import a full-body photo of one person to start analysis.";
    private Task<PoseAnalysis>? task;
    private PoseEstimate? estimate;
    private IDalamudTextureWrap? preview;
    private bool mirror;
    private bool showBody = true, showHands = true, showFace, handCloseups;
    private bool fitFingers = true;
    private float threshold = .35f;
    private float viewYaw;
    private RetargetResult? generated;
    private IGameObject? generatedActor;
    private string? baseline;
    private IGameObject? undoActor;
    private string? undoJson;

    public MainWindow(IPluginLog log, ITextureProvider textures, INotificationManager notifications, BrioBridge brio, string configDir)
        : base("Image2Pose###Image2Pose")
    {
        this.log = log;
        this.textures = textures;
        this.notifications = notifications;
        this.brio = brio;
        this.configDir = configDir;
        Size = new Vector2(680, 860);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void OnGPoseChanged(bool active)
    {
        // Run even when the window is closed. References and undo data belong to one GPose session.
        Invalidate();
        actors = [];
        selectedActor = 0;
        undoActor = null;
        undoJson = null;
        nextActorCheck = active ? Environment.TickCount64 : null;
        retriesLeft = active ? MaxActorRetries : 0;
        brioStatus = "";
        connectionStatus = active ? "Waiting for Brio actors..." : "Check Brio here or enter GPose to select an actor.";
    }

    private void CheckBrio(bool manual, long now)
    {
        if (!manual && (nextActorCheck is null || now < nextActorCheck)) return;
        if (manual) retriesLeft = MaxActorRetries;
        nextActorCheck = null;
        var previous = actors.Count > 0 ? actors[selectedActor].Target : null;
        actors = brio.CheckConnection(out var message, out var state);
        selectedActor = 0;
        for (var i = 0; i < actors.Count; i++)
            if (ReferenceEquals(actors[i].Target, previous)) selectedActor = i;
        if (actors.Count == 0 || !ReferenceEquals(actors[selectedActor].Target, previous))
        {
            Invalidate();
            brioStatus = "";
        }
        if (state == BrioConnection.WaitingForActors)
        {
            if (retriesLeft > 0)
            {
                retriesLeft--;
                nextActorCheck = now + 1000;
                message += " Retrying in 1 second.";
            }
            else message += " Check again when the actor appears in Brio.";
        }

        var label = manual ? $"Check #{++manualChecks}" : "Auto check";
        connectionStatus = $"{label} ({DateTime.Now:HH:mm:ss})  {message}";
        if (!manual) return;
        log.Information("{Result}", connectionStatus);
        notifications.AddNotification(new Notification
        {
            Title = $"Image2Pose - Brio check #{manualChecks}",
            Content = message,
            Type = state switch
            {
                BrioConnection.Failed => NotificationType.Error,
                BrioConnection.WaitingForActors => NotificationType.Info,
                _ => NotificationType.Success
            },
            InitialDuration = TimeSpan.FromSeconds(4)
        });
    }

    private void ClearAnalysis()
    {
        Invalidate();
        brioStatus = "";
        estimate = null;
        preview?.Dispose();
        preview = null;
        analysedPath = "";
        status = "Choose Analyse image to update the overlay.";
    }

    private void StartAnalysis()
    {
        if (task is not null) return;
        ClearAnalysis();
        var path = imagePath.Trim().Trim('"');
        if (path.Length == 0)
        {
            status = "Import an image or paste its file path first.";
            return;
        }
        analysedPath = path;
        var flip = mirror;
        status = "Analysing locally. First use downloads the verified 134 MB model. Later runs are offline.";
        task = Task.Run(() => pipeline.AnalyseAsync(path, flip, configDir, lifetime.Token));
    }

    private void OnImageSelected(bool accepted, List<string> paths)
    {
        if (!accepted || paths.Count != 1 || string.IsNullOrWhiteSpace(paths[0]) || task is not null) return;
        imagePath = paths[0];
        StartAnalysis();
    }

    public override void OnClose() => imageDialog.Reset();

    public override void Draw()
    {
        PollAnalysis();
        CheckBrio(ImGui.Button("Check Brio connection"), Environment.TickCount64);
        ImGui.TextWrapped(connectionStatus);
        ImGui.Separator();
        ImGui.BeginDisabled(task is not null);
        var import = ImGui.Button("Import image...");
        ImGui.SameLine();
        ImGui.TextDisabled("PNG, JPG, JPEG or BMP");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##path", "Or paste a local file path", ref imagePath, 32768)) ClearAnalysis();
        if (ImGui.Checkbox("Mirror image", ref mirror)) ClearAnalysis();
        ImGui.SameLine();
        if (ImGui.Button("Analyse image")) StartAnalysis();
        ImGui.EndDisabled();
        try
        {
            if (import)
            {
                imageDialog.OpenFileDialog("Import reference image", "Images{.png,.jpg,.jpeg,.bmp}",
                    OnImageSelected, 1, startPath: string.IsNullOrEmpty(firstFolder) ? null : firstFolder, isModal: true);
                firstFolder = null; // The picker remembers the last directory on subsequent opens.
            }
            imageDialog.Draw();
        }
        catch (Exception ex)
        {
            imageDialog.Reset();
            log.Error(ex, "Image2Pose file picker failed");
            status = "Could not open the image picker. Paste a file path above and click Analyse image.";
        }
        ImGui.TextWrapped(status);

        if (estimate is not null)
        {
            if (ImGui.SliderFloat("Minimum landmark score",ref threshold,.05f,.95f)) Invalidate();
            ImGui.Checkbox("Body / feet",ref showBody);
            ImGui.SameLine();
            ImGui.Checkbox("Hands",ref showHands);
            ImGui.SameLine();
            ImGui.Checkbox("Face",ref showFace);
            DrawPreview(estimate);
            ImGui.Checkbox("Zoom into both hands",ref handCloseups);
            if(handCloseups && preview is not null)
            {
                DrawHandDetail(estimate,WholeBody.LeftHand,"Left hand",new Vector4(1,.82f,.20f,1));
                ImGui.SameLine();
                DrawHandDetail(estimate,WholeBody.RightHand,"Right hand",new Vector4(1,.34f,.67f,1));
            }
            int Count(int first,int exclusive) => estimate.Landmarks.Count(p => p.Index >= first && p.Index < exclusive && p.IsUsable(threshold));
            ImGui.Text($"Body {Count(0,17)}/17   Feet {Count(17,23)}/6   Face {Count(23,91)}/68");
            ImGui.Text($"Left hand {Count(91,112)}/21   Right hand {Count(112,133)}/21");
            if (ImGui.Button("Export landmarks JSON"))
                TryFileAction(() => Save("last-landmarks.json",JsonSerializer.Serialize(estimate,new JsonSerializerOptions { WriteIndented=true })));
        }

        ImGui.Separator();
        ImGui.Text("Retarget to Brio");
        ImGui.TextWrapped("Experimental 2.5D fitting. Start with a neutral humanoid actor, preferably in a T-pose or A-pose. Hidden depth and axial twist are retained approximately; check the resulting pose.");
        if (brioStatus.Length > 0) ImGui.TextWrapped(brioStatus);
        if (actors.Count > 0)
        {
            if (ImGui.BeginCombo("Target actor",actors[selectedActor].Label))
            {
                for (var i=0; i<actors.Count; i++)
                {
                    if (ImGui.Selectable($"{actors[i].Label}##actor{i}",i==selectedActor))
                    { selectedActor=i; Invalidate(); }
                    if (i==selectedActor) ImGui.SetItemDefaultFocus();
                }
                ImGui.EndCombo();
            }
            if (ImGui.SliderFloat("Reference view yaw",ref viewYaw,-180,180,"%.0f deg")) Invalidate();
            ImGui.TextDisabled("0 = front-facing reference; adjust for side-facing references.");
            if (ImGui.Checkbox("Fit individual finger bones",ref fitFingers)) Invalidate();

            var actor=actors[selectedActor].Target;
            if (ImGui.Button("Export current actor pose"))
            {
                if (brio.TryGetPoseJson(actor,out var json,out var error))
                    TryFileAction(() => Save("brio-actor-pose.json",json));
                else brioStatus=error;
            }

            var current = estimate is not null && estimate.Mirrored == mirror &&
                string.Equals(analysedPath,imagePath.Trim().Trim('"'),StringComparison.Ordinal) && task is null;
            if (!current) ImGui.TextDisabled("Analyse the current image and mirror setting first.");
            ImGui.BeginDisabled(!current);
            if (ImGui.Button("Generate pose preview JSON") && current)
                Generate(actor);
            ImGui.EndDisabled();

            if (generated is not null && ReferenceEquals(generatedActor,actor))
            {
                ImGui.TextWrapped($"Generated {generated.AimedBones} model-space bone targets ({generated.FingerBones} finger bones). No actor changes yet.");
                if (generated.Warnings.Count>0)
                    ImGui.TextWrapped(string.Join("; ",generated.Warnings));
                if (ImGui.Button("Export generated .pose"))
                    TryFileAction(() => Save("image2pose-generated.pose",generated.Json));
                ImGui.SameLine();
                if (ImGui.Button("Apply experimental pose to selected actor"))
                    ImGui.OpenPopup("Confirm Image2Pose application");
                if (ImGui.BeginPopupModal("Confirm Image2Pose application",ImGuiWindowFlags.AlwaysAutoResize))
                {
                    ImGui.TextWrapped("Apply to the selected GPose actor? Save the current pose as an undo backup first.");
                    if (ImGui.Button("Apply"))
                    {
                        Apply(actor);
                        ImGui.CloseCurrentPopup();
                    }
                    ImGui.SameLine();
                    if (ImGui.Button("Cancel")) ImGui.CloseCurrentPopup();
                    ImGui.EndPopup();
                }
            }

            if (undoJson is not null && ReferenceEquals(undoActor,actor) && ImGui.Button("Restore pre-apply pose"))
            {
                if (brio.TryApplyPoseJson(actor,undoJson,out var error))
                { brioStatus="Brio accepted the restore request."; undoJson=null; undoActor=null; Invalidate(); }
                else brioStatus=error;
            }
        }
    }

    private void PollAnalysis()
    {
        if (task is not { IsCompleted: true }) return;
        try
        {
            var result=task.GetAwaiter().GetResult();
            estimate=result.Estimate;
            status=$"Analysis complete: {estimate.ImageWidth} × {estimate.ImageHeight}; 133 candidate landmarks.";
            try
            {
                preview=textures.CreateFromRaw(RawImageSpecification.Rgba32(result.PreviewWidth,result.PreviewHeight),
                    result.PreviewRgba,"Image2Pose reference");
            }
            catch (Exception ex)
            {
                log.Error(ex,"Could not create Image2Pose preview texture");
                status+=" Preview texture unavailable; landmark skeleton still shown.";
            }
        }
        catch(Exception ex)
        {
            estimate=null;
            status=$"Analysis failed: {ex.Message}";
            log.Error(ex,"Image2Pose inference failed");
        }
        finally { task=null; }
    }

    private void DrawPreview(PoseEstimate pose)
    {
        var width=Math.Max(100,ImGui.GetContentRegionAvail().X);
        var scale=Math.Min(width/pose.ImageWidth,420f/pose.ImageHeight);
        var size=new Vector2(pose.ImageWidth*scale,pose.ImageHeight*scale);
        var origin=ImGui.GetCursorScreenPos();
        if (preview is not null) ImGui.Image(preview.Handle,size);
        else ImGui.Dummy(size);
        var draw=ImGui.GetWindowDrawList();
        var bodyColor=ImGui.GetColorU32(new Vector4(.18f,.91f,1,1));
        var leftColor=ImGui.GetColorU32(new Vector4(1,.82f,.20f,1));
        var rightColor=ImGui.GetColorU32(new Vector4(1,.34f,.67f,1));
        var faceColor=ImGui.GetColorU32(new Vector4(1,1,1,1));
        var outline=ImGui.GetColorU32(new Vector4(0,0,0,.85f));
        var points=pose.Landmarks.Where(p=>p.IsUsable(threshold)).ToDictionary(p=>p.Index);
        Vector2 Pixel(PoseLandmark p)=>origin+new Vector2(p.X*size.X,p.Y*size.Y);
        void Edge(int a,int b,uint color)
        {
            if(!points.TryGetValue(a,out var x)||!points.TryGetValue(b,out var y)) return;
            draw.AddLine(Pixel(x),Pixel(y),outline,4);
            draw.AddLine(Pixel(x),Pixel(y),color,2);
        }
        if(showBody) foreach(var (a,b) in WholeBody.BodyEdges) Edge(a,b,bodyColor);
        if(showHands)
        {
            foreach(var (a,b) in WholeBody.HandEdges(WholeBody.LeftHand)) Edge(a,b,leftColor);
            foreach(var (a,b) in WholeBody.HandEdges(WholeBody.RightHand)) Edge(a,b,rightColor);
        }
        var hovered=ImGui.IsItemHovered();
        var mouse=ImGui.GetMousePos();
        PoseLandmark? closest=null;
        var best=9f*9f;
        foreach(var p in points.Values)
        {
            if((p.Index<23&&!showBody)||(p.Index is >=23 and <91&&!showFace)||(p.Index>=91&&!showHands)) continue;
            var color=p.Index<23?bodyColor:p.Index<91?faceColor:p.Index<112?leftColor:rightColor;
            var radius=p.Index<23?4f:p.Index<91?1.8f:2.5f;
            var at=Pixel(p);
            draw.AddCircleFilled(at,radius+1,outline);
            draw.AddCircleFilled(at,radius,color);
            var distance=Vector2.DistanceSquared(at,mouse);
            if(hovered&&distance<best) {best=distance;closest=p;}
        }
        if(closest is not null) ImGui.SetTooltip($"{WholeBody.Name(closest.Index)} | score {closest.Confidence:F2}");
        ImGui.TextDisabled("Cyan: body/feet   Yellow: left hand   Pink: right hand");
    }

    private void DrawHandDetail(PoseEstimate pose,int start,string label,Vector4 rgba)
    {
        var hand=pose.Landmarks.Where(p=>p.Index>=start&&p.Index<start+21&&p.IsUsable(threshold)).ToArray();
        ImGui.BeginGroup();
        ImGui.Text(label);
        if(hand.Length<3)
        {
            ImGui.TextDisabled("Not enough visible joints");
            ImGui.EndGroup();
            return;
        }
        var w=pose.ImageWidth;var h=pose.ImageHeight;
        var minX=hand.Min(p=>p.X)*w;var maxX=hand.Max(p=>p.X)*w;
        var minY=hand.Min(p=>p.Y)*h;var maxY=hand.Max(p=>p.Y)*h;
        var crop=Math.Clamp(Math.Max(maxX-minX,maxY-minY)*1.45f,Math.Min(48,Math.Min(w,h)),Math.Min(w,h));
        var x=Math.Clamp((minX+maxX-crop)/2,0,w-crop);
        var y=Math.Clamp((minY+maxY-crop)/2,0,h-crop);
        var uv0=new Vector2(x/w,y/h);var uv1=new Vector2((x+crop)/w,(y+crop)/h);
        var size=new Vector2(144,144);
        var origin=ImGui.GetCursorScreenPos();
        ImGui.Image(preview!.Handle,size,uv0,uv1);
        var draw=ImGui.GetWindowDrawList();
        var points=hand.ToDictionary(p=>p.Index);
        var color=ImGui.GetColorU32(rgba);
        var outline=ImGui.GetColorU32(new Vector4(0,0,0,.85f));
        Vector2 At(PoseLandmark p)=>origin+new Vector2((p.X*w-x)/crop*size.X,(p.Y*h-y)/crop*size.Y);
        foreach(var (a,b) in WholeBody.HandEdges(start))
        {
            if(!points.TryGetValue(a,out var first)||!points.TryGetValue(b,out var second)) continue;
            draw.AddLine(At(first),At(second),outline,4);
            draw.AddLine(At(first),At(second),color,2);
        }
        var hover=ImGui.IsItemHovered();var mouse=ImGui.GetMousePos();
        PoseLandmark? nearest=null;var best=49f;
        foreach(var p in hand)
        {
            var pos=At(p);draw.AddCircleFilled(pos,4,outline);draw.AddCircleFilled(pos,2.8f,color);
            var dist=Vector2.DistanceSquared(pos,mouse);if(hover&&dist<best){best=dist;nearest=p;}
        }
        if(nearest is not null) ImGui.SetTooltip($"{WholeBody.Name(nearest.Index)} | score {nearest.Confidence:F2}");
        ImGui.EndGroup();
    }

    private void Generate(IGameObject actor)
    {
        Invalidate();
        if (estimate is null) return;
        if (!brio.TryGetPoseJson(actor,out var json,out var error)) {brioStatus=error;return;}
        try
        {
            generated=BrioRetargeter.Generate(estimate,json,threshold,viewYaw,fitFingers);
            generatedActor=actor;
            baseline=json;
            brioStatus="Pose JSON ready for inspection/export. Apply only when satisfied with the landmark overlay.";
        }
        catch(Exception ex) { brioStatus=$"Fitting failed: {ex.Message}"; }
    }

    private void Apply(IGameObject actor)
    {
        if(generated is null||baseline is null||!ReferenceEquals(generatedActor,actor)) return;
        if (!brio.TryGetPoseJson(actor,out var fresh,out var error)) {brioStatus=error;return;}
        try
        {
            // A fresh capture avoids applying targets based on a changed stance. The
            // user must regenerate if actor bone positions/rotations have changed.
            if (!BrioRetargeter.IsSameBaseline(baseline,fresh,generated.Json))
            { Invalidate(); brioStatus="Actor pose changed after generation. Freeze the actor and regenerate."; return; }
            Directory.CreateDirectory(configDir);
            File.WriteAllText(Path.Combine(configDir,"image2pose-before-apply.pose"),fresh);
            if (brio.TryApplyPoseJson(actor,generated.Json,out error))
            {
                undoActor=actor;undoJson=fresh;
                brioStatus="Brio accepted the experimental pose request. Inspect it in GPose; restore if needed.";
                Invalidate();
            }
            else brioStatus=error;
        }
        catch(Exception ex) {brioStatus=$"Could not safely apply: {ex.Message}";}
    }

    private void Invalidate() {generated=null;generatedActor=null;baseline=null;}
    private void TryFileAction(Func<string> action)
    {
        try {status=action();} catch(Exception ex) {status=$"Export failed: {ex.Message}";}
    }
    private string Save(string name,string content)
    {
        Directory.CreateDirectory(configDir);
        var path=Path.Combine(configDir,name);
        File.WriteAllText(path,content);
        return $"Saved {path}";
    }

    public void Dispose()
    {
        imageDialog.Reset();
        lifetime.Cancel();
        try {task?.GetAwaiter().GetResult();} catch { }
        preview?.Dispose();
        pipeline.Dispose();
        lifetime.Dispose();
    }
}
