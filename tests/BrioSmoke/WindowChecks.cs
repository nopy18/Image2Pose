using System.Reflection;
using Dalamud.Game.Command;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Image2Pose;

internal static class WindowChecks
{
    public static void Run()
    {
        var inGPose = false;
        var allowGPose = false;
        var allowHiddenHud = false;
        CommandInfo? command = null;
        IFramework.OnUpdateDelegate? update = null;
        Action? openMain = null;
        var ui = Stub.Make<IUiBuilder>((method, args) =>
        {
            switch (method.Name)
            {
                case "set_DisableGposeUiHide": allowGPose = (bool)args[0]!; break;
                case "set_DisableUserUiHide": allowHiddenHud = (bool)args[0]!; break;
                case "add_OpenMainUi": openMain += (Action)args[0]!; break;
                case "remove_OpenMainUi": openMain -= (Action)args[0]!; break;
                case "add_Draw": case "remove_Draw": case "add_OpenConfigUi": case "remove_OpenConfigUi": break;
                default: throw new InvalidOperationException(method.Name);
            }
            return null;
        });
        var api = Stub.Make<IDalamudPluginInterface>((method, _) => method.Name switch
        {
            "get_UiBuilder" => ui,
            "GetPluginConfigDirectory" => Path.GetTempPath(),
            "GetIpcSubscriber" => Stub.Make(method.ReturnType, (_, _) => throw new InvalidOperationException("Unexpected IPC on window open")),
            _ => throw new InvalidOperationException(method.Name)
        });
        var fw = Stub.Make<IFramework>((method, args) =>
        {
            if (method.Name == "add_Update") update += (IFramework.OnUpdateDelegate)args[0]!;
            else if (method.Name == "remove_Update") update -= (IFramework.OnUpdateDelegate)args[0]!;
            else throw new InvalidOperationException(method.Name);
            return null;
        });
        var commands = Stub.Make<ICommandManager>((method, args) =>
        {
            if (!Equals(args[0],"/image2pose")) throw new InvalidOperationException("Wrong command");
            if (method.Name == "AddHandler") command = (CommandInfo)args[1]!;
            else if (method.Name == "RemoveHandler") command = null;
            else throw new InvalidOperationException(method.Name);
            return true;
        });

        // Reproduce Dalamud's plugin service injection against the compiled release assembly.
        static void Inject(string name, object value) =>
            typeof(Plugin).GetProperty(name, BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, value);
        Inject("PluginInterface", api);
        Inject("Framework", fw);
        Inject("CommandManager", commands);
        Inject("Log", Stub.Make<IPluginLog>((_, _) => null));
        Inject("ClientState", Stub.Make<IClientState>((m, _) => m.Name == "get_IsGPosing" ? inGPose : throw new InvalidOperationException(m.Name)));
        using (var plugin = new Plugin())
        {
            var window = (Window)typeof(Plugin).GetField("mainWindow", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(plugin)!;
            if (!allowGPose || allowHiddenHud || window.IsOpen) throw new Exception("Incorrect initial UI state");
            inGPose = true;
            update!(fw);
            command!.Handler("/image2pose", "");
            command.Handler("/image2pose", "");
            if (!window.IsOpen || !window.RequestFocus || !allowGPose || !allowHiddenHud)
                throw new Exception("GPose command failed to open or focus the window");
            command.Handler("/image2pose", "close");
            if (window.IsOpen) throw new Exception("Close command failed");
            openMain!();
            if (!window.IsOpen) throw new Exception("Plugin installer open action failed");
            inGPose = false;
            update(fw);
            if (allowHiddenHud || !window.IsOpen) throw new Exception("HUD behavior did not reset on exit");
            inGPose = true;
            update(fw);
            if (!window.IsOpen || !allowHiddenHud) throw new Exception("Open window did not survive GPose entry");
        }
        if (update != null || command != null || openMain != null) throw new Exception("Plugin handlers leaked");
        Console.WriteLine("Compiled plugin passed simulated GPose entry, HUD visibility, command, focus, exit and unload checks.");
    }
}
