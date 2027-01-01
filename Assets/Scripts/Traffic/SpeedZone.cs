using UnityEngine;

/// <summary>An area with a lower speed limit (market road, residential street, construction zone).</summary>
public class SpeedZone : MonoBehaviour
{
    public string zoneName = "Zone";
    public Vector3 size = new Vector3(20f, 10f, 100f);
    public float speedLimitKph = 15f;

    private SpeedZoneInfo info;

    void OnEnable()
    {
        info = new SpeedZoneInfo { name = zoneName, bounds = new Bounds(transform.position, size), speedLimitKph = speedLimitKph };
        TrafficWorld.Zones.Add(info);
    }

    void OnDisable() => TrafficWorld.Zones.Remove(info);

    void OnDrawGizmosSelected()
    {
        Gizmos.color = new Color(1f, 0.5f, 0f, 0.5f);
        Gizmos.DrawWireCube(transform.position, size);
    }
}
