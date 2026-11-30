using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A four-way traffic signal with north-south and east-west phases (green, amber, all-red).
/// When `broken` it blinks amber in every direction and its JunctionControl falls back to
/// informal right-of-way.
/// </summary>
public class TrafficSignal : MonoBehaviour
{
    public enum Light { Off, Green, Amber, Red }

    public float greenSeconds = 14f;
    public float amberSeconds = 3f;
    public float allRedSeconds = 2f;
    public float phaseOffset;
    public bool broken;

    [System.Serializable]
    public class Head
    {
        [Tooltip("Direction traffic travels when it faces this head (head is on the far side of the junction).")]
        public Vector3 servesDirection;
        public Renderer red;
        public Renderer amber;
        public Renderer green;
    }

    public List<Head> heads = new List<Head>();
    public Material redOn, amberOn, greenOn, lampOff;

    private float CycleLength => 2f * (greenSeconds + amberSeconds + allRedSeconds);

    /// <summary>Light shown to traffic travelling along `direction` (north-south vs east-west axis).</summary>
    public Light LightFor(Vector3 direction)
    {
        if (broken)
            return Light.Off;
        bool northSouth = Mathf.Abs(direction.z) >= Mathf.Abs(direction.x);
        float t = Mathf.Repeat(Time.time + phaseOffset, CycleLength);
        // Phase layout: NS green, NS amber, all red, EW green, EW amber, all red.
        float half = greenSeconds + amberSeconds + allRedSeconds;
        float local = northSouth ? t : Mathf.Repeat(t - half, CycleLength);
        if (local < greenSeconds) return Light.Green;
        if (local < greenSeconds + amberSeconds) return Light.Amber;
        return Light.Red;
    }

    /// <summary>Short description for the UI and the LLM state.</summary>
    public string Describe(Vector3 direction) => broken ? "broken (blinking amber)" : LightFor(direction).ToString().ToLowerInvariant();

    void Update()
    {
        bool blinkOn = Mathf.Repeat(Time.time, 1f) < 0.5f;
        foreach (Head head in heads)
        {
            Light light = LightFor(head.servesDirection);
            Set(head.red, !broken && light == Light.Red, redOn);
            Set(head.amber, broken ? blinkOn : light == Light.Amber, amberOn);
            Set(head.green, !broken && light == Light.Green, greenOn);
        }
    }

    private void Set(Renderer lamp, bool on, Material onMaterial)
    {
        if (lamp == null)
            return;
        Material wanted = on ? onMaterial : lampOff;
        if (lamp.sharedMaterial != wanted)
            lamp.sharedMaterial = wanted;
    }
}
