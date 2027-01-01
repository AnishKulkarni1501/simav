using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Renders every candidate traffic/pedestrian/animal model from the front (+Z side) with a
/// red arrow along +Z, so their yaw corrections can be checked. Writes TestTownPreviews/lineup_*.png.
/// Command line: -executeMethod TestTownLineup.RenderFromCommandLine
/// </summary>
public static class TestTownLineup
{
    public static readonly (string path, Vector3 euler)[] Models =
    {
        ("Assets/Models/sketchfab/tata_se_lorry/scene.gltf", new Vector3(-90f, 0f, 0f)),
        ("Assets/Models/sketchfab/tata_se_lorry/scene.gltf", new Vector3(90f, 0f, 0f)),
        ("Assets/Models/sketchfab/indian_truck_low/scene.gltf", Vector3.zero),
        ("Assets/Models/sketchfab/indian_bus/scene.gltf", new Vector3(-90f, 0f, 0f)),
        ("Assets/Models/sketchfab/autorickshaw_lowpoly/scene.gltf", new Vector3(-90f, 0f, 0f)),
        ("Assets/Models/sketchfab/hyundai_i20/scene.gltf", new Vector3(-90f, 0f, 0f)),
    };

    public static void RenderFromCommandLine()
    {
        try { Render(); EditorApplication.Exit(0); }
        catch (System.Exception e) { Debug.LogException(e); EditorApplication.Exit(1); }
    }

    [MenuItem("Capstone/Render Model Lineup")]
    public static void Render()
    {
        EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
        string dir = Path.Combine(Directory.GetCurrentDirectory(), "TestTownPreviews");
        Directory.CreateDirectory(dir);
        for (int i = 0; i < Models.Length; i++)
        {
            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(Models[i].path);
            if (asset == null)
            {
                Debug.LogWarning("Lineup: missing " + Models[i].path);
                continue;
            }
            var root = new GameObject("root");
            var model = (GameObject)Object.Instantiate(asset, root.transform);
            model.transform.localRotation = Quaternion.Euler(Models[i].euler);
            Bounds bounds = TestTownBuilder.LocalBounds(root.transform);
            float size = Mathf.Max(bounds.size.x, bounds.size.y, bounds.size.z);
            model.transform.localScale *= 4f / Mathf.Max(size, 0.001f);
            bounds = TestTownBuilder.LocalBounds(root.transform);
            model.transform.localPosition -= new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
            bounds = TestTownBuilder.LocalBounds(root.transform);

            var arrow = GameObject.CreatePrimitive(PrimitiveType.Cube);
            arrow.transform.position = new Vector3(0f, 0.05f, 3.5f);
            arrow.transform.localScale = new Vector3(0.15f, 0.1f, 3f);
            arrow.GetComponent<Renderer>().sharedMaterial = TestTownBuilder.GetMaterial("LineupArrow", Color.red);

            var cameraObject = new GameObject("cam");
            var camera = cameraObject.AddComponent<Camera>();
            cameraObject.transform.position = new Vector3(9f, 2.2f, 0.5f);
            cameraObject.transform.LookAt(new Vector3(0f, bounds.size.y * 0.4f, 0f));
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.8f, 0.85f, 0.9f);
            string name = Path.GetFileName(Path.GetDirectoryName(Models[i].path)).Replace(" ", "_");
            Debug.Log($"Lineup {i}: {name} raw size {bounds.size}");
            TestTownBuilder.RenderWith(camera, Path.Combine(dir, $"lineup4_{i:00}_{name}.png"), 480, 320);
            Object.DestroyImmediate(cameraObject);
            Object.DestroyImmediate(arrow);
            Object.DestroyImmediate(root);
        }
    }
}
