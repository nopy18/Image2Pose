using Dalamud.Game.Command;
using Dalamud.IoC;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Image2Pose.Windows;
using Image2Pose.Brio;

namespace Image2Pose;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/image2pose";

    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static INotificationManager Notifications { get; private set; } = null!;

    private readonly WindowSystem windowSystem = new("Image2Pose");
    private readonly MainWindow mainWindow;

    private bool? wasInGPose;

    public string Name => "Image2Pose";

    public Plugin()
    {
        var brioBridge = new BrioBridge(PluginInterface, ClientState);
        mainWindow = new MainWindow(Log, TextureProvider, Notifications, brioBridge, PluginInterface.GetPluginConfigDirectory());
        windowSystem.AddWindow(mainWindow);

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open or focus Image2Pose, including in GPose. Use /image2pose close to hide it."
        });

        PluginInterface.UiBuilder.DisableGposeUiHide = true;
        UpdateGPose(Framework);
        Framework.Update += UpdateGPose;
        PluginInterface.UiBuilder.Draw += windowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi += Open;
        PluginInterface.UiBuilder.OpenMainUi += Open;
        Log.Information("Image2Pose loaded.");
    }

    private void UpdateGPose(IFramework framework)
    {
        var active = ClientState.IsGPosing;
        if (wasInGPose == active) return;
        wasInGPose = active;
        // GPose can hide the normal HUD independently of Dalamud's GPose setting.
        // Keep the usual HUD and cutscene behavior outside GPose.
        PluginInterface.UiBuilder.DisableUserUiHide = active;
        mainWindow.OnGPoseChanged(active);
    }

    private void OnCommand(string command, string args)
    {
        if (args.Trim().Equals("close", StringComparison.OrdinalIgnoreCase))
            mainWindow.IsOpen = false;
        else
            Open();
    }

    private void Open()
    {
        mainWindow.IsOpen = true;
        mainWindow.BringToFront();
    }

    public void Dispose()
    {
        Framework.Update -= UpdateGPose;
        PluginInterface.UiBuilder.Draw -= windowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= Open;
        PluginInterface.UiBuilder.OpenMainUi -= Open;
        CommandManager.RemoveHandler(CommandName);
        windowSystem.RemoveAllWindows();
        mainWindow.Dispose();
    }
}
