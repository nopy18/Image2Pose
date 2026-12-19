using System.Reflection;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Image2Pose.Brio;

// Exercise the production bridge through the actual Dalamud interface types, without a running game.
var inGPose = false;
var major = 3;
var minor = 0;
var exists = true;
var ready = true;
var available = true;
var accepted = true;
var actorQueries = 0;
var writes = 0;
var calls = new List<string>();
const string pose = """{"Bones":{"j_kosi":{}}}""";
var actor = Stub.Make<IGameObject>((method, _) => method.Name switch
{
    "IsValid" => true,
    "get_Name" => new SeStringBuilder().AddText("Test actor").Build(),
    _ => throw new InvalidOperationException(method.Name)
});
var client = Stub.Make<IClientState>((m, _) => m.Name == "get_IsGPosing" ? inGPose : throw new InvalidOperationException(m.Name));
var pi = Stub.Make<IDalamudPluginInterface>((method, args) =>
{
    if (method.Name != "GetIpcSubscriber") throw new InvalidOperationException(method.Name);
    var label = (string)args[0]!;
    return Stub.Make(method.ReturnType, (invoke, input) =>
    {
        if (invoke.Name != "InvokeFunc") throw new InvalidOperationException(invoke.Name);
        calls.Add(label);
        if (!available) throw new InvalidOperationException("No provider");
        if (label == "Brio.ApiVersion") return (major, minor);
        if (!inGPose) throw new InvalidOperationException("Unexpected actor lookup outside GPose");
        if (label == (major == 3 ? "Brio.GetAllActors.V3" : "Brio.Actor.GetAll"))
        {
            actorQueries++;
            return ready ? new[] { actor } : null;
        }
        if (!ReferenceEquals(input[0], actor)) throw new InvalidOperationException("Incorrect actor");
        if (label == (major == 3 ? "Brio.ActorExists.V3" : "Brio.Actor.Exists")) return exists;
        if (label == (major == 3 ? "Brio.GetPoseAsJson.V3" : "Brio.Actor.Pose.GetPoseAsJson")) return pose;
        if (label == (major == 3 ? "Brio.LoadPoseFromJson.V3" : "Brio.Actor.Pose.LoadFromJson"))
        {
            if (input.Length != 3 || input[major == 3 ? 1 : 2] is not false ||
                !Equals(input[major == 3 ? 2 : 1], pose)) throw new InvalidOperationException("Incorrect JSON/legacy flag order");
            writes++;
            return accepted;
        }
        throw new InvalidOperationException("Unexpected IPC " + label);
    });
});
var bridge = new BrioBridge(pi, client);
static void Check(bool success, string message)
{
    if (!success) throw new InvalidOperationException(message);
}
foreach (var v in new[] { (3,0), (2,0), (3,1) })
{
    (major, minor) = v;
    calls.Clear();
    inGPose = false;
    var list = bridge.CheckConnection(out var status, out var state);
    Check(state == BrioConnection.OutsideGPose && list.Count == 0 && status.Contains($"v{major}.{minor} connected") && status.Contains("Enter GPose"),status);
    Check(!bridge.TryApplyPoseJson(actor, pose, out _), "Wrote outside GPose");
    Check(!bridge.TryGetPoseJson(actor, out _, out _), "Read outside GPose");
    Check(calls.SequenceEqual(new[] { "Brio.ApiVersion" }), "Unexpected IPC outside GPose");

    inGPose = true;
    ready = false;
    Check(bridge.CheckConnection(out status, out state).Count == 0 && state == BrioConnection.WaitingForActors && status.Contains("session"),status);
    ready = true;
    list = bridge.CheckConnection(out status, out state);
    Check(state == BrioConnection.Ready && list.Count == 1 && list[0].Label == "Test actor" && ReferenceEquals(list[0].Target, actor),status);
    Check(bridge.TryGetPoseJson(actor, out var json, out var error) && json == pose,error);
    Check(bridge.TryApplyPoseJson(actor, json, out error),error);
    var before = writes;
    exists = false;
    Check(!bridge.TryApplyPoseJson(actor, pose, out _) && writes == before, "Missing actor got a write");
    exists = true;
    accepted = false;
    Check(!bridge.TryApplyPoseJson(actor, pose, out _) && writes == before+1,"Rejected write was retried or accepted");
    accepted = true;
    Console.WriteLine($"Brio API v{major}.{minor} simulated connection, GPose gating, lookup, JSON export/import and rejection checks passed.");
}
major = 4;
calls.Clear();
Check(bridge.CheckConnection(out var warning, out var failure).Count == 0 && failure == BrioConnection.Failed && warning.Contains("supports"), warning);
Check(!bridge.TryApplyPoseJson(actor, pose, out _) && calls.All(c => c == "Brio.ApiVersion"),"Unknown API used");
available = false;
Check(bridge.CheckConnection(out warning, out failure).Count == 0 && failure == BrioConnection.Failed && warning.Contains("unavailable"),warning);
Check(actorQueries == 6 && writes == 6, "Unexpected provider call count");
Console.WriteLine("Missing and unsupported provider checks passed.");

WindowChecks.Run(args);

public class Stub : DispatchProxy
{
    private Func<MethodInfo,object?[],object?> callback = null!;
    public static object Make(Type contract, Func<MethodInfo,object?[],object?> handler)
    {
        var proxy = (Stub)Create(contract, typeof(Stub));
        proxy.callback = handler;
        return proxy;
    }
    public static T Make<T>(Func<MethodInfo,object?[],object?> handler) where T : class => (T)Make(typeof(T),handler);
    protected override object? Invoke(MethodInfo? method, object?[]? args) => callback(method!, args ?? []);
}
