using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Random = System.Random;

/// <summary>
/// Town dressing for Test Town from Sketchfab models (CC Attribution, see
/// Assets/Models/sketchfab/CREDITS.md; fetched with tools/sketchfab_fetch.py): Indian houses on
/// the outer blocks, tower blocks for the tall inner buildings, water tanks on the remaining
/// flat roofs, and electric poles, street lamps, coconut trees, kiosks and dustbins on the
/// verges of the main roads. Props have no colliders, so traffic, pedestrians and the car's
/// sensors are unaffected; buildings keep a box collider as the plain blocks had.
/// Called from TestTownBuilder.Build. It has its own random seed, so the builder's random
/// sequence (and with it traffic and scenario placement) is unchanged.
/// Lineup check: -executeMethod TestTownDressing.LineupFromCommandLine (TestTownPreviews/dress_*.png).
/// </summary>
public static class TestTownDressing
{
    private const string Dir = "Assets/Models/sketchfab/";

    /// <summary>Model, rotation that stands it up (Sketchfab glTF is Z-up), yaw that turns its front to +Z.</summary>
    private static readonly Dictionary<string, (Vector3 euler, float yaw)> Models = new Dictionary<string, (Vector3, float)>
    {
        ["indian_house"] = (new Vector3(-90f, 0f, 0f), 0f),
        ["indian_house_old"] = (new Vector3(-90f, 0f, 0f), 0f),
        ["village_house"] = (new Vector3(-90f, 0f, 0f), 0f),
        ["house_under_construction"] = (new Vector3(-90f, 0f, 0f), 0f),
        ["indian_street_shop"] = (new Vector3(-90f, 0f, 0f), 0f),
        ["asian_tower_block"] = (new Vector3(-90f, 0f, 0f), 0f),
        ["lowpoly_apartment"] = (new Vector3(-90f, 0f, 0f), 0f),
        ["electric_pole"] = (new Vector3(-90f, 0f, 0f), 0f),
        ["coconut_tree"] = (new Vector3(-90f, 0f, 0f), 0f),
        ["water_tank"] = (new Vector3(-90f, 0f, 0f), 0f),
        ["street_lamp"] = (new Vector3(-90f, 0f, 0f), 0f),
        ["trash_can"] = (new Vector3(-90f, 0f, 0f), 0f),
        // Modelled in Blender (tools/blender/town_models.py): glTF Y-up, front already +Z.
        ["shop_row_a"] = (Vector3.zero, 0f),
        ["shop_row_b"] = (Vector3.zero, 0f),
        ["vendor_cart"] = (Vector3.zero, 0f),
        ["tea_stall"] = (Vector3.zero, 0f),
        ["bus_shelter"] = (Vector3.zero, 0f),
    };

    private const string BlenderDir = "Assets/Models/blender/";

    private static readonly string[] Houses = { "indian_house", "indian_house_old", "village_house", "indian_house", "house_under_construction" };

    private static Random random = new Random(1740);

    /// <summary>Start a fresh, repeatable placement (once per build).</summary>
    public static void Reset() => random = new Random(1740);

    private static float Range(float min, float max) => min + (float)random.NextDouble() * (max - min);

    private static GameObject LoadModel(string name) =>
        AssetDatabase.LoadAssetAtPath<GameObject>(Dir + name + "/scene.gltf") ??
        AssetDatabase.LoadAssetAtPath<GameObject>(BlenderDir + name + ".glb");

    /// <summary>
    /// One model standing on `at`, front turned by `yaw` (0 = +Z), scaled uniformly to `height`
    /// metres but no wider than `maxFootprint` (0: no limit). Null if the model is missing.
    /// </summary>
    public static GameObject Place(Transform parent, string name, Vector3 at, float yaw, float height, float maxFootprint = 0f)
    {
        GameObject asset = LoadModel(name);
        if (asset == null)
        {
            Debug.LogWarning("TestTownDressing: missing model " + name + " (run tools/sketchfab_fetch.py or tools/blender/town_models.py)");
            return null;
        }
        var root = new GameObject(name);
        root.transform.SetParent(parent, false);
        var model = (GameObject)PrefabUtility.InstantiatePrefab(asset, root.transform);
        model.transform.localRotation = Quaternion.Euler(0f, Models[name].yaw, 0f) * Quaternion.Euler(Models[name].euler);
        Bounds bounds = MeshBounds(root.transform);
        float scale = height / Mathf.Max(bounds.size.y, 0.001f);
        if (maxFootprint > 0f)
            scale = Mathf.Min(scale, maxFootprint / Mathf.Max(bounds.size.x, bounds.size.z, 0.001f));
        model.transform.localScale *= scale;
        bounds = MeshBounds(root.transform);
        model.transform.localPosition -= new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
        root.transform.SetPositionAndRotation(at, Quaternion.Euler(0f, yaw, 0f));
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            GameObjectUtility.SetStaticEditorFlags(t.gameObject, StaticEditorFlags.BatchingStatic);
        return root;
    }

    /// <summary>
    /// Extent of the actual mesh vertices in `root`'s space. Renderer bounds come from the glTF's
    /// declared min/max, which some exports get wrong (village_house claims 1.7 m below its
    /// lowest vertex, so it floated above the ground).
    /// </summary>
    private static Bounds MeshBounds(Transform root)
    {
        bool any = false;
        var bounds = new Bounds();
        foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>(true))
        {
            if (filter.sharedMesh == null)
                continue;
            Matrix4x4 toRoot = root.worldToLocalMatrix * filter.transform.localToWorldMatrix;
            foreach (Vector3 vertex in filter.sharedMesh.vertices)
            {
                Vector3 p = toRoot.MultiplyPoint3x4(vertex);
                if (!any) { bounds = new Bounds(p, Vector3.zero); any = true; }
                else bounds.Encapsulate(p);
            }
        }
        return any ? bounds : TestTownBuilder.LocalBounds(root);
    }

    /// <summary>Yaw that turns a front (+Z) towards the nearest grid road.</summary>
    private static float FacingNearestRoad(Vector3 centre, float spacing, int grid)
    {
        float bestX = float.PositiveInfinity, lineX = 0f, bestZ = float.PositiveInfinity, lineZ = 0f;
        for (int k = 0; k < grid; k++)
        {
            float line = (k - 1) * spacing;
            if (Mathf.Abs(centre.x - line) < bestX) { bestX = Mathf.Abs(centre.x - line); lineX = line; }
            if (Mathf.Abs(centre.z - line) < bestZ) { bestZ = Mathf.Abs(centre.z - line); lineZ = line; }
        }
        if (bestX < bestZ)
            return centre.x < lineX ? 90f : -90f;
        return centre.z < lineZ ? 0f : 180f;
    }

    /// <summary>
    /// Models for one building plot (centre at ground level, footprint w x d, planned height h):
    /// a tower block for tall inner plots, otherwise a cluster of houses. False only when the
    /// models are missing; then the plot stays a plain block (call RoofTanks for it).
    /// </summary>
    public static bool Building(Transform parent, Vector3 centre, float w, float d, float h, bool outer, float spacing, int grid)
    {
        float yaw = FacingNearestRoad(centre, spacing, grid);
        if (!outer && h > 16f)
        {
            GameObject tower = Place(parent, "asian_tower_block", centre, yaw, h, Mathf.Min(w, d));
            if (tower != null)
            {
                AddCollider(tower);
                return true;
            }
        }
        // A two-storey row of shops facing the road on about half of the remaining inner plots.
        if (!outer && random.NextDouble() < 0.5)
        {
            GameObject shops = Place(parent, random.NextDouble() < 0.5 ? "shop_row_a" : "shop_row_b", centre, yaw,
                Range(7.6f, 8.6f), Mathf.Min(w, d) * 0.95f);
            if (shops != null)
            {
                AddCollider(shops);
                return true;
            }
        }
        {
            // Two by two houses, each facing the road, a little jitter so the row is not a grid.
            int placed = 0;
            for (int a = 0; a < 2; a++)
            {
                for (int b = 0; b < 2; b++)
                {
                    Vector3 at = centre + new Vector3((a - 0.5f) * w * 0.5f + Range(-1f, 1f), 0f, (b - 0.5f) * d * 0.5f + Range(-1f, 1f));
                    string house = Houses[random.Next(Houses.Length)];
                    GameObject go = Place(parent, house, at, yaw + (random.NextDouble() < 0.15 ? 90f : 0f),
                        outer ? Range(5.5f, 8f) : Range(7f, 9.5f), Mathf.Min(w, d) * 0.42f);
                    if (go != null)
                    {
                        AddCollider(go);
                        placed++;
                    }
                }
            }
            return placed > 0;
        }
    }

    /// <summary>One or two water tanks on a flat roof (Indian rooftops), top centre at `roof`.</summary>
    public static void RoofTanks(Transform parent, Vector3 roof, float w, float d)
    {
        int count = random.Next(1, 3);
        for (int i = 0; i < count; i++)
        {
            Vector3 at = roof + new Vector3(Range(-0.3f, 0.3f) * w, 0f, Range(-0.3f, 0.3f) * d);
            Place(parent, "water_tank", at, random.Next(4) * 90f, 1.9f);
        }
    }

    private static void AddCollider(GameObject root)
    {
        Bounds bounds = MeshBounds(root.transform);
        var box = root.AddComponent<BoxCollider>();
        box.center = bounds.center;
        box.size = bounds.size;
    }

    /// <summary>
    /// Street furniture along the main grid roads: electric poles on one side and street lamps on
    /// the other every 30 m, coconut trees, kiosks and dustbins in between. Each spot is found by
    /// stepping out from the road until a ray hits the bare ground beyond the footpath; spots
    /// where none is found within the setback (side roads, junction mouths) are skipped.
    /// Needs the roads' colliders (call after Physics.SyncTransforms).
    /// </summary>
    public static void Streets(float spacing, int grid, float setback)
    {
        var parent = new GameObject("Street Furniture").transform;
        for (int along = 0; along < 2; along++)   // 0: roads along X, 1: roads along Z
        {
            for (int line = 0; line < grid; line++)
            {
                for (int seg = 0; seg + 1 < grid; seg++)
                {
                    float fixedCoord = (line - 1) * spacing;
                    float from = (seg - 1) * spacing + 20f, to = seg * spacing - 20f;
                    int slot = 0;
                    bool shelterPlaced = false;
                    for (float s = from; s <= to; s += 15f, slot++)
                    {
                        foreach (float side in new[] { -1f, 1f })
                        {
                            Vector3 roadPoint = along == 0 ? new Vector3(s, 0f, fixedCoord) : new Vector3(fixedCoord, 0f, s);
                            Vector3 outward = along == 0 ? new Vector3(0f, 0f, side) : new Vector3(side, 0f, 0f);
                            if (!VergeOffset(roadPoint, outward, setback, out float verge))
                                continue;
                            // Fronts face the road.
                            float yaw = Quaternion.LookRotation(-outward).eulerAngles.y;
                            bool poleSide = side > 0f;
                            double roll = random.NextDouble();
                            if (slot % 2 == 0)
                                Place(parent, poleSide ? "electric_pole" : "street_lamp", roadPoint + outward * (verge + 0.8f), yaw, poleSide ? 9f : 7.5f);
                            else if (!shelterPlaced && slot == 3 && verge + 3f < setback - 1f)
                            {
                                Place(parent, "bus_shelter", roadPoint + outward * (verge + 1.6f), yaw, 3f);   // one stop per block side
                                shelterPlaced = true;
                            }
                            else if (roll < 0.14)
                                Place(parent, "vendor_cart", roadPoint + outward * (verge + 1.3f) + Jitter(along) * 0.3f, yaw + Range(-15f, 15f), 2.6f);
                            else if (roll < 0.24 && verge + 4f < setback - 1f)
                                Place(parent, "tea_stall", roadPoint + outward * (verge + 2.2f), yaw, 2.9f);
                            else if (random.NextDouble() < 0.55 && verge + 3f < setback - 1f)
                                Place(parent, "coconut_tree", roadPoint + outward * (verge + 2.5f) + Jitter(along), random.Next(360), Range(7f, 10f));
                            else if (random.NextDouble() < 0.25)
                                Place(parent, "indian_street_shop", roadPoint + outward * (verge + 1.8f), yaw, 2.6f, 3f);
                            else if (random.NextDouble() < 0.3)
                                Place(parent, "trash_can", roadPoint + outward * (verge + 0.6f), random.Next(360), 1f);
                        }
                    }
                }
            }
        }
    }

    private static Vector3 Jitter(int along) => along == 0 ? new Vector3(Range(-3f, 3f), 0f, 0f) : new Vector3(0f, 0f, Range(-3f, 3f));

    /// <summary>Distance out from the road centre line to the first bare ground (past the footpath).</summary>
    private static bool VergeOffset(Vector3 roadPoint, Vector3 outward, float setback, out float offset)
    {
        for (offset = 4f; offset < setback - 2f; offset += 0.5f)
        {
            Vector3 probe = roadPoint + outward * offset + Vector3.up * 40f;
            if (Physics.Raycast(probe, Vector3.down, out RaycastHit hit, 80f) && hit.collider.gameObject.name == "Ground")
                return true;
        }
        return false;
    }

    // ---- Lineup ----

    public static void LineupFromCommandLine()
    {
        try { Lineup(); EditorApplication.Exit(0); }
        catch (System.Exception e) { Debug.LogException(e); EditorApplication.Exit(1); }
    }

    /// <summary>Each model at 4 m, front (+Z, red arrow) towards the camera's right.</summary>
    public static void Lineup()
    {
        EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
        string dir = Path.Combine(Directory.GetCurrentDirectory(), "TestTownPreviews");
        Directory.CreateDirectory(dir);
        var parent = new GameObject("Lineup").transform;
        var groundPlane = GameObject.CreatePrimitive(PrimitiveType.Plane);
        groundPlane.transform.localScale = Vector3.one * 3f;
        groundPlane.GetComponent<Renderer>().sharedMaterial = TestTownBuilder.GetMaterial("Grass", new Color(0.42f, 0.45f, 0.28f));
        foreach (string name in Models.Keys)
        {
            GameObject root = Place(parent, name, Vector3.zero, 0f, 4f, 4f);
            if (root == null)
                continue;
            Bounds bounds = TestTownBuilder.LocalBounds(root.transform);

            var arrow = GameObject.CreatePrimitive(PrimitiveType.Cube);
            arrow.transform.position = new Vector3(0f, 0.05f, 3.5f);
            arrow.transform.localScale = new Vector3(0.15f, 0.1f, 3f);
            arrow.GetComponent<Renderer>().sharedMaterial = TestTownBuilder.GetMaterial("LineupArrow", Color.red);

            var cameraObject = new GameObject("cam");
            var camera = cameraObject.AddComponent<Camera>();
            cameraObject.transform.position = new Vector3(4.5f, 0.6f, 7f);   // eye level: shows gaps under a model
            cameraObject.transform.LookAt(new Vector3(0f, bounds.size.y * 0.4f, 0f));
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.8f, 0.85f, 0.9f);
            TestTownBuilder.RenderWith(camera, Path.Combine(dir, $"dress_{name}.png"), 480, 360);
            Object.DestroyImmediate(cameraObject);
            Object.DestroyImmediate(arrow);
            Object.DestroyImmediate(root);
        }
    }
}
