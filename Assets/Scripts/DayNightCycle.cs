using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Day-night cycle for interactive play: the sun moves across the sky (warm and low at dawn and
/// dusk, below the horizon at night), the procedural sky, fog and ambient light follow it, and at
/// night street lamps, the ego car's head and tail lamps and traffic headlights come on.
///
/// It never runs in training, validation or headless trials (batch mode, any "-rl..." argument,
/// a connected ML-Agents trainer, or DAYNIGHT=0 in the environment): those keep the scene's fixed
/// afternoon light, so benchmark results and the detector's input stay as they were. It touches
/// no physics and no random numbers. Keys: T = one hour on, Y = fast time on/off.
/// </summary>
[DisallowMultipleComponent]
public class DayNightCycle : MonoBehaviour
{
    [Tooltip("Real minutes for one full 24-hour day.")]
    public float dayLengthMinutes = 24f;
    [Range(0f, 24f)] public float startHour = 10f;
    [Tooltip("Highest sun elevation (degrees) at noon.")]
    public float noonElevation = 50f;
    [Tooltip("Sun compass direction (degrees) at 10:00; it moves 12 degrees per hour.")]
    public float yawAt10 = -35f;
    public float fastTimeFactor = 30f;
    public Light sun;
    public bool trafficHeadlights = true;
    public bool showClock = true;

    public float Hour { get; private set; }
    public bool Night => nightFactor > 0.5f;

    private float nightFactor;
    private bool fast;
    private bool prepared;

    // Scene state at start, restored when the cycle stops.
    private Quaternion sunRotation;
    private Color sunColor;
    private float sunIntensity, fogDensity, skyExposure, skyAtmosphere, reflectionIntensity;
    private Color skyTint;
    // Ambient light: the scene's own daytime probe, scaled and tinted per hour. Recomputing it from
    // the changing sky (DynamicGI.UpdateEnvironment) runs on a worker thread while the sky material
    // is being edited, and crashed the player within a minute at normal frame rates.
    private SphericalHarmonicsL2 dayProbe;
    private AmbientMode ambientMode;
    private int lightsState = -1;   // -1 unknown, 0 off, 1 on
    private readonly List<(Renderer renderer, Material[] materials)> unlitRenderers = new List<(Renderer, Material[])>();
    private Color fogColor;
    private Material originalSky, sky;

    private Light moon;
    private readonly List<Light> lampLights = new List<Light>();
    private readonly List<Light> carLights = new List<Light>();
    private readonly List<(Renderer renderer, int index, Color on)> lampGlow = new List<(Renderer, int, Color)>();
    private float nextRunCheck;

    private static readonly Color DaySun = new Color(1f, 0.93f, 0.82f);
    private static readonly Color LowSun = new Color(1f, 0.52f, 0.26f);
    private static readonly Color DuskFog = new Color(0.62f, 0.5f, 0.45f);
    private static readonly Color NightFog = new Color(0.035f, 0.045f, 0.07f);

    /// <summary>False in training, validation and headless runs (see the class summary).</summary>
    public static bool ShouldRun()
    {
        if (Application.isBatchMode || System.Environment.GetEnvironmentVariable("DAYNIGHT") == "0")
            return false;
        foreach (string arg in System.Environment.GetCommandLineArgs())
            if (arg.StartsWith("-rl"))
                return false;
        return !TrainerConnected();
    }

    private static bool TrainerConnected()
    {
        return Unity.MLAgents.Academy.IsInitialized && Unity.MLAgents.Academy.Instance.IsCommunicatorOn;
    }

    private void Start()
    {
        if (!ShouldRun())
        {
            enabled = false;
            return;
        }
        // "-dayStart 16.5" and "-dayMinutes 48" on the command line (demo recordings).
        string[] args = System.Environment.GetCommandLineArgs();
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "-dayStart" && float.TryParse(args[i + 1], System.Globalization.NumberStyles.Float, invariant, out float start))
                startHour = Mathf.Repeat(start, 24f);
            else if (args[i] == "-dayMinutes" && float.TryParse(args[i + 1], System.Globalization.NumberStyles.Float, invariant, out float minutes))
                dayLengthMinutes = Mathf.Max(0.5f, minutes);
        }
        Prepare();
        Hour = startHour;
        ApplyHour(Hour, true);
    }

    private void Update()
    {
        if (Time.unscaledTime > nextRunCheck)
        {
            nextRunCheck = Time.unscaledTime + 2f;
            if (TrainerConnected())
            {
                enabled = false;   // OnDisable puts the fixed light back
                return;
            }
        }
        if (Input.GetKeyDown(KeyCode.T))
            Hour += 1f;
        if (Input.GetKeyDown(KeyCode.Y))
            fast = !fast;
        float hoursPerSecond = 24f / Mathf.Max(0.1f, dayLengthMinutes * 60f) * (fast ? fastTimeFactor : 1f);
        Hour = Mathf.Repeat(Hour + Time.deltaTime * hoursPerSecond, 24f);
        ApplyHour(Hour);
    }

    /// <summary>Finds the sun, sky, lamps and vehicles and adds the night lights (off). Safe to repeat.</summary>
    public void Prepare()
    {
        if (prepared)
            return;
        prepared = true;
        if (sun == null)
            sun = RenderSettings.sun;
        if (sun == null)
            foreach (Light light in FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (light.type == LightType.Directional) { sun = light; break; }
        if (sun != null)
        {
            sunRotation = sun.transform.rotation;
            sunColor = sun.color;
            sunIntensity = sun.intensity;
        }
        dayProbe = RenderSettings.ambientProbe;
        ambientMode = RenderSettings.ambientMode;
        reflectionIntensity = RenderSettings.reflectionIntensity;
        RenderSettings.ambientMode = AmbientMode.Custom;   // we set the probe ourselves from now on
        fogColor = RenderSettings.fogColor;
        fogDensity = RenderSettings.fogDensity;
        originalSky = RenderSettings.skybox;
        if (originalSky != null)
        {
            sky = new Material(originalSky) { name = originalSky.name + " (day-night)" };   // never edit the asset
            RenderSettings.skybox = sky;
            skyExposure = sky.HasProperty("_Exposure") ? sky.GetFloat("_Exposure") : 1f;
            skyAtmosphere = sky.HasProperty("_AtmosphereThickness") ? sky.GetFloat("_AtmosphereThickness") : 1f;
            skyTint = sky.HasProperty("_SkyTint") ? sky.GetColor("_SkyTint") : Color.grey;
        }

        // Moonlight: a faint cool fill from the other side of the sky (no shadows).
        var moonObject = new GameObject("Moonlight");
        moonObject.transform.SetParent(transform, false);
        moon = moonObject.AddComponent<Light>();
        moon.type = LightType.Directional;
        moon.color = new Color(0.6f, 0.7f, 1f);
        moon.shadows = LightShadows.Soft;
        moon.shadowStrength = 0.6f;
        moon.intensity = 0f;
        moon.enabled = false;

        LightUnlitMaterials();
        AddStreetLamps();
        AddEgoLamps();
        if (trafficHeadlights)
            AddTrafficHeadlights();
    }

    /// <summary>
    /// Some downloaded models (the coconut palms) use unlit glTF materials, which ignore the light
    /// and glowed bright green at night. While the cycle runs they get lit copies (same texture).
    /// </summary>
    private void LightUnlitMaterials()
    {
        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        if (lit == null)
            return;
        var copies = new Dictionary<Material, Material>();
        foreach (Renderer renderer in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
        {
            if (renderer is ParticleSystemRenderer || renderer is LineRenderer || renderer is TrailRenderer)
                continue;
            Material[] shared = renderer.sharedMaterials;
            Material[] swapped = null;
            for (int i = 0; i < shared.Length; i++)
            {
                Material m = shared[i];
                if (m == null || m.shader == null || !IsGltfUnlit(m.shader.name))
                    continue;
                if (!copies.TryGetValue(m, out Material copy))
                {
                    copy = new Material(lit) { name = m.name + " (lit)" };
                    Texture texture = m.HasProperty("baseColorTexture") ? m.GetTexture("baseColorTexture") :
                        m.HasProperty("_BaseMap") ? m.GetTexture("_BaseMap") : m.mainTexture;
                    Color colour = m.HasProperty("baseColorFactor") ? m.GetColor("baseColorFactor") :
                        m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : Color.white;
                    copy.SetTexture("_BaseMap", texture);
                    copy.SetColor("_BaseColor", colour);
                    copy.SetFloat("_Smoothness", 0.12f);
                    copy.SetFloat("_Metallic", 0f);
                    if (m.HasProperty("alphaCutoff") && m.IsKeywordEnabled("_ALPHATEST_ON"))
                    {
                        copy.SetFloat("_AlphaClip", 1f);
                        copy.SetFloat("_Cutoff", m.GetFloat("alphaCutoff"));
                        copy.EnableKeyword("_ALPHATEST_ON");
                    }
                    copies[m] = copy;
                }
                if (swapped == null)
                    swapped = (Material[])shared.Clone();
                swapped[i] = copy;
            }
            if (swapped != null)
            {
                unlitRenderers.Add((renderer, shared));
                renderer.sharedMaterials = swapped;
            }
        }
    }

    private static bool IsGltfUnlit(string shader)
    {
        string s = shader.ToLowerInvariant();
        return s.Contains("unlit") && s.Contains("gltf");
    }

    private void AddStreetLamps()
    {
        foreach (Transform t in FindObjectsByType<Transform>(FindObjectsSortMode.None))
        {
            if (!t.name.StartsWith("street_lamp") || (t.parent != null && t.parent.name.StartsWith("street_lamp")))
                continue;
            Renderer[] renderers = t.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0)
                continue;
            Bounds bounds = renderers[0].bounds;
            foreach (Renderer r in renderers)
                bounds.Encapsulate(r.bounds);
            var lightObject = new GameObject("Lamp Light");
            lightObject.transform.SetParent(t, false);
            lightObject.transform.SetPositionAndRotation(new Vector3(bounds.center.x, bounds.max.y - 0.35f, bounds.center.z),
                Quaternion.LookRotation(Vector3.down, t.forward));
            Light light = lightObject.AddComponent<Light>();
            light.type = LightType.Spot;
            light.spotAngle = 135f;
            light.innerSpotAngle = 60f;
            light.range = 20f;
            light.intensity = 55f;
            light.color = new Color(1f, 0.78f, 0.5f);   // sodium-ish warm white
            light.shadows = LightShadows.None;
            light.enabled = false;
            lampLights.Add(light);
        }
    }

    private void AddEgoLamps()
    {
        GameObject ego = GameObject.Find("EgoCar");
        if (ego == null)
            return;
        Transform root = ego.transform;
        BoxCollider body = ego.GetComponentInChildren<BoxCollider>();
        Vector3 centre = body != null ? body.center : new Vector3(0f, 0.8f, 0f);
        Vector3 size = body != null ? body.size : new Vector3(1.85f, 1.2f, 4.8f);
        float front = centre.z + size.z * 0.5f, rear = centre.z - size.z * 0.5f;
        float halfWidth = size.x * 0.5f - 0.25f;
        foreach (float side in new[] { -1f, 1f })
        {
            Light head = NewLight(root, "Ego Headlight", new Vector3(side * halfWidth, 0.72f, front + 0.05f), Quaternion.Euler(4f, 0f, 0f));
            head.type = LightType.Spot;
            head.spotAngle = 70f;
            head.innerSpotAngle = 30f;
            head.range = 60f;
            head.intensity = 70f;
            head.color = new Color(1f, 0.97f, 0.9f);
            Light tail = NewLight(root, "Ego Tail Light", new Vector3(side * halfWidth, 0.85f, rear - 0.1f), Quaternion.identity);
            tail.type = LightType.Point;
            tail.range = 2.2f;
            tail.intensity = 0.35f;
            tail.color = new Color(1f, 0.08f, 0.05f);
        }
        // The lamp materials (EgoCar_HeadLamp / EgoCar_TailLamp) glow at night.
        foreach (Renderer r in ego.GetComponentsInChildren<Renderer>(true))
        {
            Material[] shared = r.sharedMaterials;
            for (int i = 0; i < shared.Length; i++)
            {
                if (shared[i] == null)
                    continue;
                if (shared[i].name.StartsWith("EgoCar_HeadLamp"))
                    lampGlow.Add((r, i, new Color(1f, 0.97f, 0.9f) * 3f));
                else if (shared[i].name.StartsWith("EgoCar_TailLamp"))
                    lampGlow.Add((r, i, new Color(1f, 0.05f, 0.03f) * 2.5f));
            }
        }
    }

    private void AddTrafficHeadlights()
    {
        foreach (TrafficAgent agent in FindObjectsByType<TrafficAgent>(FindObjectsSortMode.None))
        {
            Renderer[] renderers = agent.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0)
                continue;
            Bounds bounds = renderers[0].bounds;
            foreach (Renderer r in renderers)
                bounds.Encapsulate(r.bounds);
            Transform t = agent.transform;
            Vector3 local = t.InverseTransformPoint(bounds.center);
            float reach = Mathf.Abs(Vector3.Dot(bounds.extents, new Vector3(Mathf.Abs(t.forward.x), Mathf.Abs(t.forward.y), Mathf.Abs(t.forward.z))));
            Light head = NewLight(t, "Headlight", new Vector3(local.x, 0.75f, local.z + reach), Quaternion.Euler(5f, 0f, 0f));
            head.type = LightType.Spot;
            head.spotAngle = 75f;
            head.innerSpotAngle = 35f;
            head.range = 35f;
            head.intensity = 45f;
            head.color = new Color(1f, 0.95f, 0.85f);
        }
    }

    private Light NewLight(Transform parent, string name, Vector3 localPosition, Quaternion localRotation)
    {
        var lightObject = new GameObject(name);
        lightObject.transform.SetParent(parent, false);
        lightObject.transform.localPosition = localPosition;
        lightObject.transform.localRotation = localRotation;
        Light light = lightObject.AddComponent<Light>();
        light.shadows = LightShadows.None;
        light.enabled = false;
        carLights.Add(light);
        return light;
    }

    /// <summary>Sets every light, the sky, fog and ambient for an hour of the day (0-24).</summary>
    public void ApplyHour(float hour, bool refreshAmbient = false)
    {
        Prepare();
        Hour = Mathf.Repeat(hour, 24f);
        // Sun elevation: up at 6:00, highest at noon, down at 18:00, below the horizon at night.
        float elevation = noonElevation * Mathf.Sin((Hour - 6f) / 12f * Mathf.PI);
        float yaw = yawAt10 + (Hour - 10f) * 12f;
        float day = Smooth(Mathf.InverseLerp(-3f, 14f, elevation));   // 0 night, 1 full day
        float low = 1f - Smooth(Mathf.InverseLerp(4f, 28f, elevation));   // warm low-sun light
        nightFactor = 1f - Smooth(Mathf.InverseLerp(-7f, 2f, elevation));

        // Below the horizon the moon takes over as the main light (it casts the shadows and the
        // procedural sky is drawn round it, dim and blue), rising opposite the setting sun.
        bool sunUp = elevation > 0f;
        if (sun != null)
        {
            sun.transform.rotation = Quaternion.Euler(Mathf.Max(elevation, -10f), yaw, 0f);
            sun.color = Color.Lerp(DaySun, LowSun, low);
            sun.intensity = sunIntensity * day;
            sun.enabled = sunUp;
        }
        if (moon != null)
        {
            moon.enabled = !sunUp;
            moon.intensity = 0.22f * Smooth(Mathf.InverseLerp(0f, 12f, -elevation));
            moon.transform.rotation = Quaternion.Euler(Mathf.Min(-elevation, 42f), yaw + 180f, 0f);
        }
        RenderSettings.sun = sunUp || moon == null ? sun : moon;

        if (sky != null)
        {
            if (sky.HasProperty("_Exposure"))
                sky.SetFloat("_Exposure", sunUp ? Mathf.Lerp(0.55f, skyExposure, day) : Mathf.Lerp(0.55f, 0.1f, nightFactor));
            if (sky.HasProperty("_SkyTint"))
                sky.SetColor("_SkyTint", Color.Lerp(skyTint, new Color(0.3f, 0.38f, 0.62f), nightFactor));
            if (sky.HasProperty("_AtmosphereThickness"))
                sky.SetFloat("_AtmosphereThickness", Mathf.Lerp(skyAtmosphere, skyAtmosphere * 1.35f, low * day));
        }
        // Ambient and reflections: the daytime probe dimmed towards night, warmer at a low sun and
        // bluer at night, plus a faint blue floor so shaded sides never go fully black.
        SphericalHarmonicsL2 probe = dayProbe * Mathf.Lerp(0.1f, 1f, day);
        Color tint = Color.Lerp(Color.Lerp(Color.white, new Color(1f, 0.88f, 0.76f), low * day), new Color(0.7f, 0.8f, 1f), nightFactor);
        for (int c = 0; c < 9; c++)
        {
            probe[0, c] *= tint.r;
            probe[1, c] *= tint.g;
            probe[2, c] *= tint.b;
        }
        probe.AddAmbientLight(new Color(0.025f, 0.035f, 0.07f) * nightFactor);
        RenderSettings.ambientProbe = probe;
        RenderSettings.reflectionIntensity = reflectionIntensity * Mathf.Lerp(0.15f, 1f, day);
        Color fog = Color.Lerp(fogColor, DuskFog, low * day);
        RenderSettings.fogColor = Color.Lerp(fog, NightFog, nightFactor);
        RenderSettings.fogDensity = fogDensity * Mathf.Lerp(1f, 1.4f, Mathf.Max(nightFactor, low * day));

        // Lamps and glow only change when they switch on or off, not every frame.
        int state = nightFactor > 0.35f ? 1 : 0;
        if (state != lightsState)
        {
            lightsState = state;
            SetNightLights(state == 1);
        }
    }

    private void SetNightLights(bool on)
    {
        foreach (Light light in lampLights)
            if (light != null) light.enabled = on;
        foreach (Light light in carLights)
            if (light != null) light.enabled = on;
        foreach (var glow in lampGlow)
        {
            if (glow.renderer == null)
                continue;
            var block = new MaterialPropertyBlock();
            glow.renderer.GetPropertyBlock(block, glow.index);
            block.SetColor("_EmissionColor", on ? glow.on : Color.black);
            glow.renderer.SetPropertyBlock(block, glow.index);
        }
    }

    private static float Smooth(float x) => x * x * (3f - 2f * x);

    private void OnDisable()
    {
        if (!prepared)
            return;
        // Back to the scene's fixed light.
        if (sun != null)
        {
            sun.transform.rotation = sunRotation;
            sun.color = sunColor;
            sun.intensity = sunIntensity;
            sun.enabled = true;
        }
        if (originalSky != null)
            RenderSettings.skybox = originalSky;
        RenderSettings.sun = sun;
        foreach (var (renderer, materials) in unlitRenderers)
            if (renderer != null) renderer.sharedMaterials = materials;
        RenderSettings.ambientMode = ambientMode;
        RenderSettings.ambientProbe = dayProbe;
        RenderSettings.reflectionIntensity = reflectionIntensity;
        RenderSettings.fogColor = fogColor;
        RenderSettings.fogDensity = fogDensity;
        if (moon != null) moon.enabled = false;
        foreach (Light light in lampLights) if (light != null) light.enabled = false;
        foreach (Light light in carLights) if (light != null) light.enabled = false;
        foreach (var glow in lampGlow)
            if (glow.renderer != null) glow.renderer.SetPropertyBlock(null, glow.index);
        lightsState = -1;
    }

    private void OnGUI()
    {
        if (!showClock || !enabled)
            return;
        int h = Mathf.FloorToInt(Hour), m = Mathf.FloorToInt((Hour - h) * 60f);
        string text = $"{h:00}:{m:00}   T +1 h   Y {(fast ? "normal" : "fast")} time";
        var style = new GUIStyle(GUI.skin.box) { fontSize = 14, alignment = TextAnchor.MiddleCenter };
        GUI.Box(new Rect(Screen.width * 0.5f - 120f, 8f, 240f, 26f), text, style);
    }
}
