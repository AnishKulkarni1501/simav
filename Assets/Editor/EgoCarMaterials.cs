using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>
/// Real materials for the ego car. FINAL_MODEL.fbx imports with no textures: nearly all of its
/// materials came in plain white (tyres, rims, trim, interior, chrome, underbody) and its glass at
/// alpha 0 (invisible, so the white interior showed through the windows and the roof). This builds
/// a small set of URP materials in Assets/Materials/EgoCar (clear-coated paint, tinted glass, black
/// trim, rubber, chrome, head and tail lamps that the day-night cycle lights up at night) and assigns
/// them by the model's material names; head and tail lamp parts are told apart by where they sit.
/// The detection camera never sees the ego body (its layer is culled), so detection is unaffected.
/// Applied by TestTownLook.Apply (and so on every town build).
/// </summary>
public static class EgoCarMaterials
{
    private const string Folder = "Assets/Materials/EgoCar";

    /// <summary>Assigns the materials to the ego car's renderers. Safe to repeat.</summary>
    public static int Apply(GameObject ego)
    {
        if (ego == null)
            return 0;
        var mats = BuildMaterials();
        int assigned = 0;
        foreach (Renderer renderer in ego.GetComponentsInChildren<Renderer>(true))
        {
            Material[] shared = renderer.sharedMaterials;
            bool front = ego.transform.InverseTransformPoint(renderer.bounds.center).z > 0f;
            bool changed = false;
            for (int i = 0; i < shared.Length; i++)
            {
                if (shared[i] == null)
                    continue;
                string key = Pick(shared[i].name, renderer.name, front);
                if (key == null || !mats.TryGetValue(key, out Material material) || shared[i] == material)
                    continue;
                shared[i] = material;
                changed = true;
                assigned++;
            }
            if (changed)
            {
                Undo.RecordObject(renderer, "Ego car materials");
                renderer.sharedMaterials = shared;
                EditorUtility.SetDirty(renderer);
            }
        }
        return assigned;
    }

    /// <summary>Which of our materials replaces the model's `material` on renderer `part`.</summary>
    private static string Pick(string material, string part, bool front)
    {
        if (material.StartsWith("EgoCar_"))
        {
            // Re-applying: keep lamp sides right, otherwise leave as is.
            if (material == "EgoCar_HeadLamp" || material == "EgoCar_TailLamp")
                return front ? "HeadLamp" : "TailLamp";
            return null;
        }
        switch (material)
        {
            case "CarPaint": return "Paint";
            case "glass": return part == "glass_HL" ? "HeadlampGlass" : "Glass";
            case "dark_glass": return "DarkGlass";
            case "red_glass": return "TailGlass";
            case "glas_surr": return "BlackGloss";
            case "Plastic_MapB": return "BlackPlastic";
            case "Map_C": return "BlackGloss";
            case "Blask_Light": return "BlackGloss";
            case "rearLight_Plast": return front ? "BlackGloss" : "TailHousing";
            case "rubber1": return "Rubber";
            case "tyre1": return "Tyre";
            case "black_rim": return "DarkAlloy";
            case "rim_Chrome":
            case "Chrome":
            case "chrome_2":
            case "Chrome_Mat":
            case "Ch_Rearlight":
            case "rim_alpha":
            case "alpha1":
            case "rim_badge": return "Chrome";
            case "chrome_light":
            case "glass_light": return front ? "Reflector" : "TailHousing";
            case "breaks": return "Brakes";
            case "interior1": return "Interior";
            case "mirrors": return "Mirror";
            case "under": return "Underbody";
            case "emiss_light": return front ? "HeadLamp" : "TailLamp";
            case "Blue_Light": return "BlueTrim";
            default: return null;
        }
    }

    private static Dictionary<string, Material> BuildMaterials()
    {
        if (!AssetDatabase.IsValidFolder(Folder))
        {
            if (!AssetDatabase.IsValidFolder("Assets/Materials"))
                AssetDatabase.CreateFolder("Assets", "Materials");
            AssetDatabase.CreateFolder("Assets/Materials", "EgoCar");
        }
        var m = new Dictionary<string, Material>();
        // Deep red metallic paint under a clear coat (Complex Lit), like the original colour.
        m["Paint"] = Make("Paint", new Color(0.50f, 0.025f, 0.035f), 0.55f, 0.78f, clearCoat: true);
        m["Glass"] = Make("Glass", new Color(0.03f, 0.045f, 0.05f, 0.62f), 0f, 0.96f, transparent: true);
        m["DarkGlass"] = Make("DarkGlass", new Color(0.01f, 0.012f, 0.015f, 0.88f), 0f, 0.97f, transparent: true);
        m["HeadlampGlass"] = Make("HeadlampGlass", new Color(0.85f, 0.9f, 0.95f, 0.14f), 0f, 0.98f, transparent: true);
        m["TailGlass"] = Make("TailGlass", new Color(0.55f, 0.01f, 0.01f, 0.72f), 0f, 0.93f, transparent: true);
        m["BlackGloss"] = Make("BlackGloss", new Color(0.018f, 0.018f, 0.02f), 0f, 0.82f);
        m["BlackPlastic"] = Make("BlackPlastic", new Color(0.035f, 0.035f, 0.037f), 0f, 0.32f);
        m["Rubber"] = Make("Rubber", new Color(0.03f, 0.03f, 0.03f), 0f, 0.22f);
        m["Tyre"] = Make("Tyre", new Color(0.045f, 0.045f, 0.047f), 0f, 0.18f);
        m["DarkAlloy"] = Make("DarkAlloy", new Color(0.12f, 0.125f, 0.13f), 0.85f, 0.62f);
        m["Chrome"] = Make("Chrome", new Color(0.86f, 0.87f, 0.88f), 1f, 0.9f);
        m["Reflector"] = Make("Reflector", new Color(0.78f, 0.8f, 0.82f), 1f, 0.86f);
        m["Brakes"] = Make("Brakes", new Color(0.32f, 0.31f, 0.3f), 0.8f, 0.42f);
        m["Interior"] = Make("Interior", new Color(0.085f, 0.075f, 0.068f), 0f, 0.28f);
        m["Mirror"] = Make("Mirror", new Color(0.92f, 0.93f, 0.94f), 1f, 0.97f);
        m["Underbody"] = Make("Underbody", new Color(0.04f, 0.04f, 0.04f), 0f, 0.1f);
        m["TailHousing"] = Make("TailHousing", new Color(0.16f, 0.01f, 0.012f), 0f, 0.85f);
        m["BlueTrim"] = Make("BlueTrim", new Color(0.04f, 0.09f, 0.28f), 0.3f, 0.8f);
        // Lamps: emission on, black by day; DayNightCycle lights them at night.
        m["HeadLamp"] = Make("HeadLamp", new Color(0.92f, 0.93f, 0.95f), 0f, 0.9f, emissive: true);
        m["TailLamp"] = Make("TailLamp", new Color(0.6f, 0.02f, 0.02f), 0f, 0.9f, emissive: true);
        AssetDatabase.SaveAssets();
        return m;
    }

    private static Material Make(string key, Color colour, float metallic, float smoothness,
        bool transparent = false, bool clearCoat = false, bool emissive = false)
    {
        string path = $"{Folder}/EgoCar_{key}.mat";
        Shader shader = clearCoat ? Shader.Find("Universal Render Pipeline/Complex Lit") : null;
        if (shader == null)
            shader = Shader.Find("Universal Render Pipeline/Lit");
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            material = new Material(shader);
            AssetDatabase.CreateAsset(material, path);
        }
        material.shader = shader;
        material.name = "EgoCar_" + key;
        material.SetColor("_BaseColor", colour);
        material.SetFloat("_Metallic", metallic);
        material.SetFloat("_Smoothness", smoothness);
        material.SetFloat("_EnvironmentReflections", 1f);
        material.SetFloat("_SpecularHighlights", 1f);

        if (transparent)
        {
            // Premultiplied: the glass stays see-through but keeps its full reflections.
            material.SetFloat("_Surface", 1f);
            material.SetFloat("_Blend", 1f);
            material.SetFloat("_SrcBlend", (float)BlendMode.One);
            material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            material.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_ZWrite", 0f);
            material.SetOverrideTag("RenderType", "Transparent");
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.EnableKeyword("_ALPHAPREMULTIPLY_ON");
            material.renderQueue = (int)RenderQueue.Transparent;
            material.SetShaderPassEnabled("DepthOnly", false);
            material.SetShaderPassEnabled("ShadowCaster", false);
        }
        else
        {
            material.SetFloat("_Surface", 0f);
            material.SetFloat("_ZWrite", 1f);
            material.SetFloat("_SrcBlend", (float)BlendMode.One);
            material.SetFloat("_DstBlend", (float)BlendMode.Zero);
            material.SetOverrideTag("RenderType", "Opaque");
            material.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            material.renderQueue = -1;
            material.SetShaderPassEnabled("DepthOnly", true);
            material.SetShaderPassEnabled("ShadowCaster", true);
        }
        if (clearCoat)
        {
            material.SetFloat("_ClearCoat", 1f);
            material.SetFloat("_ClearCoatMask", 1f);
            material.SetFloat("_ClearCoatSmoothness", 0.95f);
            material.EnableKeyword("_CLEARCOAT");
        }
        if (emissive)
        {
            material.EnableKeyword("_EMISSION");
            material.SetColor("_EmissionColor", Color.black);
            material.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
        }
        else
            material.DisableKeyword("_EMISSION");
        EditorUtility.SetDirty(material);
        return material;
    }

    // ---- Command line: apply to the saved scene, plus close-ups and day-night previews ----

    /// <summary>
    ///   Unity.exe -batchmode -projectPath . -executeMethod EgoCarMaterials.ApplyFromCommandLine
    /// Assigns the materials, adds the day-night cycle object, saves the scene, and renders
    /// TestTownPreviews/ego_close_*.png and daynight_*.png (the preview lights are not saved).
    /// </summary>
    public static void ApplyFromCommandLine()
    {
        try
        {
            EditorSceneManager.OpenScene("Assets/Scenes/TestTown.unity");
            int n = Apply(GameObject.Find("EgoCar"));
            TestTownLook.EnsureDayNightCycle();
            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene());
            AssetDatabase.SaveAssets();
            Debug.Log($"EgoCarMaterials: {n} material slots assigned");
            Previews();
            EditorApplication.Exit(0);
        }
        catch (System.Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
    }

    /// <summary>Only the previews, from the saved scene (nothing saved).</summary>
    public static void PreviewsFromCommandLine()
    {
        try
        {
            EditorSceneManager.OpenScene("Assets/Scenes/TestTown.unity");
            Previews();
            EditorApplication.Exit(0);
        }
        catch (System.Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
    }

    /// <summary>Close-ups of the ego car and the town at several hours (scene left unsaved).</summary>
    public static void Previews()
    {
        string dir = Path.Combine(Directory.GetCurrentDirectory(), "TestTownPreviews");
        Directory.CreateDirectory(dir);
        GameObject ego = GameObject.Find("EgoCar");
        Transform e = ego.transform;
        Vector3 c = e.position + Vector3.up * 0.8f;
        // Warm-up: the first frame in a fresh editor can render before shaders finish compiling.
        Shot(dir, "ego_warmup.png", c + e.forward * 6.5f, c, 320, 200, 45f);
        File.Delete(Path.Combine(dir, "ego_warmup.png"));
        Shot(dir, "ego_close_front.png", c + e.forward * 6.5f + e.right * 2.5f + Vector3.up * 1.0f, c, 960, 600, 45f);
        Shot(dir, "ego_close_rear.png", c - e.forward * 6.5f - e.right * 2.5f + Vector3.up * 1.4f, c, 960, 600, 45f);
        Shot(dir, "ego_close_side.png", c + e.right * 6.5f + Vector3.up * 0.4f, c, 960, 600, 45f);

        var cycle = Object.FindFirstObjectByType<DayNightCycle>();
        if (cycle == null)
            return;
        cycle.Prepare();
        foreach (float hour in new[] { 6.6f, 10f, 17.3f, 18.4f, 22f })
        {
            cycle.ApplyHour(hour, true);
            string tag = $"{Mathf.FloorToInt(hour):00}{Mathf.RoundToInt((hour % 1f) * 60f):00}";
            Shot(dir, $"daynight_{tag}_chase.png", e.position - e.forward * 9f + Vector3.up * 3.5f, e.position + e.forward * 10f, 1280, 720, 60f);
            Shot(dir, $"daynight_{tag}_market.png", new Vector3(-118f, 9f, -14f), new Vector3(-60f, 0f, 0f), 1280, 720, 60f);
            Shot(dir, $"daynight_{tag}_egofront.png", c + e.forward * 9f + e.right * 3f + Vector3.up * 1.5f, c + e.forward * 2f, 1280, 720, 55f);
        }
    }

    private static void Shot(string dir, string file, Vector3 eye, Vector3 look, int w, int h, float fov)
    {
        var go = new GameObject("Preview Camera");
        try
        {
            go.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(look - eye));
            var camera = go.AddComponent<Camera>();
            camera.fieldOfView = fov;
            camera.nearClipPlane = 0.1f;
            camera.farClipPlane = 2000f;
            UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
            data.renderPostProcessing = true;
            data.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            TestTownBuilder.RenderWith(camera, Path.Combine(dir, file), w, h);
        }
        finally
        {
            Object.DestroyImmediate(go);
        }
    }
}
