using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// RL training only: varies each episode so the policy learns situations, not places.
///   Routes: most episodes drive between two random junctions on any road, starting partway along;
///           the rest keep the A-to-B route. Routes through a held-out area are never used.
///   Obstacles: a few parked or broken-down vehicles (copies of the town's own) are placed at random
///           points along the episode's route: tucked against the kerb, half in the lane, blocking it,
///           or parked on the far kerb.
/// CarRLAgent calls PrepareEpisode and PlaceObstacles from OnEpisodeBegin while a trainer is connected, never otherwise, so
/// drive checks and the editor see the town as built. The held-out area defaults to Residential St, the
/// narrow street the drive check's narrow route uses, so that test stays unseen.
/// </summary>
public class RLScenarioRandomizer : MonoBehaviour
{
    [Header("Routes")]
    [Tooltip("Share of episodes on a route between two random junctions (the rest use the A-to-B route).")]
    [Range(0f, 1f)] public float randomRouteShare = 0.6f;
    [Min(50f)] public float minRouteMetres = 120f;
    [Min(100f)] public float maxRouteMetres = 450f;

    [Header("Obstacles")]
    [Tooltip("Share of episodes with random obstacles.")]
    [Range(0f, 1f)] public float obstacleShare = 0.8f;
    [Min(1)] public int maxObstacles = 3;
    [Min(10f)] public float minSpacingMetres = 30f;
    [Tooltip("Copies of the town's parked vehicles kept for placing (each kind is represented).")]
    [Min(1)] public int poolSize = 10;

    [Header("Held out")]
    [Tooltip("Areas (x, z centre and size) that random routes and obstacles never touch, kept for testing.")]
    public Rect[] heldOutAreas = { new Rect(-248f, -110f, 16f, 225f) };   // Residential St: x = -240 +- 8, z = -110..115

    /// <summary>
    /// Validation only (RL/ppo_validate.py): every episode is a random route that runs mostly through a
    /// held-out area, with random obstacles allowed there. Never set while training.
    /// </summary>
    [System.NonSerialized] public bool heldOutOnly;
    /// <summary>
    /// Validation only: the scenario depends on the random seed alone. Start points and obstacle spots are
    /// chosen without looking at moving traffic (ClearTraffic then moves it out of the way), and the
    /// obstacle pool and junction order are fixed.
    /// </summary>
    [System.NonSerialized] public bool deterministic;

    public string LastEpisode { get; private set; } = "";
    public int LastPlaced { get; private set; }

    private readonly List<StaticObstacle> pool = new List<StaticObstacle>();
    private readonly List<float> poolY = new List<float>();
    private bool poolBuilt;

    /// <summary>
    /// First half of an episode's setup: switches last episode's obstacles off and, for a share of episodes,
    /// moves the car onto a random route. False: the car was not moved, so the caller makes its own start
    /// (and this clears any earlier random route). Then call PlaceObstacles once the route is planned.
    /// </summary>
    public bool PrepareEpisode(CarsController car, Rigidbody body)
    {
        BuildPool();
        foreach (StaticObstacle obstacle in pool)
            obstacle.gameObject.SetActive(false);
        lastRouteRandom = (heldOutOnly || Random.value < randomRouteShare) && TryRandomRoute(car, body);
        if (!lastRouteRandom)
            car.SetRouteGoalsOverride(null);
        return lastRouteRandom;
    }

    /// <summary>Second half: puts this episode's obstacles along the car's planned route.</summary>
    public void PlaceObstacles(CarsController car)
    {
        int placed = 0;
        if (car.Route != null && Random.value < obstacleShare)
            placed = PlaceObstacles(car, Random.Range(1, maxObstacles + 1));
        LastPlaced = placed;
        LastEpisode = $"{(lastRouteRandom ? "random route" : "A-to-B")} {(car.Route != null ? car.Route.Length : 0f):F0} m, {placed} obstacle(s)";
    }

    private bool lastRouteRandom;
    public bool LastRouteRandom => lastRouteRandom;
    /// <summary>The obstacle copies; the active ones are this episode's (for RLScenarioCheck).</summary>
    public IReadOnlyList<StaticObstacle> Obstacles => pool;

    public bool InHeldOutArea(Vector3 p)
    {
        foreach (Rect area in heldOutAreas)
            if (area.Contains(new Vector2(p.x, p.z)))
                return true;
        return false;
    }

    // ---- Routes ----

    private bool TryRandomRoute(CarsController car, Rigidbody body)
    {
        List<JunctionControl> junctions = TrafficWorld.Junctions;
        if (junctions.Count < 2)
            return false;
        if (deterministic)
        {
            junctions = new List<JunctionControl>(junctions);
            junctions.RemoveAll(j => j == null);
            junctions.Sort((a, b) => a.Centre.x != b.Centre.x ? a.Centre.x.CompareTo(b.Centre.x) : a.Centre.z.CompareTo(b.Centre.z));
        }
        float laneOffset = RoadNetwork.RoadHalfWidth * car.laneCentreFraction;
        for (int attempt = 0; attempt < (heldOutOnly ? 400 : 12); attempt++)
        {
            JunctionControl from = junctions[Random.Range(0, junctions.Count)];
            JunctionControl to = junctions[Random.Range(0, junctions.Count)];
            if (from == null || to == null || from == to)
                continue;
            float straight = Vector3.Distance(Flat(from.Centre), Flat(to.Centre));
            if (straight < minRouteMetres * 0.6f || straight > maxRouteMetres)
                continue;
            RoadRoute plan = RoadRoute.Plan(from.Centre, new List<Vector3> { to.Centre }, laneOffset, car.keepLeft);
            if (plan == null || plan.Length < minRouteMetres || plan.Length > maxRouteMetres * 1.5f)
                continue;
            if (heldOutOnly ? HeldOutShare(plan.Points) < 0.5f : TouchesHeldOut(plan.Points))
                continue;
            if (!TryStartOn(plan, out Vector3 position, out Quaternion rotation))
                continue;

            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
            transform.SetPositionAndRotation(position, rotation);
            Physics.SyncTransforms();
            car.SetAgentControls(0f, 0f, 1f);
            car.SetRouteGoalsOverride(new List<Vector3> { to.Centre });
            car.RestartRouteFrom(0);
            car.RefreshRoadGeometry();
            if (car.Route != null && car.Route.Length > 60f)
                return true;
            car.SetRouteGoalsOverride(null);
        }
        return false;
    }

    private bool TouchesHeldOut(IReadOnlyList<Vector3> points)
    {
        for (int i = 0; i < points.Count; i += 3)
            if (InHeldOutArea(points[i]))
                return true;
        return false;
    }

    private float HeldOutShare(IReadOnlyList<Vector3> points)
    {
        int inside = 0;
        foreach (Vector3 p in points)
            if (InHeldOutArea(p))
                inside++;
        return points.Count > 0 ? (float)inside / points.Count : 0f;
    }

    /// <summary>A clear point 10-30% along the route, out of junctions, heading along it.</summary>
    private bool TryStartOn(RoadRoute plan, out Vector3 position, out Quaternion rotation)
    {
        position = default;
        rotation = default;
        IReadOnlyList<Vector3> points = plan.Points;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            int i = Mathf.Clamp(Mathf.RoundToInt(points.Count * Random.Range(0.1f, 0.3f)), 1, points.Count - 2);
            Vector3 tangent = Flat(points[i + 1] - points[i - 1]);
            if (tangent.sqrMagnitude < 0.01f)
                continue;
            Vector3 candidate = points[i] + Vector3.up * 0.3f;
            if (!IsClear(candidate, 10f, 4f))
                continue;
            position = candidate;
            rotation = Quaternion.LookRotation(tangent.normalized, Vector3.up);
            return true;
        }
        return false;
    }

    private bool IsClear(Vector3 point, float actorRadius, float junctionMargin)
    {
        foreach (TrafficActor actor in TrafficWorld.Actors)
            if (actor.transform != null && actor.transform != transform && (!deterministic || actor.owner is StaticObstacle) &&
                Vector3.Distance(Flat(actor.Position), Flat(point)) < actorRadius)
                return false;
        foreach (JunctionControl junction in TrafficWorld.Junctions)
            if (junction != null && junction.Contains(point, junctionMargin))
                return false;
        return true;
    }

    // ---- Obstacles ----

    /// <summary>Copies of the town's parked and broken-down vehicles, made once and kept switched off between uses.</summary>
    private void BuildPool()
    {
        if (poolBuilt)
            return;
        poolBuilt = true;
        var templates = new List<StaticObstacle>();
        foreach (StaticObstacle obstacle in FindObjectsByType<StaticObstacle>(FindObjectsSortMode.None))
        {
            string n = obstacle.name;
            if ((n.StartsWith("Parked") || n.StartsWith("Broken-down")) && obstacle.GetComponentInChildren<Renderer>() != null)
                templates.Add(obstacle);
        }
        Random.State saved = Random.state;
        if (deterministic)
        {
            templates.Sort((a, b) => a.name != b.name ? string.CompareOrdinal(a.name, b.name)
                : a.transform.position.x != b.transform.position.x ? a.transform.position.x.CompareTo(b.transform.position.x)
                : a.transform.position.z.CompareTo(b.transform.position.z));
            Random.InitState(424242);
        }
        if (templates.Count == 0)
        {
            Debug.LogWarning("RLScenarioRandomizer: no parked vehicles in the scene to copy; obstacles are off.");
            return;
        }
        // Every kind the town has (parked cars, two-wheelers, the broken-down car...), taken in turn so each is
        // in the pool; each episode then draws from the pool at random.
        var kinds = new SortedDictionary<string, List<StaticObstacle>>(System.StringComparer.Ordinal);
        foreach (StaticObstacle template in templates)
        {
            string kind = template.name.Split('(')[0].Trim();
            if (!kinds.TryGetValue(kind, out List<StaticObstacle> list))
                kinds[kind] = list = new List<StaticObstacle>();
            list.Add(template);
        }
        var kindLists = new List<List<StaticObstacle>>(kinds.Values);
        var root = new GameObject("RL random obstacles").transform;
        int size = Mathf.Max(maxObstacles, poolSize);
        for (int i = 0; i < size; i++)
        {
            List<StaticObstacle> list = kindLists[i % kindLists.Count];
            StaticObstacle template = list[Random.Range(0, list.Count)];
            GameObject copy = Instantiate(template.gameObject, root);
            copy.name = "RL random " + template.name;
            copy.SetActive(false);
            pool.Add(copy.GetComponent<StaticObstacle>());
            poolY.Add(template.transform.position.y);
        }
        if (deterministic)
            Random.state = saved;
        Debug.Log($"RLScenarioRandomizer: obstacle pool of {size} from {kindLists.Count} kind(s): {string.Join(", ", kinds.Keys)}");
    }

    /// <summary>
    /// Validation (deterministic): moves traffic vehicles away from the car's start (10 m) and from this
    /// episode's obstacles (9 m), since those spots were chosen without looking at traffic. Returns how
    /// many vehicles could not be moved.
    /// </summary>
    public int ClearTraffic(Vector3 start)
    {
        var points = new List<Vector3> { start };
        foreach (StaticObstacle obstacle in pool)
            if (obstacle.gameObject.activeSelf)
                points.Add(obstacle.transform.position);
        int left = 0;
        foreach (TrafficActor actor in new List<TrafficActor>(TrafficWorld.Actors))
        {
            if (actor.transform == null || !(actor.owner is TrafficAgent agent))
                continue;
            bool near = false;
            for (int i = 0; i < points.Count; i++)
                near |= Vector3.Distance(Flat(actor.Position), Flat(points[i])) < (i == 0 ? 10f : 9f) + actor.halfLength;
            if (near && !agent.MoveClearOf(points, 14f + actor.halfLength))
                left++;
        }
        return left;
    }

    /// <summary>
    /// Puts one spare obstacle right in front of the car's nose (gap in metres, shifted `side` metres to the
    /// right and turned `yawDegrees`), as if the car had just driven up against it: practice for backing
    /// off and going round. False: no spare obstacle, or the spot is in a junction, off the road or taken.
    /// </summary>
    public bool PlaceWedge(CarsController car, float gap, float side, float yawDegrees)
    {
        BuildPool();
        int k = -1;
        int first = pool.Count > 0 ? Random.Range(0, pool.Count) : 0;
        for (int i = 0; i < pool.Count && k < 0; i++)
            if (!pool[(first + i) % pool.Count].gameObject.activeSelf)
                k = (first + i) % pool.Count;
        if (k < 0)
            return false;
        Vector3 forward = Flat(car.transform.forward).normalized;
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        StaticObstacle obstacle = pool[k];
        Vector3 at = car.transform.position + forward * (2.4f + obstacle.halfLength + gap) + right * side;
        if (!RoadNetwork.TryGetRoadInfo(at, out _, out _, out bool inJunction) || inJunction || !IsClear(at, 6f, 2f))
            return false;
        at.y = poolY[k];
        obstacle.transform.SetPositionAndRotation(at, Quaternion.LookRotation(forward, Vector3.up) * Quaternion.Euler(0f, yawDegrees, 0f));
        obstacle.gameObject.SetActive(true);
        return true;
    }

    private int PlaceObstacles(CarsController car, int count)
    {
        RoadRoute route = car.Route;
        IReadOnlyList<Vector3> points = route.Points;
        float start = route.DistanceTravelled + 25f;
        float end = route.Length - 30f;
        var used = new List<float>();
        int placed = 0;
        var order = new List<int>();
        for (int k = 0; k < pool.Count; k++)
            order.Insert(Random.Range(0, order.Count + 1), k);
        foreach (int k in order)
        {
            if (placed >= count)
                break;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                if (end - start < 10f)
                    return placed;
                float along = Random.Range(start, end);
                bool spaced = true;
                foreach (float u in used)
                    spaced &= Mathf.Abs(u - along) > minSpacingMetres;
                if (!spaced)
                    continue;
                int i = Mathf.Clamp(Mathf.RoundToInt(along / Mathf.Max(0.01f, route.Length) * (points.Count - 1)), 1, points.Count - 2);
                Vector3 lane = points[i];
                Vector3 forward = Flat(points[i + 1] - points[i - 1]).normalized;
                if (forward.sqrMagnitude < 0.5f || (!heldOutOnly && InHeldOutArea(lane)) || !IsClear(lane, 9f, 6f))
                    continue;
                if (!RoadNetwork.TryGetRoadInfo(lane, out float fromCentre, out float halfWidth, out bool inJunction) || inJunction)
                    continue;
                StaticObstacle obstacle = pool[k];
                if (!TryLateral(car.keepLeft, forward, fromCentre, halfWidth, obstacle.halfWidth, out float lateral, out bool farSide))
                    continue;
                Vector3 kerbward = car.keepLeft ? -Vector3.Cross(Vector3.up, forward) : Vector3.Cross(Vector3.up, forward);
                Vector3 at = lane + kerbward * lateral;
                at.y = poolY[k];
                obstacle.transform.SetPositionAndRotation(at, Quaternion.LookRotation(farSide ? -forward : forward, Vector3.up));
                obstacle.gameObject.SetActive(true);
                used.Add(along);
                placed++;
                break;
            }
        }
        return placed;
    }

    /// <summary>
    /// How far towards our kerb (negative: towards the centre and beyond) to put an obstacle whose centre
    /// would otherwise sit at the lane centre: against the kerb, half in the lane, blocking it, or on the far kerb.
    /// </summary>
    private static bool TryLateral(bool keepLeft, Vector3 forward, float laneFromCentre, float halfWidth, float obstacleHalfWidth,
        out float lateral, out bool farSide)
    {
        farSide = false;
        float toKerb = halfWidth - laneFromCentre;   // lane centre to our kerb
        if (toKerb < 0.5f)
        {
            lateral = 0f;
            return false;
        }
        float kerbside = toKerb - obstacleHalfWidth - 0.3f;
        float r = Random.value;
        if (r < 0.4f)
            lateral = kerbside;                                   // tucked against the kerb
        else if (r < 0.7f)
            lateral = Mathf.Max(0f, kerbside * 0.4f);             // half in the lane
        else if (r < 0.88f)
            lateral = 0f;                                         // blocking the lane (broken down)
        else
        {
            lateral = -(laneFromCentre + halfWidth - obstacleHalfWidth - 0.3f);   // parked on the far kerb
            farSide = true;
        }
        return true;
    }

    private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
}
