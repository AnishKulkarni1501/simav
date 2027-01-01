using System;
using System.Collections.Generic;
using System.Linq;
using Barmetler.RoadSystem;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;
using Random = System.Random;

/// <summary>
/// Indian-road scenarios for the Test Town:
///  * dense mixed traffic (cars, taxis, vans, autos, motorbikes, scooters, buses, ambulances)
///    on lane loops, with TrafficAgent behaviour (car-following, junction negotiation,
///    passing, filtering, cut-ins, sudden stops, buses stopping anywhere, emergency runs);
///  * a working signal (centre), a broken signal (east) and uncontrolled junctions;
///  * a wrong-way scooter, a broken-down car blocking a lane, potholes, speed breakers,
///    worn-out lane markings;
///  * a market road (stalls spilling into the lane, vendors, crowds, cows), a construction
///    zone (lane closed, barriers, cones, workers, machine), a narrow residential street
///    (houses, cars parked both sides, a car reversing out of a driveway, stray dogs);
///  * jaywalkers, a pedestrian hidden in front of a stopped bus, cows standing in the road.
/// The ego car's route tours all of them.
/// </summary>
public static partial class TestTownBuilder
{
    private const float ResidentialX = -240f;
    private static Vector3 ResidentialSouth => new Vector3(ResidentialX, 0f, -Spacing);
    private static Vector3 ResidentialNorth => new Vector3(ResidentialX, 0f, Spacing);

    // =========================================================
    // RESIDENTIAL STREETS (narrow 2-lane roads joining the west edge of town)
    // =========================================================

    private static List<Intersection> BuildResidentialRoads(Transform parent, GameObject intersectionPrefab, Intersection[,] grid, ref int roadCount)
    {
        narrowRoads.Clear();
        var narrowPrefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{RoadPrefabs}/Roads/Road 2-Lane.prefab");
        var corners = new List<Intersection>();
        Intersection Corner(string name, Vector3 at)
        {
            var go = (GameObject)PrefabUtility.InstantiatePrefab(intersectionPrefab, parent);
            PrefabUtility.UnpackPrefabInstance(go, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            go.name = name;
            go.transform.position = at;
            var intersection = go.GetComponent<Intersection>();
            corners.Add(intersection);
            return intersection;
        }
        Intersection south = Corner("Residential corner S", ResidentialSouth);
        Intersection north = Corner("Residential corner N", ResidentialNorth);
        narrowRoads.Add(ConnectRoad(narrowPrefab, parent, Anchor(grid[0, 0], "West"), Anchor(south, "East"), "Residential Rd S", ref roadCount));
        narrowRoads.Add(ConnectRoad(narrowPrefab, parent, Anchor(south, "North"), Anchor(north, "South"), "Residential St", ref roadCount));
        narrowRoads.Add(ConnectRoad(narrowPrefab, parent, Anchor(north, "East"), Anchor(grid[0, 2], "West"), "Residential Rd N", ref roadCount));
        return corners;
    }

    // =========================================================
    // MODELS
    // =========================================================

    private struct VehicleSpec
    {
        public string path;
        public Vector3 euler;
        public float length;
        public ActorKind kind;
        public VehicleSpec(string path, Vector3 euler, float length, ActorKind kind)
        {
            this.path = path; this.euler = euler; this.length = length; this.kind = kind;
        }
    }

    private const string Hodaart = "Assets/Hodaart/LowPoly Vehicle Collection 2/Models/";
    private static readonly VehicleSpec[] CarSpecs =
    {
        new VehicleSpec(Hodaart + "Car 01.fbx", Vector3.zero, 4.4f, ActorKind.Car),
        new VehicleSpec(Hodaart + "Car 02.fbx", Vector3.zero, 4.4f, ActorKind.Car),
        new VehicleSpec(Hodaart + "Car 03.fbx", Vector3.zero, 4.4f, ActorKind.Car),
        new VehicleSpec(Hodaart + "Car 04.fbx", Vector3.zero, 4.5f, ActorKind.Car),   // yellow taxi
        new VehicleSpec(Hodaart + "Car 05.fbx", Vector3.zero, 4.6f, ActorKind.Car),
        new VehicleSpec(Hodaart + "Car 06.fbx", Vector3.zero, 4.3f, ActorKind.Car),
        new VehicleSpec(Hodaart + "Car 07.fbx", Vector3.zero, 4.4f, ActorKind.Car),
        new VehicleSpec(Hodaart + "Car 08.fbx", Vector3.zero, 4.6f, ActorKind.Car),
        new VehicleSpec(Hodaart + "Car 09.fbx", Vector3.zero, 4.4f, ActorKind.Car),
        new VehicleSpec(Hodaart + "Car 10.fbx", Vector3.zero, 4.9f, ActorKind.Truck),  // delivery van
        new VehicleSpec("Assets/Models/tata-nano/source/Tata_nano.blend", new Vector3(-90f, -90f, 0f), 3.1f, ActorKind.Car),
    };
    private static readonly VehicleSpec[] TwoWheelerSpecs =
    {
        new VehicleSpec("Assets/Models/motorcycle/source/Honda CB650R .fbx", Vector3.zero, 2.1f, ActorKind.TwoWheeler),
        new VehicleSpec("Assets/Prefabs/bike.prefab", Vector3.zero, 1.8f, ActorKind.TwoWheeler),   // scooter
    };
    // Sketchfab models (CC Attribution, see Assets/Models/sketchfab/CREDITS.md; fetched with
    // tools/sketchfab_fetch.py). glTF from Sketchfab is Z-up, hence the -90 degrees about X.
    private const string Sketchfab = "Assets/Models/sketchfab/";
    private static readonly VehicleSpec[] AutoSpecs =
    {
        new VehicleSpec("Assets/Prefabs/autorickshaw.prefab", Vector3.zero, 2.9f, ActorKind.AutoRickshaw),
        new VehicleSpec(Sketchfab + "autorickshaw_lowpoly/scene.gltf", new Vector3(-90f, 0f, 0f), 2.9f, ActorKind.AutoRickshaw),
    };
    private static readonly VehicleSpec BusSpec = new VehicleSpec(Sketchfab + "indian_bus/scene.gltf", new Vector3(-90f, 0f, 0f), 11f, ActorKind.Bus);
    private static readonly VehicleSpec TruckSpec = new VehicleSpec(Sketchfab + "tata_se_lorry/scene.gltf", new Vector3(-90f, 0f, 0f), 7.5f, ActorKind.Truck);
    private static readonly VehicleSpec AmbulanceSpec = new VehicleSpec("Assets/Models/shvan-92-ambulance-low-poly-model/source/chvan_ambulance.fbx", new Vector3(0f, 90f, 0f), 5.5f, ActorKind.Emergency);

    /// <summary>Vehicle body at scale-correct size: root (collider, kinematic rigidbody) + model child facing +Z.</summary>
    private static GameObject BuildVehicleBody(Transform parent, VehicleSpec spec, string name, out Bounds bounds)
    {
        var root = new GameObject(name);
        root.transform.SetParent(parent, false);
        bounds = new Bounds(Vector3.zero, Vector3.one);
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>(spec.path);
        if (asset == null)
        {
            Debug.LogWarning("TestTownBuilder: missing model " + spec.path);
            return root;
        }
        var instance = (GameObject)PrefabUtility.InstantiatePrefab(asset);
        if (PrefabUtility.IsPartOfPrefabInstance(instance))
            PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        StripSceneExtras(instance);
        StripDisplayBase(instance);
        instance.transform.SetParent(root.transform, false);
        instance.transform.localPosition = Vector3.zero;
        instance.transform.localRotation = Quaternion.Euler(spec.euler);
        foreach (MonoBehaviour behaviour in instance.GetComponentsInChildren<MonoBehaviour>(true))
            Object.DestroyImmediate(behaviour);
        foreach (Rigidbody rigidbody in instance.GetComponentsInChildren<Rigidbody>(true))
            Object.DestroyImmediate(rigidbody);
        foreach (Collider collider in instance.GetComponentsInChildren<Collider>(true))
            Object.DestroyImmediate(collider);
        foreach (Animator animator in instance.GetComponentsInChildren<Animator>(true))
            Object.DestroyImmediate(animator);

        bounds = LocalBounds(root.transform);
        instance.transform.localScale *= spec.length / Mathf.Max(bounds.size.z, 0.01f);
        bounds = LocalBounds(root.transform);
        instance.transform.localPosition -= new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
        bounds = LocalBounds(root.transform);

        var box = root.AddComponent<BoxCollider>();
        box.center = bounds.center;
        box.size = bounds.size;
        var body = root.AddComponent<Rigidbody>();
        body.isKinematic = true;
        return root;
    }

    private static Material Emissive(string name, Color color, float intensity)
    {
        Material material = GetMaterial(name, color * 0.7f);
        material.EnableKeyword("_EMISSION");
        if (material.HasProperty("_EmissionColor"))
            material.SetColor("_EmissionColor", color * intensity);
        material.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
        EditorUtility.SetDirty(material);
        return material;
    }

    private static GameObject Prop(Transform parent, string name, PrimitiveType type, Vector3 position, Quaternion rotation,
        Vector3 scale, Material material, bool collider, bool castShadows = true)
    {
        GameObject prop = GameObject.CreatePrimitive(type);
        prop.name = name;
        prop.transform.SetParent(parent, true);
        prop.transform.SetPositionAndRotation(position, rotation);
        prop.transform.localScale = scale;
        Renderer renderer = prop.GetComponent<Renderer>();
        renderer.sharedMaterial = material;
        if (!castShadows)
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        if (!collider)
            Object.DestroyImmediate(prop.GetComponent<Collider>());
        return prop;
    }

    private static Renderer Lamp(Transform parent, Vector3 position, float size, Material material)
    {
        return Prop(parent, "Lamp", PrimitiveType.Sphere, position, Quaternion.identity, Vector3.one * size, material, false, false).GetComponent<Renderer>();
    }

    /// <summary>Blinking amber hazard lights at the four corners of a vehicle body.</summary>
    private static void AddHazardLights(GameObject vehicle, Bounds bounds)
    {
        Material on = Emissive("HazardOn", new Color(1f, 0.6f, 0.05f), 4f);
        Material off = GetMaterial("HazardOff", new Color(0.35f, 0.25f, 0.1f));
        var lamps = new List<Renderer>();
        foreach (float x in new[] { bounds.min.x + 0.15f, bounds.max.x - 0.15f })
            foreach (float z in new[] { bounds.min.z + 0.05f, bounds.max.z - 0.05f })
                lamps.Add(Lamp(vehicle.transform, vehicle.transform.TransformPoint(new Vector3(x, bounds.min.y + bounds.size.y * 0.45f, z)), 0.18f, off));
        var blinker = vehicle.AddComponent<BlinkingLights>();
        blinker.lamps = lamps.ToArray();
        blinker.onMaterial = on;
        blinker.offMaterial = off;
    }

    // ---- people and animals ----

    private static AnimatorController walkController;

    /// <summary>Animator controller playing the Walking.fbx clip on a loop (the import is switched to looping).</summary>
    private static AnimatorController WalkController()
    {
        if (walkController != null)
            return walkController;
        const string modelPath = "Assets/Models/Walking.fbx";
        var importer = AssetImporter.GetAtPath(modelPath) as ModelImporter;
        if (importer != null)
        {
            ModelImporterClipAnimation[] clips = importer.clipAnimations.Length > 0 ? importer.clipAnimations : importer.defaultClipAnimations;
            if (clips.Any(c => !c.loopTime))
            {
                foreach (ModelImporterClipAnimation clip in clips)
                    clip.loopTime = true;
                importer.clipAnimations = clips;
                importer.SaveAndReimport();
            }
        }
        AnimationClip walk = AssetDatabase.LoadAllAssetsAtPath(modelPath).OfType<AnimationClip>().FirstOrDefault(c => !c.name.StartsWith("__preview"));
        if (walk == null)
            return null;
        string path = $"{MaterialDir}/PedestrianWalk.controller";
        AssetDatabase.DeleteAsset(path);
        walkController = AnimatorController.CreateAnimatorControllerAtPathWithClip(path, walk);
        return walkController;
    }

    private static readonly Color[] ClothingTints =
    {
        new Color(0.95f, 0.85f, 0.75f), new Color(0.55f, 0.65f, 0.95f), new Color(0.95f, 0.55f, 0.55f),
        new Color(0.6f, 0.9f, 0.6f), new Color(0.95f, 0.9f, 0.5f), new Color(0.8f, 0.6f, 0.95f),
    };

    private static StreetWalker CreateHuman(Transform parent, string name, Vector3 position, int tint, bool worker = false)
    {
        var root = new GameObject(name);
        root.transform.SetParent(parent, false);
        var asset = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Models/Walking.fbx");
        var model = (GameObject)PrefabUtility.InstantiatePrefab(asset);
        PrefabUtility.UnpackPrefabInstance(model, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
        StripSceneExtras(model);
        model.transform.SetParent(root.transform, false);
        Bounds bounds = LocalBounds(root.transform);
        model.transform.localScale *= 1.7f / Mathf.Max(bounds.size.y, 0.01f);
        bounds = LocalBounds(root.transform);
        model.transform.localPosition -= new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);

        Color colour = worker ? new Color(1f, 0.5f, 0.05f) : ClothingTints[tint % ClothingTints.Length];
        string materialName = worker ? "PedestrianWorker" : $"PedestrianTint{tint % ClothingTints.Length}";
        foreach (Renderer renderer in model.GetComponentsInChildren<Renderer>(true))
        {
            Material source = renderer.sharedMaterial;
            string path = $"{MaterialDir}/{materialName}.mat";
            var tinted = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (tinted == null && source != null)
            {
                tinted = new Material(source);
                AssetDatabase.CreateAsset(tinted, path);
            }
            if (tinted != null)
            {
                tinted.color = colour;
                if (tinted.HasProperty("_BaseColor")) tinted.SetColor("_BaseColor", colour);
                renderer.sharedMaterial = tinted;
            }
        }

        Animator animator = model.GetComponentInChildren<Animator>();
        if (animator != null)
        {
            animator.runtimeAnimatorController = WalkController();
            animator.applyRootMotion = false;
            if (worker && animator.isHuman)
            {
                Transform head = animator.GetBoneTransform(HumanBodyBones.Head);
                if (head != null)
                {
                    GameObject hat = Prop(head, "Hard hat", PrimitiveType.Sphere, head.position + Vector3.up * 0.12f, Quaternion.identity,
                        Vector3.one, GetMaterial("HardHat", new Color(1f, 0.85f, 0.05f)), false);
                    hat.transform.localScale = new Vector3(0.3f, 0.16f, 0.3f) / Mathf.Max(head.lossyScale.x, 0.0001f);
                }
            }
        }

        var capsule = root.AddComponent<CapsuleCollider>();
        capsule.height = 1.7f;
        capsule.radius = 0.28f;
        capsule.center = new Vector3(0f, 0.85f, 0f);
        root.AddComponent<Rigidbody>().isKinematic = true;
        root.transform.position = position;
        var walker = root.AddComponent<StreetWalker>();
        walker.animator = animator;
        walker.kind = ActorKind.Pedestrian;
        return walker;
    }

    private static StreetWalker CreateAnimal(Transform parent, string name, bool cow, Vector3 position)
    {
        var spec = cow
            ? new VehicleSpec("Assets/Models/cow/source/cow/source/cow.FBX", new Vector3(0f, -90f, 0f), 2.3f, ActorKind.Animal)
            : new VehicleSpec("Assets/Models/dog/dog.fbx", Vector3.zero, 0.85f, ActorKind.Animal);
        GameObject root = BuildVehicleBody(parent, spec, name, out Bounds bounds);
        root.transform.position = position;
        var walker = root.AddComponent<StreetWalker>();
        walker.kind = ActorKind.Animal;
        walker.halfLength = bounds.extents.z;
        walker.halfWidth = Mathf.Max(0.2f, bounds.extents.x);
        walker.model = root.transform.GetChild(0);
        walker.bobHeight = cow ? 0.03f : 0.05f;
        walker.bobRate = cow ? 4f : 12f;
        walker.walkSpeed = cow ? 0.7f : 2.6f;
        walker.hurrySpeed = cow ? 1f : 4f;
        walker.carefulness = cow ? 0f : 0.2f;
        return walker;
    }

    // =========================================================
    // SCENARIOS
    // =========================================================

    private static readonly List<(Vector3 centre, float half)> junctionSquares = new List<(Vector3, float)>();

    private static void BuildScenarios(RoadSystem roadSystem, Random random, GameObject ego)
    {
        junctionSquares.Clear();
        foreach (JunctionControl junction in Object.FindObjectsByType<JunctionControl>(FindObjectsSortMode.None))
            junctionSquares.Add((junction.transform.position, junction.halfSize));

        var root = new GameObject("Scenarios").transform;
        BuildSignals();
        BuildTraffic(roadSystem, random, root);
        BuildSouthRoad(root, roadSystem, random);
        BuildCentralAvenue(root, random);
        BuildNorthRoad(root, random);
        BuildMarket(root, random);
        BuildConstruction(root, random);
        BuildResidentialLife(root, random);
        BuildSidewalkWalkers(root, random);
        BuildTour(ego);
        new GameObject("ScenarioDirector").AddComponent<ScenarioDirector>();
    }

    private static bool InJunction(Vector3 p, float margin = 0f)
    {
        foreach ((Vector3 centre, float half) in junctionSquares)
            if (Mathf.Abs(p.x - centre.x) <= half + margin && Mathf.Abs(p.z - centre.z) <= half + margin)
                return true;
        return false;
    }

    private static float A => profile.asphaltHalfWidth;          // asphalt half-width (4-lane)
    private static float Kerbside => (profile.asphaltHalfWidth + profile.totalHalfWidth) * 0.5f;   // middle of the sidewalk
    private static float RoadTop => profile.asphaltTop;

    // ---- signals ----

    private static void BuildSignals()
    {
        foreach (JunctionControl junction in Object.FindObjectsByType<JunctionControl>(FindObjectsSortMode.None))
        {
            Vector3 c = junction.transform.position;
            bool centre = Vector3.Distance(c, IntersectionPosition(1, 1)) < 1f;
            bool east = Vector3.Distance(c, IntersectionPosition(2, 1)) < 1f;
            if (!centre && !east)
                continue;
            junction.name += centre ? " (signal)" : " (broken signal)";
            var signal = junction.gameObject.AddComponent<TrafficSignal>();
            junction.signal = signal;
            junction.mode = JunctionControl.Mode.Signal;
            signal.broken = east;
            signal.redOn = Emissive("SignalRed", new Color(1f, 0.08f, 0.05f), 5f);
            signal.amberOn = Emissive("SignalAmber", new Color(1f, 0.6f, 0.05f), 5f);
            signal.greenOn = Emissive("SignalGreen", new Color(0.1f, 1f, 0.3f), 5f);
            signal.lampOff = GetMaterial("SignalOff", new Color(0.12f, 0.12f, 0.12f));
            Material pole = GetMaterial("SignalPole", new Color(0.2f, 0.2f, 0.22f));
            Material housing = GetMaterial("SignalHousing", new Color(0.08f, 0.08f, 0.08f));

            float corner = A + 1.3f;
            foreach (Vector3 travel in new[] { Vector3.forward, Vector3.back, Vector3.right, Vector3.left })
            {
                // Pole on the far-left corner (keep-left), head facing the approaching traffic.
                Vector3 left = -Vector3.Cross(Vector3.up, travel);
                Vector3 basePoint = c + travel * corner + left * corner;
                Transform parent = junction.transform;
                Prop(parent, "Signal pole", PrimitiveType.Cylinder, basePoint + Vector3.up * 2.1f, Quaternion.identity, new Vector3(0.18f, 2.1f, 0.18f), pole, true);
                Quaternion facing = Quaternion.LookRotation(-travel);
                Vector3 headCentre = basePoint + Vector3.up * 3.7f;
                Prop(parent, "Signal head", PrimitiveType.Cube, headCentre, facing, new Vector3(0.45f, 1.2f, 0.35f), housing, false);
                Vector3 face = headCentre - travel * 0.19f;
                var head = new TrafficSignal.Head
                {
                    servesDirection = travel,
                    red = Lamp(parent, face + Vector3.up * 0.38f, 0.28f, signal.lampOff),
                    amber = Lamp(parent, face, 0.28f, signal.lampOff),
                    green = Lamp(parent, face - Vector3.up * 0.38f, 0.28f, signal.lampOff),
                };
                signal.heads.Add(head);
            }
        }
    }

    // ---- traffic ----

    private struct LoopSpec
    {
        public string name;
        public Vector3[] corners;
        public float laneOffset;
        public int vehicles;
        public bool ambulance;
        public bool wide;
    }

    private static void BuildTraffic(RoadSystem roadSystem, Random random, Transform parent)
    {
        var traffic = new GameObject("Traffic").transform;
        traffic.SetParent(parent, false);
        Vector3 C(int i, int j) => IntersectionPosition(i, j);
        float inner = A * 0.25f, outer = A * 0.75f;
        float narrowLane = Mathf.Min(narrowProfile.asphaltHalfWidth * 0.5f, inner);

        var loops = new[]
        {
            new LoopSpec { name = "Outer ring clockwise", corners = new[] { C(0, 0), C(0, 2), C(2, 2), C(2, 0) }, laneOffset = outer, vehicles = 8, wide = true },
            new LoopSpec { name = "Outer ring anticlockwise", corners = new[] { C(0, 0), C(2, 0), C(2, 2), C(0, 2) }, laneOffset = outer, vehicles = 8, wide = true },
            new LoopSpec { name = "East half", corners = new[] { C(1, 0), C(1, 2), C(2, 2), C(2, 0) }, laneOffset = inner, vehicles = 8, ambulance = true },
            new LoopSpec { name = "West half", corners = new[] { C(1, 2), C(1, 0), C(0, 0), C(0, 2) }, laneOffset = inner, vehicles = 7 },
            new LoopSpec { name = "Middle eastbound", corners = new[] { C(0, 1), C(2, 1), C(2, 2), C(0, 2) }, laneOffset = outer, vehicles = 8, ambulance = true, wide = true },
            new LoopSpec { name = "Middle westbound", corners = new[] { C(2, 1), C(0, 1), C(0, 0), C(2, 0) }, laneOffset = outer, vehicles = 7, wide = true },
            new LoopSpec { name = "North-east block", corners = new[] { C(1, 1), C(2, 1), C(2, 2), C(1, 2) }, laneOffset = inner, vehicles = 4 },
            new LoopSpec { name = "South-west block", corners = new[] { C(0, 0), C(0, 1), C(1, 1), C(1, 0) }, laneOffset = inner, vehicles = 4 },
            new LoopSpec { name = "Residential", corners = new[] { C(0, 0), ResidentialSouth, ResidentialNorth, C(0, 2), C(0, 1) }, laneOffset = narrowLane, vehicles = 4 },
        };

        var placed = new List<Vector3>();
        int vehicleCount = 0;
        foreach (LoopSpec loop in loops)
        {
            Vector3[] path = BakeLoop(loop.corners, loop.laneOffset);
            if (path == null)
            {
                Debug.LogWarning($"TestTownBuilder: could not route loop '{loop.name}'");
                continue;
            }
            ComputeRooms(roadSystem, path, true, out float[] left, out float[] right, out float[] pass, out bool kerbLeft);
            float length = LoopLength(path);
            for (int k = 0; k < loop.vehicles; k++)
            {
                VehicleSpec spec = PickVehicle(random, loop, k);
                float start = length * (k + 0.25f + (float)random.NextDouble() * 0.5f) / loop.vehicles;
                bool ok = false;
                for (int attempt = 0; attempt < 8 && !ok; attempt++, start += 9f)
                {
                    Vector3 p = SampleLoop(path, start);
                    ok = !InJunction(p, 3f) && placed.All(q => Vector3.Distance(p, q) > 10f) && Vector3.Distance(p, StartA) > 45f;
                }
                if (!ok)
                    continue;
                placed.Add(SampleLoop(path, start));
                CreateAgent(traffic, spec, loop.name, k, path, true, left, right, pass, kerbLeft, start, random);
                vehicleCount++;
            }
        }

        // Wrong-way scooter: rides west along the kerb of South Rd's eastbound carriageway.
        float z = -Spacing + (A - 1.1f);
        float sidewalk = -Spacing + Kerbside;
        var wrongWay = new List<Vector3>();
        // Starts and ends on the sidewalk (out of the traffic), rides against the flow in between.
        for (float x = -26f; x >= -92f; x -= 2f)   // well clear of both junctions
        {
            float t = Mathf.Min(Mathf.InverseLerp(-26f, -34f, x), Mathf.InverseLerp(-92f, -84f, x));
            bool onSidewalk = t < 0.5f;
            wrongWay.Add(new Vector3(x, onSidewalk ? profile.sidewalkTop : RoadTop, Mathf.Lerp(sidewalk, z, t)));
        }
        Vector3[] wrongPath = wrongWay.ToArray();
        ComputeRooms(roadSystem, wrongPath, false, out float[] wl, out float[] wr, out float[] wp, out bool wk);
        TrafficAgent wrong = CreateAgent(traffic, TwoWheelerSpecs[1], "Wrong-way scooter", 0, wrongPath, false, wl, wr, wp, wk, 0f, random);
        wrong.cruiseKph = 22f;
        wrong.spontaneousStopsPerMinute = 0f;
        wrong.canFilter = false;
        wrong.allowPassing = false;
        Debug.Log($"TestTownBuilder: {vehicleCount + 1} traffic vehicles.");
    }

    private static VehicleSpec PickVehicle(Random random, LoopSpec loop, int index)
    {
        if (loop.ambulance && index == 0)
            return AmbulanceSpec;
        double roll = random.NextDouble();
        if (loop.wide && roll < 0.08) return BusSpec;
        if (loop.wide && roll < 0.13) return TruckSpec;
        if (roll < 0.40) return TwoWheelerSpecs[random.Next(TwoWheelerSpecs.Length)];
        if (roll < 0.58) return AutoSpecs[random.Next(AutoSpecs.Length)];
        return CarSpecs[random.Next(CarSpecs.Length)];
    }

    private static TrafficAgent CreateAgent(Transform parent, VehicleSpec spec, string loopName, int index, Vector3[] path, bool loop,
        float[] left, float[] right, float[] pass, bool kerbLeft, float start, Random random)
    {
        string label = spec.kind == ActorKind.Emergency ? "Ambulance" : spec.kind.ToString();
        GameObject body = BuildVehicleBody(parent, spec, $"{label} ({loopName} #{index + 1})", out Bounds bounds);
        var agent = body.AddComponent<TrafficAgent>();
        agent.path = path;
        agent.loop = loop;
        agent.roomLeft = left;
        agent.roomRight = right;
        agent.passRight = pass;
        agent.kerbIsLeft = kerbLeft;
        agent.startDistance = start;
        agent.laneWidth = A * 0.5f;
        agent.kind = spec.kind;
        agent.halfLength = bounds.extents.z;
        agent.halfWidth = Mathf.Max(0.35f, bounds.extents.x);
        float r = (float)random.NextDouble();
        switch (spec.kind)
        {
            case ActorKind.TwoWheeler:
                agent.cruiseKph = Mathf.Lerp(30f, 48f, r);
                agent.aggressiveness = Mathf.Lerp(0.6f, 1f, (float)random.NextDouble());
                agent.canFilter = true;
                break;
            case ActorKind.AutoRickshaw:
                agent.cruiseKph = Mathf.Lerp(22f, 32f, r);
                agent.aggressiveness = Mathf.Lerp(0.5f, 0.9f, (float)random.NextDouble());
                agent.spontaneousStopsPerMinute = 0.5f;
                break;
            case ActorKind.Bus:
                agent.cruiseKph = Mathf.Lerp(22f, 30f, r);
                agent.aggressiveness = Mathf.Lerp(0.4f, 0.7f, (float)random.NextDouble());
                agent.spontaneousStopsPerMinute = 0.4f;
                break;
            case ActorKind.Emergency:
                agent.cruiseKph = 32f;
                agent.aggressiveness = 0.8f;
                AddSiren(agent, body, bounds);
                break;
            default:
                agent.cruiseKph = Mathf.Lerp(28f, 42f, r);
                agent.aggressiveness = Mathf.Lerp(0.2f, 0.75f, (float)random.NextDouble());
                break;
        }

        // Show it at its start position in the editor.
        Vector3 p = SampleLoop(path, start);
        Vector3 ahead = SampleLoop(path, start + 3f) - SampleLoop(path, start - 1f);
        ahead.y = 0f;
        body.transform.SetPositionAndRotation(p, Quaternion.LookRotation(ahead.normalized, Vector3.up));
        return agent;
    }

    private static void AddSiren(TrafficAgent agent, GameObject body, Bounds bounds)
    {
        agent.sirenRed = Emissive("SirenRed", new Color(1f, 0.05f, 0.05f), 6f);
        agent.sirenBlue = Emissive("SirenBlue", new Color(0.1f, 0.3f, 1f), 6f);
        agent.lampOff = GetMaterial("SirenOff", new Color(0.25f, 0.25f, 0.3f));
        var lamps = new List<Renderer>();
        foreach (float x in new[] { -0.45f, 0.45f })
            lamps.Add(Lamp(body.transform, body.transform.TransformPoint(new Vector3(x, bounds.max.y + 0.08f, bounds.center.z + bounds.extents.z * 0.4f)), 0.3f, agent.lampOff));
        agent.sirenLamps = lamps.ToArray();
    }

    /// <summary>
    /// Per path point, free room to the left/right edge of the carriageway the point is on
    /// (kerb on one side, centre line on the other), plus how far into the oncoming lane a
    /// vehicle may move on narrow streets. Junction squares get a small symmetric allowance.
    /// </summary>
    private static void ComputeRooms(RoadSystem roadSystem, Vector3[] path, bool loop,
        out float[] left, out float[] right, out float[] pass, out bool kerbLeft)
    {
        int n = path.Length;
        left = new float[n];
        right = new float[n];
        pass = new float[n];
        int leftVotes = 0, votes = 0;
        for (int i = 0; i < n; i++)
        {
            Vector3 p = path[i];
            Vector3 next = loop ? path[(i + 1) % n] : path[Mathf.Min(i + 1, n - 1)];
            Vector3 previous = loop ? path[(i - 1 + n) % n] : path[Mathf.Max(i - 1, 0)];
            Vector3 tangent = next - previous;
            tangent.y = 0f;
            tangent = tangent.sqrMagnitude > 0.0001f ? tangent.normalized : Vector3.forward;
            if (InJunction(p))
            {
                left[i] = right[i] = 2.5f;
                continue;
            }
            roadSystem.GetMinDistance(p, 1f, 1f, out Road road, out Vector3 closest, out _);
            bool narrow = road != null && narrowRoads.Contains(road);
            float asphalt = narrow ? narrowProfile.asphaltHalfWidth : profile.asphaltHalfWidth;
            Vector3 offset = p - closest;
            offset.y = 0f;
            float side = Vector3.Dot(offset, Vector3.Cross(Vector3.up, tangent));   // + = right of the centre line
            votes++;
            if (side <= 0f)
            {
                // Centre line on our right (keep-left driving).
                right[i] = -side;
                left[i] = asphalt + side;
                pass[i] = narrow ? asphalt : 0f;
                leftVotes++;
            }
            else
            {
                left[i] = side;
                right[i] = asphalt - side;
            }
        }
        kerbLeft = leftVotes * 2 >= votes;
    }

    // ---- South Rd: potholes, broken-down car, cow and dog ----

    private static void BuildSouthRoad(Transform parent, RoadSystem roadSystem, Random random)
    {
        var area = new GameObject("South Rd hazards").transform;
        area.SetParent(parent, false);
        float zc = -Spacing;
        foreach ((float x, float dz, float r) in new[] { (-70f, 2.0f, 0.6f), (-58f, 3.6f, 0.5f), (-26f, 2.2f, 0.7f), (30f, -2.5f, 0.6f), (70f, -5.5f, 0.5f) })
            Pothole(area, new Vector3(x, 0f, zc + dz), r, random);

        // Broken-down car in the eastbound inner lane (the ego lane) with hazard lights.
        GameObject broken = BuildVehicleBody(area, CarSpecs[2], "Broken-down car (blocking lane)", out Bounds bounds);
        broken.transform.SetPositionAndRotation(new Vector3(-40f, RoadTop, zc + A * 0.25f), Quaternion.Euler(0f, 90f, 0f));
        var obstacle = broken.AddComponent<StaticObstacle>();
        obstacle.kind = ActorKind.Car;
        obstacle.halfLength = bounds.extents.z;
        obstacle.halfWidth = bounds.extents.x;
        AddHazardLights(broken, bounds);

        CrossingAnimal(area, true, new Vector3(60f, 0f, zc), 0.5f);
        CrossingAnimal(area, false, new Vector3(85f, 0f, zc), 0f);
        Jaywalker(area, new Vector3(45f, 0f, zc), random, 0.3f);
    }

    private static void Pothole(Transform parent, Vector3 at, float radius, Random random)
    {
        Material dark = GetMaterial("Pothole", new Color(0.09f, 0.09f, 0.085f));
        Material rim = GetMaterial("PotholeRim", new Color(0.2f, 0.19f, 0.18f));
        float y = RoadTop + 0.004f;
        GameObject hole = Prop(parent, "Pothole", PrimitiveType.Cylinder, new Vector3(at.x, y, at.z),
            Quaternion.Euler(0f, (float)random.NextDouble() * 180f, 0f), new Vector3(radius * 2f, 0.004f, radius * 1.5f), dark, false, false);
        Prop(hole.transform, "Rim", PrimitiveType.Cylinder, new Vector3(at.x + radius * 0.3f, y - 0.001f, at.z + radius * 0.1f),
            Quaternion.identity, new Vector3(radius * 2.4f, 0.003f, radius * 1.9f), rim, false, false);
        var hazard = hole.AddComponent<RoadHazard>();
        hazard.kind = HazardKind.Pothole;
        hazard.radius = radius;
    }

    private static void SpeedBreaker(Transform parent, Vector3 centre, Vector3 roadDirection, float asphaltHalfWidth)
    {
        Quaternion rotation = Quaternion.LookRotation(roadDirection);
        Vector3 across = Vector3.Cross(Vector3.up, roadDirection);
        float width = asphaltHalfWidth * 2f;
        GameObject hump = Prop(parent, "Speed breaker", PrimitiveType.Cube, centre + Vector3.up * (RoadTop + 0.04f), rotation,
            new Vector3(width, 0.08f, 0.9f), GetMaterial("SpeedBreakerBlack", new Color(0.08f, 0.08f, 0.08f)), true, false);
        Material yellow = GetMaterial("SpeedBreakerYellow", new Color(1f, 0.8f, 0.05f));
        for (float s = -width * 0.5f + 0.5f; s < width * 0.5f; s += 1.2f)
            Prop(hump.transform, "Stripe", PrimitiveType.Cube, centre + across * s + Vector3.up * (RoadTop + 0.0805f), rotation,
                new Vector3(0.55f, 0.002f, 0.88f), yellow, false, false);
        var hazard = hump.AddComponent<RoadHazard>();
        hazard.kind = HazardKind.SpeedBreaker;
        hazard.radius = 1f;
    }

    private static void Jaywalker(Transform parent, Vector3 roadCentre, Random random, float carefulness, bool alongX = true)
    {
        // alongX: the road runs along X, so crossing goes along Z.
        Vector3 across = alongX ? Vector3.forward : Vector3.right;
        Vector3 a = roadCentre - across * Kerbside, b = roadCentre + across * Kerbside;
        StreetWalker walker = CreateHuman(parent, "Jaywalker", new Vector3(a.x, RoadTop + 0.15f, a.z), random.Next(100));
        walker.mode = StreetWalker.Mode.Cross;
        walker.points = new[] { new Vector3(a.x, 0f, a.z), new Vector3(b.x, 0f, b.z) };
        walker.carefulness = carefulness;
        walker.waitSeconds = new Vector2(4f, 14f);
    }

    private static void CrossingAnimal(Transform parent, bool cow, Vector3 roadCentre, float standInRoad, bool alongX = true)
    {
        Vector3 across = alongX ? Vector3.forward : Vector3.right;
        Vector3 a = roadCentre - across * Kerbside, b = roadCentre + across * Kerbside;
        StreetWalker animal = CreateAnimal(parent, cow ? "Stray cow" : "Stray dog", cow, new Vector3(a.x, RoadTop + 0.15f, a.z));
        animal.mode = StreetWalker.Mode.Cross;
        animal.points = new[] { new Vector3(a.x, 0f, a.z), new Vector3(b.x, 0f, b.z) };
        animal.standInRoadChance = standInRoad;
        animal.waitSeconds = cow ? new Vector2(10f, 30f) : new Vector2(3f, 12f);
    }

    // ---- Central Ave: jaywalkers and the pedestrian hidden in front of a stopped bus ----

    private static void BuildCentralAvenue(Transform parent, Random random)
    {
        var area = new GameObject("Central Ave").transform;
        area.SetParent(parent, false);
        foreach (float z in new[] { -95f, -55f, -28f, 28f, 95f })
            Jaywalker(area, new Vector3(0f, 0f, z), random, (float)random.NextDouble() * 0.7f, alongX: false);

        // Bus stopped at the kerb of the northbound carriageway (west half), hazards on.
        GameObject bus = BuildVehicleBody(area, BusSpec, "Stopped bus", out Bounds bounds);
        float busX = -(A - bounds.extents.x - 0.25f);
        const float busZ = 62f;
        bus.transform.SetPositionAndRotation(new Vector3(busX, RoadTop, busZ), Quaternion.identity);
        var obstacle = bus.AddComponent<StaticObstacle>();
        obstacle.kind = ActorKind.Bus;
        obstacle.halfLength = bounds.extents.z;
        obstacle.halfWidth = bounds.extents.x;
        AddHazardLights(bus, bounds);

        // Hidden just in front of the bus; steps out across the avenue as the ego car comes up behind it.
        Vector3 hide = new Vector3(busX + 0.4f, RoadTop + 0.15f, busZ + bounds.extents.z + 0.9f);
        StreetWalker ambusher = CreateHuman(area, "Pedestrian hidden by bus", hide, 2);
        ambusher.mode = StreetWalker.Mode.Ambush;
        ambusher.points = new[] { new Vector3(hide.x, 0f, hide.z), new Vector3(Kerbside, 0f, hide.z) };
        ambusher.triggerDistance = 30f;
        ambusher.hurrySpeed = 2.0f;
    }

    // ---- North Rd: speed breakers, potholes, worn-out markings, jaywalkers, a cow ----

    private static void BuildNorthRoad(Transform parent, Random random)
    {
        var area = new GameObject("North Rd").transform;
        area.SetParent(parent, false);
        float zc = Spacing;
        SpeedBreaker(area, new Vector3(-75f, 0f, zc), Vector3.right, A);
        SpeedBreaker(area, new Vector3(62f, 0f, zc), Vector3.right, A);
        Pothole(area, new Vector3(-42f, 0f, zc - 2.3f), 0.6f, random);
        Pothole(area, new Vector3(-22f, 0f, zc + 1.8f), 0.55f, random);
        Pothole(area, new Vector3(30f, 0f, zc - 5.0f), 0.7f, random);

        // Worn-out lane markings: patches of fresh asphalt over the painted lines.
        Material patch = GetMaterial("AsphaltPatch", new Color(0.24f, 0.24f, 0.25f));
        foreach (float line in new[] { 0f, A * 0.5f, -A * 0.5f, A - 0.25f, -(A - 0.25f) })
        {
            float x = 12f;
            while (x < 108f)
            {
                float length = 2f + (float)random.NextDouble() * 9f;
                if (random.NextDouble() < 0.7)
                    Prop(area, "Worn marking", PrimitiveType.Cube, new Vector3(x + length * 0.5f, RoadTop + 0.006f, zc + line),
                        Quaternion.identity, new Vector3(length, 0.004f, line == 0f ? 0.7f : 0.45f), patch, false, false);
                x += length + 1f + (float)random.NextDouble() * 6f;
            }
        }
        foreach (float x in new[] { -95f, -10f, 85f })
            Jaywalker(area, new Vector3(x, 0f, zc), random, 0.4f);
        CrossingAnimal(area, true, new Vector3(-100f, 0f, zc), 0.7f);
    }

    // ---- Market road (Middle Rd west): stalls, vendors, crowds, cows ----

    private static void BuildMarket(Transform parent, Random random)
    {
        var area = new GameObject("Market road").transform;
        area.SetParent(parent, false);
        // Keep stalls 14 m clear of both junctions so turning traffic is never boxed in.
        const float x0 = -95f, x1 = -25f;
        var zone = new GameObject("Market speed zone").AddComponent<SpeedZone>();
        zone.transform.SetParent(area, false);
        zone.transform.position = new Vector3((x0 + x1) * 0.5f, 0f, 0f);
        zone.size = new Vector3(x1 - x0 + 6f, 20f, 26f);
        zone.zoneName = "Market";
        zone.speedLimitKph = 12f;

        Color[] cloth = { new Color(0.9f, 0.2f, 0.2f), new Color(0.15f, 0.5f, 0.9f), new Color(0.95f, 0.75f, 0.1f), new Color(0.2f, 0.7f, 0.3f), new Color(0.9f, 0.45f, 0.1f) };
        int k = 0;
        for (float x = x0 + 4f; x < x1 - 2f; x += 9f, k++)
        {
            foreach (float side in new[] { 1f, -1f })
            {
                bool spill = (k + (side > 0 ? 0 : 2)) % 4 == 0;
                float z = side * (spill ? A - 0.5f : Kerbside);
                Stall(area, new Vector3(x + (side > 0 ? 0f : 4f), 0f, z), side, cloth[random.Next(cloth.Length)], spill, random);
                StreetWalker vendor = CreateHuman(area, "Vendor", new Vector3(x + (side > 0 ? 0f : 4f) + 1.6f, RoadTop + 0.15f, z + side * 1.2f), random.Next(100));
                vendor.mode = StreetWalker.Mode.Idle;
            }
        }
        // Hand carts and parked two-wheelers along the kerb.
        foreach ((float x, float side) in new[] { (-88f, 1f), (-63f, -1f), (-40f, 1f) })
            HandCart(area, new Vector3(x, 0f, side * (A - 0.6f)));
        foreach ((float x, float side) in new[] { (-90f, -1f), (-80f, 1f), (-68f, -1f), (-52f, 1f), (-38f, -1f), (-30f, 1f) })
        {
            GameObject parked = BuildVehicleBody(area, TwoWheelerSpecs[random.Next(TwoWheelerSpecs.Length)], "Parked two-wheeler", out Bounds b);
            parked.transform.SetPositionAndRotation(new Vector3(x, RoadTop, side * (A - 0.25f)), Quaternion.Euler(0f, side > 0 ? 92f : 272f, 0f));
            var obstacle = parked.AddComponent<StaticObstacle>();
            obstacle.halfLength = b.extents.z;
            obstacle.halfWidth = b.extents.x;
        }

        var bounds = new Bounds(new Vector3((x0 + x1) * 0.5f, 0f, 0f), new Vector3(x1 - x0, 1f, 2f * Kerbside));
        for (int i = 0; i < 22; i++)
        {
            // Most shoppers browse along one side (sidewalk and road edge); a few roam the whole street.
            bool roamer = i % 4 == 0;
            float side = i % 2 == 0 ? 1f : -1f;
            // Browsers stay on the sidewalk and the last 30 cm of road, clear of the kerb lane.
            Bounds browse = roamer ? bounds : new Bounds(new Vector3(bounds.center.x, 0f, side * (A - 0.3f + profile.totalHalfWidth) * 0.5f),
                new Vector3(bounds.size.x, 1f, profile.totalHalfWidth - A + 0.3f));
            Vector3 at = new Vector3(Mathf.Lerp(x0, x1, (float)random.NextDouble()), RoadTop + 0.15f, browse.center.z + ((float)random.NextDouble() - 0.5f) * browse.size.z);
            StreetWalker shopper = CreateHuman(area, roamer ? "Shopper (crossing)" : "Shopper", at, random.Next(100));
            shopper.mode = StreetWalker.Mode.Wander;
            shopper.area = browse;
            shopper.walkSpeed = 0.9f + (float)random.NextDouble() * 0.6f;
            shopper.waitSeconds = new Vector2(1f, 6f);
        }
        // One cow ambles along the road edge among the stalls; another crosses now and then
        // and sometimes stands in the road for a while.
        StreetWalker cow = CreateAnimal(area, "Market cow", true, new Vector3(-80f, RoadTop + 0.15f, A - 0.6f));
        cow.mode = StreetWalker.Mode.Wander;
        cow.area = new Bounds(new Vector3(bounds.center.x, 0f, A + 0.2f), new Vector3(bounds.size.x, 1f, 2.6f));
        cow.waitSeconds = new Vector2(8f, 25f);
        CrossingAnimal(area, true, new Vector3(-50f, 0f, 0f), 0.35f);
    }

    /// <summary>Renders the downloaded vehicles as the builder places them (TestTownPreviews/built_*.png).</summary>
    public static void RenderBuiltVehiclesFromCommandLine()
    {
        try
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.DefaultGameObjects, UnityEditor.SceneManagement.NewSceneMode.Single);
            string dir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), "TestTownPreviews");
            var parent = new GameObject("Preview").transform;
            foreach ((string name, VehicleSpec spec) in new[] { ("truck", TruckSpec), ("bus", BusSpec), ("auto", AutoSpecs[1]) })
            {
                GameObject vehicle = BuildVehicleBody(parent, spec, name, out Bounds b);
                Debug.Log($"Built {name}: bounds {b.size}, renderers {vehicle.GetComponentsInChildren<Renderer>().Length}");
                foreach ((string view, Vector3 eye) in new[] { ("side", new Vector3(b.size.z * 1.4f, 2f, 0f)), ("front", new Vector3(2f, 2f, b.size.z * 1.6f)) })
                {
                    var cam = new GameObject("cam").AddComponent<Camera>();
                    cam.transform.position = eye;
                    cam.transform.LookAt(new Vector3(0f, b.size.y * 0.5f, 0f));
                    RenderWith(cam, System.IO.Path.Combine(dir, $"built_{name}_{view}.png"), 480, 320);
                    Object.DestroyImmediate(cam.gameObject);
                }
                Object.DestroyImmediate(vehicle);
            }
            EditorApplication.Exit(0);
        }
        catch (System.Exception e) { Debug.LogException(e); EditorApplication.Exit(1); }
    }

    /// <summary>Remove the flat showroom plate some downloaded models stand on (a large, zero-thickness mesh).</summary>
    private static void StripDisplayBase(GameObject model)
    {
        MeshFilter[] filters = model.GetComponentsInChildren<MeshFilter>(true);
        float largest = 0f;
        foreach (MeshFilter filter in filters)
            if (filter.sharedMesh != null)
                largest = Mathf.Max(largest, filter.sharedMesh.bounds.size.magnitude);
        foreach (MeshFilter filter in filters)
        {
            if (filter.sharedMesh == null)
                continue;
            Vector3 size = filter.sharedMesh.bounds.size;
            float thin = Mathf.Min(size.x, Mathf.Min(size.y, size.z)), wide = Mathf.Max(size.x, Mathf.Max(size.y, size.z));
            if (thin < wide * 0.005f && size.magnitude > largest * 0.6f)
                Object.DestroyImmediate(filter.gameObject);
        }
    }

    /// <summary>Remove cameras, lights and audio listeners that came in with a downloaded model.</summary>
    private static void StripSceneExtras(GameObject model)
    {
        foreach (MonoBehaviour behaviour in model.GetComponentsInChildren<MonoBehaviour>(true))
            if (behaviour.GetType().Name == "UniversalAdditionalCameraData" || behaviour.GetType().Name == "UniversalAdditionalLightData")
                Object.DestroyImmediate(behaviour);
        foreach (Camera camera in model.GetComponentsInChildren<Camera>(true))
            Object.DestroyImmediate(camera.gameObject);
        foreach (Light light in model.GetComponentsInChildren<Light>(true))
            Object.DestroyImmediate(light.gameObject);
        foreach (AudioListener listener in model.GetComponentsInChildren<AudioListener>(true))
            Object.DestroyImmediate(listener);
    }

    private static void Stall(Transform parent, Vector3 at, float side, Color cloth, bool spill, Random random)
    {
        var stall = new GameObject(spill ? "Stall (in the lane)" : "Stall").transform;
        stall.SetParent(parent, false);
        stall.position = at;
        Material wood = GetMaterial("StallWood", new Color(0.45f, 0.3f, 0.18f));
        Material canopy = GetMaterial($"StallCloth{Mathf.RoundToInt(cloth.r * 9)}{Mathf.RoundToInt(cloth.g * 9)}{Mathf.RoundToInt(cloth.b * 9)}", cloth);
        float top = RoadTop + (spill ? 0f : profile.sidewalkTop - profile.asphaltTop);
        GameObject table = Prop(stall, "Table", PrimitiveType.Cube, at + Vector3.up * (top + 0.45f), Quaternion.identity, new Vector3(2.4f, 0.9f, 1.1f), wood, true);
        Prop(stall, "Canopy", PrimitiveType.Cube, at + Vector3.up * (top + 2.3f), Quaternion.identity, new Vector3(2.8f, 0.08f, 1.8f), canopy, false);
        foreach (Vector2 corner in new[] { new Vector2(-1.3f, -0.8f), new Vector2(1.3f, -0.8f), new Vector2(-1.3f, 0.8f), new Vector2(1.3f, 0.8f) })
            Prop(stall, "Pole", PrimitiveType.Cylinder, at + new Vector3(corner.x, top + 1.15f, corner.y), Quaternion.identity, new Vector3(0.06f, 1.15f, 0.06f), wood, false);
        Color[] goods = { new Color(0.9f, 0.3f, 0.1f), new Color(0.95f, 0.85f, 0.2f), new Color(0.4f, 0.8f, 0.2f), new Color(0.8f, 0.1f, 0.3f) };
        for (int g = 0; g < 4; g++)
            Prop(stall, "Goods", PrimitiveType.Cube, at + new Vector3(-0.85f + g * 0.57f, top + 1.0f, 0f), Quaternion.Euler(0f, random.Next(40), 0f),
                new Vector3(0.45f, 0.2f, 0.6f), GetMaterial($"Goods{g}", goods[g]), false);
        if (spill)
        {
            // Only the table edge sticks into the lane: cars squeeze by, buses go round.
            table.transform.localScale = new Vector3(2.4f, 0.9f, 0.9f);
            var obstacle = table.AddComponent<StaticObstacle>();
            obstacle.halfLength = 1.3f;
            obstacle.halfWidth = 0.45f;
        }
    }

    private static void HandCart(Transform parent, Vector3 at)
    {
        Material wood = GetMaterial("StallWood", new Color(0.45f, 0.3f, 0.18f));
        Material tyre = GetMaterial("CartTyre", new Color(0.1f, 0.1f, 0.1f));
        GameObject cart = Prop(parent, "Hand cart", PrimitiveType.Cube, at + Vector3.up * (RoadTop + 0.75f), Quaternion.identity, new Vector3(2.2f, 0.12f, 1.1f), wood, true);
        foreach (float s in new[] { -0.6f, 0.6f })
            Prop(cart.transform, "Wheel", PrimitiveType.Cylinder, at + new Vector3(0f, RoadTop + 0.4f, s), Quaternion.Euler(90f, 0f, 0f), new Vector3(0.8f, 0.05f, 0.8f), tyre, false);
        Prop(cart.transform, "Produce", PrimitiveType.Cube, at + Vector3.up * (RoadTop + 0.95f), Quaternion.identity, new Vector3(1.9f, 0.3f, 0.9f),
            GetMaterial("Goods1", new Color(0.95f, 0.85f, 0.2f)), false);
        var obstacle = cart.AddComponent<StaticObstacle>();
        obstacle.halfLength = 1.1f;
        obstacle.halfWidth = 0.6f;
    }

    // ---- Construction zone (Middle Rd east, eastbound outer lane closed) ----

    private static void BuildConstruction(Transform parent, Random random)
    {
        var area = new GameObject("Road works").transform;
        area.SetParent(parent, false);
        const float x0 = 42f, x1 = 82f;
        float laneLine = A * 0.5f;   // between inner and outer eastbound lanes (north half)
        var zone = new GameObject("Road works speed zone").AddComponent<SpeedZone>();
        zone.transform.SetParent(area, false);
        zone.transform.position = new Vector3((x0 + x1) * 0.5f - 6f, 0f, 0f);
        zone.size = new Vector3(x1 - x0 + 36f, 20f, 2f * A);
        zone.zoneName = "Road works";
        zone.speedLimitKph = 18f;

        Material red = GetMaterial("BarrierRed", new Color(0.85f, 0.1f, 0.1f));
        Material white = GetMaterial("BarrierWhite", new Color(0.95f, 0.95f, 0.95f));
        Material orange = GetMaterial("ConeOrange", new Color(1f, 0.45f, 0.05f));
        Material beaconOn = Emissive("BeaconOn", new Color(1f, 0.65f, 0.05f), 5f);
        Material beaconOff = GetMaterial("BeaconOff", new Color(0.4f, 0.3f, 0.1f));
        var beacons = new List<Renderer>();

        // Barrier line along the lane line, then across at both ends.
        int n = 0;
        for (float x = x0; x <= x1; x += 2f, n++)
        {
            Prop(area, "Barrier", PrimitiveType.Cube, new Vector3(x, RoadTop + 0.5f, laneLine + 0.2f), Quaternion.identity,
                new Vector3(1.9f, 1f, 0.35f), n % 2 == 0 ? red : white, true);
            if (n % 3 == 0)
                beacons.Add(Lamp(area, new Vector3(x, RoadTop + 1.12f, laneLine + 0.2f), 0.2f, beaconOff));
        }
        // Taper of cones leading drivers out of the closed lane.
        for (int c = 0; c < 7; c++)
        {
            float t = c / 6f;
            Vector3 at = new Vector3(x0 - 14f + t * 14f, RoadTop, Mathf.Lerp(A - 0.5f, laneLine + 0.2f, t));
            Prop(area, "Cone", PrimitiveType.Cylinder, at + Vector3.up * 0.38f, Quaternion.identity, new Vector3(0.35f, 0.38f, 0.35f), orange, true);
            Prop(area, "Cone band", PrimitiveType.Cylinder, at + Vector3.up * 0.5f, Quaternion.identity, new Vector3(0.36f, 0.06f, 0.36f), white, false);
        }
        var blinker = area.gameObject.AddComponent<BlinkingLights>();
        blinker.lamps = beacons.ToArray();
        blinker.onMaterial = beaconOn;
        blinker.offMaterial = beaconOff;
        blinker.alternate = true;

        // The closed lane is an obstacle for traffic (so they merge), in short segments.
        for (float x = x0 - 6f; x <= x1; x += 6f)
        {
            var block = new GameObject("Closed lane").AddComponent<StaticObstacle>();
            block.transform.SetParent(area, false);
            block.transform.SetPositionAndRotation(new Vector3(x, RoadTop, (laneLine + A) * 0.5f + 0.1f), Quaternion.Euler(0f, 90f, 0f));
            block.halfLength = 3f;
            block.halfWidth = (A - laneLine) * 0.5f;
        }

        // Excavator-like machine and a sign.
        Material yellow = GetMaterial("MachineYellow", new Color(0.95f, 0.75f, 0.05f));
        Material dark = GetMaterial("MachineDark", new Color(0.15f, 0.15f, 0.15f));
        Vector3 machine = new Vector3(66f, RoadTop, (laneLine + A) * 0.5f + 0.2f);
        Prop(area, "Machine tracks", PrimitiveType.Cube, machine + Vector3.up * 0.4f, Quaternion.identity, new Vector3(3.6f, 0.8f, 2.4f), dark, true);
        Prop(area, "Machine body", PrimitiveType.Cube, machine + Vector3.up * 1.4f, Quaternion.identity, new Vector3(2.6f, 1.2f, 2.2f), yellow, true);
        Prop(area, "Machine cab", PrimitiveType.Cube, machine + new Vector3(-0.6f, 2.5f, 0f), Quaternion.identity, new Vector3(1.2f, 1.1f, 1.4f), yellow, false);
        Prop(area, "Machine arm", PrimitiveType.Cube, machine + new Vector3(2.2f, 2.4f, 0f), Quaternion.Euler(0f, 0f, -35f), new Vector3(3.2f, 0.3f, 0.3f), yellow, false);
        GameObject sign = Prop(area, "Road work sign", PrimitiveType.Cube, new Vector3(x0 - 20f, RoadTop + 1.5f, A + 1.2f), Quaternion.identity,
            new Vector3(0.1f, 1.0f, 1.4f), orange, true);
        Prop(area, "Sign post", PrimitiveType.Cylinder, new Vector3(x0 - 20f, RoadTop + 0.5f, A + 1.2f), Quaternion.identity, new Vector3(0.08f, 0.5f, 0.08f), dark, false);
        var text = new GameObject("Sign text").AddComponent<TextMesh>();
        text.transform.SetParent(sign.transform, false);
        text.transform.position = sign.transform.position + Vector3.left * 0.06f;
        text.transform.rotation = Quaternion.Euler(0f, 90f, 0f);
        text.text = "ROAD\nWORK";
        text.anchor = TextAnchor.MiddleCenter;
        text.alignment = TextAlignment.Center;
        text.characterSize = 0.08f;
        text.fontSize = 48;
        text.color = Color.black;
        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (font != null)
        {
            text.font = font;
            text.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        }

        // Workers: some standing, some walking about inside the closure.
        for (int w = 0; w < 5; w++)
        {
            Vector3 at = new Vector3(Mathf.Lerp(x0 + 3f, x1 - 3f, w / 4f), RoadTop + 0.15f, (laneLine + A) * 0.5f + 0.6f);
            StreetWalker worker = CreateHuman(area, "Road worker", at, w, worker: true);
            if (w % 2 == 0)
            {
                worker.mode = StreetWalker.Mode.Idle;
            }
            else
            {
                worker.mode = StreetWalker.Mode.Patrol;
                worker.points = new[] { at, at + Vector3.right * 6f, at + new Vector3(6f, 0f, 1.2f) };
                worker.walkSpeed = 0.8f;
            }
        }
    }

    // ---- Residential street: houses, cars parked both sides, a reversing car, dogs ----

    private static void BuildResidentialLife(Transform parent, Random random)
    {
        var area = new GameObject("Residential street").transform;
        area.SetParent(parent, false);
        float a = narrowProfile.asphaltHalfWidth, total = narrowProfile.totalHalfWidth;
        float x = ResidentialX;
        float zMin = ResidentialSouth.z + narrowProfile.totalHalfWidth + 4f, zMax = ResidentialNorth.z - narrowProfile.totalHalfWidth - 4f;

        var zone = new GameObject("Residential speed zone").AddComponent<SpeedZone>();
        zone.transform.SetParent(area, false);
        zone.transform.position = new Vector3(x, 0f, 0f);
        zone.size = new Vector3(2f * total + 4f, 20f, zMax - zMin + 20f);
        zone.zoneName = "Residential";
        zone.speedLimitKph = 20f;

        Color[] walls = { new Color(0.95f, 0.88f, 0.7f), new Color(0.85f, 0.6f, 0.5f), new Color(0.7f, 0.82f, 0.9f), new Color(0.95f, 0.95f, 0.85f), new Color(0.7f, 0.85f, 0.65f) };
        Material roof = GetMaterial("HouseRoof", new Color(0.55f, 0.2f, 0.15f));
        int index = 0;
        foreach (float side in new[] { -1f, 1f })
        {
            for (float z = zMin + 4f; z < zMax - 4f; z += 17f, index++)
            {
                if (side > 0f && Mathf.Abs(z - 0f) < 9f)
                    continue;   // driveway gap for the reversing car
                float depth = 9f, width = 11f, height = 5f + (float)random.NextDouble() * 4f;
                Vector3 at = new Vector3(x + side * (total + 3f + depth * 0.5f), height * 0.5f, z);
                Prop(area, "House", PrimitiveType.Cube, at, Quaternion.identity, new Vector3(depth, height, width), GetMaterial($"HouseWall{index % walls.Length}", walls[index % walls.Length]), true);
                Prop(area, "Roof", PrimitiveType.Cube, at + Vector3.up * (height * 0.5f + 0.25f), Quaternion.identity, new Vector3(depth + 0.6f, 0.5f, width + 0.6f), roof, false);
            }
        }

        // Cars parked along both kerbs, staggered so a car can squeeze past one at a time.
        var parkedLeft = new[] { -88f, -52f, -14f, 34f, 78f };   // west kerb
        var parkedRight = new[] { -70f, -33f, 10f, 56f };    // east kerb, midway between the west ones
        int carIndex = 0;
        foreach ((float[] zs, float side) in new[] { (parkedLeft, -1f), (parkedRight, 1f) })
        {
            foreach (float z in zs)
            {
                if (z < zMin || z > zMax)
                    continue;
                // Ordinary-width cars only: a wide van at the kerb leaves no room on a 7.9 m street.
                GameObject car = BuildVehicleBody(area, CarSpecs[carIndex++ % CarSpecs.Length], "Parked car", out Bounds b);
                for (int tries = 0; b.extents.x > 1.05f && tries < CarSpecs.Length; tries++)
                {
                    Object.DestroyImmediate(car);
                    car = BuildVehicleBody(area, CarSpecs[carIndex++ % CarSpecs.Length], "Parked car", out b);
                }
                car.transform.SetPositionAndRotation(new Vector3(x + side * (a - b.extents.x - 0.15f), RoadTop, z), Quaternion.Euler(0f, side < 0 ? 0f : 180f, 0f));
                var obstacle = car.AddComponent<StaticObstacle>();
                obstacle.kind = ActorKind.Car;
                obstacle.halfLength = b.extents.z;
                obstacle.halfWidth = b.extents.x;
            }
        }

        // Car in a driveway (east side, z = 0) that reverses into the southbound lane as the ego car approaches.
        GameObject reverser = BuildVehicleBody(area, CarSpecs[4], "Car reversing out of driveway", out Bounds rb);
        Vector3 parked = new Vector3(x + total + rb.extents.z + 0.5f, RoadTop, 0f);
        reverser.transform.SetPositionAndRotation(parked, Quaternion.Euler(0f, 90f, 0f));   // nose towards the house
        var reversing = reverser.AddComponent<ReversingCar>();
        reversing.outPosition = new Vector3(x + a * 0.5f + rb.extents.z * 0.4f, RoadTop, 0f);
        reversing.halfLength = rb.extents.z;
        reversing.halfWidth = rb.extents.x;
        Material lampOn = Emissive("ReverseLampOn", Color.white, 3f);
        Material lampOff = GetMaterial("ReverseLampOff", new Color(0.4f, 0.4f, 0.4f));
        reversing.lampOn = lampOn;
        reversing.lampOff = lampOff;
        reversing.reverseLamps = new[]
        {
            Lamp(reverser.transform, reverser.transform.TransformPoint(new Vector3(-0.5f, rb.center.y, rb.min.z)), 0.16f, lampOff),
            Lamp(reverser.transform, reverser.transform.TransformPoint(new Vector3(0.5f, rb.center.y, rb.min.z)), 0.16f, lampOff),
        };
        Prop(area, "Driveway", PrimitiveType.Cube, new Vector3(x + total + 3.5f, RoadTop + 0.01f, 0f), Quaternion.identity,
            new Vector3(7f, 0.02f, 3.4f), GetMaterial("JunctionRoad", new Color(0.27f, 0.27f, 0.28f)), true, false);

        SpeedBreaker(area, new Vector3(x, 0f, 48f), Vector3.forward, a);
        SpeedBreaker(area, new Vector3(x, 0f, -46f), Vector3.forward, a);
        foreach (float z in new[] { 26f, -66f })
        {
            Vector3 across = Vector3.right;
            Vector3 p = new Vector3(x, 0f, z);
            StreetWalker dog = CreateAnimal(area, "Stray dog", false, p - across * (total - 0.8f) + Vector3.up * (RoadTop + 0.15f));
            dog.mode = StreetWalker.Mode.Cross;
            dog.points = new[] { p - across * (total - 0.8f), p + across * (total - 0.8f) };
            dog.waitSeconds = new Vector2(3f, 10f);
        }
        for (int i = 0; i < 3; i++)
        {
            float side = i % 2 == 0 ? -1f : 1f;
            float sx = x + side * (a + total) * 0.5f;
            StreetWalker resident = CreateHuman(area, "Resident", new Vector3(sx, RoadTop + 0.15f, -60f + i * 45f), random.Next(100));
            resident.mode = StreetWalker.Mode.Patrol;
            resident.points = new[] { new Vector3(sx, 0f, zMin + 5f), new Vector3(sx, 0f, zMax - 5f) };
        }
    }

    // ---- People walking round the blocks ----

    private static void BuildSidewalkWalkers(Transform parent, Random random)
    {
        var area = new GameObject("Sidewalk walkers").transform;
        area.SetParent(parent, false);
        for (int bi = 0; bi < Grid - 1; bi++)
        {
            for (int bj = 0; bj < Grid - 1; bj++)
            {
                Vector3 c0 = IntersectionPosition(bi, bj), c1 = IntersectionPosition(bi + 1, bj + 1);
                float k = Kerbside;
                var corners = new[]
                {
                    new Vector3(c0.x + k, 0f, c0.z + k), new Vector3(c1.x - k, 0f, c0.z + k),
                    new Vector3(c1.x - k, 0f, c1.z - k), new Vector3(c0.x + k, 0f, c1.z - k),
                };
                for (int w = 0; w < 2; w++)
                {
                    int start = (w * 2 + bi + bj) % 4;
                    var points = new Vector3[4];
                    for (int p = 0; p < 4; p++)
                        points[p] = corners[(start + (w == 0 ? p : 4 - p)) % 4];
                    StreetWalker walker = CreateHuman(area, "Pedestrian", points[0] + Vector3.up * (profile.sidewalkTop + 0.02f), random.Next(100));
                    walker.mode = StreetWalker.Mode.Patrol;
                    walker.points = points;
                    walker.waitSeconds = new Vector2(0.5f, 3f);
                }
            }
        }
    }

    // ---- The ego car's tour through every scenario ----

    private static void BuildTour(GameObject ego)
    {
        Transform route = GameObject.Find("Route").transform;
        var stops = new (string name, Vector3 at)[]
        {
            ("1 Central Ave south (traffic, signal ahead)", new Vector3(0f, 0f, -60f)),
            ("2 Central Ave north (bus, hidden pedestrian)", new Vector3(0f, 0f, 40f)),
            ("3 North Rd (speed breakers, worn markings)", new Vector3(-60f, 0f, Spacing)),
            ("4 Residential street", new Vector3(ResidentialX, 0f, 0f)),
            ("5 West Rd", new Vector3(-Spacing, 0f, -60f)),
            ("6 Market road", new Vector3(-60f, 0f, 0f)),
            ("7 Road works", new Vector3(60f, 0f, 0f)),
        };
        var waypoints = new List<Transform> { route.Find("A Start") };
        foreach ((string name, Vector3 at) in stops)
        {
            var t = new GameObject(name).transform;
            t.SetParent(route, false);
            t.position = at;
            waypoints.Add(t);
        }
        waypoints.Add(route.Find("B Destination"));
        ego.GetComponent<CarRLAgent>().waypoints = waypoints.ToArray();
    }
}
