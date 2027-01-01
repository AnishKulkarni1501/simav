using UnityEngine;

/// <summary>Registers a pothole or speed breaker with TrafficWorld so vehicles slow for it or steer round it.</summary>
public class RoadHazard : MonoBehaviour
{
    public HazardKind kind = HazardKind.Pothole;
    public float radius = 0.6f;

    private RoadHazardInfo info;

    void OnEnable()
    {
        info = new RoadHazardInfo { kind = kind, position = transform.position, radius = radius };
        TrafficWorld.Hazards.Add(info);
    }

    void OnDisable() => TrafficWorld.Hazards.Remove(info);
}
