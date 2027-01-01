using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// The LLM as a tactical planner: when the situation changes (held up behind something,
/// approaching a junction, a person or animal ahead, an ambulance behind, a pass finished, or
/// every few seconds) it sends a short scene summary to the detection server's /plan endpoint
/// and hands the reply -- follow, overtake, wait, creep or yield, plus a speed -- to the car,
/// whose autopilot executes it (CarsController.SetPlannerDecision). Between decisions, and when
/// the server is slow or down, the autopilot keeps driving safely on the last decision.
///
/// Active whenever the car is in LLM mode with llmPlannerMode on. Adds itself to the scene if
/// missing (TestTownPlayCheck.EnsurePlanner).
/// </summary>
public class LLMPlannerClient : MonoBehaviour
{
    public string planUrl = "http://localhost:8000/plan";
    [Tooltip("Seconds between routine re-plans when nothing happens.")]
    public float heartbeatSeconds = 10f;
    [Tooltip("Never ask more often than this (seconds).")]
    public float minIntervalSeconds = 1f;
    public int requestTimeoutSeconds = 12;

    public string Status { get; private set; } = "Idle";
    public int Decisions { get; private set; }
    public int Failures { get; private set; }
    public float LastLatencyMs { get; private set; }

    private CarsController car;
    private bool inFlight;
    private float lastAskTime = -100f;
    private float retryDelay;   // back-off after failed requests (free tiers rate limit), 0 after a success
    private TrafficActor lastLeader;
    private float leaderStillSince = -1f;
    private bool wasEmergency, askedForJunction;
    private float passingSince = -1f;   // when the current pass started (-1: not passing)
    private TrafficActor lastVulnerable;
    private const float CarHalfWidth = 0.95f, CarHalfLength = 2.4f;

    void Start() => SeededDrive.Remember(this);

    void Update()
    {
        if (car == null)
            car = FindFirstObjectByType<CarsController>();
        if (car == null || car.Mode != DriveMode.LLM || !car.llmPlannerMode)
        {
            Status = "Idle";
            return;
        }
        TrackLeader();
        string trigger = Trigger();
        if (trigger != null && !inFlight && Time.unscaledTime - lastAskTime >= Mathf.Max(minIntervalSeconds, retryDelay))
            StartCoroutine(Ask(trigger));
    }

    private void TrackLeader()
    {
        TrafficActor leader = car.AwarenessLeader;
        bool still = leader != null && leader.velocity.sqrMagnitude < 0.25f && car.AwarenessGap < 40f;
        if (leader != lastLeader || !still)
            leaderStillSince = still ? SimClock.Now : -1f;
        else if (leaderStillSince < 0f)
            leaderStillSince = SimClock.Now;
        lastLeader = leader;
    }

    /// <summary>Why to ask the planner now, or null.</summary>
    private string Trigger()
    {
        float sinceDecision = car.PlannerDecidedAt < 0f ? float.PositiveInfinity : SimClock.Now - car.PlannerDecidedAt;
        if (car.PlannerDecidedAt < 0f)
            return "start";

        // Only a real pass counts as finished: the pass flag can flicker for a moment while the
        // autopilot weighs a pull-out it then rejects.
        bool passing = car.IsPassing;
        if (passing && passingSince < 0f)
            passingSince = SimClock.Now;
        if (!passing && passingSince >= 0f)
        {
            bool realPass = SimClock.Now - passingSince >= 1.5f;
            passingSince = -1f;
            if (realPass)
                return "pass finished";
        }

        if (car.EmergencyBehind && !wasEmergency)
        {
            wasEmergency = true;
            return "emergency vehicle behind";
        }
        wasEmergency = car.EmergencyBehind;

        TrafficActor leader = car.AwarenessLeader;
        if (leader != null && leader.kind >= ActorKind.Pedestrian && leader.kind != ActorKind.Static &&
            car.AwarenessGap < 20f && leader != lastVulnerable)
        {
            lastVulnerable = leader;
            return $"{leader.kind} ahead";
        }

        if (car.SignalDistance >= 0f && car.SignalDistance < 35f)
        {
            if (!askedForJunction)
            {
                askedForJunction = true;
                return "approaching junction";
            }
        }
        else
        {
            askedForJunction = false;
        }

        if (!passing && car.BlockedSeconds > 1.5f && car.CurrentPlannerManeuver != PlannerManeuver.Overtake &&
            sinceDecision > 3f)
            return "held up";
        if (car.CurrentPlannerManeuver == PlannerManeuver.Overtake && !passing && sinceDecision > 10f)
            return "overtake did not start";
        if (car.CurrentPlannerManeuver == PlannerManeuver.Wait && sinceDecision > 4f)
            return "waiting";
        if (sinceDecision > heartbeatSeconds)
            return "heartbeat";
        return null;
    }

    private IEnumerator Ask(string trigger)
    {
        inFlight = true;
        int drive = SeededDrive.Number;
        lastAskTime = Time.unscaledTime;
        PlannerScene scene = BuildScene(trigger);
        string body = JsonUtility.ToJson(scene);
        float started = Time.realtimeSinceStartup;
        using (UnityWebRequest request = UnityWebRequest.Post(planUrl, body, "application/json"))
        {
            request.timeout = requestTimeoutSeconds;
            yield return request.SendWebRequest();
            if (drive != SeededDrive.Number)
                yield break;   // a new test drive began meanwhile: this answer is about the last one
            LastLatencyMs = (Time.realtimeSinceStartup - started) * 1000f;
            if (request.result == UnityWebRequest.Result.Success)
            {
                PlannerReply reply = null;
                try { reply = JsonUtility.FromJson<PlannerReply>(request.downloadHandler.text); }
                catch (Exception e) { Status = "Bad planner reply: " + e.Message; }
                if (reply != null && Enum.TryParse(reply.maneuver, true, out PlannerManeuver maneuver))
                {
                    car.SetPlannerDecision(maneuver, reply.target_speed_kph, reply.reason);
                    Decisions++;
                    retryDelay = 0f;
                    Status = $"{maneuver} {reply.target_speed_kph:F0} km/h ({LastLatencyMs:F0} ms, {reply.model}) [{trigger}]: {reply.reason}";
                }
                else
                {
                    Failures++;
                    Status = "Unknown manoeuvre from planner";
                }
            }
            else
            {
                // The autopilot keeps driving on the last decision; a pending overtake lapses by itself.
                Failures++;
                retryDelay = Mathf.Min(retryDelay <= 0f ? 2f : retryDelay * 2f, 16f);
                Status = $"Planner request failed ({request.responseCode} {request.error}); keeping {car.CurrentPlannerManeuver}";
            }
        }
        inFlight = false;
    }

    private PlannerScene BuildScene(string trigger)
    {
        Vector3 position = car.transform.position;
        Vector3 forward = Vector3.ProjectOnPlane(car.transform.forward, Vector3.up).normalized;
        TrafficActor leader = car.AwarenessLeader;
        bool hasLeader = leader != null && !float.IsInfinity(car.AwarenessGap) && car.AwarenessGap < 60f;

        // The lanes either side of ours (where a pass would go): which way they run, the gap ahead in
        // each, and whether each is clear alongside us.
        SideLane left = DescribeSideLane(-1f, position, forward);
        SideLane right = DescribeSideLane(1f, position, forward);

        return new PlannerScene
        {
            trigger = trigger,
            speed_kph = Round(car.CurrentSpeed),
            cruise_kph = car.CruiseKph,
            current_maneuver = car.CurrentPlannerManeuver.ToString().ToLowerInvariant(),
            seconds_since_decision = car.PlannerDecidedAt < 0f ? -1f : Round(SimClock.Now - car.PlannerDecidedAt),
            passing_now = car.IsPassing,
            held_up_s = Round(car.BlockedSeconds),
            route_left_m = Round(car.CurrentWaypointDistance),
            leader_kind = hasLeader ? leader.kind.ToString() : "none",
            leader_gap_m = hasLeader ? Round(car.AwarenessGap) : -1f,
            leader_speed_kph = hasLeader ? Round(leader.velocity.magnitude * 3.6f) : -1f,
            leader_stationary_s = hasLeader && leaderStillSince >= 0f ? Round(SimClock.Now - leaderStillSince) : 0f,
            leader_hazard_lights = hasLeader && leader.transform != null && leader.transform.GetComponentInChildren<BlinkingLights>() != null,
            left_lane = left.kind,
            left_lane_gap_m = left.gap,
            left_lane_vehicle = left.vehicle,
            left_lane_clear_alongside = left.clear,
            right_lane = right.kind,
            right_lane_gap_m = right.gap,
            right_lane_vehicle = right.vehicle,
            right_lane_clear_alongside = right.clear,
            pass_option = PassOption(left, right),
            junction_ahead = car.SignalAhead,
            junction_distance_m = Round(car.SignalDistance),
            junction_status = car.JunctionStatus,
            zone = car.ZoneName,
            hazard_ahead = car.HazardAhead,
            emergency_vehicle_behind = car.EmergencyBehind,
            wall_t = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0,
            sim_t = Round(SimClock.Now),
        };
    }

    private struct SideLane
    {
        public string kind, vehicle;
        public float gap;
        public bool clear;
    }

    /// <summary>
    /// The lane one lane-width to the left (side -1) or right (+1) of our route lane: "none" past the
    /// kerb, "same direction" on a multi-lane side, "oncoming" across the centre line.
    /// </summary>
    private SideLane DescribeSideLane(float side, Vector3 position, Vector3 forward)
    {
        var lane = new SideLane { kind = "none", vehicle = "none", gap = -1f, clear = false };
        RoadRoute route = car.Route;
        float laneWidth = RoadNetwork.LaneWidth;
        if (route == null || !RoadNetwork.TryGetRoadInfo(route.LookaheadPoint(0f), out float laneFromCentre, out float half, out _))
            return lane;
        if (half < 5.5f)
            laneWidth = 2f * laneFromCentre;
        float towardsCentre = car.keepLeft ? 1f : -1f;
        bool centreSide = Mathf.Approximately(Mathf.Sign(side), towardsCentre);
        float room = centreSide ? laneFromCentre : half - laneFromCentre;   // lane centre to centre line / kerb
        if (!centreSide && room - CarHalfWidth - 0.25f < laneWidth * 0.8f)
            return lane;   // kerb or pavement there
        lane.kind = centreSide && room - CarHalfWidth - 0.25f < laneWidth * 0.8f ? "oncoming" : "same direction";

        float offset = side * laneWidth - route.LateralError(position);
        TrafficWorld.FindLeader(position, forward, offset, CarHalfWidth + 0.3f, 60f, CarHalfLength, car,
            out float gap, out TrafficActor leader, 1.5f, true);
        lane.gap = float.IsInfinity(gap) ? 99f : Round(gap);
        if (leader != null)
            lane.vehicle = (leader.IsVehicle && Vector3.Dot(leader.Forward, forward) < -0.5f ? "oncoming " : "") +
                leader.kind + (leader.velocity.sqrMagnitude < 0.25f ? " (stopped)" : "");
        lane.clear = TrafficWorld.CorridorClear(position, forward, offset, CarHalfWidth + 0.3f, 8f, 6f, car, 1.5f);
        return lane;
    }

    /// <summary>Where a pass would go, in plain words (the model misread "oncoming" as "no lane").</summary>
    private string PassOption(SideLane left, SideLane right)
    {
        SideLane kerbSide = car.keepLeft ? left : right, centreSide = car.keepLeft ? right : left;
        string kerbName = car.keepLeft ? "left" : "right", centreName = car.keepLeft ? "right" : "left";
        if (kerbSide.kind != "none")
            return $"{kerbName} lane (same direction)";
        if (centreSide.kind == "same direction")
            return $"{centreName} lane (same direction)";
        if (centreSide.kind == "oncoming")
            return $"{centreName}, across the centre line (usable: the autopilot waits for a gap in oncoming traffic)";
        return "none";
    }

    private static float Round(float value) => float.IsInfinity(value) || float.IsNaN(value) ? -1f : Mathf.Round(value * 10f) / 10f;

    [Serializable]
    private class PlannerScene
    {
        public string trigger;
        public float speed_kph, cruise_kph;
        public string current_maneuver;
        public float seconds_since_decision;
        public bool passing_now;
        public float held_up_s, route_left_m;
        public string leader_kind;
        public float leader_gap_m, leader_speed_kph, leader_stationary_s;
        public bool leader_hazard_lights;
        public string left_lane;
        public float left_lane_gap_m;
        public string left_lane_vehicle;
        public bool left_lane_clear_alongside;
        public string right_lane;
        public float right_lane_gap_m;
        public string right_lane_vehicle;
        public bool right_lane_clear_alongside;
        public string pass_option;
        public string junction_ahead;
        public float junction_distance_m;
        public string junction_status, zone, hazard_ahead;
        public bool emergency_vehicle_behind;
        public double wall_t;
        public float sim_t;
    }

    [Serializable]
    private class PlannerReply
    {
        public string maneuver;
        public float target_speed_kph;
        public string reason;
        public string model;
    }
}
