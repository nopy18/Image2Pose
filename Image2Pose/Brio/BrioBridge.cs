using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Image2Pose.Brio;

// Cache labels while the actors are live, so rendering a combo never reads a despawned actor.
internal sealed record BrioActor(IGameObject Target, string Label);
internal enum BrioConnection { Failed, OutsideGPose, WaitingForActors, Ready }

/// <summary>Brio IPC v2 and v3. Read the shared version endpoint on each operation, including after plugin reloads.</summary>
internal sealed class BrioBridge(IDalamudPluginInterface pi, IClientState client)
{
    private readonly ICallGateSubscriber<(int Major, int Minor)> apiVersion =
        pi.GetIpcSubscriber<(int, int)>("Brio.ApiVersion");

    private bool TryVersion(out int major, out string version, out string error)
    {
        major = 0;
        version = "";
        try
        {
            var value = apiVersion.InvokeFunc();
            major = value.Major;
            version = $"Brio API v{major}.{value.Minor}";
            if (major is not (2 or 3))
            {
                error = $"Detected {version}. Image2Pose supports Brio API v2 and v3.";
                return false;
            }

            error = "";
            return true;
        }
        catch (Exception ex)
        {
            error = $"Brio is unavailable. Check that Brio is installed and enabled. ({ex.Message})";
            return false;
        }
    }

    // Version checks also work before GPose. Only ask Brio for game objects during a session.
    public IReadOnlyList<BrioActor> CheckConnection(out string status, out BrioConnection state)
    {
        state = BrioConnection.Failed;
        if (!TryVersion(out var major, out var version, out status)) return [];
        if (!client.IsGPosing)
        {
            state = BrioConnection.OutsideGPose;
            status = $"{version} connected. Enter GPose to list actors.";
            return [];
        }

        try
        {
            var label = major == 3 ? "Brio.GetAllActors.V3" : "Brio.Actor.GetAll";
            var found = pi.GetIpcSubscriber<IGameObject[]?>(label).InvokeFunc();
            if (found is null)
            {
                state = BrioConnection.WaitingForActors;
                status = $"{version} connected. Brio has no active GPose session yet.";
                return [];
            }

            var actors = new List<BrioActor>();
            foreach (var actor in found)
            {
                if (actor is null || !actor.IsValid()) continue;
                var name = actor.Name.TextValue;
                actors.Add(new(actor, string.IsNullOrWhiteSpace(name) ? $"Actor {actors.Count+1}" : name));
            }

            state = actors.Count == 0 ? BrioConnection.WaitingForActors : BrioConnection.Ready;
            status = actors.Count == 0
                ? $"{version} connected. No actors yet."
                : $"{version} connected. Found {actors.Count} {(actors.Count == 1 ? "actor" : "actors")}.";
            return actors;
        }
        catch (Exception ex)
        {
            status = $"{version} detected. Brio actor query failed: {ex.Message}";
            return [];
        }
    }

    private bool TryCheckActor(IGameObject actor, out int major, out string error)
    {
        major = 0;
        if (!client.IsGPosing)
        {
            error = "Enter GPose and check the Brio connection again.";
            return false;
        }

        if (!TryVersion(out major, out _, out error)) return false;
        var label = major == 3 ? "Brio.ActorExists.V3" : "Brio.Actor.Exists";
        if (!actor.IsValid() || !pi.GetIpcSubscriber<IGameObject, bool>(label).InvokeFunc(actor))
        {
            error = "The selected actor is no longer available. Check the Brio connection again.";
            return false;
        }

        return true;
    }

    public bool TryGetPoseJson(IGameObject actor, out string poseJson, out string error)
    {
        poseJson = "";
        try
        {
            if (!TryCheckActor(actor, out var major, out error)) return false;
            var label = major == 3 ? "Brio.GetPoseAsJson.V3" : "Brio.Actor.Pose.GetPoseAsJson";
            poseJson = pi.GetIpcSubscriber<IGameObject, string?>(label).InvokeFunc(actor) ?? "";
            if (string.IsNullOrWhiteSpace(poseJson))
            {
                error = "Brio returned an empty pose. Wait for the actor to load in GPose and try again.";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = $"Brio pose export failed: {ex.Message}";
            return false;
        }
    }

    public bool TryApplyPoseJson(IGameObject actor, string poseJson, out string error)
    {
        if (string.IsNullOrWhiteSpace(poseJson))
        {
            error = "Pose JSON is empty.";
            return false;
        }

        try
        {
            if (!TryCheckActor(actor, out var major, out error)) return false;
            // v3 moved the legacy-CMTool flag before the JSON string. Never retry a write via a different API.
            var accepted = major == 3
                ? pi.GetIpcSubscriber<IGameObject, bool, string, bool>("Brio.LoadPoseFromJson.V3")
                    .InvokeFunc(actor, false, poseJson)
                : pi.GetIpcSubscriber<IGameObject, string, bool, bool>("Brio.Actor.Pose.LoadFromJson")
                    .InvokeFunc(actor, poseJson, false);
            if (!accepted)
                error = "Brio rejected the pose JSON. Check the target actor and pose format.";
            return accepted;
        }
        catch (Exception ex)
        {
            error = $"Brio pose import failed: {ex.Message}";
            return false;
        }
    }
}
