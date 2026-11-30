using UnityEngine;

/// <summary>
/// Something standing on or at the edge of the road that traffic must drive around:
/// parked or broken-down vehicles, construction barriers, market stalls.
/// </summary>
public class StaticObstacle : MonoBehaviour
{
    public ActorKind kind = ActorKind.Static;
    public float halfLength = 2.2f;
    public float halfWidth = 0.9f;

    private TrafficActor actor;

    void OnEnable() => actor = TrafficWorld.Register(transform, kind, halfLength, halfWidth, this);
    void OnDisable() => TrafficWorld.Unregister(actor);
}
