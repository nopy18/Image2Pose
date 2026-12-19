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
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private readonly WindowSystem windowSystem = new("Image2Pose");
    private readonly MainWindow mainWindow;

    public string Name => "Image2Pose";

    public Plugin()
    {
        var brioBridge = new BrioBridge(PluginInterface);
        mainWindow = new MainWindow(Log, TextureProvider, brioBridge, PluginInterface.GetPluginConfigDirectory());
        windowSystem.AddWindow(mainWindow);

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Image2Pose: local image-to-pose workbench."
        });

        PluginInterface.UiBuilder.Draw += windowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi += Toggle;
        PluginInterface.UiBuilder.OpenMainUi += Toggle;
        Log.Information("Image2Pose loaded.");
    }

    private void OnCommand(string command, string args) => Toggle();
    private void Toggle() => mainWindow.IsOpen = !mainWindow.IsOpen;

    public void Dispose()
    {
        PluginInterface.UiBuilder.Draw -= windowSystem.Draw;
        PluginInterface.UiBuilder.OpenConfigUi -= Toggle;
        PluginInterface.UiBuilder.OpenMainUi -= Toggle;
        CommandManager.RemoveHandler(CommandName);
        windowSystem.RemoveAllWindows();
        mainWindow.Dispose();
    }
}
