using System.Collections.Generic;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;
using UnityEngine;

/// <summary>
/// Reinforcement-learning driver trained with PPO (RL/ppo_train.py, or mlagents-learn with
/// Training/car_ppo.yaml). It only controls the car in DriveMode.RL (the UI's RL button, or
/// automatically while a trainer is connected), and it only resets/teleports the car while
/// training.
///
/// Observations (43, must match Behavior Parameters > Vector Observation > Space Size):
///   motion 3, route 9, road 2, situation 10 (leader gap/closing speed/kind, junction stop,
///   speed limit, emergency vehicle), obstacle rays 7, road edges 3 (room to the kerb and to the
///   centre line, road width ahead), neighbouring lanes 6 (gap, closing speed, clear alongside
///   for the lane on each side), leader placement 2 (its sideways offset and half-width), and the
///   current sideways-offset command 1.
/// Actions (2 continuous). Tactical (CarsController.rlTactical, the default): sideways offset from
/// the lane [-1, 1] x about one lane, and speed [-1, 1] (0..1 = 0..cruise, -0.6..0 = stop, below
/// -0.6 = creep backwards); the route follower and a speed controller execute them. Direct:
/// steering [-1, 1] and acceleration [-1, 1] (negative brakes; firm negative when stopped reverses).
/// </summary>
[RequireComponent(typeof(CarsController))]
[RequireComponent(typeof(Unity.MLAgents.Policies.BehaviorParameters))]
[RequireComponent(typeof(DecisionRequester))]
public class CarRLAgent : Agent
{
    public const int ObservationCount = 43;
    private const float CarHalfWidth = 0.95f;
    public const int ActionCount = 2;

    /// <summary>What the policy saw and did last (for the drive check log).</summary>
    public string DebugLine { get; private set; } = "";

    [Header("Task")]
    [Tooltip("Ordered route checkpoints; the last one is the destination. Shared with the heuristic and LLM drivers.")]
    public Transform[] waypoints;
    [Min(5f)] public float sensorRange = 35f;
    [Min(1f)] public float cruiseKph = 40f;
    [Tooltip("Physics steps per training episode (50 per second).")]
    [Min(100)] public int episodeStepLimit = 6000;
    [Tooltip("Training: start each episode at a random clear point along the route (else at the start).")]
    public bool randomStarts = true;
    [Tooltip("Training: share of episodes that start 15-40 m before a parked or broken-down vehicle (overtaking practice).")]
    [Range(0f, 1f)] public float obstacleStartShare = 0.3f;
    [Tooltip("Training: after a light collision (under 3 m/s, with a vehicle or parked obstacle) the episode goes on, so the policy learns to back off and get going again. The third one ends it.")]
    public bool recoverAfterLightCollisions = false;
    [Tooltip("Training: share of episodes that start with an obstacle right at the car's nose (practice for backing off and going round).")]
    [Range(0f, 1f)] public float wedgedStartShare = 0f;
    [Tooltip("Training: vary each episode with RLScenarioRandomizer (random routes between junctions, random parked obstacles; Residential St held out).")]
    public bool useScenarioRandomizer = true;
    private RLScenarioRandomizer scenarios;

    [Header("Scenario seed (Play mode)")]
    [Tooltip("Seed of the scenario to load in Play mode: the route, the start point and the placed obstacles, exactly as the validation episode with this seed. Validation episodes use first seed + episode number (the 'seed' column of their results).")]
    public int scenarioSeed = 7000000;
    [Tooltip("Load the seed as a held-out scenario (routes through Residential St) instead of the seen-streets mix.")]
    public bool scenarioHeldOut = false;
    [Tooltip("Also start the traffic the way the validation drive with this seed does: where every vehicle is, the signals, the pedestrians and everyone's random choices (SeededDrive).")]
    public bool seedTraffic = false;
    /// <summary>What the last LoadScenario call set up, for the panel.</summary>
    public string LastScenario { get; private set; } = "";
    private bool seededSetup;   // LoadScenario: choose the start as validation does (moving traffic doesn't block it)

    [ContextMenu("Load scenario seed")]
    private void LoadScenarioFromInspector() => LoadScenario(scenarioSeed, scenarioHeldOut);

    /// <summary>
    /// Play mode: sets up the scenario of this seed (route, start, placed obstacles) the way a validation
    /// episode with the same seed and set does, then moves any traffic out of the way. False outside Play mode.
    /// </summary>
    public bool LoadScenario(int seed, bool heldOut)
    {
        if (!Application.isPlaying)
        {
            Debug.LogWarning("CarRLAgent: scenarios can only be loaded in Play mode.");
            return false;
        }
        if (car == null) car = GetComponent<CarsController>();
        if (body == null) body = GetComponent<Rigidbody>();
        if (scenarios == null && !TryGetComponent(out scenarios))
            scenarios = gameObject.AddComponent<RLScenarioRandomizer>();
        scenarios.heldOutOnly = heldOut;
        scenarios.deterministic = true;
        int inTheWay;
        seededSetup = true;
        try { inTheWay = seedTraffic ? StartSeededDrive(seed) : SetUpAmongTraffic(seed); }
        finally { seededSetup = false; }
        scenarioSeed = seed;
        scenarioHeldOut = heldOut;
        LastScenario = $"seed {seed} ({(heldOut ? "held-out" : "seen")}): {scenarios.LastEpisode}" +
            (inTheWay > 0 ? $", {inTheWay} vehicle(s) could not be moved clear" : "");
        Debug.Log("CarRLAgent: loaded scenario " + LastScenario);
        return true;
    }

    private static readonly float[] RayAngles = { -90f, -45f, -20f, 0f, 20f, 45f, 90f };
    private CarsController car;
    private Rigidbody body;
    private int collisionCountAtLastAction;
    private float previousTravelled;
    private float previousSteer, previousAccel;
    private float stuckSeconds, parkedWaitSeconds;
    private int stepsInEpisode;
    private string debugLeader = "", debugLanes = "";
    private List<float> obstacleStartDistances;   // route distances 15-40 m before parked obstacles
    private TrafficActor obstacleBeingPassed;      // parked vehicle/stall close ahead that we should get round
    private Vector3 episodeStartPosition;
    private Quaternion episodeStartRotation;
    private List<Vector3> startRoute;          // the full route from the start, cached once
    private List<float> startRouteDistance;

    private bool Training => Academy.IsInitialized && Academy.Instance.IsCommunicatorOn;

    public override void Initialize()
    {
        car = GetComponent<CarsController>();
        body = GetComponent<Rigidbody>();
        episodeStartPosition = transform.position;
        episodeStartRotation = transform.rotation;

        // Episodes (and their resets) only exist while training.
        MaxStep = Training ? episodeStepLimit : 0;
        ReadValidationArgs();
        // Validation of the whole system keeps the overtaking rule and safety shield on, as in the game.
        car.RLTrainingActive = Training && !(Validating && (valSystem || valDriver != null));
        // The recovery script is for the game: never while training, and in validation only when asked for.
        if (Training)
            car.rlWedgeRecovery = Validating && valRecover;
        if (Training)
        {
            // Validation of the other drivers on the same seeded scenarios: the agent only scores.
            car.SetDriveMode(valDriver == "autopilot" ? DriveMode.Heuristic : valDriver == "llm" ? DriveMode.LLM : DriveMode.RL);
            // No detection server or LLM while training: don't send frames to nobody.
            foreach (CameraCapture capture in FindObjectsByType<CameraCapture>(FindObjectsSortMode.None))
                capture.enabled = false;
            foreach (DetectionClient client in FindObjectsByType<DetectionClient>(FindObjectsSortMode.None))
                client.enabled = false;
        }
        if (Training && SeededDrives)
        {
            // The Decision Requester counts from when the simulator started, so the policy's first decision came
            // 1 to 5 steps into a drive. RequestSeededDecision takes over and counts from the start of the drive.
            DecisionRequester requester = GetComponent<DecisionRequester>();
            decisionPeriod = Mathf.Max(1, requester.DecisionPeriod);
            requester.DecisionStep = requester.DecisionPeriod;   // a remainder that never comes up
            requester.TakeActionsBetweenDecisions = false;
            Academy.Instance.AgentPreStep += RequestSeededDecision;
        }
    }

    private int decisionPeriod = 5;

    /// <summary>Seeded drives: a decision at steps 1, 6, 11... of every drive, the last action repeated in between.</summary>
    private void RequestSeededDecision(int academyStep)
    {
        int step = SimClock.Steps;
        if (step < 1 && !valOutOfSeeds)
            return;   // the step in which the drive is set up
        if (valOutOfSeeds || (step - 1) % decisionPeriod == 0)
            RequestDecision();   // (with no drive left too: Python waits for the next one before it can say stop)
        else
            RequestAction();
    }

    protected override void OnDisable()
    {
        base.OnDisable();
        if (Academy.IsInitialized)
            Academy.Instance.AgentPreStep -= RequestSeededDecision;
        if (car != null && car.RLDrivingEnabled)
            car.SetDriveMode(DriveMode.Manual);
    }

    public override void OnEpisodeBegin()
    {
        collisionCountAtLastAction = car.CollisionCount;
        stuckSeconds = parkedWaitSeconds = 0f;
        stepsInEpisode = 0;
        struckAtStep = -1;
        struckCount = 0;
        struckBy = "";
        lightCollisions = 0;
        lightHit = null;
        lightHitStep = -9999;
        recoverDeadlineStep = -1;
        obstacleBeingPassed = null;
        previousSteer = previousAccel = 0f;
        if (!Training)
            return;   // never teleport the car outside training
        if (Validating)
        {
            MaxStep = 0;   // validation applies its own time limit so the ending is recorded
            // A player's first drive is set up twice (ML-Agents resets once more when Python connects): one seed per
            // drive, not per set-up.
            if (valSeedOfEpisode != valEpisode)
            {
                valSeedOfEpisode = valEpisode;
                valOutOfSeeds = !NextSeed(out valDriveSeed);
            }
            if (valOutOfSeeds)
                return;   // the other players are driving the last ones
            // The scenario (route, start, obstacles) and the traffic come from this episode's seed, so every
            // driver is validated on the same list and no drive inherits anything from the one before.
            if (scenarios == null && useScenarioRandomizer && !TryGetComponent(out scenarios))
                scenarios = gameObject.AddComponent<RLScenarioRandomizer>();
            if (scenarios != null)
            {
                scenarios.heldOutOnly = valSet == "heldout";
                scenarios.deterministic = true;
            }
            valTrafficLeft = valCarryOver ? SetUpAmongTraffic(valDriveSeed) : StartSeededDrive(valDriveSeed);
            valTrafficStart = (valCarryOver ? "carried-" : "fresh-") + SeededDrive.Fingerprint();
            collisionCountAtLastAction = car.CollisionCount;
            LogTraffic();
            jams = new JamMeter(valFolder, valDriveSeed);
            nearMisses = new NearMissMeter(valFolder, valDriveSeed, car);
            valCollisions = valStruck = valPasses = 0;
            valHits = "";
            valStatusSeconds.Clear();
            valFarSide = "";
            valLastHit = null;
            valLastHitStep = -9999;
            valStillSeconds = 0f;
            valStartMetres = car.Route != null ? Mathf.Max(0f, car.Route.Length - car.Route.DistanceTravelled) : 0f;
            valLimitSteps = Mathf.Max(episodeStepLimit / 2, Mathf.RoundToInt((40f + valStartMetres / 3f) / Time.fixedDeltaTime));
            valHandoversAtStart = car.RLOvertakeHandovers;
            valRecoveriesAtStart = car.RLRecoveries;
            return;
        }
        SetUpScenarioEpisode();
        if (Random.value < wedgedStartShare && SetUpWedge())
            CountStat("wedged_start");
        // Time allowed grows with the route: 40 s plus the distance at 3 m/s (11 km/h), so a timeout
        // means the car was too slow, not that the route was too long.
        float metres = car.Route != null ? Mathf.Max(0f, car.Route.Length - car.Route.DistanceTravelled) : 0f;
        MaxStep = Mathf.Max(episodeStepLimit / 2, Mathf.RoundToInt((40f + metres / 3f) / Time.fixedDeltaTime));
    }

    /// <summary>
    /// Starts the drive of this seed from scratch (SeededDrive): the car and the traffic forget whatever came
    /// before, and the seed decides the scenario as well as the traffic, the same for every driver. Returns how many
    /// vehicles found no free place.
    /// </summary>
    private int StartSeededDrive(int seed)
    {
        SeededDrive.Begin();
        Random.InitState(seed);
        SetUpScenarioEpisode();
        var keepClear = new List<Vector3> { transform.position };
        if (scenarios != null)
            foreach (StaticObstacle obstacle in scenarios.Obstacles)
                if (obstacle.gameObject.activeSelf)
                    keepClear.Add(obstacle.transform.position);
        int left = SeededDrive.PlaceTraffic(seed, keepClear);
        car.BeginSeededDrive();
        return left;
    }

    /// <summary>
    /// Sets up the scenario of this seed in traffic that just carries on from before, moving vehicles off the
    /// start and the obstacles (the scenario was chosen without looking at them). All results up to December 2026 were
    /// made this way ("-rlValCarryOver"). Returns how many vehicles could not be moved.
    /// </summary>
    private int SetUpAmongTraffic(int seed)
    {
        Random.State saved = Random.state;
        Random.InitState(seed);
        SetUpScenarioEpisode();
        Random.state = saved;
        return scenarios != null ? scenarios.ClearTraffic(transform.position) : 0;
    }

    /// <summary>
    /// Puts the car at the start of a training scenario: a random route with random obstacles, or a random
    /// point on the A-to-B route. Used by training episodes and by RLDemoRecorder (so the expert's
    /// demonstrations cover the same scenarios).
    /// </summary>
    public void SetUpScenarioEpisode()
    {
        // Varied scenarios (random routes and obstacles), unless switched off by removing the component.
        if (scenarios == null && useScenarioRandomizer && !TryGetComponent(out scenarios))
            scenarios = gameObject.AddComponent<RLScenarioRandomizer>();
        bool randomRoute = scenarios != null && scenarios.PrepareEpisode(car, body);
        if (!randomRoute && (!randomStarts || !RespawnAtRandomPoint()))
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
            transform.SetPositionAndRotation(episodeStartPosition, episodeStartRotation);
            Physics.SyncTransforms();
            car.SetAgentControls(0f, 0f, 1f);
            car.RestartRoute();
            car.RefreshRoadGeometry();
        }
        if (scenarios != null)
            scenarios.PlaceObstacles(car);
        previousTravelled = car.Route != null ? car.Route.DistanceTravelled : 0f;
        episodeStartedAt = transform.position;
        nearestWalkerAtStart = 999f;
        foreach (TrafficActor actor in TrafficWorld.Actors)
            if (actor.transform != null && actor.owner is StreetWalker)
                nearestWalkerAtStart = Mathf.Min(nearestWalkerAtStart, Vector3.Distance(actor.Position, transform.position));
    }

    /// <summary>
    /// Puts an obstacle right at the car's nose (0.4-1.5 m ahead, up to 1 m to either side, turned up to
    /// 15 degrees), the position a light collision leaves the car in. Used by a share of training episodes
    /// and by RLDemoRecorder's recovery demonstrations. Call after SetUpScenarioEpisode.
    /// </summary>
    public bool SetUpWedge()
    {
        return scenarios != null &&
            scenarios.PlaceWedge(car, Random.Range(0.4f, 1.5f), Random.Range(-1f, 1f), Random.Range(-15f, 15f));
    }

    /// <summary>Moves the car to a random clear point on the route, stopped, heading to B.</summary>
    public bool RespawnAtRandomPoint()
    {
        CacheStartRoute();
        if (startRoute == null || !TryPickStart(out Vector3 position, out Quaternion rotation))
            return false;
        body.linearVelocity = Vector3.zero;
        body.angularVelocity = Vector3.zero;
        transform.SetPositionAndRotation(position, rotation);
        Physics.SyncTransforms();
        car.SetAgentControls(0f, 0f, 1f);
        car.RestartRouteFrom(waypoints != null ? waypoints.Length - 1 : 0);
        car.RefreshRoadGeometry();
        previousTravelled = car.Route != null ? car.Route.DistanceTravelled : 0f;
        return true;
    }

    /// <summary>The route from the original start, used to pick training start points.</summary>
    private void CacheStartRoute()
    {
        if (startRoute != null)
            return;
        // Plan A-to-B afresh: the car's current route may be a random training route left over from the
        // last episode (RLScenarioRandomizer), and starts picked along that would face away from B.
        RoadRoute aToB = null;
        if (waypoints != null && waypoints.Length >= 2 && waypoints[0] != null && RoadNetwork.System != null)
        {
            var goals = new List<Vector3>();
            for (int i = 1; i < waypoints.Length; i++)
                if (waypoints[i] != null)
                    goals.Add(waypoints[i].position);
            aToB = RoadRoute.Plan(waypoints[0].position, goals, RoadNetwork.RoadHalfWidth * car.laneCentreFraction, car.keepLeft);
        }
        if (aToB == null && scenarios == null)
            aToB = car.Route;
        if (aToB == null || aToB.PointCount < 2)
            return;
        startRoute = new List<Vector3>(aToB.Points);
        startRouteDistance = new List<float> { 0f };
        for (int i = 1; i < startRoute.Count; i++)
            startRouteDistance.Add(startRouteDistance[i - 1] + Vector3.Distance(startRoute[i - 1], startRoute[i]));

        // Parked/broken-down vehicles and stalls that sit on (or at the edge of) the route.
        obstacleStartDistances = new List<float>();
        foreach (TrafficActor actor in TrafficWorld.Actors)
        {
            if (actor.transform == null || !(actor.owner is StaticObstacle))
                continue;
            int nearest = -1;
            float best = 4.5f;
            for (int i = 0; i < startRoute.Count; i++)
            {
                float d = Vector3.Distance(Flat(startRoute[i]), Flat(actor.Position));
                if (d < best)
                {
                    best = d;
                    nearest = i;
                }
            }
            if (nearest >= 0 && startRouteDistance[nearest] > 45f)
                obstacleStartDistances.Add(startRouteDistance[nearest]);
        }
    }

    private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

    /// <summary>A random point on the route, at least 150 m before the end, with nobody within 10 m.</summary>
    private bool TryPickStart(out Vector3 position, out Quaternion rotation)
    {
        position = default;
        rotation = default;
        float usable = startRouteDistance[startRouteDistance.Count - 1] - 150f;
        if (usable <= 0f)
            return false;
        for (int attempt = 0; attempt < 20; attempt++)
        {
            float target = Random.Range(0f, usable);
            // Curriculum: some episodes start just before a parked obstacle to practise going round it.
            if (obstacleStartDistances != null && obstacleStartDistances.Count > 0 && attempt < 10 && Random.value < obstacleStartShare)
                target = Mathf.Clamp(obstacleStartDistances[Random.Range(0, obstacleStartDistances.Count)] - Random.Range(15f, 40f), 0f, usable);
            int i = startRouteDistance.BinarySearch(target);
            if (i < 0)
                i = Mathf.Clamp(~i, 1, startRoute.Count - 1);
            Vector3 tangent = startRoute[Mathf.Min(i + 1, startRoute.Count - 1)] - startRoute[Mathf.Max(i - 1, 0)];
            tangent.y = 0f;
            if (tangent.sqrMagnitude < 0.01f)
                continue;
            Vector3 candidate = startRoute[i] + Vector3.up * 0.3f;
            bool clear = true;
            foreach (TrafficActor actor in TrafficWorld.Actors)
                if (actor.owner != (object)car && actor.transform != null && (!(Validating || seededSetup) || actor.owner is StaticObstacle) &&
                    Vector3.Distance(actor.Position, candidate) < 10f)
                {
                    clear = false;
                    break;
                }
            foreach (JunctionControl junction in TrafficWorld.Junctions)
                clear &= !junction.Contains(candidate, 4f);
            if (!clear)
                continue;
            position = candidate;
            rotation = Quaternion.LookRotation(tangent.normalized, Vector3.up);
            return true;
        }
        return false;
    }

    public override void CollectObservations(VectorSensor sensor)
    {
        // Motion (3). The previous action is deliberately not observed: with it, behaviour cloning
        // learns to copy its last action (the "copycat" problem) instead of reading the road.
        Vector3 localVelocity = transform.InverseTransformDirection(body.linearVelocity);
        sensor.AddObservation(Mathf.Clamp(localVelocity.z / 20f, -1f, 2f));
        sensor.AddObservation(Mathf.Clamp(localVelocity.x / 5f, -2f, 2f));
        sensor.AddObservation(Mathf.Clamp(transform.InverseTransformDirection(body.angularVelocity).y / 2f, -2f, 2f));

        // Route (9)
        RoadRoute route = car.Route;
        if (route == null)
        {
            for (int i = 0; i < 9; i++)
                sensor.AddObservation(0f);
        }
        else
        {
            float routeLaneWidth = Mathf.Max(1f, RoadNetwork.LaneWidth);
            float headingError = Vector3.SignedAngle(Vector3.ProjectOnPlane(transform.forward, Vector3.up), route.TangentAtProgress, Vector3.up);
            sensor.AddObservation(1f);
            sensor.AddObservation(Mathf.Clamp(route.LateralError(transform.position) / routeLaneWidth, -3f, 3f));
            sensor.AddObservation(Mathf.Sin(headingError * Mathf.Deg2Rad));
            sensor.AddObservation(Mathf.Cos(headingError * Mathf.Deg2Rad));
            sensor.AddObservation(BearingTo(route.LookaheadPoint(6f)));
            sensor.AddObservation(BearingTo(route.LookaheadPoint(12f)));
            sensor.AddObservation(BearingTo(route.LookaheadPoint(24f)));
            sensor.AddObservation(Mathf.Clamp01(route.TurnAngleAhead(25f) / 90f));
            sensor.AddObservation(Mathf.Clamp01(route.RemainingDistance / 200f));
        }

        // Road (2)
        sensor.AddObservation(car.HasRoadGeometry
            ? Mathf.Clamp(car.DistanceFromRoadCentre / Mathf.Max(1f, RoadNetwork.RoadHalfWidth), 0f, 2f)
            : 0f);
        sensor.AddObservation(car.InsideIntersection ? 1f : 0f);

        // Situation (10): what the car perceives ahead and around.
        float limit = car.AwarenessSpeedLimitKph;
        sensor.AddObservation(float.IsInfinity(limit) ? 1f : Mathf.Clamp01(limit / 50f));
        PerceiveAhead(out float gap, out TrafficActor leader);
        bool hasLeader = leader != null && !float.IsInfinity(gap);
        float speed = Mathf.Max(0f, localVelocity.z);
        sensor.AddObservation(hasLeader ? 1f : 0f);
        sensor.AddObservation(hasLeader ? Mathf.Clamp01(gap / 45f) : 1f);
        float leaderSpeed = hasLeader ? Mathf.Max(0f, Vector3.Dot(leader.velocity, Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized)) : 0f;
        sensor.AddObservation(hasLeader ? Mathf.Clamp((speed - leaderSpeed) / 15f, -1f, 1f) : 0f);
        sensor.AddObservation(hasLeader && leader.IsVehicle ? 1f : 0f);
        sensor.AddObservation(hasLeader && (leader.kind == ActorKind.Pedestrian || leader.kind == ActorKind.Animal) ? 1f : 0f);
        sensor.AddObservation(hasLeader && (leader.kind == ActorKind.Static || leader.owner is StaticObstacle) ? 1f : 0f);
        float junctionGap = car.AwarenessJunctionGap;
        sensor.AddObservation(float.IsInfinity(junctionGap) ? 0f : 1f);
        sensor.AddObservation(float.IsInfinity(junctionGap) ? 1f : Mathf.Clamp01(junctionGap / 40f));
        sensor.AddObservation(car.EmergencyBehind ? 1f : 0f);

        // Obstacle rays (7)
        Vector3 origin = transform.position + Vector3.up * 0.8f;
        foreach (float angle in RayAngles)
            sensor.AddObservation(RayDistance(origin, Quaternion.AngleAxis(angle, Vector3.up) * transform.forward) / sensorRange);

        // Road edges (3): the rays pass over the 20 cm kerbs, so say where the road ends.
        RoadSides(out float toKerb, out float toCentre, out float halfAhead, out float laneWidth);
        sensor.AddObservation(Mathf.Clamp(toKerb / 4f, -1f, 2f));
        sensor.AddObservation(Mathf.Clamp(toCentre / 4f, -1f, 2f));
        sensor.AddObservation(Mathf.Clamp01(halfAhead / 8f));

        // Neighbouring lanes (6): is there room to pull out round something?
        Vector3 forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
        Vector3 here = transform.position;
        debugLeader = "";
        debugLanes = $"kerb {toKerb:F1} centre {toCentre:F1}";
        float kerbSide = car.keepLeft ? -1f : 1f;
        foreach (float side in new[] { -1f, 1f })
        {
            float offset = side * laneWidth;
            TrafficWorld.FindLeader(here, forward, offset, CarHalfWidth + 0.3f, 45f, 2.4f, car, out float sideGap, out TrafficActor sideLeader, 1.5f, true);
            bool clearBeside = TrafficWorld.CorridorClear(here, forward, offset, CarHalfWidth + 0.3f, 8f, 4f, car, 1.5f);
            // On the kerb side there may be no lane at all (pavement, parked cars): not a way round.
            if (side == kerbSide && toKerb < laneWidth - 0.5f)
            {
                sideGap = 0f;
                sideLeader = null;
                clearBeside = false;
            }
            debugLanes += $" | {(side < 0 ? "L" : "R")} gap {(float.IsInfinity(sideGap) ? 99f : sideGap):F0} {(clearBeside ? "clear" : "busy")}";
            float sideClosing = sideLeader != null ? speed - Vector3.Dot(sideLeader.velocity, forward) : 0f;
            sensor.AddObservation(float.IsInfinity(sideGap) ? 1f : Mathf.Clamp01(sideGap / 45f));
            sensor.AddObservation(Mathf.Clamp(sideClosing / 15f, -1f, 2f));
            sensor.AddObservation(clearBeside ? 1f : 0f);
        }

        // Leader placement (2): how far to the side it sits, and how wide it is.
        if (hasLeader)
        {
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            sensor.AddObservation(Mathf.Clamp(Vector3.Dot(leader.Position - here, right) / 3f, -2f, 2f));
            sensor.AddObservation(Mathf.Clamp01(leader.halfWidth / 2f));
            debugLeader = $"leader {leader.kind} gap {gap:F1} side {Vector3.Dot(leader.Position - here, right):+0.0;-0.0}";
        }
        else
        {
            sensor.AddObservation(0f);
            sensor.AddObservation(0f);
        }

        // Current sideways-offset command (tactical mode), so the policy knows its own plan.
        sensor.AddObservation(Mathf.Clamp(car.EgoLateralTarget / Mathf.Max(1f, car.TacticalMaxOffset), -1f, 1f));
    }

    /// <summary>
    /// The road user straight ahead of the car's nose (with people/animals and cut-ins predicted
    /// 1.5 s ahead). The agent does its own search so its inputs are the same whether the policy
    /// or the autopilot (recording demonstrations, with its own planned path) is driving.
    /// </summary>
    private void PerceiveAhead(out float gap, out TrafficActor leader)
    {
        Vector3 forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
        TrafficWorld.FindLeader(transform.position, forward, 0f, CarHalfWidth + 0.35f, 45f, 2.4f, car,
            out gap, out leader, 1.5f, true);
    }

    /// <summary>
    /// Room (m) from the car's sides to the kerb and to the road centre line (negative = over it),
    /// the road half-width 15 m ahead, and the lane width, from the road network around the route.
    /// </summary>
    private void RoadSides(out float toKerb, out float toCentre, out float halfAhead, out float laneWidth)
    {
        toKerb = toCentre = 2f;
        halfAhead = RoadNetwork.RoadHalfWidth;
        laneWidth = RoadNetwork.LaneWidth;
        RoadRoute route = car.Route;
        if (route == null)
            return;
        if (RoadNetwork.TryGetRoadInfo(route.LookaheadPoint(0f), out float laneFromCentre, out float half, out bool inJunction) && !inJunction)
        {
            float lateral = route.LateralError(transform.position);   // + = right of the lane centre
            float towardsCentre = car.keepLeft ? 1f : -1f;
            toCentre = laneFromCentre - towardsCentre * lateral - CarHalfWidth;
            toKerb = half - laneFromCentre + towardsCentre * lateral - CarHalfWidth;
            laneWidth = half < 5.5f ? 2f * laneFromCentre : RoadNetwork.LaneWidth;
        }
        if (RoadNetwork.TryGetRoadInfo(route.LookaheadPoint(15f), out _, out float ahead, out _))
            halfAhead = ahead;
    }

    private float BearingTo(Vector3 point)
    {
        Vector3 local = transform.InverseTransformPoint(point);
        return Mathf.Atan2(local.x, local.z) / Mathf.PI;
    }

    public override void OnActionReceived(ActionBuffers actions)
    {
        if (valOutOfSeeds || (SeededDrives && SimClock.Steps == 0))
            return;   // nothing left to drive; or asked for before this drive was set up
        if (!car.RLDrivingEnabled)
        {
            // Another mode owns the car; in validation of that driver, keep scoring the episode.
            if (Training && Validating && valDriver != null)
                AddStepReward(0f, 0f);
            collisionCountAtLastAction = car.CollisionCount;
            return;
        }

        var continuous = actions.ContinuousActions;
        float steering = Mathf.Clamp(continuous[0], -1f, 1f);
        float accel = Mathf.Clamp(continuous[1], -1f, 1f);
        if (car.rlTactical)
        {
            car.SetAgentTactical(steering, accel);
        }
        else
        {
            // Brake while rolling forward; when (nearly) stopped, a firm negative input reverses.
            bool reverse = accel < -0.5f && car.SignedSpeedKph < 1f;
            if (reverse)
                car.SetAgentControls(steering, 0.9f * accel, 0f);
            else
                car.SetAgentControls(steering, Mathf.Max(0f, accel), Mathf.Max(0f, -accel));
        }
        DebugLine = $"steer {steering:+0.00;-0.00} accel {accel:+0.00;-0.00} | {debugLeader} | {debugLanes}";

        if (Training)
            AddStepReward(steering, accel);
        previousSteer = steering;
        previousAccel = accel;
    }

    /// <summary>
    /// Reward shaping: drive along the route at a safe speed, in lane, smoothly; big penalties for
    /// collisions and leaving the road. "Safe speed" is the lowest of the situation's speed limit,
    /// the cruise speed and what still lets us stop for the leader or a junction (v = sqrt(2 a d)).
    /// Called on every physics step (the Decision Requester repeats the last action between
    /// decisions), so timers advance by fixedDeltaTime and terminations wait for a short grace
    /// period after a respawn.
    /// </summary>
    private void AddStepReward(float steering, float accel)
    {
        stepsInEpisode++;
        bool settled = stepsInEpisode > 10;
        if (Validating)
        {
            valStillSeconds = car.CurrentSpeed < 1f ? valStillSeconds + Time.fixedDeltaTime : 0f;
            // Where the time went: seconds per status line while crawling (numbers and names taken out).
            if (valFarSide.Length == 0 && car.Route != null && Mathf.Abs(car.Route.LateralError(transform.position)) > 3.5f)
                valFarSide = $"{stepsInEpisode * Time.fixedDeltaTime:F0}s {car.SelfDrivingStatus}";
            if (car.CurrentSpeed < 5f)
            {
                string key = System.Text.RegularExpressions.Regex.Replace(car.SelfDrivingStatus ?? "", @"\[[^\]]*\]", "[]");
                key = System.Text.RegularExpressions.Regex.Replace(key, @"[-+]?\d+(\.\d+)?", "#");
                valStatusSeconds[key] = (valStatusSeconds.TryGetValue(key, out float t) ? t : 0f) + Time.fixedDeltaTime;
            }
            TraceStep(steering, accel);
            if (stepsInEpisode % Mathf.RoundToInt(5f / Time.fixedDeltaTime) == 0)
                LogTraffic();
            if (stepsInEpisode % Mathf.RoundToInt(JamMeter.Interval / Time.fixedDeltaTime) == 0)
                jams.Sample(stepsInEpisode * Time.fixedDeltaTime);
            nearMisses.Step(stepsInEpisode * Time.fixedDeltaTime);
            if (stepsInEpisode >= valLimitSteps)
            {
                EndWith("timeout");
                return;
            }
        }
        // Rate-type shaping terms are written per 0.1 s (one decision); this runs every physics
        // step, so scale them. Progress (metres) and one-off bonuses/penalties are not scaled.
        float k = Time.fixedDeltaTime / 0.1f;
        AddReward(-0.001f * k);
        RoadRoute route = car.Route;
        float v = car.CurrentSpeed / 3.6f;

        if (route != null)
        {
            float travelled = route.DistanceTravelled;
            AddReward(Mathf.Clamp(travelled - previousTravelled, -2f, 2f) * 0.05f);
            previousTravelled = travelled;

            // Lane keeping. Leaving the lane is fine while getting round something in it; otherwise
            // small errors cost a little and cutting a corner (> 0.6 m off the lane) a lot more.
            UpdateObstacleBeingPassed();
            float laneError = Mathf.Min(Mathf.Abs(route.LateralError(transform.position)), 4f);
            if (obstacleBeingPassed == null)
            {
                float turn = Mathf.Clamp01(route.TurnAngleAhead(15f) / 45f);
                AddReward(k * (-0.004f * laneError - (0.03f + 0.03f * turn) * Mathf.Max(0f, laneError - 0.6f)));
            }
            float headingError = Vector3.Angle(Vector3.ProjectOnPlane(transform.forward, Vector3.up), route.TangentAtProgress);
            AddReward(-0.01f * k * (1f - Mathf.Cos(headingError * Mathf.Deg2Rad)));

            // Road edges: brushing the kerb, or crossing the centre line into oncoming traffic
            // when not getting round something.
            RoadSides(out float toKerb, out float toCentre, out _, out _);
            if (!car.InsideIntersection)
            {
                if (toKerb < 0.3f)
                    AddReward(-0.02f * k * Mathf.Clamp(0.3f - toKerb, 0f, 2f));
                if (toCentre < -0.5f && obstacleBeingPassed == null)
                    AddReward(-0.01f * k);
            }

            if (car.RouteComplete)
            {
                AddReward(5f);
                EndWith("reached_B");
                return;
            }
        }

        PerceiveAhead(out float aheadGap, out TrafficActor ahead);
        float aheadSpeed = ahead != null ? Mathf.Max(0f, Vector3.Dot(ahead.velocity, Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized)) : 0f;
        float limit = Mathf.Min(cruiseKph, float.IsInfinity(car.AwarenessSpeedLimitKph) ? cruiseKph : car.AwarenessSpeedLimitKph) / 3.6f;
        float stopDistance = Mathf.Min(aheadGap, car.AwarenessJunctionGap) - 2.5f;
        float safeSpeed = Mathf.Min(limit, float.IsInfinity(stopDistance) ? limit : Mathf.Sqrt(2f * 3f * Mathf.Max(0f, stopDistance)) + aheadSpeed * 0.5f);
        if (v > safeSpeed + 0.5f)
            AddReward(-0.05f * k * Mathf.Min((v - safeSpeed) / 3f, 3f));

        // Comfort: no jerky steering or pedal flapping.
        AddReward(-0.005f * Mathf.Abs(steering - previousSteer) - 0.002f * Mathf.Abs(accel - previousAccel));

        if (!car.IsOnRoad && settled)
        {
            AddReward(-0.02f * k);
            if (car.HasRoadGeometry && car.DistanceFromRoadCentre > RoadNetwork.RoadHalfWidth + 4f)
            {
                AddReward(-2f);
                LogOffRoad(steering, accel);
                EndWith("off_road");
                return;
            }
        }

        if (car.CollisionCount > collisionCountAtLastAction && settled)
        {
            string hitReason = CollisionReason(v);
            // A moving road user (walker, animal, vehicle) touching the car while it stands still is not the
            // policy's doing: no penalty and the episode goes on, so stopping near people stays safe.
            bool struckWhileStopped = speedLastStep < 0.5f && v < 0.5f &&
                (hitReason == "hit_pedestrian" || hitReason == "hit_animal" || hitReason.StartsWith("hit_vehicle"));
            LogCollision(struckWhileStopped ? "struck_while_stopped:" + hitReason : hitReason, v);
            if (Validating)
            {
                // Validation: the drive goes on after a collision, as it would in the game. Scraping along
                // the same thing counts once (new contact with it only after 3 s).
                GameObject hit = car.LastCollisionObject;
                if (hit != valLastHit || stepsInEpisode - valLastHitStep > 150)
                {
                    if (struckWhileStopped) valStruck++; else valCollisions++;
                    valHits += (valHits.Length > 0 ? ";" : "") + (struckWhileStopped ? "struck:" : "") + hitReason + "@" + (stepsInEpisode * Time.fixedDeltaTime).ToString("F0");
                }
                valLastHit = hit;
                valLastHitStep = stepsInEpisode;
            }
            else if (!struckWhileStopped)
            {
                // A light bump (slow, into a vehicle or parked obstacle: not a person, animal, kerb or wall) costs the same but the episode goes
                // on: the policy has to learn what to do next (back off, go round), which it never saw
                // while every collision ended the episode. Scraping along the same thing within 3 s is one
                // collision. The third light collision, or not getting going again in 25 s, ends it.
                GameObject hitObject = car.LastCollisionObject;
                bool sameContact = hitObject == lightHit && stepsInEpisode - lightHitStep < 150;
                bool light = recoverAfterLightCollisions && speedLastStep < 3f && v < 3f &&
                    hitReason != "hit_pedestrian" && hitReason != "hit_animal" && hitReason != "hit_scenery";
                lightHit = hitObject;
                lightHitStep = stepsInEpisode;
                if (light && sameContact)
                    AddReward(-0.2f);
                else
                {
                    AddReward(-3f);
                    if (!light || lightCollisions >= 2)
                    {
                        EndWith(hitReason);
                        return;
                    }
                    lightCollisions++;
                    recoverFromMetres = route != null ? route.DistanceTravelled : 0f;
                    recoverDeadlineStep = stepsInEpisode + Mathf.RoundToInt(25f / Time.fixedDeltaTime);
                    CountStat("light_" + hitReason);
                }
            }
            else
            {
                endCounts["struck_while_stopped"] = endCounts.TryGetValue("struck_while_stopped", out int struck) ? struck + 1 : 1;
                Academy.Instance.StatsRecorder.Add("struck_while_stopped", endCounts["struck_while_stopped"], StatAggregationMethod.MostRecent);
                struckAtStep = stepsInEpisode;
                struckCount++;
                struckBy = car.LastCollision;
            }
        }
        collisionCountAtLastAction = car.CollisionCount;
        speedLastStep = v;

        // After a light collision: 5 m further along the route counts as recovered; no progress in 25 s ends it.
        if (recoverDeadlineStep >= 0 && !Validating)
        {
            if (route != null && route.DistanceTravelled > recoverFromMetres + 5f)
            {
                AddReward(1f);
                recoverDeadlineStep = -1;
                CountStat("recovered_after_collision");
            }
            else if (stepsInEpisode > recoverDeadlineStep)
            {
                AddReward(-2f);
                EndWith("stuck_after_collision");
                return;
            }
        }

        // Getting past a parked or broken-down vehicle earns a bonus.
        if (obstacleBeingPassed != null && obstacleBeingPassed.transform != null)
        {
            Vector3 heading = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
            float along = Vector3.Dot(obstacleBeingPassed.Position - transform.position, heading);
            if (along < -(obstacleBeingPassed.halfLength + 2.5f))
            {
                AddReward(1.5f);
                Academy.Instance.StatsRecorder.Add("passed_obstacle", ++passedCount, StatAggregationMethod.MostRecent);
                valPasses++;
                obstacleBeingPassed = null;
            }
        }

        // Waiting behind something parked is not a solution: go round it (it costs a little
        // every step, and after 8 s the episode ends).
        bool parkedAhead = ahead != null && ahead.owner is StaticObstacle && aheadGap < 8f;
        parkedWaitSeconds = parkedAhead && v < 0.5f ? parkedWaitSeconds + Time.fixedDeltaTime : 0f;
        if (parkedAhead && v < 0.5f)
            AddReward(-0.01f * k);
        if (parkedWaitSeconds > 12f && !Validating)
        {
            AddReward(-3f);   // as bad as a collision: trying to get round it must be worth it
            EndWith("stuck_behind_parked");
            return;
        }

        // Stalling with the way clear ends the episode (anything within 8 m in a wide zone ahead,
        // e.g. a stopped car slightly off our line, is a fair reason to wait).
        TrafficWorld.FindLeader(transform.position, Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized, 0f,
            CarHalfWidth + 1.5f, 8f, 2.4f, car, out float nearGap, out _);
        bool wayClear = safeSpeed > 3f && nearGap > 6f;
        stuckSeconds = v < 0.3f && wayClear ? stuckSeconds + Time.fixedDeltaTime : 0f;
        if (stuckSeconds > 20f && !Validating)
        {
            AddReward(-1f);
            EndWith("stalled");
        }
    }

    /// <summary>
    /// Behavior Type "Heuristic Only": WASD if a key is held, otherwise the heuristic autopilot's
    /// own controls. With a Demonstration Recorder this records expert demonstrations
    /// (Capstone > Record RL Expert Demonstrations) for behaviour-cloning warm starts.
    /// </summary>
    private static readonly Dictionary<string, int> endCounts = new Dictionary<string, int>();
    private static int passedCount;

    /// <summary>
    /// Remembers the parked/broken-down vehicle (or stall) close ahead in our lane until we are past
    /// it; while it is set, lane keeping is relaxed so the policy can pull out round it.
    /// </summary>
    private void UpdateObstacleBeingPassed()
    {
        PerceiveAhead(out float gap, out TrafficActor leader);
        if (leader != null && leader.owner is StaticObstacle && gap < 30f)
            obstacleBeingPassed = leader;
        if (obstacleBeingPassed != null && (obstacleBeingPassed.transform == null ||
            Vector3.Distance(obstacleBeingPassed.Position, transform.position) > 45f))
            obstacleBeingPassed = null;
    }

    /// <summary>
    /// Ends the episode and reports why to the trainer: a running count per reason on the stats
    /// side channel ("end/<reason>"), which the trainer differences per update.
    /// </summary>
    /// <summary>
    /// What the car hit, from the object itself (not its name): an obstacle the scenario randomiser placed,
    /// one of the town's own parked vehicles or barriers, a moving vehicle, a pedestrian, an animal, or
    /// scenery (kerb, wall, pole). Vehicles are split by who ran into whom: "front" is the car driving
    /// into something ahead of it; "other" is a hit on its side or rear, or while it stood still.
    /// Also counts vehicle hits that happened within 25 m of a placed obstacle (hit_vehicle_near_placed).
    /// </summary>
    private string CollisionReason(float speed)
    {
        GameObject hit = car.LastCollisionObject;
        if (hit == null)
            return "hit_scenery";
        StaticObstacle obstacle = hit.GetComponentInParent<StaticObstacle>();
        if (obstacle != null)
            return obstacle.name.StartsWith("RL random ") ? "hit_placed_obstacle" : "hit_town_obstacle";
        StreetWalker walker = hit.GetComponentInParent<StreetWalker>();
        if (walker != null)
            return walker.kind == ActorKind.Animal ? "hit_animal" : "hit_pedestrian";
        TrafficAgent vehicle = hit.GetComponentInParent<TrafficAgent>();
        if (vehicle == null)
            return "hit_scenery";

        if (scenarios != null)
            foreach (StaticObstacle placed in scenarios.Obstacles)
                if (placed.gameObject.activeSelf && Vector3.Distance(placed.transform.position, transform.position) < 25f)
                {
                    endCounts["hit_vehicle_near_placed"] = endCounts.TryGetValue("hit_vehicle_near_placed", out int near) ? near + 1 : 1;
                    Academy.Instance.StatsRecorder.Add("hit_vehicle_near_placed", endCounts["hit_vehicle_near_placed"], StatAggregationMethod.MostRecent);
                    break;
                }
        Vector3 heading = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
        Vector3 to = Vector3.ProjectOnPlane(vehicle.transform.position - transform.position, Vector3.up);
        bool ahead = to.sqrMagnitude > 0.01f && Vector3.Dot(to.normalized, heading) > 0.7f;
        return ahead && speed > 1f ? "hit_vehicle_front" : "hit_vehicle_other";
    }

    private float speedLastStep;
    private int lightCollisions, lightHitStep, recoverDeadlineStep = -1;
    private GameObject lightHit;
    private float recoverFromMetres;

    /// <summary>A running count on the stats side channel (the trainer logs the increase per update).</summary>
    private static void CountStat(string key)
    {
        endCounts[key] = endCounts.TryGetValue(key, out int count) ? count + 1 : 1;
        Academy.Instance.StatsRecorder.Add(key, endCounts[key], StatAggregationMethod.MostRecent);
    }
    private Vector3 episodeStartedAt;
    private float nearestWalkerAtStart;

    /// <summary>
    /// With the environment variable RL_COLLISION_LOG set to a folder, writes one line per collision there
    /// (one file per player): what was hit, where, how fast, and where the other party was.
    /// </summary>
    private int struckAtStep = -1, struckCount;
    private string struckBy = "";

    /// <summary>With RL_COLLISION_LOG set: one line per off-road ending (where, how fast, and whether the car was struck earlier).</summary>
    private void LogOffRoad(float steering, float accel)
    {
        string folder = System.Environment.GetEnvironmentVariable("RL_COLLISION_LOG");
        if (string.IsNullOrEmpty(folder))
            return;
        RoadNetwork.TryGetRoadInfo(transform.position, out float fromCentre, out float halfWidth, out bool inJunction);
        float nearestPlaced = 999f;
        if (scenarios != null)
            foreach (StaticObstacle placed in scenarios.Obstacles)
                if (placed.gameObject.activeSelf)
                    nearestPlaced = Mathf.Min(nearestPlaced, Vector3.Distance(placed.transform.position, transform.position));
        string line = string.Join(",",
            "off_road", stepsInEpisode, scenarios != null && scenarios.LastRouteRandom ? "random" : "atob",
            transform.position.x.ToString("F1"), transform.position.z.ToString("F1"), transform.position.y.ToString("F2"),
            speedLastStep.ToString("F2"), body.linearVelocity.magnitude.ToString("F2"), transform.up.y.ToString("F2"),
            car.DistanceFromRoadCentre.ToString("F1"), fromCentre.ToString("F1"), halfWidth.ToString("F1"), inJunction ? 1 : 0,
            steering.ToString("F2"), accel.ToString("F2"),
            struckAtStep < 0 ? -1 : stepsInEpisode - struckAtStep, struckCount, struckBy.Replace(",", ";"),
            nearestPlaced.ToString("F1"), Vector3.Distance(transform.position, episodeStartedAt).ToString("F1"));
        try
        {
            System.IO.Directory.CreateDirectory(folder);
            System.IO.File.AppendAllText(System.IO.Path.Combine(folder, $"offroad_{System.Diagnostics.Process.GetCurrentProcess().Id}.csv"), line + System.Environment.NewLine);
        }
        catch (System.Exception e) { Debug.LogWarning("RL off-road log: " + e.Message); }
    }

    private static string traceFolder;
    private static bool? traceEvery;

    /// <summary>
    /// Debugging aid, off by default: with the environment variable RL_TRACE set to a folder, writes
    /// the car's state every 0.5 s of validation (one file per player) so single episodes can be
    /// followed step by step.
    /// </summary>
    private void TraceStep(float steering, float accel)
    {
        traceFolder ??= System.Environment.GetEnvironmentVariable("RL_TRACE") ?? "";
        traceEvery ??= System.Environment.GetEnvironmentVariable("RL_TRACE_EVERY") == "1";
        if (traceFolder.Length == 0 || (!traceEvery.Value && stepsInEpisode % Mathf.Max(1, Mathf.RoundToInt(0.5f / Time.fixedDeltaTime)) != 0))
            return;
        var route = car.Route;
        Vector3 heading = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
        float headingError = route != null ? Vector3.SignedAngle(route.TangentAtProgress, heading, Vector3.up) : 0f;
        string line = string.Join(",",
            valDriveSeed, (stepsInEpisode * Time.fixedDeltaTime).ToString("F1"),
            transform.position.x.ToString("F2"), transform.position.z.ToString("F2"), headingError.ToString("F1"),
            car.SignedSpeedKph.ToString("F1"), route != null ? route.LateralError(transform.position).ToString("F2") : "",
            steering.ToString("F2"), accel.ToString("F2"), "\"" + (car.SelfDrivingStatus ?? "").Replace("\"", "'") + "\"", "\"" + car.AwarenessDebug + "\"");
        try
        {
            System.IO.Directory.CreateDirectory(traceFolder);
            System.IO.File.AppendAllText(System.IO.Path.Combine(traceFolder, $"trace_{System.Diagnostics.Process.GetCurrentProcess().Id}.csv"), line + System.Environment.NewLine);
        }
        catch (System.Exception e) { Debug.LogWarning("RL trace: " + e.Message); }
    }

    /// <summary>
    /// Debugging aid, off by default: with the environment variable RL_TRAFFIC_LOG set to a folder, writes where
    /// every road user is at the start of each validation drive and every 5 s after that (one file per player).
    /// </summary>
    private void LogTraffic()
    {
        string folder = System.Environment.GetEnvironmentVariable("RL_TRAFFIC_LOG");
        if (string.IsNullOrEmpty(folder))
            return;
        var lines = new System.Text.StringBuilder();
        foreach (TrafficActor actor in TrafficWorld.Actors)
            if (actor.transform != null)
                lines.AppendLine(string.Join(",", valDriveSeed, (stepsInEpisode * Time.fixedDeltaTime).ToString("F0"),
                    actor.transform.name.Replace(",", ";"), actor.kind, actor.owner.GetType().Name,
                    actor.Position.x.ToString("F3"), actor.Position.z.ToString("F3"), actor.transform.eulerAngles.y.ToString("F1"),
                    actor.velocity.magnitude.ToString("F2"), actor.halfLength.ToString("F2"), actor.halfWidth.ToString("F2")));
        try
        {
            System.IO.Directory.CreateDirectory(folder);
            System.IO.File.AppendAllText(System.IO.Path.Combine(folder, $"traffic_{System.Diagnostics.Process.GetCurrentProcess().Id}.csv"), lines.ToString());
        }
        catch (System.Exception e) { Debug.LogWarning("RL traffic log: " + e.Message); }
    }

    private void LogCollision(string reason, float speed)
    {
        string folder = System.Environment.GetEnvironmentVariable("RL_COLLISION_LOG");
        if (string.IsNullOrEmpty(folder))
            return;
        GameObject hit = car.LastCollisionObject;
        Vector3 heading = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
        Vector3 right = Vector3.Cross(Vector3.up, heading);
        Vector3 other = hit != null ? hit.transform.position : transform.position;
        StreetWalker walker = hit != null ? hit.GetComponentInParent<StreetWalker>() : null;
        TrafficAgent vehicle = hit != null ? hit.GetComponentInParent<TrafficAgent>() : null;
        Vector3 otherVelocity = walker != null && walker.Actor != null ? walker.Actor.velocity : Vector3.zero;
        if (walker != null) other = walker.transform.position;
        if (vehicle != null) other = vehicle.transform.position;
        Vector3 to = other - transform.position;
        RoadNetwork.TryGetRoadInfo(other, out float otherFromCentre, out float halfWidth, out bool otherInJunction);
        RoadNetwork.TryGetRoadInfo(transform.position, out float egoFromCentre, out _, out bool egoInJunction);
        string line = string.Join(",",
            reason, stepsInEpisode, scenarios != null && scenarios.LastRouteRandom ? "random" : "atob",
            transform.position.x.ToString("F1"), transform.position.z.ToString("F1"),
            speedLastStep.ToString("F2"), speed.ToString("F2"),
            Vector3.Distance(transform.position, episodeStartedAt).ToString("F1"), nearestWalkerAtStart.ToString("F1"),
            hit != null ? hit.name.Replace(",", ";") : "",
            walker != null ? walker.mode.ToString() : vehicle != null ? vehicle.CurrentBehaviour.ToString() : "",
            Vector3.Dot(to, heading).ToString("F2"), Vector3.Dot(to, right).ToString("F2"),
            Vector3.Dot(otherVelocity, heading).ToString("F2"), Vector3.Dot(otherVelocity, right).ToString("F2"),
            otherFromCentre.ToString("F1"), halfWidth.ToString("F1"), otherInJunction ? 1 : 0,
            egoFromCentre.ToString("F1"), egoInJunction ? 1 : 0);
        try
        {
            System.IO.Directory.CreateDirectory(folder);
            System.IO.File.AppendAllText(System.IO.Path.Combine(folder, $"collisions_{System.Diagnostics.Process.GetCurrentProcess().Id}.csv"), line + System.Environment.NewLine);
        }
        catch (System.Exception e) { Debug.LogWarning("RL collision log: " + e.Message); }
    }

    // ---- Validation (RL/ppo_validate.py) ----
    // The training player started with "-rlValidate <folder>" runs seeded episodes that are not cut short:
    // a collision is counted and the drive goes on, and an episode ends only on reaching the goal, leaving
    // the road or running out of time. One line per episode goes to <folder>/episodes_<pid>.csv.
    // "-rlValSeeds <file>": the seeds to drive, one per line, shared by all players: each takes the next one nobody
    // has taken yet and leaves its number ("-rlValPlayer <n>") in <folder>/claims/<seed>. "-rlValSeed <n>" instead:
    // seed of this player's first episode, the next one for the second, and so on. "-rlValSet seen|heldout": the training mix on
    // the streets used in training, or routes through the held-out area. "-rlValSystem": overtaking rule
    // and safety shield on (the whole system), instead of the policy alone. "-rlValCarryOver": the traffic carries on
    // from one episode to the next (how all results up to December 2026 were made) instead of starting afresh.
    // "-rlValWithout <names>": drive without these rules (RuleSwitch); which ones are on goes to <folder>/rules_<pid>.txt.
    private static string valFolder, valSet = "seen", valSeedFile;
    private static int valSeed, valPlayer;
    private static bool valSystem, valRecover, valCarryOver, valArgsRead;
    private static string valDriver;   // "-rlValDriver autopilot|llm": validate that driver instead of the policy
    private int valRecoveriesAtStart;
    private static bool Validating => !string.IsNullOrEmpty(valFolder);
    private static bool SeededDrives => Validating && !valCarryOver;
    private int valDriveSeed, valSeedOfEpisode = -1;   // the seed of this drive, and the episode it was taken for
    private bool valOutOfSeeds;   // every seed on the list is taken: stand by and record nothing
    private JamMeter jams;   // who holds up our car in this drive
    private NearMissMeter nearMisses;   // how close it came to others
    private int valTrafficLeft;
    private string valTrafficStart = "";   // fingerprint of the traffic this drive started with
    private int valEpisode, valLimitSteps, valCollisions, valStruck, valPasses, valLastHitStep, valHandoversAtStart;
    private string valHits = "";
    private string valFarSide = "";
    private readonly Dictionary<string, float> valStatusSeconds = new Dictionary<string, float>();
    private GameObject valLastHit;
    private float valStillSeconds, valStartMetres;

    private static void ReadValidationArgs()
    {
        if (valArgsRead)
            return;
        valArgsRead = true;
        string[] args = System.Environment.GetCommandLineArgs();
        string unknownRules = "";
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "-rlValidate" && i + 1 < args.Length) valFolder = args[i + 1];
            else if (args[i] == "-rlValSeed" && i + 1 < args.Length) int.TryParse(args[i + 1], out valSeed);
            else if (args[i] == "-rlValSeeds" && i + 1 < args.Length) valSeedFile = args[i + 1];
            else if (args[i] == "-rlValPlayer" && i + 1 < args.Length) int.TryParse(args[i + 1], out valPlayer);
            else if (args[i] == "-rlValSet" && i + 1 < args.Length) valSet = args[i + 1];
            else if (args[i] == "-rlValSystem") valSystem = true;
            else if (args[i] == "-rlValRecover") valRecover = true;   // scripted wedge recovery on
            else if (args[i] == "-rlValCarryOver") valCarryOver = true;
            else if (args[i] == "-rlValDriver" && i + 1 < args.Length) valDriver = args[i + 1];
            else if (args[i] == "-rlValWithout" && i + 1 < args.Length) unknownRules = RuleSwitch.TurnOff(args[i + 1]);
        }
        if (Validating)
        {
            System.IO.Directory.CreateDirectory(valFolder);
            System.IO.File.WriteAllText(System.IO.Path.Combine(valFolder, $"rules_{System.Diagnostics.Process.GetCurrentProcess().Id}.txt"),
                RuleSwitch.Describe() + (unknownRules.Length > 0 ? $"unknown {unknownRules}\n" : ""));
        }
        if (Validating)
            Debug.Log($"RL validation: folder {valFolder}, {(valSeedFile != null ? $"player {valPlayer}, seeds from {valSeedFile}" : $"first seed {valSeed}")}, set {valSet}, {(valSystem ? "rule and shield on" : "policy alone")}{(valRecover ? ", wedge recovery on" : "")}, traffic {(valCarryOver ? "carries on between drives" : "starts afresh for each drive")}");
    }

    /// <summary>
    /// The seed of the next drive: the first one on the shared list that no player has taken yet, or simply the next
    /// number ("-rlValSeed"). A drive depends on nothing but its seed and driver, so any player can drive any of
    /// them. False: none left.
    /// </summary>
    private bool NextSeed(out int seed)
    {
        seed = valSeed + valEpisode;
        if (valSeedFile == null)
            return true;
        string claims = System.IO.Path.Combine(valFolder, "claims");
        System.IO.Directory.CreateDirectory(claims);
        foreach (string line in System.IO.File.ReadAllLines(valSeedFile))
        {
            string claim = System.IO.Path.Combine(claims, line.Trim());
            if (!int.TryParse(line, out seed) || System.IO.File.Exists(claim))
                continue;
            try
            {
                // CreateNew fails if the file is there: of two players after the same seed only one gets it.
                using (var writer = new System.IO.StreamWriter(new System.IO.FileStream(claim, System.IO.FileMode.CreateNew)))
                    writer.Write(valPlayer);
                return true;
            }
            catch (System.IO.IOException) { }   // another player was quicker
        }
        return false;
    }

    private void WriteValidationLine(string outcome)
    {
        jams.Finish();
        nearMisses.Finish();
        RoadRoute route = car.Route;
        float left = route != null ? Mathf.Max(0f, route.Length - route.DistanceTravelled) : 0f;
        PerceiveAhead(out float gap, out TrafficActor leader);
        string blockedBy = leader != null && gap < 10f && leader.transform != null ? leader.transform.name.Replace(",", ";") : "";
        string line = string.Join(",",
            valEpisode, valDriveSeed, valSet, valDriver ?? (valSystem ? "system" : "policy"),
            scenarios != null && scenarios.LastRouteRandom ? "random" : "atob",
            valStartMetres.ToString("F0"), scenarios != null ? scenarios.LastPlaced : 0,
            episodeStartedAt.x.ToString("F0"), episodeStartedAt.z.ToString("F0"),
            outcome, (stepsInEpisode * Time.fixedDeltaTime).ToString("F1"), left.ToString("F0"),
            valCollisions, valStruck, valHits, valStillSeconds.ToString("F0"), blockedBy, valPasses,
            car.RLOvertakeHandovers - valHandoversAtStart, valTrafficLeft, car.RLRecoveries - valRecoveriesAtStart, valTrafficStart);
        try
        {
            System.IO.Directory.CreateDirectory(valFolder);
            if (outcome != "reached_B")
            {
                // Diagnostics for episodes that did not arrive: the last status line and the statuses
                // the car spent most slow time in.
                var top = new List<KeyValuePair<string, float>>(valStatusSeconds);
                top.Sort((a, b) => b.Value.CompareTo(a.Value));
                string where = "";
                for (int i = 0; i < top.Count && i < 5; i++)
                    where += $" || {top[i].Value:F0}s {top[i].Key}";
                System.IO.File.AppendAllText(System.IO.Path.Combine(valFolder, $"status_{System.Diagnostics.Process.GetCurrentProcess().Id}.txt"),
                    $"{valDriveSeed} | {outcome} | still {valStillSeconds:F0} | gap {gap:F1} | lane {(route != null ? route.LateralError(transform.position) : 0f):F1} | final: {car.SelfDrivingStatus} || first over 3.5 m out: {valFarSide}{where}" + System.Environment.NewLine);
            }
            System.IO.File.AppendAllText(System.IO.Path.Combine(valFolder, $"episodes_{System.Diagnostics.Process.GetCurrentProcess().Id}.csv"), line + System.Environment.NewLine);
        }
        catch (System.Exception e) { Debug.LogWarning("RL validation log: " + e.Message); }
        valEpisode++;
    }

    private void EndWith(string reason)
    {
        if (Validating)
            WriteValidationLine(reason);
        endCounts[reason] = endCounts.TryGetValue(reason, out int count) ? count + 1 : 1;
        Academy.Instance.StatsRecorder.Add("end/" + reason, endCounts[reason], StatAggregationMethod.MostRecent);
        EndEpisode();
    }

    public override void Heuristic(in ActionBuffers actionsOut)
    {
        var continuous = actionsOut.ContinuousActions;
        bool keys = Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.S) ||
            Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.Space);
        if (keys)
        {
            continuous[0] = (Input.GetKey(KeyCode.D) ? 1f : 0f) - (Input.GetKey(KeyCode.A) ? 1f : 0f);
            continuous[1] = Input.GetKey(KeyCode.Space) || Input.GetKey(KeyCode.S) ? -1f : Input.GetKey(KeyCode.W) ? 1f : 0f;
            return;
        }
        float first, second;
        if (car.rlTactical)
            car.GetExpertTacticalActions(out first, out second);
        else
            car.GetExpertActions(out first, out second);
        continuous[0] = first;
        continuous[1] = second;
    }

    private float RayDistance(Vector3 origin, Vector3 direction)
    {
        float nearest = sensorRange;
        foreach (RaycastHit hit in Physics.RaycastAll(origin, direction, sensorRange, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            if (!hit.collider.transform.IsChildOf(transform) && hit.distance < nearest)
                nearest = hit.distance;
        return nearest;
    }
}
