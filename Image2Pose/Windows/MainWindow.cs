using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using Dalamud.Bindings.ImGui;
using Image2Pose.Pose;
using Image2Pose.Brio;
using Dalamud.Game.ClientState.Objects.Types;

namespace Image2Pose.Windows;

internal sealed class MainWindow : Window, IDisposable
{
    private readonly IPluginLog log;
    private readonly ImagePosePipeline pipeline = new();
    private readonly BrioBridge brioBridge;
    private readonly string pluginConfigDirectory;
    private IReadOnlyList<IGameObject> brioActors = Array.Empty<IGameObject>();
    private int selectedBrioActorIndex;
    private string brioStatus = "Not checked yet.";
    private string imagePath = string.Empty;
    private string status = "Choose a reference image to begin.";
    private Task<PoseEstimate?>? analysisTask;
    private PoseEstimate? estimate;
    private bool mirror;
    private float confidenceThreshold = 0.25f;

    public MainWindow(IPluginLog log, BrioBridge brioBridge, string pluginConfigDirectory) : base("Image2Pose###Image2Pose")
    {
        this.log = log;
        this.brioBridge = brioBridge;
        this.pluginConfigDirectory = pluginConfigDirectory;
        Size = new System.Numerics.Vector2(560, 460);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        ImGui.TextWrapped("Turn a reference photo into a full-body FFXIV pose. Processing is designed to run locally.");
        ImGui.Separator();
        ImGui.Text("Reference image path");
        ImGui.SetNextItemWidth(-1);
        ImGui.InputText("##imagepath", ref imagePath, 1024);
        ImGui.TextDisabled("Enter a local PNG/JPEG path. The first analysis downloads a verified model; later runs work offline.");
        ImGui.SliderFloat("Minimum landmark confidence", ref confidenceThreshold, 0.05f, 0.95f);
        ImGui.Checkbox("Mirror left/right", ref mirror);
        if (ImGui.Button("Analyse image", new System.Numerics.Vector2(150, 0)) && analysisTask is null)
        {
            status = "Loading local pose model and analysing image...";
            var path = imagePath;
            var threshold = confidenceThreshold;
            var mirrorInput = mirror;
            analysisTask = Task.Run(() => pipeline.AnalyseAsync(
                path, threshold, mirrorInput, pluginConfigDirectory));
        }

        if (analysisTask is { IsCompleted: true })
        {
            try
            {
                estimate = analysisTask.GetAwaiter().GetResult();
                status = pipeline.LastError;
            }
            catch (Exception ex)
            {
                log.Error(ex, "Image2Pose analysis failed");
                status = ex.Message;
            }
            finally
            {
                analysisTask = null;
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Export debug landmarks"))
        {
            if (estimate is null) status = "Analyse an image first.";
            else
            {
                var exportPath = Path.Combine(pluginConfigDirectory, "last-landmarks.json");
                File.WriteAllText(exportPath, System.Text.Json.JsonSerializer.Serialize(estimate, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                status = $"Exported {estimate.Landmarks.Count} landmarks to {exportPath}";
            }
        }
        ImGui.Separator();
        if (ImGui.Button("Check Brio connection"))
        {
            if (brioBridge.TryGetActors(out var actors, out var error))
            {
                brioActors = actors;
                selectedBrioActorIndex = Math.Clamp(selectedBrioActorIndex, 0, Math.Max(0, brioActors.Count - 1));
                brioStatus = $"Connected to Brio API v2. Found {brioActors.Count} Brio actor(s).";
            }
            else
            {
                brioActors = Array.Empty<IGameObject>();
                brioStatus = error;
            }
        }
        ImGui.TextWrapped($"Brio: {brioStatus}");
        if (brioActors.Count > 0)
        {
            var actorPreview = brioActors[selectedBrioActorIndex].Name.TextValue;
            if (ImGui.BeginCombo("Brio actor", actorPreview))
            {
                for (var i = 0; i < brioActors.Count; i++)
                {
                    var selected = i == selectedBrioActorIndex;
                    if (ImGui.Selectable(brioActors[i].Name.TextValue, selected))
                        selectedBrioActorIndex = i;
                    if (selected)
                        ImGui.SetItemDefaultFocus();
                }
                ImGui.EndCombo();
            }

            if (ImGui.Button("Export selected actor pose JSON"))
            {
                if (brioBridge.TryGetPoseJson(brioActors[selectedBrioActorIndex], out var poseJson, out var error))
                {
                    var posePath = Path.Combine(pluginConfigDirectory, "brio-actor-pose.json");
                    File.WriteAllText(posePath, poseJson);
                    brioStatus = $"Exported actor pose JSON to {posePath}";
                }
                else
                {
                    brioStatus = error;
                }
            }
        }
        ImGui.Separator();
        ImGui.TextWrapped($"Status: {status}");
        ImGui.Spacing();
        if (estimate is not null)
            ImGui.Text($"Current estimate: {estimate.Landmarks.Count} landmarks from {estimate.ImageWidth} × {estimate.ImageHeight} image.");
        ImGui.Text("Pipeline status");
        ImGui.BulletText("Image selection and validation: local file path");
        ImGui.BulletText("2D body landmark inference: MoveNet Lightning ONNX (17 body joints)");
        ImGui.BulletText("3D skeleton fitting / finger articulation: pending (MoveNet is 2D and has no finger joints)");
        ImGui.BulletText("Brio IPC v2 connection and pose-import bridge: implemented; bone mapping pending");
        ImGui.Spacing();
        ImGui.TextWrapped("Image analysis now runs locally. Applying a pose is not enabled yet because 2D landmarks still need to be fitted to Brio bone transforms.");
    }

    public void Dispose() { pipeline.Dispose(); }
}
