using System.Linq;
using UnityEngine;
using System.Collections.Generic;

/// <summary>Who drives the ego car. Exactly one mode is active; held WASD/Space always overrides.</summary>
public enum DriveMode
{
    Manual,
    Heuristic,
    LLM,
    RL,
}

[RequireComponent(typeof(Rigidbody))]
public class CarsController : MonoBehaviour
{
    [Header("Wheels")]
    public WheelCollider frontLeft;
    public WheelCollider frontRight;
    public WheelCollider rearLeft;
    public WheelCollider rearRight;

    [Header("Cameras")]
    public GameObject[] cams;

    [Header("Car Settings")]
    public float motorTorque = 2000f;
    public float maxSteerAngle = 30f;
    public float brakeTorque = 4000f;

    [Header("Route Following (Heuristic / LLM)")]
    [Tooltip("Plan the route along the MB Road System network through the CarRLAgent waypoints " +
        "(the last waypoint is the destination). Off = head straight at each waypoint.")]
    public bool useRoadRouting = true;
    [Tooltip("Lane centre as a fraction of the asphalt half-width: 0.25 = inner lane, 0.75 = outer lane " +
        "on a two-lanes-each-way road.")]
    [Range(0f, 1f)] public float laneCentreFraction = 0.25f;
    [Tooltip("Drive on the left side of the road (India/UK); untick for right-hand traffic.")]
    public bool keepLeft = true;
    [Tooltip("Distance between front and rear axles, used by the pure-pursuit steering.")]
    public float wheelBase = 2.7f;
    public float heuristicCruiseKph = 22f;
    [Tooltip("Speed through sharp corners and intersections.")]
    public float cornerSpeedKph = 10f;
    [Tooltip("The car brakes to a stop this close to the destination.")]
    public float destinationRadius = 5f;

    [Header("LLM Driving Safety")]
    [Tooltip("Throttle is cut once the forward speed reaches this value.")]
    public float llmMaxForwardSpeedKph = 18f;
    [Tooltip("Reverse throttle is cut once the reverse speed reaches this value.")]
    public float llmMaxReverseSpeedKph = 6f;
    [Tooltip("After this many seconds since the command was requested, throttle is released.")]
    public float llmCommandHoldSeconds = 2f;
    [Tooltip("After this many seconds since the command was requested, the car brakes.")]
    public float llmCommandMaxAgeSeconds = 3.5f;
    [Tooltip("Brake if the centre ray hits anything closer than this.")]
    public float llmStopDistance = 6f;
    [Tooltip("Brake if a +/-30 degree ray hits anything closer than this.")]
    public float llmSideStopDistance = 3f;
    [Tooltip("Brake if a vehicle centre is within this range inside the car's lane corridor.")]
    public float llmVehicleStopDistance = 8f;
    [Tooltip("Block reverse throttle if the rear ray hits anything closer than this.")]
    public float llmReverseStopDistance = 3f;
    [Tooltip("Steer along the planned route locally every physics step. The LLM only " +
        "replies every 1-4 s, which is far too slow for closed-loop steering; with this on, " +
        "the LLM decides go/brake/reverse and its A/D keys are used only when reversing.")]
    public bool llmWaypointSteeringAssist = true;
    [Tooltip("Degrees of wheel angle per degree of heading error (only without a road route).")]
    public float llmSteerGain = 0.7f;
    [Tooltip("Forward speed cap while the target is far off to the side (assist mode).")]
    public float llmTurnSpeedKph = 7f;

    [Header("RL Mode")]
    [Tooltip("Outside training, apply the same obstacle braking and speed cap to the RL policy.")]
    public bool rlSafetyShield = true;
    public float rlMaxSpeedKph = 30f;

    private Rigidbody rb;
    [KeptBetweenDrives] private int currentCamera = 0;
    [KeptBetweenDrives] private DriveMode driveMode = DriveMode.Manual;
    [Header("RL")]
    [Tooltip("Tactical RL: the policy chooses a sideways offset from the lane and a speed; the route " +
             "follower steers and a speed controller drives. Off: the policy steers and pedals directly.")]
    public bool rlTactical = true;
    private float agentLateral, agentSpeed;   // tactical commands in [-1, 1]
    private float lastExpertCommandKph;
    private float agentSteering;
    private float agentThrottle;
    private float agentBraking;
    private bool llmForward;
    private bool llmLeft;
    private bool llmReverse;
    private bool llmRight;
    private bool llmBrake;
    private string llmReason = "Waiting for first LLM command";
    private float llmCommandTime = -1000f;
    private CarRLAgent drivingAgent;
    private int selfDrivingWaypointIndex;
    private float vehicleTargetRefreshTimer;
    private Transform[] vehicleTargets = System.Array.Empty<Transform>();

    private RoadRoute route;
    private int routeGoalOffset;
    private float routePlannedAt = -1000f;
    private string routeStatus = "No route";
    private float roadCheckTimer;
    private float roadSurfaceScore = 1f;

    public float CurrentSpeed { get; private set; }
    public string CurrentMaterial { get; private set; } = "Unknown";
    public int RoadWheelCount { get; private set; }
    /// <summary>
    /// On the drivable road. Uses road geometry (distance to the nearest road centreline,
    /// or inside an intersection) when a road system exists; otherwise a smoothed
    /// majority of the wheel-contact materials.
    /// </summary>
    public bool IsOnRoad { get; private set; } = true;
    public bool HasRoadGeometry { get; private set; }
    public float DistanceFromRoadCentre { get; private set; } = -1f;
    public bool InsideIntersection { get; private set; }
    public DriveMode Mode => driveMode;
    public bool SelfDrivingEnabled => driveMode == DriveMode.Heuristic;
    public bool LLMDrivingEnabled => driveMode == DriveMode.LLM;
    public bool RLDrivingEnabled => driveMode == DriveMode.RL;
    /// <summary>Set by CarRLAgent while a trainer is connected (disables the safety shield).</summary>
    [field: KeptBetweenDrives] public bool RLTrainingActive { get; set; }
    public float SignedSpeedKph => rb != null ? Vector3.Dot(rb.linearVelocity, transform.forward) * 3.6f : 0f;
    public float SelfDrivingThrottle { get; private set; }
    public float SelfDrivingBrake { get; private set; }
    public float SelfDrivingSteering { get; private set; }
    public string SelfDrivingStatus { get; private set; } = "Off";
    /// <summary>Debugging: what the awareness pass last saw (leader, path gap, gap, time).</summary>
    public string AwarenessDebug => $"{(awarenessLeader != null && awarenessLeader.transform != null ? awarenessLeader.transform.name : "none")} gap {awarenessGap:F1} path {awarenessPathGap:F1} body {awarenessBodyGap:F1} ray {awarenessRayLimited} lat {egoLateral:F2} pass {egoPassing} t {SimClock.Now:F2}";
    public string RouteStatus => routeStatus;
    public RoadRoute Route => route;
    public Transform NearestVehicle { get; private set; }
    public float NearestVehicleDistance { get; private set; } = float.PositiveInfinity;
    public float NearestVehicleBearingDegrees { get; private set; }
    public float NearestVehicleAheadDistance { get; private set; } = float.PositiveInfinity;
    /// <summary>Centre range to the nearest vehicle ahead within a ~lane-wide corridor.</summary>
    public float NearestVehicleInPathDistance { get; private set; } = float.PositiveInfinity;
    public string FrontLeftSurface { get; private set; } = "Unknown";
    public string FrontRightSurface { get; private set; } = "Unknown";
    public string RearLeftSurface { get; private set; } = "Unknown";
    public string RearRightSurface { get; private set; } = "Unknown";

    public GameObject[] events;

    void Start()
    {
        rb = GetComponent<Rigidbody>();
        drivingAgent = GetComponent<CarRLAgent>();

        rb.mass = 1400f;
        rb.centerOfMass = new Vector3(0f, -0.5f, 0f);

        // Start with the first camera
        if (cams.Length > 0)
        {
            SetCamera(0);
        }

        RefreshVehicleTargets();
        RegisterEgo();
        SeededDrive.Remember(this);
    }

    /// <summary>
    /// Last step of starting a seeded drive, once the car stands at its start: what SeededDrive.Begin cannot put
    /// back because it is not in a field (spinning wheels, what is around the new place).
    /// </summary>
    public void BeginSeededDrive()
    {
        foreach (WheelCollider wheel in new[] { frontLeft, frontRight, rearLeft, rearRight })
        {
            wheel.steerAngle = 0f;
            wheel.motorTorque = 0f;
            wheel.brakeTorque = brakeTorque;
            wheel.rotationSpeed = 0f;
        }
        rb.WakeUp();
        RefreshVehicleTargets();
        UpdateSpeed();
        manoeuvres?.Forget();
    }

    void Update()
    {
        SetCams();
        UpdateFPS();
    }

    void FixedUpdate()
    {
        // Speed, wheel surfaces and the nearest vehicle feed the driving decisions below, so they are
        // measured every physics step, not every rendered frame (frames per physics step vary with
        // load, which made the same seeded scenario end differently from run to run).
        UpdateSpeed();
        UpdateMaterial();
        UpdateNearestVehicle();

        float motor;
        float steer;
        float brake;

        UpdateRoadGeometry();
        if (egoActor != null)
            egoActor.velocity = rb.linearVelocity;
        if (driveMode != DriveMode.Manual)
        {
            UpdateRouteProgress();
            UpdateEgoAwareness();
        }
        else if (TrackRouteInManual)
            UpdateRouteProgress();   // measuring an outside driver's progress; controls stay manual

        if (HasManualInput())
        {
            ReadManualControls(out steer, out motor, out brake);
            SelfDrivingStatus = driveMode != DriveMode.Manual ? $"Manual WASD override ({driveMode} paused)" : "Manual controls";
        }
        else
        {
            switch (driveMode)
            {
                case DriveMode.Heuristic:
                    GetSelfDrivingControls(out steer, out motor, out brake);
                    break;
                case DriveMode.LLM:
                    if (llmPlannerMode)
                        GetPlannerControls(out steer, out motor, out brake);
                    else
                        GetLLMControls(out steer, out motor, out brake);
                    break;
                case DriveMode.RL:
                    GetRLControls(out steer, out motor, out brake);
                    break;
                default:
                    SelfDrivingStatus = "Manual controls";
                    ReadManualControls(out steer, out motor, out brake);
                    break;
            }
        }

        SelfDrivingSteering = maxSteerAngle != 0f ? steer / maxSteerAngle : 0f;
        SelfDrivingThrottle = motorTorque != 0f ? motor / motorTorque : 0f;
        SelfDrivingBrake = brakeTorque != 0f ? brake / brakeTorque : 0f;

        // Steering
        frontLeft.steerAngle = steer;
        frontRight.steerAngle = steer;

        // Motor
        rearLeft.motorTorque = motor;
        rearRight.motorTorque = motor;

        // Brakes
        frontLeft.brakeTorque = brake;
        frontRight.brakeTorque = brake;
        rearLeft.brakeTorque = brake;
        rearRight.brakeTorque = brake;

        UpdateSpeed();
    }

    private bool HasManualInput()
    {
        return Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.A) ||
            Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.D) ||
            Input.GetKey(KeyCode.Space);
    }

    private void ReadManualControls(out float steering, out float motor, out float brake)
    {
        bool forward = Input.GetKey(KeyCode.W);
        bool reverse = Input.GetKey(KeyCode.S);
        steering = ((Input.GetKey(KeyCode.D) ? 1f : 0f) -
            (Input.GetKey(KeyCode.A) ? 1f : 0f)) * maxSteerAngle;
        motor = 0f;
        brake = 0f;

        float signedSpeedKph = rb != null
            ? Vector3.Dot(rb.linearVelocity, transform.forward) * 3.6f
            : 0f;

        if (Input.GetKey(KeyCode.Space) || (forward && reverse))
        {
            brake = brakeTorque;
        }
        else if (forward)
        {
            if (signedSpeedKph < -1f)
                brake = brakeTorque;
            else
                motor = motorTorque;
        }
        else if (reverse)
        {
            if (signedSpeedKph > 1f)
                brake = brakeTorque;
            else
                motor = -motorTorque;
        }
    }

    // =========================================================
    // DRIVE MODES
    // =========================================================

    /// <summary>Switches who drives. Entering an autonomous mode plans a fresh route.</summary>
    public void SetDriveMode(DriveMode mode)
    {
        if (mode == driveMode)
            return;
        driveMode = mode;
        agentSteering = agentThrottle = agentBraking = 0f;
        ClearLLMCommand();
        if (mode == DriveMode.Manual)
        {
            route = null;
            routeStatus = "No route";
        }
        else
        {
            selfDrivingWaypointIndex = 0;
            PlanRoute();
        }
        // The planner client is not part of the built scene: without it, LLM mode would just
        // follow forever (the drive checks added it themselves).
        if (mode == DriveMode.LLM && llmPlannerMode && FindFirstObjectByType<LLMPlannerClient>() == null)
            new GameObject("LLM Planner").AddComponent<LLMPlannerClient>();
    }

    /// <summary>Kept for older callers: disabling RL hands the car back to manual control.</summary>
    public void SetReinforcementLearningControl(bool enabled)
    {
        if (enabled)
            SetDriveMode(DriveMode.RL);
        else if (driveMode == DriveMode.RL)
            SetDriveMode(DriveMode.Manual);
    }

    /// <summary>Supplies normalized steering, throttle, and brake commands from the RL agent.</summary>
    /// <summary>While the autopilot supplies RL actions (demonstrations), keep its lane planning on.</summary>
    public float ExpertPlanningUntil { get; private set; } = -1f;

    /// <summary>
    /// What the heuristic autopilot would do right now, as RL actions (steering and
    /// acceleration in [-1, 1]). Used to record expert demonstrations for behaviour cloning.
    /// </summary>
    public void GetExpertActions(out float steering, out float acceleration)
    {
        ExpertPlanningUntil = SimClock.Now + 0.5f;
        GetSelfDrivingControls(out float steer, out float motor, out float brake);
        steering = Mathf.Clamp(steer / Mathf.Max(maxSteerAngle, 1f), -1f, 1f);
        acceleration = brake > 0.01f ? -Mathf.Clamp01(brake / Mathf.Max(brakeTorque, 1f))
            : Mathf.Clamp(motor / Mathf.Max(motorTorque, 1f), -1f, 1f);
    }

    /// <summary>Largest sideways offset (m) a tactical RL command can ask for: about one lane.</summary>
    public float TacticalMaxOffset => RoadNetwork.LaneWidth * 1.1f;
    public float EgoLateralTarget => egoLateralTarget;

    /// <summary>
    /// Tactical RL commands: `lateral` in [-1, 1] times TacticalMaxOffset from the lane centre
    /// (+ = right), and `speed` in [-1, 1]: 0..1 = 0..cruise, -0.6..0 = stop and hold, below -0.6 = creep
    /// backwards.
    /// </summary>
    public void SetAgentTactical(float lateral, float speed)
    {
        agentLateral = Mathf.Clamp(lateral, -1f, 1f);
        agentSpeed = Mathf.Clamp(speed, -1f, 1f);
    }

    /// <summary>The autopilot's current decision as tactical RL commands (for demonstrations).</summary>
    public void GetExpertTacticalActions(out float lateral, out float speed)
    {
        ExpertPlanningUntil = SimClock.Now + 0.5f;
        GetSelfDrivingControls(out _, out _, out _);   // updates the plan and lastExpertCommandKph
        lateral = Mathf.Clamp(egoLateralTarget / TacticalMaxOffset, -1f, 1f);
        if (SimClock.Now < egoReverseUntil)
            speed = -0.85f;
        else if (lastExpertCommandKph < 0.5f)
            speed = -0.3f;
        else
            speed = Mathf.Clamp01(lastExpertCommandKph / Mathf.Max(1f, heuristicCruiseKph));
    }

    public void SetAgentControls(float steering, float throttle, float braking)
    {
        agentSteering = Mathf.Clamp(steering, -1f, 1f);
        agentThrottle = Mathf.Clamp(throttle, -0.5f, 1f);   // negative: reverse (RL backing out)
        agentBraking = Mathf.Clamp01(braking);
    }

    public void SetSelfDrivingEnabled(bool enabled)
    {
        if (enabled)
            SetDriveMode(DriveMode.Heuristic);
        else if (driveMode == DriveMode.Heuristic)
            SetDriveMode(DriveMode.Manual);
    }

    public void SetLLMDrivingEnabled(bool enabled)
    {
        if (enabled)
            SetDriveMode(DriveMode.LLM);
        else if (driveMode == DriveMode.LLM)
            SetDriveMode(DriveMode.Manual);
        ClearLLMCommand();
    }

    /// <summary>
    /// Applies an LLM command. issuedAt is the Time.unscaledTime when the state
    /// snapshot was sent, so request latency counts toward command staleness.
    /// </summary>
    public void SetLLMCommand(bool forward, bool left, bool reverse, bool right, bool brake, string reason, float issuedAt)
    {
        llmForward = forward;
        llmLeft = left;
        llmReverse = reverse;
        llmRight = right;
        llmBrake = brake;
        llmReason = reason ?? "";
        llmCommandTime = issuedAt;
    }

    public float LLMCommandAgeSeconds => Time.unscaledTime - llmCommandTime;

    private float llmTargetSpeedKph = -1f;   // -1 = no target from the model (keys only)
    private float lastLaneChangeTime = -1000f;

    /// <summary>
    /// High-level decisions from the (vision) model: the speed to drive at, and an optional
    /// lane change ("inner"/"outer") that re-plans the route into that lane.
    /// </summary>
    public void SetLLMTargets(float targetSpeedKph, string lane)
    {
        llmTargetSpeedKph = Mathf.Max(0f, targetSpeedKph);
        float wanted = lane == "outer" ? 0.75f : lane == "inner" ? 0.25f : laneCentreFraction;
        if (!Mathf.Approximately(wanted, laneCentreFraction) && SimClock.Now - lastLaneChangeTime > 6f &&
            driveMode == DriveMode.LLM && route != null)
        {
            laneCentreFraction = wanted;
            lastLaneChangeTime = SimClock.Now;
            selfDrivingWaypointIndex = CurrentWaypointIndex;
            PlanRoute();
        }
    }

    /// <summary>
    /// Seconds between LLM commands (set by DetectionClient). When a rate-limited
    /// provider forces a slow cadence, the stale timers stretch so the car does not
    /// brake between every command; the proximity guards still run every step.
    /// </summary>
    [field: KeptBetweenDrives] public float LLMExpectedCommandPeriod { get; set; } = 1f;
    private float EffectiveLLMHoldSeconds => Mathf.Max(llmCommandHoldSeconds, LLMExpectedCommandPeriod + 1f);
    private float EffectiveLLMMaxAgeSeconds => Mathf.Max(llmCommandMaxAgeSeconds, LLMExpectedCommandPeriod + 2.5f);

    public void ClearLLMCommand()
    {
        llmForward = llmLeft = llmReverse = llmRight = llmBrake = false;
        llmTargetSpeedKph = -1f;
        llmCommandTime = -1000f;
        llmReason = "Waiting for an LLM command";
    }

    // =========================================================
    // ROUTE (A -> B along the road network)
    // =========================================================

    /// <summary>Distance left to the destination (route length when routed), -1 when done or no route.</summary>
    public float CurrentWaypointDistance
    {
        get
        {
            if (route != null)
                return RouteComplete ? -1f : route.RemainingDistance;
            Transform waypoint = GetCurrentSelfDrivingWaypoint();
            return waypoint != null ? Vector3.Distance(transform.position, waypoint.position) : -1f;
        }
    }

    /// <summary>Bearing (degrees, + = right) to the steering target: the route look-ahead point or the next waypoint.</summary>
    public float CurrentWaypointBearingDegrees
    {
        get
        {
            Vector3? target = SteeringTarget();
            if (!target.HasValue)
                return 0f;
            Vector3 local = transform.InverseTransformPoint(target.Value);
            return Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
        }
    }

    public int CurrentWaypointIndex => route != null ? Mathf.Min(routeGoalOffset + route.GoalsPassed, WaypointCount) : selfDrivingWaypointIndex;
    public int WaypointCount => drivingAgent != null && drivingAgent.waypoints != null ? drivingAgent.waypoints.Length : 0;
    public string LLMReason => llmReason;

    public bool RouteComplete
    {
        get
        {
            if (route != null)
                return route.IsComplete(transform.position, destinationRadius);
            return WaypointCount > 0 && GetCurrentSelfDrivingWaypoint() == null;
        }
    }

    /// <summary>Starts the route over from the first waypoint (used after an RL training reset).</summary>
    public void RestartRoute() => RestartRouteFrom(0);

    private List<Vector3> routeGoalsOverride;

    /// <summary>
    /// RL training only (RLScenarioRandomizer): plan to these goals instead of the A-to-B waypoints, so
    /// episodes cover other roads. Null goes back to the waypoints. Takes effect at the next RestartRouteFrom.
    /// </summary>
    public void SetRouteGoalsOverride(List<Vector3> goals) => routeGoalsOverride = goals;

    /// <summary>Plans the route from the current position through waypoints `firstWaypoint`.. (RL training starts mid-route).</summary>
    public void RestartRouteFrom(int firstWaypoint)
    {
        selfDrivingWaypointIndex = Mathf.Clamp(firstWaypoint, 0, Mathf.Max(0, WaypointCount - 1));
        egoLateral = egoLateralTarget = 0f;
        egoPassing = false;
        egoStalledFor = 0f;
        egoTurnReverseUntil = -1f;
        manoeuvres?.Forget();
        PlanRoute();
    }

    /// <summary>
    /// In Manual mode, plan and follow the A-to-B route for measurement only (route left, route
    /// complete), e.g. while an external keyboard agent drives. Does not touch the controls.
    /// </summary>
    public bool TrackRouteInManual
    {
        get => trackRouteInManual;
        set
        {
            trackRouteInManual = value;
            if (value && driveMode == DriveMode.Manual)
            {
                selfDrivingWaypointIndex = 0;
                PlanRoute();
            }
        }
    }
    [KeptBetweenDrives] private bool trackRouteInManual;

    /// <summary>Plans the road route from the current position through the remaining waypoints.</summary>
    public void PlanRoute()
    {
        routePlannedAt = SimClock.Now;
        route = null;
        if (routeGoalsOverride != null && routeGoalsOverride.Count > 0 && useRoadRouting && RoadNetwork.System != null)
        {
            routeGoalOffset = WaypointCount;
            route = RoadRoute.Plan(transform.position, routeGoalsOverride, RoadNetwork.RoadHalfWidth * laneCentreFraction, keepLeft);
            routeStatus = route != null ? $"Training route {route.Length:F0} m" : "Training route not found";
            return;
        }
        if (WaypointCount == 0)
        {
            routeStatus = "No waypoints on CarRLAgent";
            return;
        }

        var goals = new List<Vector3>();
        routeGoalOffset = -1;
        for (int i = selfDrivingWaypointIndex; i < drivingAgent.waypoints.Length; i++)
        {
            Transform waypoint = drivingAgent.waypoints[i];
            if (waypoint == null)
                continue;
            Vector3 flat = waypoint.position - transform.position;
            flat.y = 0f;
            // Skip waypoints the car is already at (e.g. the start point).
            if (goals.Count == 0 && flat.magnitude < 10f)
                continue;
            if (routeGoalOffset < 0)
                routeGoalOffset = i;
            goals.Add(waypoint.position);
        }
        if (routeGoalOffset < 0)
            routeGoalOffset = WaypointCount;

        if (goals.Count == 0)
        {
            routeStatus = "Already at the destination";
            return;
        }
        if (!useRoadRouting || RoadNetwork.System == null)
        {
            routeStatus = useRoadRouting ? "No road system; heading straight to waypoints" : "Road routing off";
            return;
        }

        float laneOffset = RoadNetwork.RoadHalfWidth * laneCentreFraction;
        route = RoadRoute.Plan(transform.position, goals, laneOffset, keepLeft);
        routeStatus = route != null
            ? $"Road route {route.Length:F0} m via {goals.Count} goal(s), {(keepLeft ? "left" : "right")} lane"
            : "Road path not found; heading straight to waypoints";
    }

    private void UpdateRouteProgress()
    {
        if (route != null)
        {
            route.UpdateProgress(transform.position);
            // Far off the planned lane (pushed aside, wrong turn): plan again from here.
            if (SimClock.Now - routePlannedAt > 3f &&
                Mathf.Abs(route.LateralError(transform.position)) > RoadNetwork.RoadHalfWidth * 1.5f)
            {
                selfDrivingWaypointIndex = CurrentWaypointIndex;
                PlanRoute();
            }
        }
        else
        {
            GetCurrentSelfDrivingWaypoint();
        }
    }

    // Shorter at walking pace while edging round something, so the car can tuck out sharply.
    // Shorter in turns (pure pursuit cuts corners by about lookahead^2 * curvature / 2) and at
    // walking pace while edging round something.
    private float LookaheadDistance
    {
        get
        {
            if ((egoPassing || Mathf.Abs(egoLateralTarget) > 0.5f) && CurrentSpeed < 15f)
                return Mathf.Clamp(2.5f + CurrentSpeed / 3.6f * 0.6f, 3f, 5f);
            float straight = Mathf.Clamp(5f + CurrentSpeed / 3.6f * 0.9f, 6f, 14f);
            float turn = route != null ? Mathf.InverseLerp(10f, 60f, route.TurnAngleAhead(12f)) : 0f;
            return Mathf.Lerp(straight, Mathf.Min(straight, 4f), turn);
        }
    }

    private Vector3? SteeringTarget()
    {
        if (route != null)
        {
            Vector3 point = route.LookaheadPoint(LookaheadDistance);
            // Sideways offset from the lane (passing an obstacle, dodging a pothole, pulling over).
            if (Mathf.Abs(egoLateral) > 0.01f)
                point += Vector3.Cross(Vector3.up, route.TangentAt(LookaheadDistance)) * egoLateral;
            return point;
        }
        Transform waypoint = GetCurrentSelfDrivingWaypoint();
        return waypoint != null ? waypoint.position : (Vector3?)null;
    }

    /// <summary>
    /// Pure-pursuit steering toward the route look-ahead point, plus the speed the route
    /// allows (slower before corners and when arriving). Returns false without a target.
    /// </summary>
    private bool RouteSteering(float cruiseKph, out float steering, out float targetSpeedKph, out string note)
    {
        steering = 0f;
        targetSpeedKph = 0f;
        note = "";
        Vector3? target = SteeringTarget();
        if (!target.HasValue)
            return false;

        Vector3 local = transform.InverseTransformPoint(target.Value);
        local.y = 0f;
        float alpha = Mathf.Atan2(local.x, local.z);
        float distance = Mathf.Max(local.magnitude, 1f);

        if (route != null)
        {
            // Pure pursuit: wheel angle that puts the rear axle on an arc through the target.
            steering = Mathf.Atan2(2f * wheelBase * Mathf.Sin(alpha), distance) * Mathf.Rad2Deg;
            float turnAhead = route.TurnAngleAhead(Mathf.Max(15f, CurrentSpeed / 3.6f * 3f));
            targetSpeedKph = Mathf.Lerp(cruiseKph, Mathf.Min(cornerSpeedKph, cruiseKph), Mathf.InverseLerp(10f, 60f, turnAhead));
            // Arrive gently: v = sqrt(2 a d) with a comfortable 2 m/s^2.
            float arrival = Mathf.Sqrt(2f * 2f * Mathf.Max(0f, route.RemainingDistance - destinationRadius * 0.5f)) * 3.6f;
            targetSpeedKph = Mathf.Min(targetSpeedKph, Mathf.Max(arrival, 3f));
            note = $" | route {route.RemainingDistance:F0} m left, lane err {route.LateralError(transform.position):+0.0;-0.0} m";
        }
        else
        {
            float headingError = alpha * Mathf.Rad2Deg;
            steering = headingError * llmSteerGain;
            targetSpeedKph = Mathf.Lerp(cruiseKph, Mathf.Min(llmTurnSpeedKph, cruiseKph), Mathf.InverseLerp(15f, 60f, Mathf.Abs(headingError)));
            note = $" | steer {headingError:+0;-0}° to WP {selfDrivingWaypointIndex + 1}";
        }

        // Target behind the car (e.g. started facing the wrong way): full lock, crawl.
        if (Mathf.Abs(alpha) > 100f * Mathf.Deg2Rad)
        {
            steering = Mathf.Sign(alpha) * maxSteerAngle;
            targetSpeedKph = Mathf.Min(targetSpeedKph, 6f);
        }

        steering = Mathf.Clamp(steering, -maxSteerAngle, maxSteerAngle);
        return true;
    }

    public float[] GetObstacleRanges(float maxDistance = 30f)
    {
        float[] ranges = new float[5];
        Vector3 origin = transform.position + Vector3.up * 0.8f;
        float[] angles = { -60f, -30f, 0f, 30f, 60f };
        for (int i = 0; i < angles.Length; i++)
        {
            Vector3 direction = Quaternion.AngleAxis(angles[i], transform.up) * transform.forward;
            ranges[i] = NearestObstacleDistance(origin, direction, maxDistance);
        }
        return ranges;
    }

    public float GetRearObstacleRange(float maxDistance = 10f)
    {
        return NearestObstacleDistance(transform.position + Vector3.up * 0.8f, -transform.forward, maxDistance);
    }

    /// <summary>Gap to the nearest road user behind the car (vehicles, people, animals); `extraWidth`
    /// widens the corridor (the tail swings sideways when reversing on a lock).</summary>
    private float RearRoadUserGap(float extraWidth = 0f) => RearRoadUserGap(extraWidth, out _);

    /// <summary>As above; `approach` (m/s) is how fast that road user is coming up behind us.</summary>
    private float RearRoadUserGap(float extraWidth, out float approach)
    {
        Vector3 back = -transform.forward;
        back.y = 0f;
        back.Normalize();
        TrafficWorld.FindLeader(transform.position, back, 0f, egoHalfWidth + 0.4f + extraWidth, 10f, egoHalfLength, this, out float gap, out TrafficActor behind);
        approach = behind != null ? Mathf.Max(0f, -Vector3.Dot(behind.velocity, back)) : 0f;
        return gap;
    }

    /// <summary>
    /// Whether to stop backing up (steering in degrees, which widens the tail corridor): something
    /// solid right behind the bumper, or a road user within 1.5 m plus 0.8 s of its own approach
    /// (a car driving up behind while we reverse closed the old fixed 1.5 m in a fraction of a second).
    /// Rule "outline": also somebody beside us or coming past, whom our outline would touch within the next metre.
    /// </summary>
    private bool RearBlockedForReversing(float steering)
    {
        if (InForce(RuleSwitch.Outline) && manoeuvres != null && !manoeuvres.FreeToBack(steering))
            return true;
        float gap = RearRoadUserGap(Mathf.Abs(steering) > 1f ? 0.6f : 0f, out float approach);
        return RearBumperClearance(6f) < 0.8f || gap < 1.5f + 0.8f * approach;
    }

    /// <summary>
    /// Free room (m) beside the front half of the car on one side (+1 right, -1 left), and diagonally
    /// ahead of that front corner. Backing up on a lock swings the nose sideways; with the nose up
    /// against the corner of what we are getting round, swinging it towards that side hit it.
    /// </summary>
    private float NoseSideClearance(float side)
    {
        Vector3 forward = Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        Vector3 across = right * side;
        float best = 5f;
        foreach (float along in new[] { egoHalfLength - 0.1f, egoHalfLength * 0.5f, 0f })
            foreach (float height in new[] { 0.45f, 0.8f })
            {
                Vector3 origin = transform.position + Vector3.up * height + forward * along + across * (egoHalfWidth - 0.15f);
                best = Mathf.Min(best, NearestObstacleDistance(origin, across, 5f) - 0.15f);
                if (along > egoHalfLength * 0.9f)
                    best = Mathf.Min(best, NearestObstacleDistance(origin, (forward + across).normalized, 5f) - 0.15f);
            }
        return Mathf.Max(0f, best);
    }

    /// <summary>Reversing steering (degrees) made safe for the nose: straight back while the side the
    /// nose would swing towards (opposite to the wheels) is within 0.9 m of something.</summary>
    private float SafeReverseSteer(float steering)
    {
        if (Mathf.Abs(steering) < 0.5f || NoseSideClearance(-Mathf.Sign(steering)) > 0.9f)
            return steering;
        return 0f;
    }

    /// <summary>
    /// Free distance (m) behind the rear bumper for backing up: rays from both rear corners and the
    /// middle, low and at bumper height. GetRearObstacleRange is one ray from the car's centre at 0.8 m,
    /// which misses low things (a parked two-wheeler, a bollard) and anything off the centre line,
    /// and measures from the middle of the car: reversing stopped 0.1 m short of what it did see.
    /// </summary>
    private float RearBumperClearance(float maxDistance, bool ignoreRoadUsers = false)
    {
        Vector3 back = -transform.forward;
        Vector3 right = transform.right;
        float best = maxDistance;
        foreach (float side in new[] { 0f, -(egoHalfWidth - 0.15f), egoHalfWidth - 0.15f })
            foreach (float height in new[] { 0.45f, 0.8f })
            {
                Vector3 origin = transform.position + Vector3.up * height + right * side;
                best = Mathf.Min(best, NearestObstacleDistance(origin, back, egoHalfLength + maxDistance, ignoreRoadUsers) - egoHalfLength);
            }
        return Mathf.Max(0f, best);
    }

    public Rigidbody Body => rb != null ? rb : GetComponent<Rigidbody>();

    // =========================================================
    // HEURISTIC AUTOPILOT
    // =========================================================

    private void GetSelfDrivingControls(out float steering, out float motor, out float brake)
    {
        float throttle;
        float braking;

        if (RouteComplete)
        {
            steering = 0f;
            motor = 0f;
            brake = brakeTorque;
            SelfDrivingStatus = "Destination reached";
            return;
        }

        if (DriveManoeuvre(out steering, out motor, out brake))
            return;

        // Pressing on but not moving (the nose against a kerb or wall halfway through turning round
        // on a narrow street): back up on the opposite lock, a three-point turn.
        if (SimClock.Now < egoTurnReverseUntil)
        {
            steering = SafeReverseSteer(egoTurnReverseSteer);
            motor = -0.45f * motorTorque;
            brake = 0f;
            if (RearBlockedForReversing(maxSteerAngle) || SignedSpeedKph < -6f)
            {
                motor = 0f;
                brake = SignedSpeedKph < -6f ? 0f : brakeTorque;
                if (SignedSpeedKph > -6f)
                    egoTurnReverseUntil = SimClock.Now;
            }
            SelfDrivingStatus = "Backing up to turn round";
            return;
        }

        // Boxed in right behind something we are trying to pass: back up a little, then go round.
        if (SimClock.Now < egoReverseUntil)
        {
            // Steer the other way while reversing so the nose swings towards the side we are
            // passing on (a three-point shuffle instead of backing straight out of the gap).
            float actual = route != null ? route.LateralError(transform.position) : 0f;
            float stillNeeded = egoLateralTarget - actual;
            // The tail swings the other way: only where there is room for it (on a narrow street
            // the kerb is a metre away, and the swing put the car on the footpath, into a house).
            ClampToRoad(0f, out float roomLeft, out float roomRight);
            float tailRoom = stillNeeded > 0f ? actual + roomLeft : roomRight - actual;
            bool backToLane = Mathf.Abs(egoLateralTarget) < Mathf.Abs(actual) - 0.4f;
            steering = !backToLane && Mathf.Abs(stillNeeded) > 0.4f && tailRoom > 1f ? -Mathf.Sign(stillNeeded) * maxSteerAngle * 0.45f : 0f;
            steering = SafeReverseSteer(steering);
            // Never back off the asphalt (the road's own width, not a main-road figure), and never
            // let the swing carry us more than 1.2 m sideways: on a narrow street it put the car
            // across at the far kerb, among the cars parked on the other side.
            if (!IsOnRoad || actual < -roomLeft - 0.3f || actual > roomRight + 0.3f ||
                Mathf.Abs(actual - egoReverseFromLateral) > ReverseSidewaysLimit)
                egoReverseUntil = SimClock.Now;
            motor = -0.45f * motorTorque;
            brake = 0f;
            bool rearBlocked = RearBlockedForReversing(steering);
            if (rearBlocked || SignedSpeedKph < -6f)
            {
                motor = 0f;
                brake = rearBlocked ? brakeTorque : 0f;
            }
            SelfDrivingStatus = "Backing up to get round an obstacle";
            return;
        }
        // Also when only the nose is blocked (e.g. stopped mid-turn next to a waiting truck)
        // while the path we are steering along is clear: reversing gives room to steer.
        bool noseBlocked = awarenessBodyGap < 1.2f && awarenessPathGap > awarenessBodyGap + 3f && !OutlineFree(2f);
        // Nose to nose with an oncoming vehicle on a narrow street: back off and let it through.
        bool headOnJam = roomLeader != null && roomLeader.IsVehicle && roomGap < 3f &&
            Vector3.Dot(roomLeader.Forward, transform.forward) < -0.5f;
        // Rule "backout": only if it is on us to back out, and then far enough (Manoeuvres does that). Until then we stand;
        // like this only after 20 s, when neither of us has been able to.
        bool waitForAnswer = headOnJam && InForce(RuleSwitch.BackOut) && roomLeader.owner is TrafficAgent;
        headOnJam &= !waitForAnswer;
        if (headOnJam)
        {
            egoPassing = false;
            egoLateralTarget = 0f;
            noseBlocked = true;
        }
        jamNote = "";
        // Overtaking rule 4: wedged within 3 m of something parked without a pass under way (it
        // crept up, or a pass was called off): back up to the waiting spot so a pass can start.
        bool wedged = !egoPassing && StaticLeader(roomLeader) && roomGap < 3f;
        // A cow or a person standing at our bumper (each waiting for the other in a crowded
        // market): after 12 s, back off a few metres so they have room to move on.
        bool liveStandoff = roomLeader != null &&
            (roomLeader.kind == ActorKind.Pedestrian || roomLeader.kind == ActorKind.Animal) &&
            roomGap < 2.5f && roomLeader.velocity.sqrMagnitude < 0.09f && CurrentSpeed < 1f;
        egoLiveStandoffSince = liveStandoff ? (egoLiveStandoffSince < 0f ? SimClock.Now : egoLiveStandoffSince) : -1f;
        if (egoLiveStandoffSince >= 0f && SimClock.Now - egoLiveStandoffSince > 12f)
            wedged = true;   // (reversing opens the gap, which resets the timer)
        if ((egoPassing && Mathf.Min(OutlineFree(3f) ? roomGap : awarenessBodyGap, roomGap) < 3f || noseBlocked || wedged || waitForAnswer) && CurrentSpeed < 1f)
        {
            if (egoJammedSince < 0f)
                egoJammedSince = SimClock.Now;
            else if (SimClock.Now - egoJammedSince > (waitForAnswer ? 20f : 1.5f))
            {
                // rearRange: free distance behind the bumper (see RearBumperClearance).
                float rearRange = RearBumperClearance(6f), rearUser = RearRoadUserGap();
                // Nose to nose with oncoming traffic someone has to give way: back off with a
                // metre or so behind us rather than freezing (the narrow-street standoff).
                bool clearBehind = headOnJam || waitForAnswer ? rearRange > 1f && rearUser > 1.5f : rearRange > 1.6f && rearUser > 4f;
                clearBehind &= !InForce(RuleSwitch.Outline) || manoeuvres == null || manoeuvres.FreeToBack(0f);
                if (clearBehind)
                {
                    egoReverseUntil = SimClock.Now + 4f;
                    egoJammedSince = -1f;
                    egoReverseFromLateral = route != null ? route.LateralError(transform.position) : 0f;
                }
                else
                {
                    jamNote = $" | can't back up: rear {rearRange:F1} m, road user {rearUser:F1} m";
                }
            }
        }
        else
        {
            egoJammedSince = -1f;
        }

        if (RouteSteering(heuristicCruiseKph, out steering, out float targetSpeed, out string note))
        {
            SelfDrivingStatus = (route != null ? "Following road route" : "Heading to waypoint") + note;
        }
        else
        {
            // No route: keep a vision-guided fallback.
            DetectionResponse lane = DetectionClient.LatestResponse;
            bool hasFreshLane = lane != null && lane.lane_found && lane.lane_confidence >= 0.5f &&
                Time.unscaledTime - DetectionClient.LatestResponseTime <= DetectionClient.LatestResponseMaxAgeSeconds;
            SelfDrivingStatus = hasFreshLane ? "No route; following lane markings" : "No route/lane; straight fallback";
            steering = hasFreshLane
                ? Mathf.Clamp((-lane.lane_offset * 0.65f - lane.lane_heading_error * 0.30f) * maxSteerAngle, -maxSteerAngle, maxSteerAngle)
                : 0f;
            targetSpeed = heuristicCruiseKph;
        }

        // Situation-dependent speed limits: zones, speed breakers, potholes, emergency vehicles.
        targetSpeed = Mathf.Min(targetSpeed, rulesSpeedLimitKph);
        bool plannerHold = false;
        if (driveMode == DriveMode.LLM && llmPlannerMode)
        {
            targetSpeed = Mathf.Min(targetSpeed, PlannerSpeedCapKph);
            plannerHold = targetSpeed < 0.5f;
        }
        string reason = awarenessReason;

        // Car-following (IDM) against everything ahead, plus the junction stop line.
        float v = CurrentSpeed / 3.6f;
        float accel = EgoIdm(targetSpeed / 3.6f, roomGap, roomLeaderSpeed);
        // Overtaking rule 2: wait about 6 m behind something parked, not at its bumper. A stopped
        // car cannot move sideways, so from closer it can no longer steer out when a gap comes
        // (from 4 m a full-lane pass ran out of room and stalled with the nose at the bumper).
        if (!egoPassing && StaticLeader(roomLeader) && !BesideOurLane(roomLeader))
            accel = Mathf.Min(accel, EgoIdm(targetSpeed / 3.6f, roomGap - WaitBehindParkedExtra, 0f));
        // Rule "standback": not quite as far behind a vehicle that stands there for another reason than the traffic ahead.
        else if (InForce(RuleSwitch.StandBack) && !egoPassing && roomLeader != null && roomLeader.IsVehicle && roomGap < 15f &&
                 roomLeader.velocity.sqrMagnitude < 0.09f && !manoeuvres.InQueue(roomLeader))
            accel = Mathf.Min(accel, EgoIdm(targetSpeed / 3.6f, roomGap - StandBackExtra, 0f));
        accel = Mathf.Min(accel, -OutlineBraking(v));
        if (!float.IsInfinity(awarenessJunctionGap))
        {
            accel = Mathf.Min(accel, EgoIdm(targetSpeed / 3.6f, awarenessJunctionGap, 0f));
            reason = JunctionStatus;
        }
        else if (roomGap < 25f && roomLeader != null)
        {
            reason = $"{(v < 0.3f ? "Stopped behind" : "Following")} {roomLeader.kind} at {roomGap:F1} m [{(roomLeader.transform != null ? roomLeader.transform.name : "?")}{(awarenessRayLimited ? ", ray" : "")}]";
        }

        // What the autopilot is asking for in about a second (its "speed command", for RL demos).
        lastExpertCommandKph = roomGap < 1.2f ? 0f : Mathf.Clamp((v + accel) * 3.6f, 0f, targetSpeed);

        // Motor and brakes deliver roughly 4.6 and 9 m/s^2 at full input.
        throttle = accel > 0f ? Mathf.Clamp01(accel / 4.6f) * 0.75f : 0f;
        braking = accel < 0f ? Mathf.Clamp01(-accel / 9f) : 0f;
        if (v > targetSpeed / 3.6f + 0.6f)
            throttle = 0f;

        // The planner said wait: hold the brake (IDM alone would creep off from standstill).
        if (plannerHold && CurrentSpeed < 3f)
        {
            throttle = 0f;
            braking = 1f;
        }

        // Something right at the bumper: full stop regardless.
        if (roomGap < 1.2f)
        {
            throttle = 0f;
            braking = 1f;
        }

        if (reason != null)
            SelfDrivingStatus = reason + note;
        if (Mathf.Abs(egoLateral) > 0.3f)
            SelfDrivingStatus += $" | offset {egoLateral:+0.0;-0.0} m{(egoPassing ? " (passing)" : "")}";
        if (!string.IsNullOrEmpty(egoPlanNote))
            SelfDrivingStatus += " | " + egoPlanNote;
        SelfDrivingStatus += jamNote;

        motor = throttle * motorTorque;
        brake = braking * brakeTorque;

        // Stalled: asking to drive on, nothing tracked in the way, yet not moving (something the
        // trackers do not see, usually a kerb or wall across the nose while turning round). After 2 s
        // back up for up to 2.5 s with the wheels the other way, if there is room behind.
        // Also when held at the gap-keeping distance by scenery the ray sees (a wall or kerb across
        // our nose, no road user in the way) while the route wants us to keep turning.
        bool turning = Mathf.Abs(steering) > maxSteerAngle * 0.5f;
        // (Rule "turnround": also when there is a road user farther off, beyond the wall.)
        bool sceneryAhead = awarenessRayLimited && (roomLeader == null || InForce(RuleSwitch.TurnRound)) && roomGap < 4f && float.IsInfinity(awarenessJunctionGap);
        bool stalled = CurrentSpeed < 0.5f && turning && ((throttle > 0.15f && roomGap > 2.5f) || sceneryAhead);
        egoStalledFor = stalled ? egoStalledFor + Time.fixedDeltaTime : 0f;
        if (egoStalledFor > 2f && RearBumperClearance(6f) > 1.5f && RearRoadUserGap(0.6f) > 2.5f)
        {
            egoStalledFor = 0f;
            egoTurnReverseUntil = SimClock.Now + 2.5f;
            egoTurnReverseSteer = -Mathf.Sign(steering) * maxSteerAngle;
        }
    }

    private float egoStalledFor, egoTurnReverseUntil, egoTurnReverseSteer;

    // =========================================================
    // RULES OF ROUND 2 (RuleSwitch): THE REAL OUTLINE, AND SLOW MANOEUVRES (Manoeuvres.cs)
    // =========================================================

    /// <summary>How fast (m/s) the planned sideways offset moves.</summary>
    public const float SidewaysSpeed = 1.2f;
    /// <summary>Speed (km/h) of a pass, while pulling out and between parked things, where our real outline has 0.5 m to spare on both sides, or 0.3 m (rule "outline").</summary>
    private const float RoomyPassKph = 12f, ClosePassKph = 9.5f;
    /// <summary>Extra distance (m) on top of the IDM minimum gap behind a standing vehicle (rule "standback").</summary>
    private const float StandBackExtra = 2f;

    [KeptBetweenDrives] private Manoeuvres manoeuvres;   // (forgets by itself: BeginSeededDrive, RestartRouteFrom)

    // The room ahead that our rules and the shield go by: awarenessGap and its leader or, with rule "outline", what our real
    // outline meets on the way we are steering. (What the policy observes, awarenessGap and so on, stays as it was trained.)
    private float roomGap = float.PositiveInfinity, roomLeaderSpeed;
    private TrafficActor roomLeader;

    /// <summary>
    /// Is this rule on, and may it act? Never while the policy is being trained or demonstrations for it are recorded: those
    /// stay as they were.
    /// </summary>
    public bool InForce(RuleSwitch.Rule rule) => rule && (driveMode != DriveMode.RL || (!RLTrainingActive && SimClock.Now > ExpertPlanningUntil));

    private bool AnyManoeuvreRule => InForce(RuleSwitch.Outline) || InForce(RuleSwitch.WayRound) || InForce(RuleSwitch.TurnRound) ||
        InForce(RuleSwitch.SafeEntry) || InForce(RuleSwitch.StandBack) || InForce(RuleSwitch.HandOver) || InForce(RuleSwitch.BackOut) ||
        InForce(RuleSwitch.Ambulance);

    /// <summary>A slow manoeuvre has the car.</summary>
    private bool Manoeuvring => manoeuvres != null && AnyManoeuvreRule && manoeuvres.Driving;

    /// <summary>Rule "outline": our real outline has this many metres free on the way we are steering, whatever the corridors say.</summary>
    private bool OutlineFree(float metres) => InForce(RuleSwitch.Outline) && manoeuvres.Free >= metres;

    /// <summary>
    /// Rule "outline": how hard (m/s2) to brake so as not to touch what our real outline is about to meet, to stand while
    /// somebody squeezes past us, or to go at walking pace (5 km/h) while somebody drives beside us before a bend to his side;
    /// -100 when there is no need.
    /// </summary>
    private float OutlineBraking(float speed)
    {
        if (!InForce(RuleSwitch.Outline))
            return -100f;
        float needed = manoeuvres.BrakingNeeded(speed);
        return needed > 2.5f ? Mathf.Min(needed, 8f) : manoeuvres.SqueezesPast != null ? 4f : manoeuvres.BesideInBend && speed > 1.4f ? 3f : -100f;
    }

    /// <summary>The fastest the place, the people beside us and the planner allow just now.</summary>
    public float MostKph => Mathf.Min(rulesSpeedLimitKph, driveMode == DriveMode.LLM && llmPlannerMode ? PlannerSpeedCapKph : float.PositiveInfinity);

    /// <summary>Metres behind our bumper to something solid that is no road user (at most 6).</summary>
    public float SolidBehind() => RearBumperClearance(6f, ignoreRoadUsers: true);

    /// <summary>Our own entry in the list of road users.</summary>
    public TrafficActor Actor => egoActor;

    /// <summary>For JamMeter: who keeps us from passing.</summary>
    public void NotePassBlocker(TrafficActor who)
    {
        egoActor.passBlocker = null;
        egoActor.NotePassBlocker(who);
    }

    /// <summary>Turns what a slow manoeuvre wants, if there is one, into wheel angle, motor and brake.</summary>
    private bool DriveManoeuvre(out float steering, out float motor, out float brake)
    {
        steering = motor = brake = 0f;
        if (!AnyManoeuvreRule || !manoeuvres.Drive(PassAuthorized && !Yielding, out float tan, out float speed, out string note))
            return false;
        // The older ways of backing up, and a pass that was under way, give way to it.
        egoReverseUntil = egoTurnReverseUntil = egoJammedSince = egoLiveStandoffSince = -1f;
        egoStalledFor = 0f;
        egoPassing = false;

        steering = Mathf.Clamp(Mathf.Atan(tan) * Mathf.Rad2Deg, -maxSteerAngle, maxSteerAngle);
        float v = SignedSpeedKph / 3.6f, way = speed != 0f ? Mathf.Sign(speed) : Mathf.Sign(v);
        float now = v * way, wanted = Mathf.Abs(speed);
        float accel = Mathf.Clamp(wanted > now ? 3f * (wanted - now) : 6f * (wanted - now), -8f, 1.8f);
        if (wanted > 0.05f && Mathf.Abs(now) < 0.1f)
            accel = 1.5f;   // enough to get going
        if (now < -0.1f || (wanted < 0.05f && now < 0.3f))
            brake = brakeTorque;   // still rolling the other way; or to be held
        else if (accel < 0f)
            brake = Mathf.Clamp01(-accel / 9f) * brakeTorque;
        else
            motor = way * Mathf.Clamp01(accel / 4.6f) * motorTorque;
        lastExpertCommandKph = Mathf.Max(0f, speed * 3.6f);
        SelfDrivingStatus = note;
        return true;
    }

    // =========================================================
    // TRAFFIC AWARENESS (signals, junctions, hazards, other road users)
    // =========================================================

    private TrafficActor egoActor;
    private float egoHalfLength = 2.4f, egoHalfWidth = 0.95f;
    private bool awarenessRayLimited;
    private string egoPlanNote = "";
    private float egoPassMinimal;
    private float awarenessPathGap = float.PositiveInfinity;
    private float egoLateral, egoLateralTarget, egoPassOffset;
    private float egoPassStuckSince = -1f;
    private bool egoPassing;
    /// <summary>The parked thing the current pass goes round (see PlanEgoLateral).</summary>
    private TrafficActor egoPassLeader;
    /// <summary>How far the current pass relaxed its clearances (0 normal, 1 tightest; see PlanEgoLateral).</summary>
    private float egoSqueeze;
    private const float SqueezeAfter = 5f, SqueezeFull = 15f, EgoSqueezeKph = 6f;
    /// <summary>Extra distance (m) on top of the IDM minimum gap at which to wait behind something parked.</summary>
    private const float WaitBehindParkedExtra = 3.5f;
    private float egoBlockedSince = -1f;
    private float nextEgoPlan;
    private float egoYieldUntil;
    /// <summary>As EmergencyBehind, and 4 s longer: the policy sees a limit of 5 km/h then, as it did in training.</summary>
    private float emergencyUntil;
    /// <summary>We make way: told to by the planner, or for the ambulance that rule "ambulance" chose (without the rule for any siren behind us).</summary>
    private bool Yielding => SimClock.Now < egoYieldUntil || (InForce(RuleSwitch.Ambulance) && manoeuvres != null && manoeuvres.MakingWayFor != null);
    private JunctionControl junctionInside;

    private float awarenessGap = float.PositiveInfinity;
    private float awarenessLeaderSpeed;
    private TrafficActor awarenessLeader;
    private float awarenessJunctionGap = float.PositiveInfinity;
    private float awarenessSpeedLimitKph = float.PositiveInfinity;
    /// <summary>The limit our rules go by: the same, except that rule "ambulance" judges for itself when to make way.</summary>
    private float rulesSpeedLimitKph = float.PositiveInfinity;
    private string awarenessReason;
    private float approachLimitKph = float.PositiveInfinity;
    private float awarenessBodyGap = float.PositiveInfinity;

    // What the car currently perceives (also the RL agent's situational observations).
    /// <summary>Bumper gap (m) to the nearest road user ahead along where we are steering (infinity if none).</summary>
    public float AwarenessGap => awarenessGap;
    /// <summary>That road user's speed along our heading (m/s).</summary>
    public float AwarenessLeaderSpeed => awarenessLeaderSpeed;
    public TrafficActor AwarenessLeader => awarenessLeader;
    /// <summary>Distance (m) to where we must stop for a junction or signal (infinity if free to go).</summary>
    public float AwarenessJunctionGap => awarenessJunctionGap;
    /// <summary>Speed limit (km/h) from zones, hazards, emergency vehicles and junction approaches.</summary>
    public float AwarenessSpeedLimitKph => awarenessSpeedLimitKph;
    /// <summary>The speed the autopilot is asking for in about a second (a training label for typed-decision models).</summary>
    public float ExpertCommandKph => lastExpertCommandKph;
    /// <summary>The autopilot is backing up to get round something.</summary>
    public bool ExpertReversing => SimClock.Now < egoReverseUntil;
    private float egoReverseUntil = -1f;
    private float egoReverseFromLateral;
    /// <summary>Most a back-up may move the car sideways (m) before it stops.</summary>
    private const float ReverseSidewaysLimit = 1.2f;
    private float egoJammedSince = -1f;
    private string jamNote = "";
    private float egoLiveStandoffSince = -1f;

    /// <summary>Junction ahead and what it means for us (signal colour, yielding), empty when none.</summary>
    public string JunctionStatus { get; private set; } = "";
    public string SignalAhead { get; private set; } = "none";
    public float SignalDistance { get; private set; } = -1f;
    public string ZoneName { get; private set; } = "";
    public string HazardAhead { get; private set; } = "none";
    public bool EmergencyBehind { get; private set; }
    public float EgoLateralOffset => egoLateral;

    private void RegisterEgo()
    {
        foreach (BoxCollider box in GetComponentsInChildren<BoxCollider>())
        {
            Vector3 size = Vector3.Scale(box.size, box.transform.lossyScale);
            egoHalfLength = Mathf.Clamp(size.z * 0.5f, 1.5f, 3f);
            egoHalfWidth = Mathf.Clamp(size.x * 0.5f, 0.7f, 1.2f);
            break;
        }
        egoActor = TrafficWorld.Register(transform, ActorKind.Ego, egoHalfLength, egoHalfWidth, this);
    }

    void OnDestroy() => TrafficWorld.Unregister(egoActor);

    /// <summary>Runs each physics step in the autonomous modes: what is ahead, junction rules, sideways plan.</summary>
    /// <summary>Nearest road user on the route ahead (curved corridor at the current lane offset).</summary>
    private void FindRouteLeader(out float gap, out TrafficActor leader)
    {
        gap = float.PositiveInfinity;
        leader = null;
        float corridor = egoHalfWidth + 0.35f;
        foreach (TrafficActor actor in TrafficWorld.Actors)
        {
            if (actor.transform == null || actor.owner == (object)this)
                continue;
            float best = RouteGapTo(actor, actor.Position, corridor);
            if (!actor.IsVehicle && actor.velocity.sqrMagnitude > 0.04f)
                best = Mathf.Min(best, RouteGapTo(actor, actor.Position + actor.velocity * 1.5f, corridor));
            if (best < gap)
            {
                gap = best;
                leader = actor;
            }
        }
    }

    private float RouteGapTo(TrafficActor actor, Vector3 actorPosition, float corridor)
    {
        Vector3 actorForward = actor.transform.forward;
        actorForward.y = 0f;
        actorForward = actorForward.sqrMagnitude > 0.0001f ? actorForward.normalized : Vector3.forward;
        Vector3 actorRight = Vector3.Cross(Vector3.up, actorForward);
        foreach ((Vector3 point, float distance, Vector3 tangent) in route.PointsAhead(45f))
        {
            Vector3 right = Vector3.Cross(Vector3.up, tangent);
            Vector3 offset = actorPosition - (point + right * egoLateral);
            offset.y = 0f;
            float along = Vector3.Dot(offset, tangent);
            if (Mathf.Abs(along) > 1.5f || distance + along <= 0f)
                continue;
            float lateralExtent = Mathf.Abs(Vector3.Dot(actorForward, right)) * actor.halfLength + Mathf.Abs(Vector3.Dot(actorRight, right)) * actor.halfWidth;
            if (Mathf.Abs(Vector3.Dot(offset, right)) > corridor + lateralExtent)
                continue;
            float alongExtent = Mathf.Abs(Vector3.Dot(actorForward, tangent)) * actor.halfLength + Mathf.Abs(Vector3.Dot(actorRight, tangent)) * actor.halfWidth;
            return Mathf.Max(0f, distance + along - alongExtent - egoHalfLength);
        }
        return float.PositiveInfinity;
    }

    private void UpdateEgoAwareness()
    {
        Vector3 position = transform.position;
        Vector3 forward = transform.forward;
        forward.y = 0f;
        forward.Normalize();
        float v = CurrentSpeed / 3.6f;

        // Leader: road users in TrafficWorld (predicting people/animals stepping in), Map's
        // legacy traffic, and a forward ray for anything else solid.
        // Look along where we are steering to (the lane plus any sideways offset), not just
        // straight ahead, so passing an obstacle does not stop us behind it.
        float steerOffset = route != null ? Mathf.Clamp(egoLateral - route.LateralError(position), -4.5f, 4.5f) : 0f;
        // The RL policy places the car itself: look straight ahead of where the car actually is
        // (so pulling out round a parked car sees the clear lane, not the obstacle in our lane).
        if (driveMode == DriveMode.RL && !rlTactical && SimClock.Now > ExpertPlanningUntil)
            steerOffset = 0f;
        // Squeezing between parked things (a pass with relaxed clearances): a narrower corridor, or
        // the parked car beside the gap stops us as if it were in the way. Moving road users are
        // still predicted into it, and the speed is held to a crawl below.
        float squeezing = egoPassing ? egoSqueeze : 0f;
        TrafficWorld.FindLeader(position, forward, steerOffset, egoHalfWidth + Mathf.Lerp(0.35f, 0.12f, squeezing), 45f, egoHalfLength, this,
            out float gap, out TrafficActor leader, predictSeconds: 1.5f, predictVehicles: true);
        // Through a turn the straight-ahead corridor sweeps across the cross street (and sees
        // cars waiting there); follow the curve of the route instead.
        if (route != null && (route.TurnAngleAhead(25f) > 15f || Vector3.Angle(forward, route.TangentAtProgress) > 15f))
            FindRouteLeader(out gap, out leader);
        // Something parked wholly beside our lane (a closed lane, a two-wheeler at the kerb) caught
        // only because the car sits a few degrees off the lane direction: the pass planner (which
        // works in the lane's frame) sees nothing to go round, so stopping for it meant waiting for
        // ever. Look again along the lane itself, with a corridor no wider than BesideOurLane allows.
        // The body and nose checks below still stop us before any real contact.
        if (route != null && !egoPassing && BesideOurLane(leader))
            TrafficWorld.FindLeader(position, route.TangentAtProgress, steerOffset, egoHalfWidth + 0.25f, 45f, egoHalfLength, this,
                out gap, out leader, predictSeconds: 1.5f, predictVehicles: true);
        awarenessPathGap = gap;
        // Safety net: anything right in front of the car's own footprint.
        // Along where we are steering (mid-turn the nose points across the cross street).
        Vector3 bodyDirection = forward;
        Vector3? steerTarget = SteeringTarget();
        if (steerTarget.HasValue)
        {
            Vector3 toTarget = steerTarget.Value - position;
            toTarget.y = 0f;
            if (toTarget.sqrMagnitude > 1f && Vector3.Angle(toTarget, forward) < 50f)
                bodyDirection = toTarget.normalized;
        }
        TrafficWorld.FindLeader(position, bodyDirection, 0f, egoHalfWidth + 0.1f, 3f, egoHalfLength, this, out float bodyGap, out TrafficActor bodyLeader);
        // ...and straight off the nose for imminent contact (a corner we are steering past).
        TrafficWorld.FindLeader(position, forward, 0f, egoHalfWidth + 0.05f, 1f, egoHalfLength, this, out float noseGap, out TrafficActor noseLeader);
        if (noseGap < 0.4f && noseGap < bodyGap)
        {
            bodyGap = noseGap;
            bodyLeader = noseLeader;
        }
        awarenessBodyGap = bodyGap;
        // Steering back into the lane at low speed angles this check sharply and can clip a closed
        // lane or stall right beside ours; only imminent contact counts for those.
        if (bodyGap < 1.2f && bodyGap < gap && (bodyGap < 0.4f || !BesideOurLane(bodyLeader)))
        {
            gap = bodyGap;
            leader = bodyLeader;
        }
        float leaderSpeed = leader != null ? Mathf.Max(0f, Vector3.Dot(leader.velocity, forward)) : 0f;
        float legacy = NearestVehicleInPathDistance - egoHalfLength - 2.2f;
        awarenessRayLimited = false;
        if (legacy < gap)
        {
            gap = Mathf.Max(0f, legacy);
            leaderSpeed = 0f;
            awarenessRayLimited = true;
        }
        // Road users are covered above along the steered corridor (so a parked car we are
        // pulling out round does not stop us); the ray is for anything else solid.
        float ray = ForwardObstacleDistance(15f, ignoreRoadUsers: true);
        if (ray < 14.9f && ray - egoHalfLength < gap)
        {
            gap = Mathf.Max(0f, ray - egoHalfLength);
            leaderSpeed = 0f;
            awarenessRayLimited = true;
        }
        awarenessGap = gap;
        awarenessLeader = leader;
        awarenessLeaderSpeed = leaderSpeed;

        // Speed limits from the situation.
        float limit = float.PositiveInfinity;
        awarenessReason = null;
        float zoneLimit = TrafficWorld.ZoneSpeedLimit(position, out string zone);
        ZoneName = zone ?? "";
        if (zoneLimit < limit)
        {
            limit = zoneLimit;
            awarenessReason = $"{zone}: {zoneLimit:F0} km/h";
        }
        HazardAhead = "none";
        if (TrafficWorld.HazardAhead(position, forward, 0f, 6f, 16f, HazardKind.SpeedBreaker, out float breaker) != null)
        {
            float slow = Mathf.Lerp(8f, 30f, Mathf.InverseLerp(3f, 16f, breaker));
            if (slow < limit) { limit = slow; awarenessReason = $"Speed breaker in {breaker:F0} m"; }
            HazardAhead = $"speed breaker {breaker:F0} m";
        }
        if (TrafficWorld.HazardAhead(position, forward, 0f, egoHalfWidth + 0.2f, 14f, HazardKind.Pothole, out float pothole) != null)
        {
            if (12f < limit) { limit = 12f; awarenessReason = $"Pothole in lane in {pothole:F0} m"; }
            HazardAhead = $"pothole {pothole:F0} m";
        }
        EmergencyBehind = TrafficWorld.EmergencyBehind(position, forward, 45f, this) != null;
        if (EmergencyBehind)
            emergencyUntil = SimClock.Now + 4f;
        bool judgesItself = InForce(RuleSwitch.Ambulance);
        if (EmergencyBehind && !judgesItself)
            egoYieldUntil = emergencyUntil;
        // Edging round something close ahead: walking pace until we are actually out beside it.
        // (Rule "outline": faster where our real outline has room to spare for the next 10 m: 0.5 m on both sides, or at least 0.3 m.)
        float roomyKph = 0f;
        if (egoPassing && InForce(RuleSwitch.Outline) && manoeuvres != null)
            roomyKph = manoeuvres.RoomAt(RoomyPassKph / 3.6f, 10f, 0.5f) ? RoomyPassKph : manoeuvres.RoomAt(ClosePassKph / 3.6f, 10f, 0.3f) ? ClosePassKph : 0f;
        float edgingKph = Mathf.Max(8f, roomyKph), squeezeKph = Mathf.Max(EgoSqueezeKph, roomyKph);
        if (egoPassing && route != null && gap < 12f && Mathf.Abs(egoLateralTarget - route.LateralError(position)) > 0.4f && limit > edgingKph)
        {
            limit = edgingKph;
            awarenessReason = "Edging out round an obstacle";
        }
        if (squeezing > 0.05f && limit > squeezeKph)
        {
            limit = squeezeKph;
            awarenessReason = "Squeezing past parked vehicles";
        }
        float peopleLimit = PeopleClearanceLimit(position, forward, out string peopleNote);
        if (peopleLimit < limit)
        {
            limit = peopleLimit;
            awarenessReason = peopleNote;
        }
        float ownLimit = limit;
        if (SimClock.Now < Mathf.Max(emergencyUntil, egoYieldUntil))
        {
            if (limit >= 5f && !judgesItself)
                awarenessReason = "Yielding to emergency vehicle";
            limit = Mathf.Min(limit, 5f);
        }
        awarenessSpeedLimitKph = limit;

        awarenessJunctionGap = JunctionStopGap(position, forward, v);
        if (approachLimitKph < awarenessSpeedLimitKph)
        {
            awarenessSpeedLimitKph = approachLimitKph;
            awarenessReason ??= $"Approaching {SignalAhead}";
        }

        // (Rule "ambulance": what the policy sees stays as it was; the rules make way when it helps the ambulance.)
        rulesSpeedLimitKph = judgesItself ? Mathf.Min(ownLimit, approachLimitKph) : awarenessSpeedLimitKph;
        if (AnyManoeuvreRule)
        {
            manoeuvres ??= new Manoeuvres(this);
            manoeuvres.Look(Mathf.Min(legacy, ray < 14.9f ? ray - egoHalfLength : float.PositiveInfinity));
            if (RuleSwitch.Outline)
                manoeuvres.Correct(ref gap, ref leader, ref leaderSpeed);
        }
        if (judgesItself)
        {
            float yieldingKph = manoeuvres.MakeWay() ? manoeuvres.MakeWayKph : 5f;
            if (Yielding && rulesSpeedLimitKph >= yieldingKph)
            {
                rulesSpeedLimitKph = yieldingKph;
                awarenessReason = "Yielding to emergency vehicle";
            }
        }
        roomGap = gap;
        roomLeader = leader;
        roomLeaderSpeed = leaderSpeed;

        if (driveMode == DriveMode.RL && rlTactical && SimClock.Now > ExpertPlanningUntil)
            UpdateRLOvertakeRule(leader, gap, leaderSpeed);
        if (Manoeuvring)
        {
            // The manoeuvre steers; what comes after it starts from where the car is then.
            egoPassing = false;
            egoLateralTarget = 0f;
            egoLateral = route != null ? Mathf.Clamp(route.LateralError(position), -TacticalMaxOffset, TacticalMaxOffset) : 0f;
        }
        else if (driveMode == DriveMode.RL && rlTactical && SimClock.Now > ExpertPlanningUntil && !RLOvertakeRuleActive)
        {
            // Tactical RL: the policy sets egoLateralTarget itself (GetTacticalControls).
            egoPassing = false;
        }
        else if (driveMode == DriveMode.RL && rlTactical && SimClock.Now > ExpertPlanningUntil)
        {
            // Overtaking rule in charge: plan the pass exactly as the autopilot does.
            if (SimClock.Now >= nextEgoPlan)
            {
                nextEgoPlan = SimClock.Now + 0.25f;
                PlanEgoLateral(position, gap, leader, leaderSpeed);
                HoldBesideStatic(position);
            }
        }
        else if (driveMode == DriveMode.RL && SimClock.Now > ExpertPlanningUntil)
        {
            // The RL policy steers itself: perceive along our own lane, no planned offsets
            // (unless the autopilot is supplying the actions for demonstrations).
            egoLateralTarget = 0f;
            egoPassing = false;
        }
        else if (SimClock.Now >= nextEgoPlan)
        {
            nextEgoPlan = SimClock.Now + 0.25f;
            PlanEgoLateral(position, gap, leader, leaderSpeed);
            HoldBesideStatic(position);
        }
        egoLateral = Mathf.MoveTowards(egoLateral, egoLateralTarget, SidewaysSpeed * Time.fixedDeltaTime);
        NoteWait();
    }

    // For JamMeter: who made JunctionStopGap and PeopleClearanceLimit stop the car last (null: the signal).
    private TrafficActor junctionBlocker, personBeside;

    /// <summary>
    /// For JamMeter: what keeps the car from driving on, read off what this step has just found out, by the same rule for
    /// every driver: the stop line or whatever is ahead, whichever is nearer, if it is within 8 m (the autopilot stops 2.5 to
    /// 6 m short, the policy where it likes), or somebody at our side we have to stop for. Decides nothing itself.
    /// </summary>
    private void NoteWait()
    {
        const float near = 8f;
        if (awarenessJunctionGap < near && awarenessJunctionGap <= awarenessGap)
            egoActor.NoteWait(junctionBlocker != null ? WaitReason.Junction : WaitReason.RedLight, junctionBlocker);
        else if (awarenessSpeedLimitKph < 0.5f)
            egoActor.NoteWait(WaitReason.Person, personBeside);
        else if (awarenessGap > near)
            egoActor.NoteWait(WaitReason.Nothing);
        else if (awarenessRayLimited || awarenessLeader == null)
            egoActor.NoteWait(WaitReason.Leader);   // something solid that is no road user
        else if (awarenessLeader.IsParked && egoActor.passBlocker != null && (driveMode != DriveMode.RL || RLOvertakeRuleActive))
            egoActor.NoteWait(WaitReason.NoGap, egoActor.passBlocker);   // (the policy itself plans no passes)
        else
            egoActor.NoteWait(WaitReason.Leader, awarenessLeader);
    }

    /// <summary>
    /// Speed limit (km/h) for people and animals close beside the car or just off its path. The
    /// leader check only sees what is ahead in our corridor; in a market crowd most contacts were
    /// shoppers a few centimetres off the car's side as it crept along (they walk round a car that
    /// has stopped and it then pulls away, or step towards it as it passes). Crawl when someone is
    /// close alongside, stop for someone stepping towards the body.
    /// </summary>
    private float PeopleClearanceLimit(Vector3 position, Vector3 forward, out string note)
    {
        note = null;
        float limit = float.PositiveInfinity;
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        foreach (TrafficActor actor in TrafficWorld.Actors)
        {
            if (actor.transform == null || (actor.kind != ActorKind.Pedestrian && actor.kind != ActorKind.Animal))
                continue;
            Vector3 offset = actor.Position - position;
            offset.y = 0f;
            float along = Vector3.Dot(offset, forward);
            if (along < -egoHalfLength + 0.3f || along > egoHalfLength + PeopleLookAhead)
                continue;
            Vector3 actorForward = actor.Forward;
            Vector3 actorRight = Vector3.Cross(Vector3.up, actorForward);
            float lateralExtent = Mathf.Abs(Vector3.Dot(actorForward, right)) * actor.halfLength + Mathf.Abs(Vector3.Dot(actorRight, right)) * actor.halfWidth;
            float lateral = Vector3.Dot(offset, right);
            float clearance = Mathf.Abs(lateral) - egoHalfWidth - lateralExtent;
            if (clearance > 1.5f || clearance < -0.05f)
                continue;   // well clear, or in our path (the leader check stops for those)
            float closing = -Mathf.Sign(lateral) * Vector3.Dot(actor.velocity, right);   // > 0: moving towards our side
            // People walking along the footpath are no reason to slow down; on the carriageway (a
            // market, a crossing) or stepping off the kerb towards us they are.
            bool onFootpath = RoadNetwork.TryGetRoadInfo(actor.Position, out float actorFromCentre, out float roadHalf, out bool actorInJunction) &&
                !actorInJunction && actorFromCentre > roadHalf + 0.2f;
            if (onFootpath && closing < 0.3f)
                continue;
            bool beside = along < egoHalfLength + 0.5f;
            float allowed;
            // Seconds until they reach the side of the car at their present pace.
            float timeToPath = closing > 0.1f ? clearance / closing : float.PositiveInfinity;
            if (beside)
                // Someone walking at the car's side: stop (they walk round a stopped car); the
                // collision log showed shoppers stepping into a car crawling at 1-3 m/s.
                allowed = (clearance < 0.5f && closing > 0.15f) || (closing > 0.2f && timeToPath < 1f) ? 0f : clearance < 0.6f ? 4f : 8f;
            else
            {
                // Ahead: will they be in our path by the time we get there (jaywalkers stepping off
                // the kerb, a cow wandering across)? Then slow down early, not at the last metre.
                float ahead = Mathf.Max(0f, along - egoHalfLength);
                float timeToReach = ahead / Mathf.Max(CurrentSpeed / 3.6f, 0.5f);
                if (ahead < 4f && closing > 0.2f && timeToPath < 1.5f)
                    allowed = 3f;   // stepping across right in front of the bumper
                else if (clearance < 0.7f)
                    allowed = 6f;
                else if (timeToPath < timeToReach + 1.5f)
                    allowed = ahead < 6f ? 6f : 10f;
                else
                    continue;
            }
            if (allowed < limit)
            {
                limit = allowed;
                personBeside = actor;
                note = $"{actor.kind} {(beside ? "beside us" : "close to our path")} ({clearance:F1} m)";
            }
        }
        return limit;
    }

    private const float PeopleLookAhead = 12f;

    private float EgoIdm(float desired, float gap, float leaderSpeed)
    {
        const float maxAccel = 2.2f, comfort = 3f, maxDecel = 8f, headway = 1.4f, minGap = 2.5f;
        float v = CurrentSpeed / 3.6f;
        float free = maxAccel * (1f - Mathf.Pow(v / Mathf.Max(desired, 0.1f), 4f));
        if (float.IsInfinity(gap))
            return Mathf.Clamp(free, -maxDecel, maxAccel);
        float wanted = minGap + Mathf.Max(0f, v * headway + v * (v - leaderSpeed) / (2f * Mathf.Sqrt(maxAccel * comfort)));
        return Mathf.Clamp(free - maxAccel * Mathf.Pow(wanted / Mathf.Max(gap, 0.1f), 2f), -maxDecel, maxAccel);
    }

    /// <summary>Bumper distance to where we must stop for the next junction (infinity when we may go).</summary>
    private float JunctionStopGap(Vector3 position, Vector3 forward, float v)
    {
        JunctionStatus = "";
        SignalAhead = "none";
        SignalDistance = -1f;
        approachLimitKph = float.PositiveInfinity;
        if (TrafficWorld.Junctions.Count == 0)
            return float.PositiveInfinity;

        if (junctionInside != null && !junctionInside.Contains(position, 1f))
        {
            junctionInside.Release(this);
            junctionInside = null;
        }
        foreach (JunctionControl junction in TrafficWorld.Junctions)
            if (junction.Contains(position))
                junctionInside = junction;

        JunctionControl next = null;
        float distance = float.PositiveInfinity;
        Vector3 direction = forward;
        if (route != null)
        {
            foreach ((Vector3 point, float d, Vector3 tangent) in route.PointsAhead(40f))
            {
                foreach (JunctionControl junction in TrafficWorld.Junctions)
                {
                    if (junction != junctionInside && junction.Contains(point))
                    {
                        next = junction;
                        distance = d;
                        direction = tangent;
                        break;
                    }
                }
                if (next != null)
                    break;
            }
        }
        if (next == null)
            return float.PositiveInfinity;

        TrafficSignal.Light light = next.LightFor(direction);
        SignalDistance = distance;
        bool signalled = next.EffectiveMode == JunctionControl.Mode.Signal;
        SignalAhead = signalled ? light.ToString().ToLowerInvariant()
            : next.EffectiveMode == JunctionControl.Mode.BrokenSignal ? "broken signal" : "uncontrolled junction";
        // Without a working signal: slow down on the approach, negotiate at the entry.
        if (!signalled)
        {
            approachLimitKph = Mathf.Lerp(18f, heuristicCruiseKph, Mathf.Clamp01(distance / 25f));
            if (distance - egoHalfLength > 12f)
                return float.PositiveInfinity;
        }
        bool may = next.MayEnter(this, direction, 0.35f);
        // An amber we cannot stop for in comfort: go through.
        if (!may && light == TrafficSignal.Light.Amber && distance < v * v / (2f * 4f) + egoHalfLength + 1f)
            may = true;
        if (may)
            return float.PositiveInfinity;

        junctionBlocker = next.RefusedBy(this);
        JunctionStatus = next.EffectiveMode == JunctionControl.Mode.Signal
            ? $"Waiting at {light.ToString().ToLowerInvariant()} light ({distance:F0} m)" + (light == TrafficSignal.Light.Green ? $": {next.RefusalFor(this)}" : "")
            : $"Yielding at {SignalAhead} ({distance:F0} m): {next.RefusalFor(this)}";
        return Mathf.Max(0f, distance - egoHalfLength - 1.5f);
    }

    /// <summary>
    /// Sideways plan relative to the route lane: pull over for an ambulance, pass something
    /// slow or stopped through the next lane (or the oncoming lane on a narrow street, only
    /// when clear), dodge potholes, otherwise return to the lane centre.
    /// </summary>
    /// <summary>A parked or broken-down vehicle, stall or barrier (not a car queuing in traffic).</summary>
    private static bool StaticLeader(TrafficActor actor) =>
        actor != null && (actor.owner is StaticObstacle || actor.kind == ActorKind.Static);

    /// <summary>
    /// True for a static obstacle (parked object, closed lane, stall) that lies wholly outside our
    /// route lane, with room for the car beside it.
    /// </summary>
    /// <summary>
    /// True when `actor` is a stopped road user at the back of a queue (up to four long) whose front
    /// is held up by something parked or broken down in the lane.
    /// </summary>
    private static bool BehindParkedQueue(TrafficActor actor)
    {
        for (int i = 0; i < 4 && actor != null; i++)
        {
            if (actor.owner is StaticObstacle || actor.kind == ActorKind.Static)
                return i > 0;
            if (!(actor.owner is TrafficAgent agent) || actor.velocity.sqrMagnitude > 0.09f)
                return false;
            actor = agent.CurrentLeader;
        }
        return false;
    }

    private bool BesideOurLane(TrafficActor actor)
    {
        if (route == null || actor == null || !(actor.owner is StaticObstacle || actor.kind == ActorKind.Static))
            return false;
        Vector3 right = Vector3.Cross(Vector3.up, route.TangentAtProgress);
        Vector3 actorForward = actor.Forward;
        Vector3 actorRight = Vector3.Cross(Vector3.up, actorForward);
        float extent = Mathf.Abs(Vector3.Dot(actorForward, right)) * actor.halfLength +
            Mathf.Abs(Vector3.Dot(actorRight, right)) * actor.halfWidth;
        // Clear of our lane, and clear of where the car actually is: out at the kerb side (after a
        // pass, or squeezed over) a car parked "beside the lane" is straight ahead of us, and
        // treating it as beside the lane let us drive into it.
        float actorLateral = route.LateralError(actor.Position);
        float carLateral = route.LateralError(transform.position);
        return Mathf.Abs(actorLateral) - extent > egoHalfWidth + 0.3f &&
            Mathf.Abs(actorLateral - carLateral) - extent > egoHalfWidth + 0.2f;
    }

    /// <summary>
    /// Out of our lane (after a pass) with a closed lane or other static obstacle beside our lane
    /// on the other side, just ahead or alongside: don't cut back in yet. Merging swings the nose
    /// towards it, and stopped against it with traffic close behind there is no way out.
    /// </summary>
    private void HoldBesideStatic(Vector3 position)
    {
        if (route == null || egoPassing)
            return;
        float actual = route.LateralError(position);
        if (Mathf.Abs(actual) < 0.3f)
            return;
        // Only when the plan is to come back towards the lane.
        if (Mathf.Sign(egoLateralTarget) == Mathf.Sign(actual) && Mathf.Abs(egoLateralTarget) >= Mathf.Abs(actual))
            return;
        // Rule "outline": the same for anybody who stands beside us, judged by our real outline.
        if (InForce(RuleSwitch.Outline) && manoeuvres.StayOut(actual, egoLateralTarget))
        {
            egoLateralTarget = actual;
            egoPlanNote = "holding offset: the way back into the lane is not free yet";
            return;
        }
        Vector3 forward = route.TangentAtProgress;
        foreach (TrafficActor actor in TrafficWorld.Actors)
        {
            if (actor.transform == null || !StaticLeader(actor) || !BesideOurLane(actor))
                continue;
            Vector3 offset = actor.Position - position;
            offset.y = 0f;
            float along = Vector3.Dot(offset, forward);
            if (along < -(actor.halfLength + egoHalfLength) || along > actor.halfLength + 10f)
                continue;
            float side = route.LateralError(actor.Position);
            if (Mathf.Sign(side) == Mathf.Sign(actual))
                continue;
            // Only tight ones (a closed lane right beside ours); a car parked well clear at the
            // kerb is fine to merge back past.
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            Vector3 actorRight = Vector3.Cross(Vector3.up, actor.Forward);
            float extent = Mathf.Abs(Vector3.Dot(actor.Forward, right)) * actor.halfLength +
                Mathf.Abs(Vector3.Dot(actorRight, right)) * actor.halfWidth;
            if (Mathf.Abs(side) - extent - egoHalfWidth > 1f)
                continue;
            egoLateralTarget = actual;
            egoPlanNote = $"holding offset beside {actor.transform.name}";
            return;
        }
    }

    /// <summary>
    /// Adds a sideways pass offset if it stays within a lane's width of our lane and on the asphalt:
    /// past the room on our own side only towards the centre line (into the oncoming lane, which the
    /// planner then checks for oncoming traffic), never over the kerb.
    /// </summary>
    private static void AddPassCandidate(List<(float offset, bool oncoming)> candidates, float shift, float laneWidth,
        float roomLeft, float roomRight, float towardsCentre)
    {
        if (Mathf.Abs(shift) < 0.3f || Mathf.Abs(shift) > laneWidth * 0.95f)
            return;
        float room = shift > 0f ? roomRight : roomLeft;
        bool intoOncoming = Mathf.Abs(shift) > room + 0.05f;
        if (intoOncoming && Mathf.Sign(shift) != towardsCentre)
            return;
        candidates.Add((shift, intoOncoming));
    }

    private void PlanEgoLateral(Vector3 position, float gap, TrafficActor leader, float leaderSpeed)
    {
        egoActor.passBlocker = null;
        if (route == null || TrafficWorld.Actors.Count <= 1)
        {
            egoLateralTarget = 0f;
            return;
        }
        Vector3 forward = route.TangentAtProgress;
        Vector3 lanePoint = route.LookaheadPoint(0f);
        if (!RoadNetwork.TryGetRoadInfo(lanePoint, out float laneFromCentre, out float half, out bool lanePointInJunction))
        {
            egoLateralTarget = 0f;
            egoPlanNote = "plan: no road info";
            return;
        }
        float toCentre = laneFromCentre - egoHalfWidth - 0.25f;
        float toKerb = half - laneFromCentre - egoHalfWidth - 0.25f;
        float roomRight = Mathf.Max(0f, keepLeft ? toCentre : toKerb);
        float roomLeft = Mathf.Max(0f, keepLeft ? toKerb : toCentre);
        bool narrow = half < 5.5f;
        float laneWidth = narrow ? 2f * laneFromCentre : RoadNetwork.LaneWidth;
        float towardsCentre = keepLeft ? 1f : -1f;

        // Something static wholly beside our lane is nothing to go round (planning a pass round
        // the closed lane next to ours steers us into it).
        string besideNote = "";
        if (BesideOurLane(leader))
        {
            besideNote = "plan: beside lane " + (leader.transform != null ? leader.transform.name : "?");
            leader = null;
            gap = float.PositiveInfinity;
        }
        // Mid-pass the leader is looked for along the line we are steering to, which stops touching
        // the obstacle as soon as the planned offset grows, long before the car itself is out. The
        // planner then saw nothing parked ahead and (near a junction, or with the lane apparently
        // clear) called the pass off, the offset shrank, the obstacle came back, the pass was planned
        // again: twice a second, for ever, creeping up to the bumper (a fifth of the dev timeouts).
        // Until we are beside it, the thing we are passing is still what is ahead of us.
        if (egoPassing && egoPassLeader != null && egoPassLeader.transform != null && leader != egoPassLeader)
        {
            float passGap = Vector3.Dot(egoPassLeader.Position - position, forward) - egoPassLeader.halfLength - egoHalfLength;
            if (passGap > -1f && passGap < 30f && passGap < gap)
            {
                leader = egoPassLeader;
                gap = passGap;
                leaderSpeed = 0f;
            }
        }
        if (!egoPassing)
            egoPassLeader = null;

        // No lane changes in or close to a junction, except to get round something parked
        // (then only stay out of the box itself, as the traffic agents do).
        // A stopped car (or a short queue) waiting behind something parked: traffic never goes
        // round those, so the queue would wait for ever; treat it like the parked thing itself.
        bool queueBehindParked = leader != null && gap < 20f && BehindParkedQueue(leader);
        bool parkedAhead = (leader != null && (leader.owner is StaticObstacle || leader.kind == ActorKind.Static) && gap < 30f) || queueBehindParked;
        // Something parked just past a junction we are leaving (its centre behind us) is no reason
        // to wait: the dev runs had a fifth of the stuck routes waiting "near junction" behind a
        // parked car just round the corner. The corridor checks below still look for oncoming traffic.
        bool nearJunction = false, leavingJunction = false;
        foreach (JunctionControl junction in TrafficWorld.Junctions)
        {
            // Rule "pastjunction": out of the box with its centre behind us we are leaving it, whatever is ahead of us.
            if (InForce(RuleSwitch.PastJunction) && junction.Contains(position, 12f) && !junction.Contains(position) &&
                Vector3.Dot(junction.Centre - position, forward) < 0f)
            {
                leavingJunction = true;
                continue;
            }
            if (!junction.Contains(position, parkedAhead ? 3f : 12f))
                continue;
            if (parkedAhead && Vector3.Dot(junction.Centre - position, forward) < 0f)
                leavingJunction = true;
            else
                nearJunction = true;
        }
        if (lanePointInJunction && !leavingJunction)
            nearJunction = true;

        if (Yielding)
        {
            egoPassing = false;
            egoLateralTarget = InForce(RuleSwitch.Ambulance) && manoeuvres.MakingWayFor != null ? manoeuvres.MakeWayTo
                : -towardsCentre * (keepLeft ? roomLeft : roomRight);
            egoPlanNote = "plan: yielding";
            return;
        }
        if (nearJunction)
        {
            egoPassing = false;
            egoLateralTarget = 0f;
            egoPlanNote = parkedAhead ? "plan: near junction"
                : leader != null && gap < 6f && leader.velocity.sqrMagnitude < 0.1f && leader.owner is TrafficAgent jammed
                    ? $"plan: queue by junction {{{jammed.DebugState}}}" : besideNote.Length > 0 ? besideNote : "plan: by junction";
            return;
        }

        float desired = Mathf.Min(heuristicCruiseKph, rulesSpeedLimitKph) / 3.6f;
        // Parked / broken-down vehicles, barriers and stalls: plan to go round as soon as they are
        // in sight (stopping right behind them leaves no room to steer out).
        bool staticLeader = leader != null && (leader.owner is StaticObstacle || leader.kind == ActorKind.Static) && gap < 30f;
        bool slowLeader = staticLeader || (leader != null && gap < 20f &&
            (leaderSpeed < 1.5f || leader.kind >= ActorKind.Pedestrian || leaderSpeed < desired * 0.4f));
        // Don't overtake a queue that is waiting at a junction.
        if (!staticLeader && !queueBehindParked && SignalDistance >= 0f && SignalDistance < 40f && slowLeader)
        {
            slowLeader = false;
            if (leader != null && leaderSpeed < 0.3f && gap < 6f && leader.owner is TrafficAgent queued)
                besideNote = $"plan: queue at junction ({SignalDistance:F0} m) {{{queued.DebugState}}}";
        }
        egoBlockedSince = slowLeader ? (egoBlockedSince < 0f ? SimClock.Now : egoBlockedSince) : -1f;
        if (!slowLeader && !egoPassing)
            egoPlanNote = besideNote.Length > 0 || leader == null || gap > 30f ? besideNote
                : $"plan: not held up ({(leader.transform != null ? leader.transform.name : "?")} {gap:F1} m, {leaderSpeed:F1} m/s, {leader.kind}{(leader.owner is StaticObstacle ? " static" : "")})";
        float blockedPatience = staticLeader ? 0f : 2.5f;

        float actualLateral = route.LateralError(position);
        // Rule "entry": as long as we are on our side of the road, a pass over the centre line can still be called off.
        if (egoPassing && InForce(RuleSwitch.SafeEntry) && actualLateral * towardsCentre + egoHalfWidth < laneFromCentre &&
            manoeuvres.PassRefused(egoPassOffset, leader, gap, egoSqueeze > 0.5f, true, 0f, out TrafficActor comes) is string why)
        {
            egoPassing = false;
            egoLateralTarget = 0f;
            egoPlanNote = "pass called off: " + why;
            egoActor.NotePassBlocker(comes);
            return;
        }
        if (egoPassing)
        {
            TrafficWorld.FindLeader(position, forward, -actualLateral, egoHalfWidth + 0.3f, 20f, egoHalfLength, this, out float laneGap, out _);
            // Boxed in behind something parked: nose back in with a smaller gap (traffic in
            // that lane sees us and gives way), otherwise wait for a comfortable gap.
            bool boxedIn = staticLeader && gap < 8f && CurrentSpeed < 3.6f;
            bool laneClear = boxedIn
                ? laneGap > 6f && TrafficWorld.CorridorClear(position, forward, -actualLateral, egoHalfWidth + 0.2f, 3f, 3f, this, 1.2f)
                : laneGap > 14f && TrafficWorld.CorridorClear(position, forward, -actualLateral, egoHalfWidth + 0.3f, 6f, 4f, this, 1f);
            // Rule "entry": what we are passing is still in front of us, so the pass is not over, however far off it is.
            if (InForce(RuleSwitch.SafeEntry) && !boxedIn && leader != null && leader == egoPassLeader && gap > 0f)
                laneClear = false;
            // Oncoming vehicle while we are out: tuck in as far as the obstacle allows so both
            // can squeeze past (the other driver edges to their side too).
            bool headOn = leader != null && leader.IsVehicle && gap < 20f && Vector3.Dot(leader.Forward, forward) < -0.5f;
            if (headOn && !laneClear)
            {
                egoLateralTarget = egoPassMinimal;
                return;
            }
            // Out at the planned offset and still stopped behind what we are passing (it sits at an
            // angle, or is wider than its footprint says): widen the pass half a metre at a time.
            // A pass that has stalled behind something parked (a second obstacle in the passing line,
            // or the one we are passing): if we are out at the offset and right behind it, widen;
            // otherwise call the pass off and plan again from where we are.
            bool passStalled = staticLeader && gap < 12f && CurrentSpeed < 3f;
            egoPassStuckSince = passStalled ? (egoPassStuckSince < 0f ? SimClock.Now : egoPassStuckSince) : -1f;
            bool atOffset = egoPassOffset != 0f && Mathf.Abs(actualLateral - egoPassOffset) < 0.4f;
            if (egoPassStuckSince >= 0f && SimClock.Now - egoPassStuckSince > 4f && !(atOffset && gap < 4f))
            {
                egoPassStuckSince = -1f;
                egoPassing = false;
                egoPlanNote = "pass stalled, re-planning";
                return;
            }
            if (egoPassStuckSince >= 0f && SimClock.Now - egoPassStuckSince > 2f && atOffset && gap < 4f && CurrentSpeed < 1f)
            {
                egoPassStuckSince = -1f;
                float wider = egoPassOffset + Mathf.Sign(egoPassOffset) * 0.5f;
                float room = wider > 0f ? roomRight : roomLeft;
                bool intoOncoming = Mathf.Abs(wider) > room + 0.05f;
                bool allowed = Mathf.Abs(wider) <= laneWidth * 1.05f && (!intoOncoming || Mathf.Sign(wider) == towardsCentre) &&
                    TrafficWorld.CorridorClear(position, forward, wider - actualLateral, egoHalfWidth + 0.3f, 8f, intoOncoming ? 30f : 6f, this, intoOncoming ? 2.5f : 1.5f);
                if (allowed)
                {
                    egoPassOffset = wider;
                    egoPlanNote += $" widened {wider:+0.0;-0.0}";
                }
            }
            if (laneClear && (boxedIn || headOn || !(slowLeader && gap < 8f)))
            {
                egoPassing = false;
                egoLateralTarget = 0f;
            }
            else
            {
                egoLateralTarget = egoPassOffset;
            }
            return;
        }

        if (egoBlockedSince >= 0f && SimClock.Now - egoBlockedSince >= blockedPatience && !PassAuthorized)
            egoPlanNote = "plan: pass not authorised";
        if (egoBlockedSince >= 0f && SimClock.Now - egoBlockedSince >= blockedPatience && PassAuthorized)
        {
            // Held up behind something parked for a while: parked things never move, so waiting for
            // a roomier gap is waiting for ever. Accept tighter clearances, step by step (5 to 15 s),
            // and creep through at walking pace (see EgoSqueezeKph).
            float squeeze = staticLeader ? Mathf.InverseLerp(SqueezeAfter, SqueezeFull, SimClock.Now - egoBlockedSince) : 0f;
            float leaderMargin = Mathf.Lerp(0.65f, 0.3f, squeeze);
            float otherMarginExtra = Mathf.Lerp(0.5f, 0.25f, squeeze);
            float clearsMargin = Mathf.Lerp(0.4f, 0.2f, squeeze);
            float corridorMargin = Mathf.Lerp(0.3f, 0.12f, squeeze);
            float tuckRoom = Mathf.Lerp(2.5f, 1f, squeeze);
            var candidates = new List<(float offset, bool oncoming)>();
            // Out of our lane already (a pass called off, or the policy left us there) with the
            // obstacle on that side: getting back into our own lane is the way round.
            if (Mathf.Abs(actualLateral) > 1.2f)
                candidates.Add((0f, false));
            // The smallest sideways shift that clears the obstacle (a parked car half in the lane
            // needs a metre or two, not a whole lane). On every road: on a two-lane carriageway the
            // whole lane towards the kerb is often where the obstacle itself is.
            if (leader != null)
            {
                float leaderLateral = route.LateralError(leader.Position);
                float margin = leader.halfWidth + egoHalfWidth + leaderMargin;
                foreach (float shift in new[] { leaderLateral + margin, leaderLateral - margin }
                    .OrderBy(Mathf.Abs))
                    AddPassCandidate(candidates, shift, laneWidth, roomLeft, roomRight, towardsCentre);
            }
            egoPassMinimal = 0f;
            foreach ((float offset, bool oncoming) in candidates)
                if (offset != 0f) { egoPassMinimal = offset; break; }
            if ((keepLeft ? roomLeft : roomRight) >= laneWidth * 0.8f) candidates.Add((-towardsCentre * laneWidth, false));
            if ((keepLeft ? roomRight : roomLeft) >= laneWidth * 0.8f) candidates.Add((towardsCentre * laneWidth, false));
            // Last resort on any road: a whole lane over the centre line (the oncoming check below
            // decides whether it is safe).
            else candidates.Add((towardsCentre * laneWidth, true));
            egoPlanNote = "no pass:";
            for (int c = 0; c < candidates.Count; c++)
            {
                (float offset, bool oncoming) = candidates[c];
                float relative = offset - actualLateral;
                TrafficWorld.FindLeader(position, forward, relative, egoHalfWidth + corridorMargin, 40f, egoHalfLength, this, out float newGap, out TrafficActor newLeader);
                egoPlanNote += $" {offset:+0.0;-0.0}";
                bool newParked = newLeader != null && (newLeader.owner is StaticObstacle || newLeader.kind == ActorKind.Static);
                // An oncoming vehicle that has backed off and tucked in to let us through: not in
                // the way if there is real room beside it.
                bool givingWay = newLeader != null && newLeader.owner is TrafficAgent yielding && yielding.GivingWay &&
                    newLeader.velocity.sqrMagnitude < 0.25f &&
                    Mathf.Abs(offset - route.LateralError(newLeader.Position)) >= newLeader.halfWidth + egoHalfWidth + 0.15f;
                if (newParked && candidates.Count < 10)
                {
                    // Something else parked in that corridor (a second obstacle, a car parked
                    // opposite): try the shift that clears both, squeezing between them.
                    float otherLateral = route.LateralError(newLeader.Position);
                    float otherMargin = newLeader.halfWidth + egoHalfWidth + otherMarginExtra;
                    float between = otherLateral > offset ? otherLateral - otherMargin : otherLateral + otherMargin;
                    bool clearsLeader = leader == null ||
                        Mathf.Abs(between - route.LateralError(leader.Position)) >= leader.halfWidth + egoHalfWidth + clearsMargin;
                    bool known = false;
                    foreach ((float o, bool _) in candidates)
                        known |= Mathf.Abs(o - between) < 0.15f;
                    if (clearsLeader && !known)
                        AddPassCandidate(candidates, between, laneWidth, roomLeft, roomRight, towardsCentre);
                }
                if (InForce(RuleSwitch.SafeEntry))
                {
                    // Free for our outline until our lane is free again, nobody about to pass us, and out of the oncoming lane in time.
                    string refused = manoeuvres.PassRefused(offset, leader, gap, squeeze > 0.5f, false, SimClock.Now - egoBlockedSince, out TrafficActor by);
                    if (refused == null && !TrafficWorld.CorridorClear(position, forward, relative, egoHalfWidth + corridorMargin, 8f, 6f, this, 1.5f, out by))
                        refused = "busy";
                    if (refused != null)
                    {
                        egoActor.NotePassBlocker(by);
                        egoPlanNote += " " + refused;
                        continue;
                    }
                }
                // Moving traffic (or a person or animal) in that corridor: we need a clear run.
                // Parked things are judged below by whether we can get past ours before them.
                else if (!newParked && !givingWay && newGap < Mathf.Max(gap + 8f, 15f))
                {
                    egoActor.NotePassBlocker(newLeader);
                    egoPlanNote += $" gap {newGap:F0} {(newLeader != null && newLeader.transform != null ? newLeader.transform.name.Split(' ')[0] + "@" + route.LateralError(newLeader.Position).ToString("F1") + "/" + Vector3.Dot(newLeader.Position - position, forward).ToString("F1") : "?")}{(newLeader != null && newLeader.owner is TrafficAgent blockerAgent ? " {" + blockerAgent.DebugState + "}" : "")}";
                    continue;
                }
                // Something parked further up the other lane (staggered parking, a stopped bus):
                // go only if there is room to get past ours and tuck back in before it. Never
                // pull out next to a stationary queue.
                if (!InForce(RuleSwitch.SafeEntry) && newLeader != null && !givingWay && newLeader.velocity.sqrMagnitude < 1f)
                {
                    float roomNeeded = leader != null ? gap + 2f * leader.halfLength + 2f * egoHalfLength + tuckRoom : 30f;
                    if (newParked ? newGap < roomNeeded : newLeader.IsVehicle && newGap < 30f)
                    {
                        egoActor.NotePassBlocker(newLeader);
                        egoPlanNote += $" parked {newGap:F0}<{roomNeeded:F0} {newLeader.transform.name.Split(' ')[0]}@{route.LateralError(newLeader.Position):F1}";
                        continue;
                    }
                }
                TrafficActor inCorridor = null;
                if (!InForce(RuleSwitch.SafeEntry) && !TrafficWorld.CorridorClear(position, forward, relative, egoHalfWidth + corridorMargin, 8f, oncoming ? 50f : 6f, this, oncoming ? 2.5f : 1.5f, out inCorridor))
                {
                    egoActor.NotePassBlocker(inCorridor);
                    egoPlanNote += oncoming ? " oncoming" : " busy";
                    continue;
                }
                egoPlanNote = $"pass {offset:+0.0;-0.0}{(oncoming ? " via oncoming" : "")} round {(leader != null && leader.transform != null ? leader.transform.name : "?")}{(squeeze > 0f ? $" (squeeze {squeeze:F1})" : "")}";
                egoActor.passBlocker = null;
                egoSqueeze = squeeze;
                egoPassing = true;
                egoPassLeader = StaticLeader(leader) ? leader : null;
                egoPassOffset = offset;
                egoLateralTarget = offset;
                return;
            }
        }

        // Pothole in our wheel path: move within the lane if there is room and nobody alongside.
        RoadHazardInfo pothole = TrafficWorld.HazardAhead(position, forward, egoLateral, egoHalfWidth + 0.3f, 18f, HazardKind.Pothole, out _);
        if (pothole != null)
        {
            float side = Vector3.Dot(pothole.position - position, Vector3.Cross(Vector3.up, forward)) - egoLateral;
            float clearance = pothole.radius + egoHalfWidth + 0.3f;
            float target = egoLateral + side + (side > 0f ? -clearance : clearance);
            target = Mathf.Clamp(target, -roomLeft, roomRight);
            if (TrafficWorld.CorridorClear(position, forward, target - egoLateral, egoHalfWidth + 0.2f, 5f, 15f, this, 1f))
            {
                egoLateralTarget = target;
                return;
            }
        }
        egoLateralTarget = 0f;
    }

    // =========================================================
    // LLM PLANNER (the LLM decides, the autopilot drives)
    // =========================================================

    [Header("LLM planner")]
    [Tooltip("LLM mode as a tactical planner: the model picks a manoeuvre (follow, overtake, wait, creep, " +
             "yield) and a speed now and then; the autopilot's route following, gap keeping, junction rules " +
             "and pass planner execute it. Off: the model presses keys (older keyboard-like LLM driver).")]
    public bool llmPlannerMode = true;

    public PlannerManeuver CurrentPlannerManeuver { get; private set; } = PlannerManeuver.Follow;
    public string PlannerReason { get; private set; } = "";
    public float PlannerDecidedAt { get; private set; } = -1f;
    private float plannerTargetKph = float.PositiveInfinity;

    /// <summary>Seconds the car has been held up behind something slow or stopped (0 when not).</summary>
    public float BlockedSeconds => egoBlockedSince < 0f ? 0f : SimClock.Now - egoBlockedSince;
    public bool IsPassing => egoPassing;
    public float CruiseKph => heuristicCruiseKph;

    /// <summary>
    /// Applies a planner decision. Overtake only authorises a pass: the pass planner still checks
    /// the next lane is clear before pulling out, and the authority lapses after 10 s if no pass
    /// started. Speeds only ever lower what the autopilot would do.
    /// </summary>
    public void SetPlannerDecision(PlannerManeuver maneuver, float targetKph, string reason)
    {
        CurrentPlannerManeuver = maneuver;
        plannerTargetKph = targetKph > 0f ? Mathf.Clamp(targetKph, 0f, heuristicCruiseKph) : heuristicCruiseKph;
        PlannerReason = reason ?? "";
        PlannerDecidedAt = SimClock.Now;
        if (maneuver == PlannerManeuver.Yield)
            egoYieldUntil = Mathf.Max(egoYieldUntil, SimClock.Now + 4f);
    }

    [Tooltip("Deadlock guard: held up this long behind a stopped vehicle or obstacle without the planner " +
             "authorising a pass, the autopilot's own pass planner takes over (as in Heuristic mode).")]
    public float plannerDeadlockSeconds = 20f;

    /// <summary>How many times the deadlock guard has overridden the planner.</summary>
    public int PlannerOverrides { get; private set; }
    private bool plannerOverrideActive;

    private bool PlannerDeadlock
    {
        get
        {
            TrafficActor leader = AwarenessLeader;
            // (A stale overtake counts as none: the server may be rate limited or down.)
            return BlockedSeconds > plannerDeadlockSeconds && CurrentSpeed < 1f && !PlannerOvertakeFresh &&
                leader != null && (leader.IsVehicle || leader.kind == ActorKind.Static) &&
                leader.velocity.sqrMagnitude < 0.25f;
        }
    }

    private bool PlannerOvertakeFresh =>
        CurrentPlannerManeuver == PlannerManeuver.Overtake && SimClock.Now - PlannerDecidedAt < 10f;

    private bool PassAuthorized =>
        driveMode != DriveMode.LLM || !llmPlannerMode || plannerOverrideActive || PlannerOvertakeFresh;

    private float PlannerSpeedCapKph
    {
        get
        {
            if (plannerOverrideActive)
                return heuristicCruiseKph;
            switch (CurrentPlannerManeuver)
            {
                case PlannerManeuver.Wait: return 0f;
                case PlannerManeuver.Creep: return Mathf.Min(6f, plannerTargetKph);
                case PlannerManeuver.Yield: return Mathf.Min(8f, plannerTargetKph);
                default: return plannerTargetKph;
            }
        }
    }

    private void GetPlannerControls(out float steering, out float motor, out float brake)
    {
        // Keep the override until the pass is under way or the leader moves off.
        bool deadlock = PlannerDeadlock || (plannerOverrideActive && !egoPassing && BlockedSeconds > 0f);
        if (deadlock && !plannerOverrideActive)
            PlannerOverrides++;
        plannerOverrideActive = deadlock;
        GetSelfDrivingControls(out steering, out motor, out brake);
        SelfDrivingStatus = (plannerOverrideActive ? "DEADLOCK GUARD | " : "") + $"LLM plan: {CurrentPlannerManeuver}" +
            (float.IsInfinity(plannerTargetKph) ? "" : $" {PlannerSpeedCapKph:F0} km/h") +
            (string.IsNullOrEmpty(PlannerReason) ? "" : $" ({PlannerReason})") + " | " + SelfDrivingStatus;
    }

    // =========================================================
    // LLM DRIVER
    // =========================================================

    private void GetLLMControls(out float steering, out float motor, out float brake)
    {
        steering = ((llmRight ? 1f : 0f) - (llmLeft ? 1f : 0f)) * maxSteerAngle;
        motor = 0f;
        brake = 0f;

        if (RouteComplete)
        {
            steering = 0f;
            brake = brakeTorque;
            SelfDrivingStatus = "LLM: destination reached; holding brake";
            return;
        }

        float commandAge = LLMCommandAgeSeconds;
        if (commandAge > EffectiveLLMMaxAgeSeconds)
        {
            steering = 0f;
            brake = brakeTorque;
            SelfDrivingStatus = $"LLM command stale ({commandAge:F1} s); braking";
            return;
        }
        bool commandAging = commandAge > EffectiveLLMHoldSeconds;

        float speed = SignedSpeedKph;
        float forwardSpeedLimit = llmMaxForwardSpeedKph;
        string steeringNote = "";
        bool reversing = llmReverse || speed < -0.5f;
        if (llmWaypointSteeringAssist && !reversing &&
            RouteSteering(llmMaxForwardSpeedKph, out float assistSteering, out float routeSpeed, out string note))
        {
            steering = assistSteering;
            forwardSpeedLimit = Mathf.Min(forwardSpeedLimit, routeSpeed);
            steeringNote = note;
        }
        if (llmTargetSpeedKph >= 0f)
            forwardSpeedLimit = Mathf.Min(forwardSpeedLimit, llmTargetSpeedKph);

        if (llmBrake || (llmForward && llmReverse))
        {
            brake = brakeTorque;
        }
        else if (llmForward)
        {
            if (speed < -1f)
                brake = brakeTorque;
            else if (!commandAging && speed < forwardSpeedLimit)
                motor = motorTorque;
            else if (speed > forwardSpeedLimit + 2f)
                brake = brakeTorque * 0.3f;
        }
        else if (llmReverse)
        {
            if (speed > 1f)
                brake = brakeTorque;
            else if (!commandAging && -speed < llmMaxReverseSpeedKph)
                motor = -motorTorque;
        }

        // Low-speed envelope: brake gently if the car overshoots either limit.
        if (speed > llmMaxForwardSpeedKph + 3f || -speed > llmMaxReverseSpeedKph + 2f)
        {
            motor = 0f;
            brake = Mathf.Max(brake, brakeTorque * 0.4f);
        }

        string safetyStop = ApplyProximityGuards(speed, ref motor, ref brake);

        if (safetyStop != null && motor == 0f && brake > 0f)
            SelfDrivingStatus = $"LLM safety stop: {safetyStop}{steeringNote}";
        else if (commandAging)
            SelfDrivingStatus = $"LLM command aging ({commandAge:F1} s); coasting{steeringNote}";
        else
            SelfDrivingStatus = $"LLM: {llmReason}{steeringNote}";
    }

    /// <summary>
    /// Independent proximity guards shared by the LLM and RL modes. Forward hazards block
    /// forward motion but still allow a slow reverse away from them, if the rear is clear.
    /// Returns a description when a guard fired.
    /// </summary>
    private string ApplyProximityGuards(float speed, ref float motor, ref float brake)
    {
        float[] ranges = GetObstacleRanges(15f);
        float centerObstacle = ranges[2];
        float sideObstacle = Mathf.Min(ranges[1], ranges[3]);
        float vehicleInPath = NearestVehicleInPathDistance;
        string safetyStop = null;
        bool gently = false;
        if (centerObstacle < llmStopDistance)
            safetyStop = $"obstacle ahead at {centerObstacle:F1} m";
        else if (sideObstacle < llmSideStopDistance)
            safetyStop = $"obstacle at front corner {sideObstacle:F1} m";
        else if (vehicleInPath < llmVehicleStopDistance)
            safetyStop = $"vehicle in path at {vehicleInPath:F1} m";
        else if (roomLeader != null && roomGap < llmStopDistance - 2f)
            safetyStop = $"{roomLeader.kind} in path at {roomGap:F1} m";
        else if (!float.IsInfinity(awarenessJunctionGap) &&
                 awarenessJunctionGap < Mathf.Max(2f, (speed / 3.6f) * (speed / 3.6f) / 8f + 2f))
            safetyStop = JunctionStatus;
        else if (OutlineBraking(speed / 3.6f) > 0f)
        {
            gently = manoeuvres.SqueezesPast == null && manoeuvres.BrakingNeeded(speed / 3.6f) <= 2.5f;
            safetyStop = gently ? "walking pace: somebody beside us where our way bends" :
                manoeuvres.SqueezesPast != null ? "somebody squeezes past us" : $"our outline meets somebody in {manoeuvres.Free:F1} m";
        }

        if (safetyStop != null && speed > -0.5f && motor >= 0f)
        {
            motor = 0f;
            brake = gently ? Mathf.Max(brake, 0.35f * brakeTorque) : brakeTorque;
        }

        if (motor < 0f || speed < -0.5f)
        {
            // From the rear bumper (both corners and the middle, low and high), plus road users behind;
            // the old single centre ray missed a car half a lane to the side.
            float rearObstacle = Mathf.Min(GetRearObstacleRange() - egoHalfLength, RearBumperClearance(6f));
            float rearUser = RearRoadUserGap(0.3f);
            if (rearObstacle < llmReverseStopDistance - egoHalfLength || rearUser < 1.5f)
            {
                motor = 0f;
                brake = brakeTorque;
                safetyStop = rearUser < 1.5f ? $"road user behind at {rearUser:F1} m" : $"obstacle behind at {Mathf.Max(0f, rearObstacle):F1} m";
            }
        }
        return safetyStop;
    }

    // =========================================================
    // RL POLICY
    // =========================================================

    [Tooltip("Tactical RL: when held up by something parked or stopped (or wedged, or nose to nose), the " +
             "rule-based overtaking module (wait 4 m back, clear oncoming corridor, back up when wedged, " +
             "never leave the asphalt) takes over until the car is back in its lane; the policy drives the rest.")]
    public bool rlOvertakeRule = true;
    [Tooltip("Held up this long behind a stopped (non-parked) vehicle before the overtaking rule takes over.")]
    public float rlOvertakeStoppedSeconds = 6f;
    /// <summary>True while the overtaking rule, not the PPO policy, controls the car.</summary>
    public bool RLOvertakeRuleActive { get; private set; }
    /// <summary>How many times the overtaking rule has taken over from the policy.</summary>
    public int RLOvertakeHandovers { get; private set; }
    private float rlRuleHeldUntil = -1f, rlRulesDriveUntil = -1f;
    private float rlStoppedBehindSince = -1f;
    private float rlShieldStoppedSince = -1f;
    [Tooltip("The safety shield holding the policy at a standstill this long hands the car to the overtaking rule.")]
    public float rlShieldHandoverSeconds = 3f;

    /// <summary>
    /// Decides whether the overtaking rule or the policy has the car. Rule: something parked in
    /// our lane within 20 m, a stopped vehicle we have been stuck behind, a vehicle nose to nose,
    /// a pass or a reverse under way, or still out of lane after one. Held at least 1.5 s.
    /// </summary>
    private void UpdateRLOvertakeRule(TrafficActor leader, float gap, float leaderSpeed)
    {
        if (!rlOvertakeRule || RLTrainingActive)
        {
            RLOvertakeRuleActive = false;
            return;
        }
        bool parkedAhead = StaticLeader(leader) && gap < 25f && !BesideOurLane(leader);
        // A stopped vehicle (not a queue at a signal) we have been stuck behind for a while.
        bool stoppedNow = leader != null && leader.IsVehicle && !StaticLeader(leader) && gap < 15f &&
            leaderSpeed < 0.5f && CurrentSpeed < 1f && (!(SignalDistance >= 0f && SignalDistance < 40f) || BehindParkedQueue(leader)) &&
            !InsideIntersection;
        rlStoppedBehindSince = stoppedNow ? (rlStoppedBehindSince < 0f ? SimClock.Now : rlStoppedBehindSince) : -1f;
        bool stoppedAhead = rlStoppedBehindSince >= 0f && SimClock.Now - rlStoppedBehindSince > rlOvertakeStoppedSeconds;
        bool noseToNose = leader != null && leader.IsVehicle && gap < 6f &&
            Vector3.Dot(leader.Forward, transform.forward) < -0.5f;
        float lane = route != null ? route.LateralError(transform.position) : 0f;
        bool outOfLane = RLOvertakeRuleActive && (Mathf.Abs(egoLateralTarget) > 0.3f || Mathf.Abs(lane) > 0.6f);
        // Front corner up against something (the policy steered into a kerbside car, say).
        bool bodyContact = awarenessBodyGap < 0.8f && CurrentSpeed < 2f && !OutlineFree(2f);
        bool want = parkedAhead || stoppedAhead || noseToNose || bodyContact || egoPassing ||
            SimClock.Now < egoReverseUntil || outOfLane || Manoeuvring;
        // Rule "handover": held up by something that does not move, facing away from the route, or standing for no reason anyone
        // can see (then the rules drive on for a while, or the policy would stand there again).
        if (InForce(RuleSwitch.HandOver))
        {
            if (manoeuvres.Blocked && manoeuvres.ForNoReason)
                rlRulesDriveUntil = SimClock.Now + 12f;
            want |= manoeuvres.Blocked || manoeuvres.FacingAway || SimClock.Now < rlRulesDriveUntil;
        }
        if (want)
            rlRuleHeldUntil = SimClock.Now + 1.5f;
        bool active = want || SimClock.Now < rlRuleHeldUntil;
        if (active && !RLOvertakeRuleActive)
            RLOvertakeHandovers++;
        if (!active && RLOvertakeRuleActive)
            egoPassing = false;
        RLOvertakeRuleActive = active;
    }

    // ---- Scripted recovery when the policy has wedged the car ----
    [Tooltip("Tactical RL: when the policy has left the car standing wedged (after driving into something, " +
             "nose up against something parked or solid, or standing 20 s for no reason) a script backs it " +
             "off about 4 m so the policy can go round. The policy was never able to learn this itself.")]
    public bool rlWedgeRecovery = true;
    /// <summary>How many times the recovery script has backed the car off.</summary>
    public int RLRecoveries { get; private set; }
    public bool RLRecovering => SimClock.Now < rlRecoverUntil;
    private float rlRecoverUntil = -1f, rlStillSince = -1f, rlDroveIntoAt = -100f, rlNextRecovery = -1f;
    private float rlRecoverMetres, rlRecoverTries;
    private Vector3 rlRecoverLastPosition, rlRecoverFrom;
    private float rlRecoverFromLateral;

    /// <summary>True while the recovery script has the car (it then supplies the controls).</summary>
    private bool RLWedgeRecovery(out float steering, out float motor, out float brake)
    {
        steering = motor = brake = 0f;
        Vector3 position = transform.position;
        // A new episode or a restart moved the car: forget everything.
        if ((position - rlRecoverLastPosition).sqrMagnitude > 9f)
        {
            rlRecoverUntil = rlStillSince = rlNextRecovery = -1f;
            rlDroveIntoAt = -100f;
            rlRecoverTries = 0f;
            rlRecoverMetres = route != null ? route.DistanceTravelled : 0f;
        }
        rlRecoverLastPosition = position;
        float actual = route != null ? route.LateralError(position) : 0f;
        ClampToRoad(0f, out float roomLeft, out float roomRight);

        if (SimClock.Now < rlRecoverUntil)
        {
            // Back off, steering the other way so the nose swings towards the side the policy is asking
            // for, where the tail has room to swing. Never off the asphalt, never into something behind.
            float stillNeeded = egoLateralTarget - actual;
            float tailRoom = stillNeeded > 0f ? actual + roomLeft : roomRight - actual;
            bool backToLane = Mathf.Abs(egoLateralTarget) < Mathf.Abs(actual) - 0.4f;
            steering = !backToLane && Mathf.Abs(stillNeeded) > 0.4f && tailRoom > 1f ? -Mathf.Sign(stillNeeded) * maxSteerAngle * 0.45f : 0f;
            steering = SafeReverseSteer(steering);
            bool offRoad = !IsOnRoad || actual < -roomLeft - 0.3f || actual > roomRight + 0.3f;
            bool rearBlocked = RearBlockedForReversing(steering);
            bool farEnough = Vector3.Distance(position, rlRecoverFrom) > 4.5f;
            bool swungOut = Mathf.Abs(actual - rlRecoverFromLateral) > ReverseSidewaysLimit;
            if (offRoad || rearBlocked || farEnough || swungOut)
            {
                rlRecoverUntil = SimClock.Now;
                brake = brakeTorque;
                return true;
            }
            motor = SignedSpeedKph > -6f ? -0.45f * motorTorque : 0f;
            SelfDrivingStatus = "RL recovery: backing off to get round";
            return true;
        }

        // 10 m further along the route: whatever it was is behind us.
        float metres = route != null ? route.DistanceTravelled : 0f;
        if (metres > rlRecoverMetres + 10f)
        {
            rlRecoverMetres = metres;
            rlRecoverTries = 0f;
        }
        if (CurrentSpeed >= 1f)
        {
            rlStillSince = -1f;
            return false;
        }
        if (rlStillSince < 0f)
            rlStillSince = SimClock.Now;
        float still = SimClock.Now - rlStillSince;
        TrafficActor leader = awarenessLeader;
        bool junctionHold = !float.IsInfinity(awarenessJunctionGap) && awarenessJunctionGap < 8f;
        bool liveAhead = leader != null && !StaticLeader(leader) && awarenessGap < 8f;
        // 1. We drove into something and have not moved since.
        bool afterCollision = SimClock.Now - rlDroveIntoAt < 8f && still > 2.5f;
        // 2. Nose up against something parked or solid: too close to steer out round it.
        bool noseAgainst = still > 5f && !liveAhead &&
            ((StaticLeader(leader) && awarenessGap < 2.5f) || awarenessBodyGap < 0.8f || (awarenessRayLimited && awarenessGap < 1.5f)) && !OutlineFree(2f);
        // 3. Standing for no reason anyone can see (not at a junction, nobody ahead).
        bool noReason = still > 20f && !junctionHold && !liveAhead;
        if (!(afterCollision || noseAgainst || noReason) || SimClock.Now < rlNextRecovery || rlRecoverTries >= 4f)
            return false;
        if (RearBumperClearance(6f) < 1.1f || RearRoadUserGap() < 2.5f ||
            !IsOnRoad || actual < -roomLeft - 0.3f || actual > roomRight + 0.3f)
        {
            rlNextRecovery = SimClock.Now + 2f;   // no room behind just now
            return false;
        }
        rlRecoverUntil = SimClock.Now + 5f;
        rlNextRecovery = SimClock.Now + 11f;   // 5 s backing off, then 6 s for the policy to get going
        rlRecoverFrom = position;
        rlRecoverFromLateral = actual;
        rlRecoverTries++;
        RLRecoveries++;
        rlStillSince = -1f;
        rlDroveIntoAt = -100f;
        return true;
    }

    private void GetRLControls(out float steering, out float motor, out float brake)
    {
        // Training episodes end on reaching B, so the policy never learned to stop there.
        if (RouteComplete && !RLTrainingActive)
        {
            steering = 0f;
            motor = 0f;
            brake = brakeTorque;
            SelfDrivingStatus = "RL: destination reached; holding brake";
            return;
        }
        if (rlTactical && rlWedgeRecovery && SimClock.Now > ExpertPlanningUntil && !Manoeuvring && RLWedgeRecovery(out steering, out motor, out brake))
            return;
        if (rlTactical && RLOvertakeRuleActive && !RLTrainingActive)
        {
            // The autopilot's overtaking rules have the car (they carry their own clearances, so
            // the proximity shield, which would stop us edging past, is not applied).
            GetSelfDrivingControls(out steering, out motor, out brake);
            SelfDrivingStatus = "RL + OVERTAKING RULE | " + SelfDrivingStatus;
            return;
        }
        if (rlTactical)
            GetTacticalControls(out steering, out motor, out brake);
        else
        {
            steering = agentSteering * maxSteerAngle;
            motor = agentThrottle * motorTorque;
            brake = agentBraking * brakeTorque;
        }
        SelfDrivingStatus = (RLTrainingActive ? "RL policy (training)" : "RL policy") +
            (rlTactical ? $" | offset {egoLateralTarget:+0.0;-0.0} m, {Mathf.Max(0f, agentSpeed) * heuristicCruiseKph:F0} km/h" : "");

        if (RLTrainingActive || !rlSafetyShield)
            return;

        float speed = SignedSpeedKph;
        if (speed > rlMaxSpeedKph)
        {
            motor = 0f;
            brake = Mathf.Max(brake, brakeTorque * 0.4f);
        }
        string safetyStop = ApplyProximityGuards(speed, ref motor, ref brake);
        if (safetyStop != null)
            SelfDrivingStatus = $"RL safety shield: {safetyStop}";
        // The shield only stops the car; if it keeps the policy at a standstill, let the
        // overtaking rule (which can edge out, go round or back up) have the car for 8 s.
        bool shieldHolding = safetyStop != null && Mathf.Abs(speed) < 1f;
        rlShieldStoppedSince = shieldHolding ? (rlShieldStoppedSince < 0f ? SimClock.Now : rlShieldStoppedSince) : -1f;
        if (rlOvertakeRule && rlShieldStoppedSince >= 0f && SimClock.Now - rlShieldStoppedSince > rlShieldHandoverSeconds)
        {
            rlRuleHeldUntil = SimClock.Now + 8f;
            rlShieldStoppedSince = -1f;
        }
    }

    /// <summary>
    /// Low-level controller for tactical RL: route-following steering towards the commanded
    /// sideways offset (pure pursuit, which keeps to the lane through turns), and speed control
    /// towards the commanded speed (never above the route's corner/arrival limit).
    /// </summary>
    /// <summary>
    /// Limits a sideways offset from the route lane to the asphalt, here and 8 m ahead: up to the
    /// kerb on our side, and up to the far kerb across the centre line (getting round something
    /// on a narrow street). The tactical command spans about one main-road lane, which on a
    /// residential street reached the footpath.
    /// </summary>
    private float ClampToRoad(float offset, out float roomLeft, out float roomRight)
    {
        roomLeft = roomRight = TacticalMaxOffset;
        if (route == null)
            return offset;
        foreach (float ahead in new[] { 0f, 8f })
        {
            if (!RoadNetwork.TryGetRoadInfo(route.LookaheadPoint(ahead), out float laneFromCentre, out float half, out bool inJunction) || inJunction)
                continue;
            float margin = egoHalfWidth + 0.3f;
            float toKerb = Mathf.Max(0f, half - laneFromCentre - margin);
            float toFarKerb = Mathf.Max(0f, half + laneFromCentre - margin);
            roomLeft = Mathf.Min(roomLeft, keepLeft ? toKerb : toFarKerb);
            roomRight = Mathf.Min(roomRight, keepLeft ? toFarKerb : toKerb);
        }
        return Mathf.Clamp(offset, -roomLeft, roomRight);
    }

    private bool policyReversing;
    private float policyReverseFromLateral;

    private void GetTacticalControls(out float steering, out float motor, out float brake)
    {
        egoLateralTarget = ClampToRoad(agentLateral * TacticalMaxOffset, out float roomLeft, out float roomRight);
        if (!RouteSteering(heuristicCruiseKph, out steering, out float routeLimitKph, out _))
        {
            steering = 0f;
            routeLimitKph = heuristicCruiseKph;
        }
        float v = SignedSpeedKph / 3.6f;
        if (agentSpeed < -0.6f)
        {
            // Creep backwards, steering so the nose swings towards the commanded offset.
            float actual = route != null ? route.LateralError(transform.position) : 0f;
            float stillNeeded = egoLateralTarget - actual;
            steering = Mathf.Abs(stillNeeded) > 0.4f ? -Mathf.Sign(stillNeeded) * maxSteerAngle * 0.45f : 0f;
            if (!RLTrainingActive)
                steering = SafeReverseSteer(steering);
            motor = v > -1f ? -0.4f * motorTorque : 0f;
            brake = v < -1.5f ? brakeTorque * 0.3f : 0f;
            // Never back off the road: the swinging tail would end up on the kerb. And no more than
            // 1.2 m sideways per spell of reversing (see ReverseSidewaysLimit).
            if (!policyReversing)
                policyReverseFromLateral = actual;
            policyReversing = true;
            // Nor into anything behind: bumper rays from both corners, and road users (moving ones
            // included) in a corridor widened for the swinging tail.
            bool rearBlocked = !RLTrainingActive && RearBlockedForReversing(steering);
            if (!IsOnRoad || actual < -roomLeft - 0.3f || actual > roomRight + 0.3f || rearBlocked ||
                (!RLTrainingActive && Mathf.Abs(actual - policyReverseFromLateral) > ReverseSidewaysLimit))
            {
                motor = 0f;
                brake = brakeTorque;
            }
            return;
        }
        policyReversing = false;
        float target = agentSpeed <= 0f ? 0f : Mathf.Min(agentSpeed * heuristicCruiseKph, routeLimitKph) / 3.6f;
        float accel = Mathf.Clamp(1.2f * (target - v), -9f, 4.6f);
        motor = accel > 0f ? Mathf.Clamp01(accel / 4.6f) * 0.75f * motorTorque : 0f;
        brake = accel < 0f ? Mathf.Clamp01(-accel / 9f) * brakeTorque : 0f;
        if (target <= 0f && Mathf.Abs(v) < 0.5f)
            brake = brakeTorque;   // hold
    }

    private Transform GetCurrentSelfDrivingWaypoint()
    {
        if (drivingAgent == null || drivingAgent.waypoints == null)
            return null;

        while (selfDrivingWaypointIndex < drivingAgent.waypoints.Length)
        {
            Transform waypoint = drivingAgent.waypoints[selfDrivingWaypointIndex];
            if (waypoint == null)
            {
                selfDrivingWaypointIndex++;
                continue;
            }

            Vector3 flatOffset = waypoint.position - transform.position;
            flatOffset.y = 0f;
            if (flatOffset.magnitude < 8f)
            {
                selfDrivingWaypointIndex++;
                continue;
            }

            return waypoint;
        }

        return null;
    }

    private float ForwardObstacleDistance(float maxDistance, bool ignoreRoadUsers = false)
    {
        Vector3 origin = transform.position + Vector3.up * 0.8f;
        return NearestObstacleDistance(origin, transform.forward, maxDistance, ignoreRoadUsers);
    }

    private float NearestObstacleDistance(Vector3 origin, Vector3 direction, float maxDistance, bool ignoreRoadUsers = false)
    {
        RaycastHit[] hits = Physics.RaycastAll(origin, direction, maxDistance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        float nearest = maxDistance;
        foreach (RaycastHit hit in hits)
        {
            if (hit.collider == null || hit.collider.transform.IsChildOf(transform) || hit.distance >= nearest)
                continue;
            if (ignoreRoadUsers && IsRoadUser(hit.collider.transform))
                continue;
            nearest = hit.distance;
        }
        return nearest;
    }

    private static bool IsRoadUser(Transform hit)
    {
        foreach (TrafficActor actor in TrafficWorld.Actors)
            if (actor.transform != null && hit.IsChildOf(actor.transform))
                return true;
        return false;
    }

    // =========================================================
    // NEARBY VEHICLES
    // =========================================================

    private void RefreshVehicleTargets()
    {
        var targets = new HashSet<Transform>();
        foreach (CarsController otherCar in FindObjectsByType<CarsController>(FindObjectsSortMode.None))
        {
            if (otherCar != null && otherCar != this)
                targets.Add(otherCar.transform);
        }

        foreach (LaneLoopVehicle traffic in FindObjectsByType<LaneLoopVehicle>(FindObjectsSortMode.None))
        {
            if (traffic != null && traffic.transform != transform)
                targets.Add(traffic.transform);
        }

        foreach (InterpolateBasic traffic in FindObjectsByType<InterpolateBasic>(FindObjectsSortMode.None))
        {
            if (traffic != null && traffic.transform != transform &&
                (IsVehicleName(traffic.name) || IsVehicleName(traffic.transform.root.name)))
                targets.Add(traffic.transform);
        }

        // Also include static or differently scripted traffic models that
        // have colliders but no CarsController/InterpolateBasic component.
        foreach (Collider nearbyCollider in Physics.OverlapSphere(transform.position, 60f))
        {
            if (nearbyCollider == null || nearbyCollider.transform.IsChildOf(transform))
                continue;

            Transform candidate = nearbyCollider.attachedRigidbody != null
                ? nearbyCollider.attachedRigidbody.transform
                : nearbyCollider.transform;
            while (candidate != null)
            {
                if (IsVehicleName(candidate.name))
                {
                    if (!candidate.IsChildOf(transform))
                        targets.Add(candidate);
                    break;
                }
                candidate = candidate.parent;
            }
        }

        // Road users registered in TrafficWorld are tracked by the corridor checks, which
        // follow the steered path; the straight-ahead legacy check would block pulling out.
        targets.RemoveWhere(IsRoadUser);
        vehicleTargets = new Transform[targets.Count];
        targets.CopyTo(vehicleTargets);
    }

    private void UpdateNearestVehicle()
    {
        vehicleTargetRefreshTimer += Time.deltaTime;
        if (vehicleTargetRefreshTimer >= 1f)
        {
            vehicleTargetRefreshTimer = 0f;
            RefreshVehicleTargets();
        }

        NearestVehicle = null;
        NearestVehicleDistance = float.PositiveInfinity;
        NearestVehicleBearingDegrees = 0f;
        NearestVehicleAheadDistance = float.PositiveInfinity;
        NearestVehicleInPathDistance = float.PositiveInfinity;
        Vector3 carPosition = transform.position;
        float corridorHalfWidth = Mathf.Max(1.6f, RoadNetwork.LaneWidth * 0.5f + 0.4f);
        foreach (Transform target in vehicleTargets)
        {
            if (target == null)
                continue;

            Vector3 offset = target.position - carPosition;
            offset.y = 0f;
            float distance = offset.magnitude;
            Vector3 localOffset = transform.InverseTransformDirection(offset);
            float bearing = Mathf.Atan2(localOffset.x, localOffset.z) * Mathf.Rad2Deg;

            if (localOffset.z > 0f && Mathf.Abs(bearing) <= 60f && distance < NearestVehicleAheadDistance)
                NearestVehicleAheadDistance = distance;

            if (localOffset.z > 0f && Mathf.Abs(localOffset.x) < corridorHalfWidth && distance < NearestVehicleInPathDistance)
                NearestVehicleInPathDistance = distance;

            if (distance >= NearestVehicleDistance)
                continue;

            NearestVehicle = target;
            NearestVehicleDistance = distance;
            NearestVehicleBearingDegrees = bearing;
        }
    }

    private static bool IsVehicleName(string objectName)
    {
        string name = objectName.ToLowerInvariant();
        return name.Contains("car") || name.Contains("bus") || name.Contains("truck") ||
            name.Contains("rickshaw") || name.Contains("motorcycle") || name.Contains("motorbike") ||
            name.Contains("ambulance") || name.StartsWith("wbr") || name.StartsWith("wpc") || name.StartsWith("wamb");
    }

    // =========================================================
    // CAMERA
    // =========================================================

    void SetCams()
    {
        // Number keys
        if (Input.GetKeyDown(KeyCode.Alpha1))
        {
            SetCamera(0);
        }
        else if (Input.GetKeyDown(KeyCode.Alpha2))
        {
            SetCamera(1);
        }
        else if (Input.GetKeyDown(KeyCode.Alpha3))
        {
            SetCamera(2);
        }

        // Cycle cameras with C
        if (Input.GetKeyDown(KeyCode.C))
        {
            CycleCamera();
        }
    }
    public int CollisionCount { get; private set; }

    [field: KeptBetweenDrives] public float CurrentFPS { get; private set; }

    [KeptBetweenDrives] private float fpsTimer = 0f;
    [KeptBetweenDrives] private int frameCount = 0;


    void UpdateFPS()
    {
        frameCount++;
        fpsTimer += Time.unscaledDeltaTime;

        if (fpsTimer >= 1f)
        {
            CurrentFPS = frameCount / fpsTimer;

            frameCount = 0;
            fpsTimer = 0f;
        }
    }

    public string LastCollision { get; private set; } = "";
    public GameObject LastCollisionObject { get; private set; }

    void OnCollisionEnter(Collision collision)
    {
        // The body settling on the surface we drive on (a road seam, a junction slab edge, a slope)
        // is not a collision: every contact faces up and the other object is not a road user or an
        // obstacle. These were a quarter of all counted collisions ("hit_scenery" on Road/Ground).
        if (IsDrivingSurfaceContact(collision))
            return;
        CollisionCount++;
        if (CurrentSpeed > 1f)
            rlDroveIntoAt = SimClock.Now;   // we drove into it (not: struck while standing)
        LastCollision = collision.gameObject.name;
        LastCollisionObject = collision.gameObject;
    }

    private static bool IsDrivingSurfaceContact(Collision collision)
    {
        GameObject other = collision.gameObject;
        if (other == null || collision.rigidbody != null || collision.contactCount == 0)
            return false;
        if (other.GetComponentInParent<StaticObstacle>() != null || other.GetComponentInParent<StreetWalker>() != null ||
            other.GetComponentInParent<TrafficAgent>() != null)
            return false;
        for (int i = 0; i < collision.contactCount; i++)
            if (Mathf.Abs(collision.GetContact(i).normal.y) < 0.8f)
                return false;   // a side-on contact: a kerb face, a wall, a pole
        return true;
    }

    void CycleCamera()
    {
        if (cams.Length == 0)
            return;

        currentCamera++;

        if (currentCamera >= cams.Length)
        {
            currentCamera = 0;
        }

        SetCamera(currentCamera);
    }

    void SetCamera(int cameraIndex)
    {
        if (cams.Length == 0)
            return;

        if (cameraIndex < 0 || cameraIndex >= cams.Length)
            return;

        currentCamera = cameraIndex;

        for (int i = 0; i < cams.Length; i++)
        {
            cams[i].SetActive(i == cameraIndex);
        }
    }

    // =========================================================
    // SPEED
    // =========================================================

    void UpdateSpeed()
    {
        CurrentSpeed = rb.linearVelocity.magnitude * 3.6f;
    }

    // =========================================================
    // ROAD / GROUND MATERIAL
    // =========================================================

    /// <summary>Geometric on-road test, a few times a second (path queries are not free).</summary>
    /// <summary>Re-measure on-road/off-road now (after a teleport) instead of at the next 0.1 s check.</summary>
    public void RefreshRoadGeometry()
    {
        roadCheckTimer = 0f;
        UpdateRoadGeometry();
    }

    private void UpdateRoadGeometry()
    {
        roadCheckTimer -= Time.fixedDeltaTime;
        if (roadCheckTimer > 0f)
            return;
        roadCheckTimer = 0.1f;

        if (RoadNetwork.TryGetRoadDistance(transform.position, out float centreDistance, out bool insideIntersection))
        {
            HasRoadGeometry = true;
            DistanceFromRoadCentre = centreDistance;
            InsideIntersection = insideIntersection;
            // The car centre must be on the asphalt (with a little margin for the car's half-width).
            IsOnRoad = insideIntersection || centreDistance <= RoadNetwork.RoadHalfWidth - 0.3f;
        }
        else
        {
            HasRoadGeometry = false;
            DistanceFromRoadCentre = -1f;
            InsideIntersection = false;
            IsOnRoad = roadSurfaceScore >= 0.5f;
        }
    }

    void UpdateMaterial()
    {
        FrontLeftSurface = GetWheelMaterial(frontLeft);
        FrontRightSurface = GetWheelMaterial(frontRight);
        RearLeftSurface = GetWheelMaterial(rearLeft);
        RearRightSurface = GetWheelMaterial(rearRight);

        int road = 0, sidewalk = 0, known = 0;
        foreach (string surface in new[] { FrontLeftSurface, FrontRightSurface, RearLeftSurface, RearRightSurface })
        {
            RoadNetwork.Surface kind = RoadNetwork.Classify(surface);
            if (kind == RoadNetwork.Surface.Unknown)
                continue;   // airborne or unresolved contact: no information, not "off road"
            known++;
            if (kind == RoadNetwork.Surface.Road) road++;
            else if (kind == RoadNetwork.Surface.Sidewalk) sidewalk++;
        }
        RoadWheelCount = road;

        // Smooth over ~0.3 s so a single wheel crossing a kerb or a bump does not flip the state.
        if (known > 0)
            roadSurfaceScore = Mathf.Lerp(roadSurfaceScore, road / (float)known, 1f - Mathf.Exp(-Time.deltaTime / 0.3f));

        if (known == 0)
            CurrentMaterial = "Unknown";
        else if (roadSurfaceScore >= 0.75f)
            CurrentMaterial = "RS_Road_mat";
        else if (roadSurfaceScore <= 0.25f && sidewalk > 0)
            CurrentMaterial = "RS_Sidewalk_mat";
        else
            CurrentMaterial = "Mixed";
    }

    private string GetWheelMaterial(WheelCollider wheel)
    {
        if (wheel == null || !wheel.GetGroundHit(out WheelHit wheelHit) || wheelHit.collider == null)
            return "Unknown";

        // Road meshes use one MeshCollider for road and concrete/sidewalk submeshes, so
        // raycast the wheel contact to resolve the actual hit triangle's material.
        Vector3 normal = wheelHit.normal.sqrMagnitude > 0.01f ? wheelHit.normal.normalized : Vector3.up;
        Ray surfaceRay = new Ray(wheelHit.point + normal * 0.1f, -normal);
        if (wheelHit.collider.Raycast(surfaceRay, out RaycastHit surfaceHit, 0.4f))
            return RoadNetwork.MaterialAt(surfaceHit);

        Renderer renderer = wheelHit.collider.GetComponentInParent<Renderer>();
        return renderer != null && renderer.sharedMaterials.Length == 1 && renderer.sharedMaterial != null
            ? renderer.sharedMaterial.name
            : "Unknown";
    }

    void OnDrawGizmosSelected()
    {
        route?.DrawGizmos(Color.cyan);
    }
}

/// <summary>Tactical decisions an LLM planner can make (executed by the autopilot).</summary>
public enum PlannerManeuver { Follow, Overtake, Wait, Creep, Yield }
