using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Image2Pose.Windows;

namespace Image2Pose;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/image2pose";
    private readonly ICommandManager commandManager;
    private readonly WindowSystem windowSystem = new("Image2Pose");
    private readonly MainWindow mainWindow;

    public string Name => "Image2Pose";

    public Plugin(IDalamudPluginInterface pluginInterface, ICommandManager commandManager,
        IUiBuilder uiBuilder, IPluginLog log)
    {
        this.commandManager = commandManager;
        mainWindow = new MainWindow(log);
        windowSystem.AddWindow(mainWindow);
        commandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Image2Pose: local image-to-pose workbench."
        });
        uiBuilder.Draw += windowSystem.Draw;
        uiBuilder.OpenConfigUi += Toggle;
    }

    private void OnCommand(string command, string args) => Toggle();
    private void Toggle() => mainWindow.IsOpen = !mainWindow.IsOpen;

    public void Dispose()
    {
        commandManager.RemoveHandler(CommandName);
        mainWindow.Dispose();
        windowSystem.RemoveAllWindows();
    }
}
