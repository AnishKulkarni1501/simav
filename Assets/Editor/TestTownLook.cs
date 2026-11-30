using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

/// <summary>
/// Visual polish for the Test Town scene (URP): a warm, lower afternoon sun with long soft
/// shadows, a hazy procedural sky lighting the scene, light dusty distance haze, longer shadow
/// distance, and post-processing (ACES tonemapping, bloom, colour grading, vignette, SMAA) on
/// the cameras people look at. The Detection Camera that feeds YOLO keeps post-processing off.
/// TestTownBuilder.Build applies it to a rebuilt scene; Capstone > Apply Test Town Look applies
/// it to the saved one. Command line (before/after shots in TestTownPreviews/look_*.png):
///   Unity.exe -batchmode -projectPath . -executeMethod TestTownLook.ApplyFromCommandLine
/// </summary>
public static class TestTownLook
{
    private const string ScenePath = "Assets/Scenes/TestTown.unity";
    private const string ProfilePath = "Assets/Settings/TestTownPostProfile.asset";
    private const string SkyPath = "Assets/Settings/TestTownSky.mat";
    private const string VolumeName = "Post Processing";

    [MenuItem("Capstone/Apply Test Town Look")]
    public static void ApplyMenu()
    {
        if (EditorSceneManager.GetActiveScene().path != ScenePath)
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;
            EditorSceneManager.OpenScene(ScenePath);
        }
        Apply();
        EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene());
    }

    public static void ApplyFromCommandLine()
    {
        try
        {
            EditorSceneManager.OpenScene(ScenePath);
            Shots("before");
            Apply();
            EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene());
            AssetDatabase.SaveAssets();
            Shots("after");
            EditorApplication.Exit(0);
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            EditorApplication.Exit(1);
        }
    }

    /// <summary>Applies the look to the open scene (and the shared URP asset). Safe to repeat.</summary>
    public static void Apply()
    {
        // Sun: warmer and lower than the default, so buildings and vehicles cast long shadows.
        Light sun = RenderSettings.sun;
        if (sun == null)
            foreach (Light light in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (light.type == LightType.Directional) { sun = light; break; }
        if (sun != null)
        {
            Undo.RecordObject(sun, "Test Town look");
            Undo.RecordObject(sun.transform, "Test Town look");
            sun.transform.rotation = Quaternion.Euler(42f, -35f, 0f);
            sun.color = new Color(1f, 0.93f, 0.82f);
            sun.intensity = 1.35f;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.85f;
            RenderSettings.sun = sun;
        }

        // Sky and ambient light from it, plus a light dusty haze.
        RenderSettings.skybox = SkyMaterial();
        RenderSettings.ambientMode = AmbientMode.Skybox;
        RenderSettings.ambientIntensity = 1.45f;   // fill so shaded walls are not black
        RenderSettings.reflectionIntensity = 0.9f;
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.ExponentialSquared;
        RenderSettings.fogDensity = 0.0035f;
        RenderSettings.fogColor = new Color(0.79f, 0.79f, 0.77f);
        DynamicGI.UpdateEnvironment();

        // Shadows reach further than the template's 50 m (they popped in front of the chase view).
        var pipeline = (QualitySettings.renderPipeline ?? GraphicsSettings.defaultRenderPipeline) as UniversalRenderPipelineAsset;
        if (pipeline != null)
        {
            pipeline.shadowDistance = 120f;
            EditorUtility.SetDirty(pipeline);
        }

        // Global post-processing volume.
        GameObject volumeObject = GameObject.Find(VolumeName) ?? new GameObject(VolumeName);
        if (!volumeObject.TryGetComponent(out Volume volume))
            volume = volumeObject.AddComponent<Volume>();
        volume.isGlobal = true;
        volume.priority = 1f;
        volume.sharedProfile = PostProfile();
        EditorUtility.SetDirty(volume);

        // Post-processing on every camera people look at; never on the detector's camera, so
        // its frames match what the detector was evaluated on.
        foreach (Camera camera in Object.FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
            bool detector = camera.name == "Detection Camera";
            data.renderPostProcessing = !detector;
            data.antialiasing = detector ? AntialiasingMode.None : AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            data.antialiasingQuality = AntialiasingQuality.High;
            EditorUtility.SetDirty(data);
            if (PrefabUtility.IsPartOfPrefabInstance(data))
                PrefabUtility.RecordPrefabInstancePropertyModifications(data);
        }
        // Proper materials on the ego car (it imported untextured, mostly plain white), and the
        // day-night cycle (interactive play only; it stays off in training and benchmark runs).
        EgoCarMaterials.Apply(GameObject.Find("EgoCar"));
        EnsureDayNightCycle();
        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
    }

    /// <summary>Adds the "Day Night Cycle" object (DayNightCycle on the scene's sun) if missing.</summary>
    public static void EnsureDayNightCycle()
    {
        var cycle = Object.FindFirstObjectByType<DayNightCycle>(FindObjectsInactive.Include);
        if (cycle == null)
        {
            var go = new GameObject("Day Night Cycle");
            Undo.RegisterCreatedObjectUndo(go, "Day-night cycle");
            cycle = go.AddComponent<DayNightCycle>();
        }
        Light sun = RenderSettings.sun;
        if (sun == null)
            foreach (Light light in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (light.type == LightType.Directional) { sun = light; break; }
        cycle.sun = sun;
        EditorUtility.SetDirty(cycle);
    }

    private static Material SkyMaterial()
    {
        var sky = AssetDatabase.LoadAssetAtPath<Material>(SkyPath);
        if (sky == null)
        {
            sky = new Material(Shader.Find("Skybox/Procedural"));
            AssetDatabase.CreateAsset(sky, SkyPath);
        }
        sky.SetFloat("_SunDisk", 2f);   // high quality sun disc
        sky.SetFloat("_SunSize", 0.035f);
        sky.SetFloat("_SunSizeConvergence", 6f);
        sky.SetFloat("_AtmosphereThickness", 0.95f);
        sky.SetColor("_SkyTint", new Color(0.55f, 0.6f, 0.68f));
        sky.SetColor("_GroundColor", new Color(0.45f, 0.42f, 0.38f));
        sky.SetFloat("_Exposure", 1.3f);
        EditorUtility.SetDirty(sky);
        return sky;
    }

    private static VolumeProfile PostProfile()
    {
        // Rebuilt each time so the settings here are the whole truth.
        AssetDatabase.DeleteAsset(ProfilePath);
        var profile = ScriptableObject.CreateInstance<VolumeProfile>();
        AssetDatabase.CreateAsset(profile, ProfilePath);

        var tonemapping = Add<Tonemapping>(profile);
        tonemapping.mode.Override(TonemappingMode.ACES);

        var bloom = Add<Bloom>(profile);
        bloom.threshold.Override(1.0f);
        bloom.intensity.Override(0.35f);
        bloom.scatter.Override(0.7f);

        var colour = Add<ColorAdjustments>(profile);
        colour.postExposure.Override(0.25f);
        colour.contrast.Override(8f);
        colour.saturation.Override(-6f);   // the flat-colour materials are already loud

        var white = Add<WhiteBalance>(profile);
        white.temperature.Override(4f);   // warm daylight

        var vignette = Add<Vignette>(profile);
        vignette.intensity.Override(0.22f);
        vignette.smoothness.Override(0.45f);

        EditorUtility.SetDirty(profile);
        AssetDatabase.SaveAssets();
        return profile;
    }

    private static T Add<T>(VolumeProfile profile) where T : VolumeComponent
    {
        T component = profile.Add<T>();
        component.name = typeof(T).Name;
        AssetDatabase.AddObjectToAsset(component, profile);
        return component;
    }

    // ---- Before/after shots ----

    private static void Shots(string tag)
    {
        string dir = Path.Combine(Directory.GetCurrentDirectory(), "TestTownPreviews");
        Directory.CreateDirectory(dir);
        GameObject ego = GameObject.Find("EgoCar");
        if (ego != null)
        {
            Transform t = ego.transform;
            Shot(dir, $"look_{tag}_chase.png", t.position - t.forward * 9f + Vector3.up * 3.5f, t.position + t.forward * 10f);
        }
        Shot(dir, $"look_{tag}_junction.png", new Vector3(-24f, 4f, -9f), new Vector3(0f, 0.5f, 0f));
        Shot(dir, $"look_{tag}_market.png", new Vector3(-118f, 9f, -14f), new Vector3(-60f, 0f, 0f));
        Shot(dir, $"look_{tag}_roadworks.png", new Vector3(18f, 7f, 14f), new Vector3(60f, 0f, 3f));
        Shot(dir, $"look_{tag}_residential.png", new Vector3(-246f, 8f, 100f), new Vector3(-240f, 0f, 30f));
    }

    private static void Shot(string dir, string file, Vector3 eye, Vector3 look)
    {
        var go = new GameObject("Look Camera");
        try
        {
            go.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(look - eye));
            var camera = go.AddComponent<Camera>();
            camera.fieldOfView = 60f;
            camera.nearClipPlane = 0.3f;
            camera.farClipPlane = 2000f;
            UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
            data.renderPostProcessing = GameObject.Find(VolumeName) != null;
            data.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            TestTownBuilder.RenderWith(camera, Path.Combine(dir, file), 1280, 720);
        }
        finally
        {
            Object.DestroyImmediate(go);
        }
    }
}
