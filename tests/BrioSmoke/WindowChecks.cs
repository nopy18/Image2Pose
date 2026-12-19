using System.Reflection;
using Dalamud.Game.Command;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Image2Pose;

internal static class WindowChecks
{
    public static void Run(string[] images)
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
        var notifications = new List<Notification>();
        int versionCalls = 0, actorCalls = 0;
        bool available = true, loaded = false;
        var actor = Stub.Make<IGameObject>((m, _) => m.Name switch
        {
            "IsValid" => true,
            "get_Name" => new SeStringBuilder().AddText("Test actor").Build(),
            _ => throw new InvalidOperationException(m.Name)
        });
        var api = Stub.Make<IDalamudPluginInterface>((method, args) => method.Name switch
        {
            "get_UiBuilder" => ui,
            "GetPluginConfigDirectory" => Path.Combine(Path.GetTempPath(), "Image2Pose-smoke"),
            "GetIpcSubscriber" => Stub.Make(method.ReturnType, (_, _) =>
            {
                if (Equals(args[0], "Brio.ApiVersion"))
                {
                    versionCalls++;
                    if (!available) throw new InvalidOperationException("No provider");
                    return (3, 0);
                }
                if (!inGPose || !Equals(args[0], "Brio.GetAllActors.V3")) throw new Exception("Unexpected actor query");
                actorCalls++;
                return loaded ? new[] { actor } : Array.Empty<IGameObject>();
            }),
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
        Inject("Notifications", Stub.Make<INotificationManager>((method, args) =>
        {
            if (method.Name != "AddNotification") throw new InvalidOperationException(method.Name);
            notifications.Add((Notification)args[0]!);
            return null;
        }));
        Inject("ClientState", Stub.Make<IClientState>((m, _) => m.Name == "get_IsGPosing" ? inGPose : throw new InvalidOperationException(m.Name)));
        using (var plugin = new Plugin())
        {
            var window = (Window)typeof(Plugin).GetField("mainWindow", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(plugin)!;
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            object? Field(string name) => window.GetType().GetField(name, flags)!.GetValue(window);
            void Call(string name, params object[] args) => window.GetType().GetMethod(name, flags)!.Invoke(window, args);
            string Connection() => (string)Field("connectionStatus")!;
            if (!allowGPose || allowHiddenHud || window.IsOpen) throw new Exception("Incorrect initial UI state");
            Call("CheckBrio", true, 1L);
            Call("CheckBrio", true, 1L);
            if (versionCalls != 2 || actorCalls != 0 || notifications.Count != 2 ||
                notifications[0].Title == notifications[1].Title || !Connection().Contains("#2") ||
                !notifications[1].Content.Contains("Enter GPose") || !Connection().Contains("v3.0 connected"))
                throw new Exception("Repeated clicks must each probe Brio and show a distinct result");
            available = false;
            Call("CheckBrio", true, 2L);
            if (notifications.Last().Type != NotificationType.Error || !Connection().Contains("unavailable"))
                throw new Exception("Missing Brio must show an actionable error");
            available = true;
            inGPose = true;
            update!(fw);
            command!.Handler("/image2pose", "");
            command.Handler("/image2pose", "");
            if (!window.IsOpen || !window.RequestFocus || !allowGPose || !allowHiddenHud)
                throw new Exception("GPose command failed to open or focus the window");
            long start = Environment.TickCount64;
            Call("CheckBrio", false, start);
            Call("CheckBrio", false, start + 999);
            if (actorCalls != 1 || !Connection().Contains("Retrying")) throw new Exception("Actor lookup was not throttled");
            loaded = true;
            Call("CheckBrio", false, start + 1000);
            Call("CheckBrio", false, start + 2000);
            if (actorCalls != 2 || notifications.Count != 3 || !Connection().Contains("Found 1 actor"))
                throw new Exception("Automatic refresh should find the new actor once without a notification");
            Call("CheckBrio", true, start + 2001);
            if (actorCalls != 3 || notifications.Count != 4 || notifications.Last().Type != NotificationType.Success)
                throw new Exception("Manual actor refresh did not report success");
            loaded = false;
            Call("CheckBrio", true, start + 3000);
            for (var i = 4; i <= 11; i++) Call("CheckBrio", false, start + 1000L * i);
            if (actorCalls != 9 || notifications.Count != 5 || !Connection().Contains("Check again"))
                throw new Exception("Auto refresh must stop after five retries");
            Call("CheckBrio", true, start + 12000);
            command.Handler("/image2pose", "close");
            if (window.IsOpen) throw new Exception("Close command failed");
            openMain!();
            if (!window.IsOpen) throw new Exception("Plugin installer open action failed");
            inGPose = false;
            update(fw);
            Call("CheckBrio", false, start + 13000);
            if (versionCalls != 13 || actorCalls != 10) throw new Exception("GPose exit failed to cancel pending checks");
            if (allowHiddenHud || !window.IsOpen) throw new Exception("HUD behavior did not reset on exit");

            void Select(bool accepted, params string[] paths) => Call("OnImageSelected", accepted, paths.ToList());
            void FinishAnalysis()
            {
                var task = Field("task") as Task ?? throw new Exception("Selecting a file did not start analysis");
                try { task.GetAwaiter().GetResult(); } catch (FileNotFoundException) { }
                Call("PollAnalysis");
                if (Field("task") != null) throw new Exception("Analysis still marked busy");
            }
            Select(false, "cancelled.jpg");
            Select(true);
            if (Field("task") != null || !Equals(Field("imagePath"), "")) throw new Exception("Cancel changed the input");
            var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + " missing.png");
            Select(true, missing);
            Select(true, "second.bmp");
            FinishAnalysis();
            if (!Equals(Field("imagePath"), missing) || !((string)Field("status")!).Contains("Analysis failed"))
                throw new Exception("A missing image should display an error and leave the picker usable");
            foreach (var path in images)
            {
                Select(true, path);
                FinishAnalysis();
                var estimate = Field("estimate") ?? throw new Exception((string)Field("status")!);
                Select(false, "cancelled.jpg");
                if (!Equals(Field("analysedPath"), path) || !ReferenceEquals(estimate, Field("estimate")))
                    throw new Exception("Cancelling an import lost the previous reference");
                Console.WriteLine($"Compiled plugin analysed {Path.GetFileName(path)} via the picker callback.");
            }
            Console.WriteLine("Repeated Brio checks, notifications, bounded actor refresh, cancelled and missing imports passed.");
            inGPose = true;
            update(fw);
            if (!window.IsOpen || !allowHiddenHud) throw new Exception("Open window did not survive GPose entry");
        }
        if (update != null || command != null || openMain != null) throw new Exception("Plugin handlers leaked");
        Console.WriteLine("Compiled plugin passed simulated GPose entry, HUD visibility, command, focus, exit and unload checks.");
    }
}
