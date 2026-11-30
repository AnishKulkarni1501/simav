using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Barmetler.RoadSystem;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;
using Random = System.Random;

/// <summary>
/// Generates Assets/Scenes/TestTown.unity: a 3x3 grid of 4-way intersections joined
/// by 4-lane MB Road System roads (so road routing works), blocks of buildings, the
/// FINAL_MODEL ego car at start A with destination B, traffic vehicles baked onto
/// lane loops (TrafficAgent), and the detection/UI rigs used by Map.
///
/// Menu: Capstone > Build Test Town Scene.
/// Command line (Unity closed):
///   Unity.exe -batchmode -projectPath . -executeMethod TestTownBuilder.BuildFromCommandLine -logFile build.log
/// which also renders preview images into TestTownPreviews/.
/// </summary>
public static partial class TestTownBuilder
{
    private const string ScenePath = "Assets/Scenes/TestTown.unity";
    private const string MaterialDir = "Assets/TestTown";
    private const string RoadPrefabs = "Assets/Samples/MB Road System/2.2.1/Roads and Intersections/Prefabs";
    private const float Spacing = 120f;
    private const int Grid = 3;

    public static Vector3 StartA => new Vector3(-95f, 0f, -Spacing);
    public static Vector3 DestinationB => new Vector3(Spacing, 0f, 60f);

    [MenuItem("Capstone/Build Test Town Scene")]
    public static void BuildMenu()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            return;
        Build();
        EditorUtility.DisplayDialog("Test Town", $"Built {ScenePath}. Press Play to drive from A to B.", "OK");
    }

    [MenuItem("Capstone/Render Test Town Previews")]
    public static void RenderPreviewsMenu() => RenderPreviews();

    public static void BuildFromCommandLine()
    {
        try
        {
            Build();
            RenderPreviews();
            EditorApplication.Exit(0);
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            EditorApplication.Exit(1);
        }
    }

    // =========================================================
    // BUILD
    // =========================================================

    public static void Build()
    {
        Directory.CreateDirectory(MaterialDir);
        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            if (root.TryGetComponent(out Camera _))
                Object.DestroyImmediate(root);   // the ego car brings its own cameras
            else if (root.TryGetComponent(out Light light))
            {
                light.transform.rotation = Quaternion.Euler(50f, -35f, 0f);
                light.intensity = 1.2f;
                light.shadows = LightShadows.Soft;
            }
        }

        var random = new Random(174);
        TestTownDressing.Reset();
        BuildGround();
        RoadSystem roadSystem = BuildRoads();
        BuildBuildings(random);
        Physics.SyncTransforms();
        TestTownDressing.Streets(Spacing, Grid, 19f);

        GameObject ego = BuildEgoCar(out Transform waypointA, out Transform waypointB);
        BuildRigs(ego);
        BuildScenarios(roadSystem, random, ego);
        TestTownLook.Apply();

        EditorSceneManager.SaveScene(scene, ScenePath);
        AddToBuildSettings();
        Debug.Log($"TestTownBuilder: saved {ScenePath}");
    }

    internal static Material GetMaterial(string name, Color color)
    {
        string path = $"{MaterialDir}/{name}.mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            material = new Material(shader);
            AssetDatabase.CreateAsset(material, path);
        }
        material.color = color;
        if (material.HasProperty("_BaseColor"))
            material.SetColor("_BaseColor", color);
        if (material.HasProperty("_Smoothness"))
            material.SetFloat("_Smoothness", 0.15f);
        EditorUtility.SetDirty(material);
        return material;
    }

    private static void BuildGround()
    {
        GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
        ground.name = "Ground";
        ground.transform.position = new Vector3(0f, -0.03f, 0f);
        ground.transform.localScale = new Vector3(70f, 1f, 70f);   // 700 m square
        Material grass = GetMaterial("Grass", new Color(0.42f, 0.45f, 0.28f));   // dry, dusty verge
        TestTownTextures.Ground(grass, 700f);   // Blender-baked dry grass and dirt, when present
        ground.GetComponent<Renderer>().sharedMaterial = grass;
        GameObjectUtility.SetStaticEditorFlags(ground, StaticEditorFlags.BatchingStatic);
    }

    private static Vector3 IntersectionPosition(int i, int j) => new Vector3((i - 1) * Spacing, 0f, (j - 1) * Spacing);

    private static RoadSystem BuildRoads()
    {
        var intersectionPrefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{RoadPrefabs}/Intersections/Intersection 4-Way.prefab");
        var roadPrefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{RoadPrefabs}/Roads/Road 4-Lane.prefab");
        if (intersectionPrefab == null || roadPrefab == null)
            throw new InvalidOperationException("MB Road System sample prefabs not found under " + RoadPrefabs);

        var systemObject = new GameObject("RoadSystem");
        var roadSystem = systemObject.AddComponent<RoadSystem>();
        roadSystem.ShowDebugInfo = false;

        var intersections = new Intersection[Grid, Grid];
        for (int i = 0; i < Grid; i++)
        {
            for (int j = 0; j < Grid; j++)
            {
                var go = (GameObject)PrefabUtility.InstantiatePrefab(intersectionPrefab, systemObject.transform);
                PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                go.name = $"Intersection {i}-{j}";
                go.transform.position = IntersectionPosition(i, j);
                intersections[i, j] = go.GetComponent<Intersection>();
            }
        }

        int roadCount = 0;
        for (int i = 0; i < Grid; i++)
        {
            for (int j = 0; j < Grid; j++)
            {
                if (i + 1 < Grid)
                    ConnectRoad(roadPrefab, systemObject.transform, Anchor(intersections[i, j], "East"), Anchor(intersections[i + 1, j], "West"), $"Road {i}-{j} E", ref roadCount);
                if (j + 1 < Grid)
                    ConnectRoad(roadPrefab, systemObject.transform, Anchor(intersections[i, j], "North"), Anchor(intersections[i, j + 1], "South"), $"Road {i}-{j} N", ref roadCount);
            }
        }

        List<Intersection> residential = BuildResidentialRoads(systemObject.transform, intersectionPrefab, intersections, ref roadCount);
        ApplyRoadMaterials(systemObject);
        Physics.SyncTransforms();

        // The sample 4-way junction is sized for narrower roads (anchors 7 m out), so its
        // sidewalk corners stick into a 4-lane carriageway. Measure the real road profile,
        // move every anchor out to the road's full width, and replace the junction mesh
        // with matching asphalt + kerbed sidewalk corners.
        Road sampleRoad = systemObject.GetComponentsInChildren<Road>().First(r => !narrowRoads.Contains(r));
        profile = MeasureRoadProfile(sampleRoad);
        narrowProfile = narrowRoads.Count > 0 ? MeasureRoadProfile(narrowRoads[0]) : profile;
        Debug.Log($"TestTownBuilder: narrow street asphalt half-width {narrowProfile.asphaltHalfWidth:F2} m, total {narrowProfile.totalHalfWidth:F2} m");
        Debug.Log($"TestTownBuilder: road profile asphalt half-width {profile.asphaltHalfWidth:F2} m, " +
            $"total half-width {profile.totalHalfWidth:F2} m, asphalt top {profile.asphaltTop:F3}, sidewalk top {profile.sidewalkTop:F3}");

        var allIntersections = new List<(Intersection intersection, RoadProfile own)>();
        foreach (Intersection intersection in intersections)
            allIntersections.Add((intersection, profile));
        foreach (Intersection intersection in residential)
            allIntersections.Add((intersection, narrowProfile));
        foreach ((Intersection intersection, RoadProfile own) in allIntersections)
        {
            foreach (RoadAnchor anchor in intersection.GetComponentsInChildren<RoadAnchor>())
            {
                Vector3 outward = anchor.transform.localPosition;
                outward.y = 0f;
                anchor.transform.localPosition = outward.normalized * own.totalHalfWidth;
            }
            intersection.Invalidate();   // recomputes the radius and re-fits the connected roads
        }
        ApplyRoadMaterials(systemObject);
        foreach ((Intersection intersection, RoadProfile own) in allIntersections)
            BuildJunction(intersection, own);
        StaggerCrossingRoads(systemObject);

        roadSystem.ConstructGraph();
        Physics.SyncTransforms();
        Debug.Log($"TestTownBuilder: {allIntersections.Count} intersections, {roadCount} roads ({narrowRoads.Count} narrow).");
        return roadSystem;
    }

    private struct RoadProfile
    {
        public float asphaltHalfWidth;
        public float totalHalfWidth;
        public float asphaltTop;
        public float sidewalkTop;
    }

    private static RoadProfile profile;
    private static RoadProfile narrowProfile;
    private static readonly List<Road> narrowRoads = new List<Road>();

    /// <summary>Cross-section of the generated 4-lane road, measured by raycasting its own collider.</summary>
    private static RoadProfile MeasureRoadProfile(Road road)
    {
        var result = new RoadProfile { asphaltHalfWidth = 7f, totalHalfWidth = 10f, asphaltTop = 0f, sidewalkTop = 0.15f };
        Collider collider = road.GetComponent<Collider>();
        Bezier.OrientedPoint[] points = road.GetEvenlySpacedPoints(5f);
        if (collider == null || points == null || points.Length < 3)
            return result;
        Bezier.OrientedPoint middle = points[points.Length / 2].ToWorldSpace(road.transform);
        Vector3 forward = middle.forward;
        forward.y = 0f;
        Vector3 right = Vector3.Cross(Vector3.up, forward.normalized);

        float lastRoad = 0f, lastHit = 0f;
        float sidewalkTop = float.NaN, asphaltTop = float.NaN;
        for (float offset = 0f; offset <= 25f; offset += 0.1f)
        {
            var ray = new Ray(middle.position + right * offset + Vector3.up * 5f, Vector3.down);
            if (!collider.Raycast(ray, out RaycastHit hit, 15f))
                break;
            lastHit = offset;
            RoadNetwork.Surface surface = RoadNetwork.Classify(RoadNetwork.MaterialAt(hit));
            if (surface == RoadNetwork.Surface.Road)
            {
                lastRoad = offset;
                if (float.IsNaN(asphaltTop) && offset > 1f)
                    asphaltTop = hit.point.y;
            }
            else if (offset > lastRoad + 0.5f && float.IsNaN(sidewalkTop))
            {
                sidewalkTop = hit.point.y;
            }
        }
        if (lastRoad > 2f) result.asphaltHalfWidth = lastRoad + 0.05f;
        if (lastHit > lastRoad) result.totalHalfWidth = lastHit + 0.05f;
        else result.totalHalfWidth = result.asphaltHalfWidth + 2.5f;
        if (!float.IsNaN(asphaltTop)) result.asphaltTop = asphaltTop;
        result.sidewalkTop = float.IsNaN(sidewalkTop) ? result.asphaltTop + 0.15f : sidewalkTop;
        return result;
    }

    /// <summary>
    /// Replaces the sample junction mesh with geometry that matches the 4-lane roads:
    /// a square of plain asphalt, raised sidewalk corners, a sidewalk across any unused
    /// arm (edge of town), and stop lines on the incoming lanes (keep-left).
    /// </summary>
    private static void BuildJunction(Intersection intersection, RoadProfile own)
    {
        foreach (Renderer renderer in intersection.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer.TryGetComponent(out MeshFilter filter))
                Object.DestroyImmediate(filter);
            Object.DestroyImmediate(renderer);
        }
        foreach (Collider collider in intersection.GetComponentsInChildren<Collider>(true))
            Object.DestroyImmediate(collider);

        float h = own.totalHalfWidth;
        float a = own.asphaltHalfWidth;
        // Below both road heights (see StaggerCrossingRoads) so road ends that overlap the slabs
        // always draw on top instead of flickering (z-fighting) against them.
        float asphaltTop = own.asphaltTop - JunctionDrop;
        float kerbTop = own.sidewalkTop - JunctionDrop;
        Material asphalt = GetMaterial("JunctionRoad", new Color(0.27f, 0.27f, 0.28f));
        Material concrete = TestTownTextures.Sidewalk(AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/Concrete.mat")) ??
            GetMaterial("JunctionConcrete", new Color(0.62f, 0.62f, 0.60f));
        Material paint = GetMaterial("RoadPaint", new Color(0.92f, 0.92f, 0.88f));

        var junction = new GameObject("Junction").transform;
        junction.SetParent(intersection.transform, false);
        Vector3 centre = intersection.transform.position;

        Slab(junction, "Asphalt", centre, new Vector3(2f * h, 0.4f, 2f * h), asphaltTop, asphalt, true);
        float corner = h - a;
        foreach (Vector2 sign in new[] { new Vector2(1, 1), new Vector2(1, -1), new Vector2(-1, 1), new Vector2(-1, -1) })
        {
            Vector3 position = centre + new Vector3(sign.x * (a + corner * 0.5f), 0f, sign.y * (a + corner * 0.5f));
            Slab(junction, "Sidewalk corner", position, new Vector3(corner, 0.5f, corner), kerbTop, concrete, true);
        }

        // RoadAnchor.GetConnectedRoad() is unreliable for freshly linked anchors (the package's
        // SetRoad skips its assignment), so read the links from the roads themselves.
        var linkedAnchors = new Dictionary<RoadAnchor, Road>();
        foreach (Road road in Object.FindObjectsByType<Road>(FindObjectsSortMode.None))
        {
            if (road.start != null) linkedAnchors[road.start] = road;
            if (road.end != null) linkedAnchors[road.end] = road;
        }

        foreach (RoadAnchor anchor in intersection.GetComponentsInChildren<RoadAnchor>())
        {
            Vector3 outward = anchor.transform.position - centre;
            outward.y = 0f;
            outward.Normalize();
            Vector3 side = Vector3.Cross(Vector3.up, outward);   // right, looking out along the arm
            if (!linkedAnchors.TryGetValue(anchor, out Road armRoad))
            {
                // Dead end at the edge of town: close it with sidewalk.
                Slab(junction, "Sidewalk edge", centre + outward * (a + corner * 0.5f),
                    Abs(side * 2f * a) + Abs(outward * corner) + Vector3.up * 0.5f, kerbTop, concrete, true);
                continue;
            }
            // A narrower street joining here: close the junction mouth down to its width.
            float armAsphalt = narrowRoads.Contains(armRoad) ? narrowProfile.asphaltHalfWidth : a;
            if (armAsphalt < a - 0.3f)
            {
                float band = a - armAsphalt;
                foreach (float sign in new[] { 1f, -1f })
                    Slab(junction, "Sidewalk mouth", centre + outward * (a + corner * 0.5f) + side * sign * (armAsphalt + band * 0.5f),
                        Abs(side * band) + Abs(outward * corner) + Vector3.up * 0.5f, kerbTop, concrete, true);
            }
            // Keep-left: traffic arriving from this arm uses the half on our right (looking outward).
            Slab(junction, "Stop line", centre + outward * (h - 0.6f) + side * (armAsphalt * 0.5f),
                Abs(side * (armAsphalt - 0.4f)) + Abs(outward * 0.4f) + Vector3.up * 0.02f, own.asphaltTop + 0.009f, paint, false);
        }

        var control = intersection.gameObject.AddComponent<JunctionControl>();
        control.halfSize = h;
    }

    // Flickering ground (z-fighting): road meshes run a little past their junction anchor, so at every
    // junction corner a north-south road's surface overlaps an east-west road's at exactly the same
    // height, and both overlap the junction slabs. Lowering north-south roads a few millimetres and the
    // junction slabs a little more gives every overlap a fixed winner. TestTownZFightCheck verifies it.
    internal const float CrossingRoadDrop = 0.004f;
    internal const float JunctionDrop = 0.008f;

    /// <summary>Lowers the mesh (and collider) of every road that runs mostly north-south by CrossingRoadDrop.</summary>
    internal static void StaggerCrossingRoads(GameObject systemObject)
    {
        int lowered = 0;
        foreach (Road road in systemObject.GetComponentsInChildren<Road>())
        {
            if (road.start == null || road.end == null || !road.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null)
                continue;
            Vector3 along = road.end.transform.position - road.start.transform.position;
            if (Mathf.Abs(along.z) <= Mathf.Abs(along.x))
                continue;
            Mesh mesh = filter.sharedMesh;
            Vector3 down = road.transform.InverseTransformVector(Vector3.down * CrossingRoadDrop);
            Vector3[] vertices = mesh.vertices;
            for (int k = 0; k < vertices.Length; k++)
                vertices[k] += down;
            mesh.vertices = vertices;
            mesh.RecalculateBounds();
            if (road.TryGetComponent(out MeshCollider collider))
            {
                collider.sharedMesh = null;
                collider.sharedMesh = mesh;
            }
            lowered++;
        }
        Debug.Log($"TestTownBuilder: lowered {lowered} north-south road(s) by {CrossingRoadDrop * 1000f:F0} mm against flickering at junctions");
    }

    private static Vector3 Abs(Vector3 v) => new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));

    private static void Slab(Transform parent, string name, Vector3 centre, Vector3 size, float top, Material material, bool collider)
    {
        GameObject slab = GameObject.CreatePrimitive(PrimitiveType.Cube);
        slab.name = name;
        slab.transform.SetParent(parent, true);
        slab.transform.position = new Vector3(centre.x, top - size.y * 0.5f, centre.z);
        slab.transform.rotation = Quaternion.identity;
        slab.transform.localScale = size;
        Renderer renderer = slab.GetComponent<Renderer>();
        renderer.sharedMaterial = material;
        // Flat ground pieces gain nothing from casting shadows and self-shadow into blotches.
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        if (!collider)
            Object.DestroyImmediate(slab.GetComponent<Collider>());
        GameObjectUtility.SetStaticEditorFlags(slab, StaticEditorFlags.BatchingStatic);
    }

    /// <summary>
    /// The sample road materials use a shader that renders white in this project's URP
    /// setup, so swap in the URP materials Map's roads use (same "road"/"Concrete" names,
    /// which RoadNetwork classifies as road/sidewalk).
    /// </summary>
    private static void ApplyRoadMaterials(GameObject systemObject)
    {
        var asphalt = AssetDatabase.LoadAssetAtPath<Material>("Assets/road.mat");
        var concrete = AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/Concrete.mat");
        if (asphalt == null || concrete == null)
        {
            Debug.LogWarning("TestTownBuilder: Map's road materials not found; keeping the sample materials.");
            return;
        }
        // Worn copies with the Blender-baked textures (Map's own materials are left untouched).
        asphalt = TestTownTextures.Road(asphalt);
        concrete = TestTownTextures.Sidewalk(concrete);
        foreach (MeshRenderer renderer in systemObject.GetComponentsInChildren<MeshRenderer>(true))
        {
            Material[] materials = renderer.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                RoadNetwork.Surface surface = RoadNetwork.Classify(materials[i] != null ? materials[i].name : "");
                materials[i] = surface == RoadNetwork.Surface.Road ? asphalt : concrete;
            }
            renderer.sharedMaterials = materials;
        }
    }

    private static RoadAnchor Anchor(Intersection intersection, string side)
    {
        RoadAnchor anchor = intersection.GetComponentsInChildren<RoadAnchor>().FirstOrDefault(a => a.name == "Anchor " + side);
        if (anchor == null)
            throw new InvalidOperationException($"{intersection.name} has no 'Anchor {side}'");
        return anchor;
    }

    private static Road ConnectRoad(GameObject prefab, Transform parent, RoadAnchor from, RoadAnchor to, string name, ref int count)
    {
        var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, parent);
        PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        go.name = name;
        go.transform.position = (from.transform.position + to.transform.position) * 0.5f;
        go.transform.rotation = Quaternion.identity;
        var road = go.GetComponent<Road>();
        road.start = from;
        road.end = to;
        road.Clear();
        road.RefreshEndPoints();
        var generator = go.GetComponent<RoadMeshGenerator>();
        if (generator != null)
            generator.GenerateRoadMesh();
        count++;
        return road;
    }

    private static void BuildBuildings(Random random)
    {
        var parent = new GameObject("Buildings").transform;
        Color[] palette =
        {
            new Color(0.78f, 0.74f, 0.68f), new Color(0.62f, 0.64f, 0.70f), new Color(0.80f, 0.58f, 0.45f),
            new Color(0.55f, 0.60f, 0.58f), new Color(0.86f, 0.82f, 0.62f), new Color(0.48f, 0.50f, 0.56f),
        };
        Material[] materials = palette.Select((c, k) => GetMaterial($"Building{k}", c)).ToArray();
        for (int k = 0; k < materials.Length; k++)
            TestTownTextures.Plaster(materials[k], palette[k]);
        const float setback = 19f;   // from road centreline: asphalt + sidewalk + verge

        // Blocks between grid lines, plus a ring of blocks outside the outer roads.
        for (int bi = -1; bi < Grid; bi++)
        {
            for (int bj = -1; bj < Grid; bj++)
            {
                float x0 = (bi - 1) * Spacing, z0 = (bj - 1) * Spacing;
                float minX = x0 + setback, maxX = x0 + Spacing - setback;
                float minZ = z0 + setback, maxZ = z0 + Spacing - setback;
                bool outer = bi < 0 || bj < 0 || bi >= Grid - 1 || bj >= Grid - 1;
                int perSide = outer ? 2 : 3;
                float cellX = (maxX - minX) / perSide, cellZ = (maxZ - minZ) / perSide;
                for (int a = 0; a < perSide; a++)
                {
                    for (int b = 0; b < perSide; b++)
                    {
                        // Leave the middle of inner blocks open (courtyards) and skip some outer cells.
                        if (!outer && a == 1 && b == 1) continue;
                        if (outer && random.NextDouble() < 0.35) continue;
                        float w = cellX * (0.55f + (float)random.NextDouble() * 0.3f);
                        float d = cellZ * (0.55f + (float)random.NextDouble() * 0.3f);
                        float h = 8f + (float)random.NextDouble() * (outer ? 14f : 28f);
                        Material material = materials[random.Next(materials.Length)];
                        var plot = new Vector3(minX + cellX * (a + 0.5f), 0f, minZ + cellZ * (b + 0.5f));
                        // Sketchfab houses / tower blocks where they fit; otherwise a plain block with roof tanks.
                        if (TestTownDressing.Building(parent, plot, w, d, h, outer, Spacing, Grid))
                            continue;
                        var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                        cube.name = $"Building {bi}-{bj}-{a}{b}";
                        cube.transform.SetParent(parent, false);
                        cube.transform.position = plot + Vector3.up * (h * 0.5f);
                        cube.transform.localScale = new Vector3(w, h, d);
                        cube.GetComponent<Renderer>().sharedMaterial = material;
                        GameObjectUtility.SetStaticEditorFlags(cube, StaticEditorFlags.BatchingStatic);
                        TestTownDressing.RoofTanks(parent, plot + Vector3.up * h, w, d);
                    }
                }
            }
        }
    }

    // =========================================================
    // EGO CAR, ROUTE, RIGS
    // =========================================================

    private static float LaneOffset(float fraction) => RoadNetwork.RoadHalfWidth * fraction;

    private static GameObject BuildEgoCar(out Transform waypointA, out Transform waypointB)
    {
        var routeParent = new GameObject("Route").transform;
        waypointA = new GameObject("A Start").transform;
        waypointA.SetParent(routeParent, false);
        waypointA.position = StartA;
        waypointB = new GameObject("B Destination").transform;
        waypointB.SetParent(routeParent, false);
        waypointB.position = DestinationB;

        // Destination marker: a tall translucent green pillar (no collider, so rays ignore it).
        var marker = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        marker.name = "B Marker";
        Object.DestroyImmediate(marker.GetComponent<Collider>());
        marker.transform.SetParent(waypointB, false);
        marker.transform.localPosition = new Vector3(0f, 6f, 0f);
        marker.transform.localScale = new Vector3(1.5f, 6f, 1.5f);
        marker.GetComponent<Renderer>().sharedMaterial = GetMaterial("DestinationMarker", new Color(0.1f, 0.9f, 0.3f));

        GameObject ego = BuildEgoRig();
        // Heading +X along the bottom road, in the left lane (keep-left: left of +X is +Z).
        ego.transform.position = StartA + new Vector3(0f, profile.asphaltTop + 0.05f, LaneOffset(0.25f));
        ego.transform.rotation = Quaternion.Euler(0f, 90f, 0f);
        ego.GetComponent<CarRLAgent>().waypoints = new[] { waypointA, waypointB };
        return ego;
    }

    private const float EgoLength = 4.9f;   // BYD Han: 4.995 m

    /// <summary>
    /// Builds the ego car at scale 1 from the FINAL_MODEL body. The FINAL_MODEL prefab is
    /// authored ~50x too large and scaled by 0.02, which left its box collider ~9.4 m long
    /// and offset, and its suspension ~6 mm; WheelColliders also misbehave under scaled
    /// transforms. Here the body is scaled to a real car length, the wheel colliders sit on
    /// the model's tyres, and the body collider is fitted to the body.
    /// </summary>
    private static GameObject BuildEgoRig()
    {
        var root = new GameObject("EgoCar");
        var bodyAsset = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Models/FINAL_MODEL.fbx");
        var body = (GameObject)PrefabUtility.InstantiatePrefab(bodyAsset);
        PrefabUtility.UnpackPrefabInstance(body, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        StripSceneExtras(body);
        body.name = "Body";
        body.transform.SetParent(root.transform, false);
        foreach (Collider collider in body.GetComponentsInChildren<Collider>(true))
            Object.DestroyImmediate(collider);
        // The detection camera sits at the windscreen and must not see the car's own interior.
        foreach (Transform part in body.GetComponentsInChildren<Transform>(true))
            part.gameObject.layer = EgoBodyLayer;

        // Scale to a real length and put the tyres' bottom on y = 0, centred on the root.
        Bounds bounds = LocalBounds(root.transform);
        body.transform.localScale *= EgoLength / Mathf.Max(bounds.size.z, 0.01f);
        bounds = LocalBounds(root.transform);
        body.transform.localPosition -= new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
        bounds = LocalBounds(root.transform);

        FindWheels(body, root.transform, bounds, out Vector3[] wheelCentres, out float wheelRadius);

        // Body collider: full length/width, from just above the tyres' centre to the roof,
        // so it never scrapes the road (the wheels carry the car).
        var colliderObject = new GameObject("BodyCollider");
        colliderObject.transform.SetParent(root.transform, false);
        var box = colliderObject.AddComponent<BoxCollider>();
        float bottom = wheelRadius * 1.1f;
        box.center = new Vector3(bounds.center.x, (bottom + bounds.max.y) * 0.5f, bounds.center.z);
        box.size = new Vector3(bounds.size.x * 0.94f, bounds.max.y - bottom, bounds.size.z * 0.97f);

        var rigidbody = root.AddComponent<Rigidbody>();
        rigidbody.mass = 1500f;
        rigidbody.linearDamping = 0.05f;
        rigidbody.angularDamping = 0.5f;
        rigidbody.interpolation = RigidbodyInterpolation.Interpolate;
        rigidbody.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

        const float suspension = 0.2f;
        string[] wheelNames = { "WheelFL", "WheelFR", "WheelRL", "WheelRR" };
        var wheels = new WheelCollider[4];
        for (int i = 0; i < 4; i++)
        {
            var wheelObject = new GameObject(wheelNames[i]);
            wheelObject.transform.SetParent(root.transform, false);
            // At rest the spring sits at its target (half travel), so raise the anchor by that much.
            wheelObject.transform.localPosition = wheelCentres[i] + Vector3.up * (suspension * 0.5f);
            WheelCollider wheel = wheelObject.AddComponent<WheelCollider>();
            wheel.radius = wheelRadius;
            wheel.mass = 20f;
            wheel.suspensionDistance = suspension;
            wheel.forceAppPointDistance = 0.1f;
            wheel.suspensionSpring = new JointSpring { spring = 35000f, damper = 4500f, targetPosition = 0.5f };
            WheelFrictionCurve forward = wheel.forwardFriction;
            forward.stiffness = 1.2f;
            wheel.forwardFriction = forward;
            WheelFrictionCurve sideways = wheel.sidewaysFriction;
            sideways.stiffness = 1.4f;
            wheel.sidewaysFriction = sideways;
            wheels[i] = wheel;
        }

        // Cameras: chase (default view), cabin (also the detection camera), and top-down.
        Camera chase = AddCamera(root.transform, "Chase Camera", new Vector3(0f, 3.0f, -7.5f), Quaternion.Euler(12f, 0f, 0f), 60f);
        chase.gameObject.AddComponent<AudioListener>();
        Camera cabin = AddCamera(root.transform, "Cabin Camera",
            new Vector3(0f, bounds.max.y * 0.86f, bounds.center.z + bounds.size.z * 0.05f), Quaternion.Euler(4f, 0f, 0f), 65f);
        // Forward ADAS-style camera behind the windscreen that feeds object detection. It never
        // renders to the screen (disabled; CameraCapture renders it on demand) and skips the body.
        Camera detection = AddCamera(root.transform, "Detection Camera",
            new Vector3(0f, bounds.max.y * 0.86f, bounds.center.z + bounds.size.z * 0.05f), Quaternion.Euler(3f, 0f, 0f), 70f);
        detection.cullingMask = ~(1 << EgoBodyLayer);
        detection.enabled = false;
        Camera top = AddCamera(root.transform, "Top Camera", new Vector3(0f, 28f, -6f), Quaternion.Euler(72f, 0f, 0f), 60f);

        var car = root.AddComponent<CarsController>();
        car.frontLeft = wheels[0];
        car.frontRight = wheels[1];
        car.rearLeft = wheels[2];
        car.rearRight = wheels[3];
        car.cams = new[] { chase.gameObject, cabin.gameObject, top.gameObject };
        car.motorTorque = 1200f;
        car.brakeTorque = 3500f;
        car.maxSteerAngle = 30f;
        car.wheelBase = Mathf.Abs(wheelCentres[0].z - wheelCentres[2].z);

        // RequireComponent adds BehaviorParameters and DecisionRequester.
        var agent = root.AddComponent<CarRLAgent>();
        var behavior = root.GetComponent<Unity.MLAgents.Policies.BehaviorParameters>();
        behavior.BehaviorName = "CarDriving";
        behavior.BrainParameters.VectorObservationSize = CarRLAgent.ObservationCount;
        behavior.BrainParameters.ActionSpec = Unity.MLAgents.Actuators.ActionSpec.MakeContinuous(CarRLAgent.ActionCount);
        root.GetComponent<Unity.MLAgents.DecisionRequester>().DecisionPeriod = 5;
        // A trained PPO policy (RL/ppo_train.py exports CarDriving.onnx), if one has been added.
        var trained = AssetDatabase.LoadAssetAtPath<Unity.InferenceEngine.ModelAsset>("Assets/ML-Agents/Models/CarDriving.onnx");
        if (trained != null)
            behavior.Model = trained;
        agent.sensorRange = 35f;

        Debug.Log($"TestTownBuilder: ego car {bounds.size.x:F2} x {bounds.size.y:F2} x {bounds.size.z:F2} m, " +
            $"wheel radius {wheelRadius:F2} m, wheelbase {car.wheelBase:F2} m, track {Mathf.Abs(wheelCentres[0].x - wheelCentres[1].x):F2} m");
        return root;
    }

    private const int EgoBodyLayer = 8;   // "EgoBody" in Tags and Layers

    private static Camera AddCamera(Transform parent, string name, Vector3 position, Quaternion rotation, float fov)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localRotation = rotation;
        var camera = go.AddComponent<Camera>();
        camera.fieldOfView = fov;
        camera.nearClipPlane = 0.1f;
        camera.farClipPlane = 1500f;
        return camera;
    }

    /// <summary>
    /// Wheel centres (root-local, FL FR RL RR) and radius from the body's tyre submeshes;
    /// falls back to typical proportions if the model has no tyre material.
    /// </summary>
    private static void FindWheels(GameObject body, Transform root, Bounds bounds, out Vector3[] centres, out float radius)
    {
        var groups = new[] { new List<Vector3>(), new List<Vector3>(), new List<Vector3>(), new List<Vector3>() };
        foreach (MeshRenderer renderer in body.GetComponentsInChildren<MeshRenderer>(true))
        {
            var filter = renderer.GetComponent<MeshFilter>();
            Mesh mesh = filter != null ? filter.sharedMesh : null;
            if (mesh == null)
                continue;
            Material[] materials = renderer.sharedMaterials;
            Vector3[] vertices = mesh.vertices;
            for (int sub = 0; sub < mesh.subMeshCount && sub < materials.Length; sub++)
            {
                string name = materials[sub] != null ? materials[sub].name.ToLowerInvariant() : "";
                if (!name.Contains("tyre") && !name.Contains("tire"))
                    continue;
                foreach (int index in mesh.GetIndices(sub))
                {
                    Vector3 local = root.InverseTransformPoint(renderer.transform.TransformPoint(vertices[index]));
                    int group = (local.z > bounds.center.z ? 0 : 2) + (local.x > bounds.center.x ? 1 : 0);
                    groups[group].Add(local);
                }
            }
        }

        centres = new Vector3[4];
        if (groups.All(g => g.Count > 20))
        {
            float radiusSum = 0f;
            for (int i = 0; i < 4; i++)
            {
                var b = new Bounds(groups[i][0], Vector3.zero);
                foreach (Vector3 v in groups[i])
                    b.Encapsulate(v);
                centres[i] = b.center;
                radiusSum += b.extents.y;
            }
            radius = radiusSum / 4f;
            Debug.Log("TestTownBuilder: wheel positions taken from the model's tyre meshes.");
            return;
        }

        radius = 0.36f;
        float halfBase = bounds.size.z * 0.31f, halfTrack = bounds.size.x * 0.42f;
        centres[0] = new Vector3(-halfTrack, radius, bounds.center.z + halfBase);
        centres[1] = new Vector3(halfTrack, radius, bounds.center.z + halfBase);
        centres[2] = new Vector3(-halfTrack, radius, bounds.center.z - halfBase);
        centres[3] = new Vector3(halfTrack, radius, bounds.center.z - halfBase);
        Debug.LogWarning("TestTownBuilder: no tyre material on the ego model; using typical wheel positions.");
    }

    private static Camera FindCaptureCamera(GameObject ego)
    {
        Transform cabin = ego.transform.Find("Detection Camera") ?? ego.transform.Find("Cabin Camera");
        return cabin != null ? cabin.GetComponent<Camera>() : ego.GetComponentInChildren<Camera>(true);
    }

    private static void BuildRigs(GameObject ego)
    {
        var car = ego.GetComponent<CarsController>();
        Camera captureCamera = FindCaptureCamera(ego);

        var mlSystem = new GameObject("MLSystem");
        var detectionClient = mlSystem.AddComponent<DetectionClient>();
        var capture = mlSystem.AddComponent<CameraCapture>();
        capture.targetCamera = captureCamera;
        capture.width = 640;
        capture.height = 360;
        capture.detectionInterval = 0.15f;

        var detectionCanvasPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/DetectionCanvas.prefab");
        if (detectionCanvasPrefab != null)
        {
            var canvas = (GameObject)PrefabUtility.InstantiatePrefab(detectionCanvasPrefab);
            Transform overlay = canvas.GetComponentsInChildren<RectTransform>(true).FirstOrDefault(t => t.name == "DetectionOverlay");
            if (overlay != null)
            {
                if (!overlay.TryGetComponent(out DetectionVisualizer visualizer))
                    visualizer = overlay.gameObject.AddComponent<DetectionVisualizer>();
                visualizer.detectionOverlay = (RectTransform)overlay;
                visualizer.boundingBoxPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/BoundingBox.prefab");
                detectionClient.visualizer = visualizer;
            }
        }

        var uiPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Canvas.prefab");
        if (uiPrefab != null)
        {
            var ui = (GameObject)PrefabUtility.InstantiatePrefab(uiPrefab);
            var vehicleUI = ui.GetComponentInChildren<VehicleUI>(true);
            if (vehicleUI != null)
            {
                vehicleUI.car = car;
                vehicleUI.cameraCapture = capture;
                PrefabUtility.RecordPrefabInstancePropertyModifications(vehicleUI);
            }
        }
    }

    // =========================================================
    // TRAFFIC
    // =========================================================

    private static Vector3[] BakeLoop(Vector3[] corners, float laneOffset)
    {
        // Start and end on a straight a quarter of the way along the first leg: the midpoint
        // can be a junction centre when two corners are collinear.
        Vector3 start = Vector3.Lerp(corners[0], corners[1], 0.25f);
        var goals = new List<Vector3>(corners.Skip(1)) { corners[0], start };
        RoadRoute route = RoadRoute.Plan(start, goals, laneOffset, keepLeft: true);
        if (route == null)
            return null;
        var points = route.Points.ToList();
        // Drop the duplicated closing point so the loop wraps cleanly.
        if (points.Count > 2 && Vector3.Distance(points[0], points[points.Count - 1]) < 3f)
            points.RemoveAt(points.Count - 1);
        return points.ToArray();
    }

    private static float LoopLength(Vector3[] path)
    {
        float length = 0f;
        for (int i = 0; i < path.Length; i++)
            length += Vector3.Distance(path[i], path[(i + 1) % path.Length]);
        return length;
    }

    private static Vector3 SampleLoop(Vector3[] path, float at)
    {
        at = Mathf.Repeat(at, LoopLength(path));
        for (int i = 0; i < path.Length; i++)
        {
            Vector3 a = path[i], b = path[(i + 1) % path.Length];
            float segment = Vector3.Distance(a, b);
            if (at <= segment)
                return Vector3.Lerp(a, b, segment > 0f ? at / segment : 0f);
            at -= segment;
        }
        return path[0];
    }

    /// <summary>Renderer bounds expressed in the root's local space (root assumed unrotated at build time).</summary>
    internal static Bounds LocalBounds(Transform root)
    {
        Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
        if (renderers.Length == 0)
            return new Bounds(Vector3.zero, Vector3.one);
        Bounds world = renderers[0].bounds;
        foreach (Renderer renderer in renderers)
            world.Encapsulate(renderer.bounds);
        return new Bounds(root.InverseTransformPoint(world.center), world.size);
    }

    private static void AddToBuildSettings()
    {
        var scenes = EditorBuildSettings.scenes.ToList();
        if (scenes.Any(s => s.path == ScenePath))
            return;
        scenes.Add(new EditorBuildSettingsScene(ScenePath, true));
        EditorBuildSettings.scenes = scenes.ToArray();
    }

    // =========================================================
    // PREVIEWS (for checking the layout without pressing Play)
    // =========================================================

    public static void RenderPreviews()
    {
        if (EditorSceneManager.GetActiveScene().path != ScenePath)
            EditorSceneManager.OpenScene(ScenePath);
        string outDir = Path.Combine(Directory.GetCurrentDirectory(), "TestTownPreviews");
        Directory.CreateDirectory(outDir);
        var temporary = new List<GameObject>();

        // Overlay the ego route (cyan) and traffic loops (yellow) as thick lines.
        GameObject ego = GameObject.Find("EgoCar");
        var agent = ego != null ? ego.GetComponent<CarRLAgent>() : null;
        if (agent != null && agent.waypoints != null)
        {
            RoadRoute route = RoadRoute.Plan(ego.transform.position,
                agent.waypoints.Where(w => w != null && Vector3.Distance(w.position, ego.transform.position) > 10f).Select(w => w.position).ToList(),
                LaneOffset(0.25f), true);
            if (route != null)
                temporary.Add(Line("Preview ego route", route.Points.ToArray(), new Color(0f, 0.9f, 1f), 2.5f, false));
            else
                Debug.LogWarning("TestTownBuilder: ego route could not be planned");
        }
        var drawnPaths = new HashSet<Vector3[]>();
        foreach (TrafficAgent vehicle in Object.FindObjectsByType<TrafficAgent>(FindObjectsSortMode.None))
            if (drawnPaths.Add(vehicle.path))
                temporary.Add(Line("Preview loop", vehicle.path, new Color(1f, 0.85f, 0f), 1.0f, vehicle.loop));

        Render(outDir, "overview.png", new Vector3(-55f, 600f, 0f), Quaternion.Euler(90f, 0f, 0f), true, 215f, 1600, 1600);
        // Intersections: the centre one from above and at street level, and an edge-of-town corner.
        Render(outDir, "junction_centre_top.png", new Vector3(0f, 80f, 0f), Quaternion.Euler(90f, 0f, 0f), true, 22f, 1000, 1000);
        Render(outDir, "junction_centre_street.png", new Vector3(-24f, 4f, -9f), Quaternion.LookRotation(new Vector3(24f, -3.5f, 9f)), false, 0f, 1280, 720);
        Render(outDir, "junction_corner_top.png", new Vector3(-Spacing, 80f, -Spacing), Quaternion.Euler(90f, 0f, 0f), true, 22f, 1000, 1000);
        if (ego != null)
        {
            Transform t = ego.transform;
            Render(outDir, "ego_chase.png", t.position - t.forward * 12f + Vector3.up * 5f, Quaternion.LookRotation(t.forward * 12f - Vector3.up * 4f), false, 0f, 1280, 720);
            Render(outDir, "start_area_top.png", t.position + Vector3.up * 70f + t.forward * 30f, Quaternion.Euler(90f, 0f, 0f), true, 45f, 1280, 1280);
            Camera capture = FindCaptureCamera(ego);
            if (capture != null)
                RenderWith(capture, Path.Combine(outDir, "cabin_camera.png"), 640, 360);
        }

        // Scenario close-ups.
        foreach ((string file, Vector3 eye, Vector3 look) in new[]
        {
            ("scene_market.png", new Vector3(-118f, 9f, -14f), new Vector3(-60f, 0f, 0f)),
            ("scene_roadworks.png", new Vector3(18f, 7f, 14f), new Vector3(60f, 0f, 3f)),
            ("scene_residential.png", new Vector3(-246f, 8f, 100f), new Vector3(-240f, 0f, 30f)),
            ("scene_bus_ambush.png", new Vector3(-3f, 5f, 28f), new Vector3(-3f, 1f, 70f)),
            ("scene_signal.png", new Vector3(-18f, 7f, -26f), new Vector3(0f, 2f, 0f)),
            ("scene_south_rd.png", new Vector3(-100f, 6f, -125f), new Vector3(-40f, 0f, -118f)),
            ("scene_north_rd.png", new Vector3(0f, 8f, 108f), new Vector3(60f, 0f, 120f)),
        })
            Render(outDir, file, eye, Quaternion.LookRotation(look - eye), false, 0f, 1280, 720);

        foreach (GameObject go in temporary)
            Object.DestroyImmediate(go);
        Debug.Log("TestTownBuilder: previews written to " + outDir);
    }

    private static string Sanitize(string name) => new string(name.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());

    private static GameObject Line(string name, Vector3[] points, Color color, float width, bool loop)
    {
        var go = new GameObject(name);
        var line = go.AddComponent<LineRenderer>();
        line.positionCount = points.Length;
        line.SetPositions(points.Select(p => p + Vector3.up * 0.6f).ToArray());
        line.loop = loop;
        line.widthMultiplier = width;
        line.alignment = LineAlignment.View;
        var material = new Material(Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color"));
        material.color = color;
        if (material.HasProperty("_BaseColor"))
            material.SetColor("_BaseColor", color);
        line.sharedMaterial = material;
        return go;
    }

    private static void Render(string dir, string file, Vector3 position, Quaternion rotation, bool orthographic, float size, int width, int height)
    {
        var go = new GameObject("Preview Camera");
        var camera = go.AddComponent<Camera>();
        go.transform.SetPositionAndRotation(position, rotation);
        camera.orthographic = orthographic;
        camera.orthographicSize = size;
        camera.fieldOfView = 60f;
        camera.nearClipPlane = 0.3f;
        camera.farClipPlane = 2000f;
        camera.clearFlags = CameraClearFlags.Skybox;
        // Top-down layout views from hundreds of metres up would be all haze.
        bool fog = RenderSettings.fog;
        RenderSettings.fog = fog && !orthographic;
        RenderWith(camera, Path.Combine(dir, file), width, height);
        RenderSettings.fog = fog;
        Object.DestroyImmediate(go);
    }

    internal static void RenderWith(Camera camera, string path, int width, int height)
    {
        var target = new RenderTexture(width, height, 24);
        RenderTexture previousTarget = camera.targetTexture;
        RenderTexture previousActive = RenderTexture.active;
        bool wasEnabled = camera.enabled;
        try
        {
            camera.enabled = true;
            camera.targetTexture = target;
            camera.Render();
            RenderTexture.active = target;
            var image = new Texture2D(width, height, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            image.Apply();
            File.WriteAllBytes(path, image.EncodeToPNG());
            Object.DestroyImmediate(image);
        }
        finally
        {
            camera.targetTexture = previousTarget;
            camera.enabled = wasEnabled;
            RenderTexture.active = previousActive;
            Object.DestroyImmediate(target);
        }
    }
}
