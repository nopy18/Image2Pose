using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;

namespace Image2Pose.Brio;

/// <summary>
/// Thin adapter for Brio's documented IPC API v2. It never accesses game memory directly.
/// </summary>
internal sealed class BrioBridge
{
    private const int SupportedMajorVersion = 2;

    private readonly ICallGateSubscriber<(int Major, int Minor)> apiVersion;
    private readonly ICallGateSubscriber<IGameObject[]?> getAllActors;
    private readonly ICallGateSubscriber<IGameObject, bool> actorExists;
    private readonly ICallGateSubscriber<IGameObject, string, bool, bool> loadPoseFromJson;
    private readonly ICallGateSubscriber<IGameObject, string> getPoseAsJson;

    public BrioBridge(IDalamudPluginInterface pluginInterface)
    {
        apiVersion = pluginInterface.GetIpcSubscriber<(int Major, int Minor)>("Brio.ApiVersion");
        getAllActors = pluginInterface.GetIpcSubscriber<IGameObject[]?>("Brio.Actor.GetAll");
        actorExists = pluginInterface.GetIpcSubscriber<IGameObject, bool>("Brio.Actor.Exists");
        loadPoseFromJson = pluginInterface.GetIpcSubscriber<IGameObject, string, bool, bool>("Brio.Actor.Pose.LoadFromJson");
        getPoseAsJson = pluginInterface.GetIpcSubscriber<IGameObject, string>("Brio.Actor.Pose.GetPoseAsJson");
    }

    public bool TryGetActors(out IReadOnlyList<IGameObject> actors, out string error)
    {
        actors = Array.Empty<IGameObject>();
        if (!TryCheckVersion(out error))
            return false;

        try
        {
            actors = getAllActors.InvokeFunc() ?? Array.Empty<IGameObject>();
            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = $"Brio actor query failed: {ex.Message}";
            return false;
        }
    }

    public bool TryGetPoseJson(IGameObject actor, out string poseJson, out string error)
    {
        poseJson = string.Empty;
        if (!TryCheckVersion(out error))
            return false;

        try
        {
            if (!actorExists.InvokeFunc(actor))
            {
                error = "The selected actor is no longer available in Brio.";
                return false;
            }

            poseJson = getPoseAsJson.InvokeFunc(actor);
            if (string.IsNullOrWhiteSpace(poseJson))
            {
                error = "Brio returned an empty pose JSON document.";
                return false;
            }

            error = string.Empty;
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
        if (!TryCheckVersion(out error))
            return false;

        if (string.IsNullOrWhiteSpace(poseJson))
        {
            error = "Pose JSON is empty.";
            return false;
        }

        try
        {
            if (!actorExists.InvokeFunc(actor))
            {
                error = "The selected actor is no longer available in Brio.";
                return false;
            }

            if (!loadPoseFromJson.InvokeFunc(actor, poseJson, false))
            {
                error = "Brio rejected the pose JSON. Check the target actor and pose format.";
                return false;
            }

            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = $"Brio pose import failed: {ex.Message}";
            return false;
        }
    }

    private bool TryCheckVersion(out string error)
    {
        try
        {
            var version = apiVersion.InvokeFunc();
            if (version.Major != SupportedMajorVersion)
            {
                error = $"Unsupported Brio IPC version {version.Major}.{version.Minor}; Image2Pose requires API v2.";
                return false;
            }

            error = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            error = $"Brio is unavailable. Install and enable Brio, then enter GPose. ({ex.Message})";
            return false;
        }
    }
}
