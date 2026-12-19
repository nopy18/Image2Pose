using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using Dalamud.Bindings.ImGui;
using Image2Pose.Pose;

namespace Image2Pose.Windows;

internal sealed class MainWindow : Window, IDisposable
{
    private readonly IPluginLog log;
    private readonly ImagePosePipeline pipeline = new();
    private string imagePath = string.Empty;
    private string status = "Choose a reference image to begin.";
    private PoseEstimate? estimate;
    private bool mirror;
    private float confidenceThreshold = 0.25f;

    public MainWindow(IPluginLog log) : base("Image2Pose###Image2Pose")
    {
        this.log = log;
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
        ImGui.TextDisabled("Enter a local PNG/JPEG path. A native file picker will be added in the next milestone.");
        ImGui.SliderFloat("Minimum landmark confidence", ref confidenceThreshold, 0.05f, 0.95f);
        ImGui.Checkbox("Mirror left/right", ref mirror);
        if (ImGui.Button("Analyse image", new System.Numerics.Vector2(150, 0)))
        {
            try
            {
                estimate = pipeline.Analyse(imagePath, confidenceThreshold, mirror);
                status = estimate is null ? pipeline.LastError : "Image decoded. Pose inference engine is not bundled in this starter build.";
            }
            catch (Exception ex)
            {
                log.Error(ex, "Image2Pose analysis failed");
                status = ex.Message;
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Export debug landmarks"))
        {
            if (estimate is null) status = "Analyse an image first.";
            else status = "No landmarks to export until the bundled inference model is integrated.";
        }
        ImGui.Separator();
        ImGui.TextWrapped($"Status: {status}");
        ImGui.Spacing();
        ImGui.Text("Pipeline status");
        ImGui.BulletText("Image selection and validation: starter implementation");
        ImGui.BulletText("2D body landmark inference: pending bundled ONNX model");
        ImGui.BulletText("3D skeleton fitting / finger articulation: pending");
        ImGui.BulletText("Brio pose application: pending verified Brio API or .pose writer");
        ImGui.Spacing();
        ImGui.TextWrapped("This build intentionally does not write game memory or call undocumented Brio internals. It is a safe plugin scaffold, not yet a working image-to-pose converter.");
    }

    public void Dispose() { }
}
