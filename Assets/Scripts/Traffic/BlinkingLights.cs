using UnityEngine;

/// <summary>Blinks lamps (hazard lights on a parked car, warning beacons at road works).</summary>
public class BlinkingLights : MonoBehaviour
{
    public Renderer[] lamps;
    public Material onMaterial;
    public Material offMaterial;
    public float period = 1f;
    [Tooltip("Alternate the lamps instead of blinking them together.")]
    public bool alternate;

    void Update()
    {
        bool phase = Mathf.Repeat(Time.time + transform.position.x * 0.01f, period) < period * 0.5f;
        for (int i = 0; i < lamps.Length; i++)
        {
            if (lamps[i] == null)
                continue;
            bool on = alternate ? (i % 2 == 0) == phase : phase;
            Material wanted = on ? onMaterial : offMaterial;
            if (lamps[i].sharedMaterial != wanted)
                lamps[i].sharedMaterial = wanted;
        }
    }
}
