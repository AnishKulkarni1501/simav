using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A traffic vehicle driving a lane path baked onto the road network (so it can never
/// leave the road), with human-like behaviour on top:
///  * car-following (IDM) against every vehicle, person, animal and obstacle in TrafficWorld;
///  * junction manners: stops for red, takes its turn at uncontrolled/broken junctions,
///    reacts to green with a delay (some drivers are distracted for several seconds);
///  * sideways moves within the road: passing a blocked or slow lane, using the oncoming lane
///    on narrow streets when clear, swerving round potholes, two-wheelers filtering between
///    lanes and overtaking on the kerb side;
///  * behaviours triggered by the ScenarioDirector or at random: sudden stop, pull over
///    anywhere (buses, autos), cut-in, yielding, emergency run with flashing lights.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
public partial class TrafficAgent : MonoBehaviour, ISeededTraffic   // (squeezing past and backing out: in StandOff.cs)
{
    public enum Behaviour { Normal, SuddenStop, PullOver, CutIn, Yield, Emergency, Filter }

    [Header("Path (baked by the Test Town builder)")]
    public Vector3[] path;
    public bool loop = true;
    [Tooltip("Free space from the path to the left / right edge of the drivable carriageway, per point.")]
    public float[] roomLeft;
    public float[] roomRight;
    [Tooltip("Extra room to the right when the oncoming lane may be borrowed (narrow streets), per point.")]
    public float[] passRight;
    public bool kerbIsLeft = true;
    public float startDistance;
    public float laneWidth = 3.9f;

    [Header("Vehicle")]
    public ActorKind kind = ActorKind.Car;
    public float cruiseKph = 30f;
    public float halfLength = 2.2f;
    public float halfWidth = 0.9f;
    [Range(0f, 1f)] public float aggressiveness = 0.4f;
    [Tooltip("Two-wheelers squeeze through gaps and overtake on the kerb side.")]
    public bool canFilter;
    /// <summary>The road user this agent is currently following (null if none).</summary>
    public TrafficActor CurrentLeader { get; private set; }
    private float mutualSince = -1f;
    private float outOfLineHoldSince = -1f;
    private float tangleSince = -1f, ghostThroughUntil = -1f;
    // Narrow-street standoff: waiting behind something parked on our side while the ego car waits
    // facing us behind something parked on its side. Only one fits through the gap between them.
    private float standoffSince = -1f, giveWayUntil = -1f, backedOff;
    private const float GiveWayBackOff = 10f;
    public bool GivingWay => SimClock.Now < giveWayUntil;
    [Tooltip("Off for the wrong-way rider: it keeps to the kerb and stops, others go round it.")]
    public bool allowPassing = true;
    public Renderer[] sirenLamps;
    public Material sirenRed, sirenBlue, lampOff;

    [Header("Random behaviour")]
    [Tooltip("Chance per minute of a spontaneous sudden stop / pull-over (autos and buses).")]
    public float spontaneousStopsPerMinute;

    public Behaviour CurrentBehaviour => behaviour;
    public float SpeedKph => speed * 3.6f;
    public TrafficActor Actor => actor;
    public float Lateral => lateral;
    public Vector3 TravelDirection => TangentAt(distance);
    /// <summary>What the agent is doing / waiting for (for diagnostics).</summary>
    public string DebugState { get; private set; } = "";

    private const float MaxAccel = 2.2f, ComfortDecel = 3f, MaxDecel = 8f;
    private float[] cumulative;
    private float length;
    private float distance;
    private float speed;
    private float lateral, lateralTarget;
    private Rigidbody body;
    private TrafficActor actor;
    private Behaviour behaviour = Behaviour.Normal;
    private float behaviourUntil;
    private float cutInTarget;
    private float blockedSince = -1f;
    private float passOffset;
    private bool passing;
    [KeptBetweenDrives] private bool passingParked;   // rule "nearjunction": the pass under way goes round something parked
    private float passBlockedSince = -1f;
    private float nextPlanTime;
    private float stuckSince = -1f;
    private float reactionDelay;
    private float goAt = -1f;
    private bool wasHeldAtJunction;
    private Vector3 lastPosition;

    private struct JunctionEntry { public JunctionControl junction; public float entry; public float exit; public Vector3 direction; }
    private readonly List<JunctionEntry> junctionEntries = new List<JunctionEntry>();
    private JunctionControl releasedPending;
    private readonly DriveRandom random = new DriveRandom();

    void Start()
    {
        body = GetComponent<Rigidbody>();
        body.isKinematic = true;
        body.interpolation = RigidbodyInterpolation.Interpolate;
        if (path == null || path.Length < 2)
        {
            enabled = false;
            return;
        }
        int count = path.Length + (loop ? 1 : 0);
        cumulative = new float[count];
        for (int i = 1; i < count; i++)
            cumulative[i] = cumulative[i - 1] + Vector3.Distance(path[i - 1], path[i % path.Length]);
        length = cumulative[count - 1];
        distance = loop ? Mathf.Repeat(startDistance, length) : Mathf.Clamp(startDistance, 0f, length);
        speed = cruiseKph / 3.6f * 0.6f;
        actor = TrafficWorld.Register(transform, kind, halfLength, halfWidth, this);
        DrawReactionDelay();
        IndexJunctions();
        Place(0f, 0f);
        lastPosition = transform.position;
        SeededDrive.Remember(this, moves: true);
    }

    private void DrawReactionDelay() =>
        reactionDelay = random.value < 0.15f ? random.Range(3f, 7f) : random.Range(0.4f, 1.6f);

    void OnDestroy() => TrafficWorld.Unregister(actor);

    // =========================================================
    // BEHAVIOURS (ScenarioDirector / random)
    // =========================================================

    public void SuddenStop(float seconds) => SetBehaviour(Behaviour.SuddenStop, seconds);
    public void PullOver(float seconds) => SetBehaviour(Behaviour.PullOver, seconds);
    public void Yield(float seconds) { if (behaviour != Behaviour.Emergency) SetBehaviour(Behaviour.Yield, seconds); }
    public void Filter(float seconds) { if (canFilter) SetBehaviour(Behaviour.Filter, seconds); }

    /// <summary>Move sideways to `targetLateral` (metres right of the lane path) and hold it.</summary>
    public void CutIn(float targetLateral, float seconds)
    {
        cutInTarget = targetLateral;
        SetBehaviour(Behaviour.CutIn, seconds);
    }

    public void EmergencyRun(float seconds)
    {
        SetBehaviour(Behaviour.Emergency, seconds);
        actor.emergencyActive = true;
    }

    private void SetBehaviour(Behaviour next, float seconds)
    {
        behaviour = next;
        behaviourUntil = SimClock.Now + seconds;
    }

    // =========================================================
    // MAIN LOOP
    // =========================================================

    void FixedUpdate()
    {
        float dt = Time.fixedDeltaTime;
        if (behaviour != Behaviour.Normal && SimClock.Now > behaviourUntil)
        {
            if (behaviour == Behaviour.Emergency)
                actor.emergencyActive = false;
            behaviour = Behaviour.Normal;
        }
        MaybeSpontaneousStop(dt);
        UpdateSiren();

        Vector3 forward = TangentAt(distance);
        Vector3 position = transform.position;

        // ---- Longitudinal: desired speed, then IDM against the leader and junction stops ----
        float desired = DesiredSpeed(position, forward);
        float corridor = halfWidth + (canFilter ? 0.15f : 0.35f);
        TrafficWorld.FindLeader(position, forward, 0f, corridor, 45f, halfLength, this, out float gap, out TrafficActor leader, predictSeconds: 1.2f);
        // In a turn, also look along where the path is heading (the straight corridor misses
        // whoever is inside the curve, e.g. a car going straight on beside us).
        Vector3 turnAhead = TangentAt(distance + Mathf.Max(4f, speed));
        if (Vector3.Angle(turnAhead, forward) > 10f)
        {
            TrafficWorld.FindLeader(position, turnAhead, 0f, corridor, 15f, halfLength, this, out float turnGap, out TrafficActor turnLeader);
            if (turnGap < gap)
            {
                gap = turnGap;
                leader = turnLeader;
            }
        }
        // Two vehicles each waiting for the other (tangled at a corner): after a few seconds
        // one of them goes first.
        if (leader != null && leader.owner is TrafficAgent other && other.CurrentLeader == actor && speed < 0.3f && other.speed < 0.3f)
        {
            if (mutualSince < 0f)
                mutualSince = SimClock.Now;
            else if (SimClock.Now - mutualSince > 4f && GetInstanceID() < other.GetInstanceID())
                ghostThroughUntil = SimClock.Now + 3f;   // long enough to actually get clear
        }
        else
        {
            mutualSince = -1f;
        }
        // Tangled with a crossing vehicle in a junction (both stopped nose to side, not a queue):
        // after a few seconds the agent with the lower id squeezes through for a moment.
        if (leader != null && leader.owner is TrafficAgent crossing && gap < 1.5f && speed < 0.3f &&
            leader.velocity.sqrMagnitude < 0.1f && Vector3.Angle(leader.Forward, forward) > 30f)
        {
            if (tangleSince < 0f)
                tangleSince = SimClock.Now;
            else if (SimClock.Now - tangleSince > 6f && GetInstanceID() < crossing.GetInstanceID())
                ghostThroughUntil = SimClock.Now + 3f;
        }
        else if (leader == null || !(leader.owner is TrafficAgent))
        {
            tangleSince = -1f;
        }
        if (SimClock.Now < ghostThroughUntil && leader != null && leader.owner is TrafficAgent through &&
            !through.SqueezingPast)   // (that one is on its way round: wait for it)
        {
            leader = null;
            gap = float.PositiveInfinity;
        }
        if (RuleSwitch.StandOff || RuleSwitch.NearJunction)
            SqueezePast(position, forward, ref desired, ref gap, ref leader);
        CurrentLeader = leader;
        float leaderSpeed = leader != null ? Mathf.Max(0f, Vector3.Dot(leader.velocity, forward)) : 0f;
        float accel = Idm(desired, RuleSwitch.StandOff || RuleSwitch.NearJunction ? RoomToPullOut(gap, leader) : gap, leaderSpeed);
        if (way.Count > 0 && desired < 0f)
            accel = -ComfortDecel;   // squeezing past something: sideways first (Idm never asks for less than 0.1 m/s)

        float stopLine = JunctionStopDistance(position, gap, leaderSpeed, out WaitReason stopReason, out TrafficActor stopFor);
        // Still out of line (after filtering or passing) at a junction and about to turn across
        // someone alongside: wait at the entry (briefly) instead of swinging into them.
        bool holdForSide = false;
        // Waiting at a red light does not use up the patience: otherwise a car queued beside
        // someone for longer than that turns straight across them when the light changes.
        if (stopLine >= 0f && speed < 0.5f && outOfLineHoldSince >= 0f && !SideClear(position, forward, -Mathf.Sign(lateral)))
            outOfLineHoldSince = SimClock.Now;
        if (Mathf.Abs(lateral) > 0.6f && SimClock.Now - outOfLineHoldSince < 6f || outOfLineHoldSince < 0f)
            foreach (JunctionEntry entry in junctionEntries)
            {
                float ahead = Forward(distance, entry.entry);
                if (Mathf.Abs(lateral) <= 0.6f || ahead <= 0f || ahead > 12f || (loop && ahead > length * 0.5f))
                    continue;
                float turn = Vector3.SignedAngle(forward, TangentAt(entry.exit), Vector3.up);
                bool turnsAcross = (turn > 30f && lateral < 0f) || (turn < -30f && lateral > 0f);
                if (turnsAcross && !SideClear(position, forward, -Mathf.Sign(lateral), out TrafficActor beside))
                {
                    holdForSide = true;
                    if (stopLine < 0f || ahead < stopLine)
                        (stopReason, stopFor) = (WaitReason.Junction, beside);
                    stopLine = stopLine < 0f ? ahead : Mathf.Min(stopLine, ahead);
                }
            }
        if (holdForSide)
        {
            if (outOfLineHoldSince < 0f)
                outOfLineHoldSince = SimClock.Now;
        }
        else if (Mathf.Abs(lateral) <= 0.6f)
        {
            outOfLineHoldSince = -1f;
        }
        if (stopLine >= 0f)
            accel = Mathf.Min(accel, Idm(desired, Mathf.Max(0.1f, stopLine), 0f));

        if (behaviour == Behaviour.SuddenStop)
            accel = -MaxDecel * 0.9f;
        else if (behaviour == Behaviour.PullOver && Mathf.Abs(lateral - lateralTarget) < 0.4f)
            accel = Mathf.Min(accel, -ComfortDecel);

        if (SimClock.Now < squeezedUntil)
            accel = Mathf.Min(accel, -ComfortDecel);   // let the one alongside get ahead
        speed = Mathf.Clamp(speed + accel * dt, 0f, 30f);
        // Last resort: never drive into what is right in front (it braked harder than we can).
        if (leader != null && gap < 0.6f)
            speed = Mathf.Min(speed, leaderSpeed);
        float reverse = RuleSwitch.StandOff ? BackOut(position, forward, leader, gap, dt) : UpdateGiveWay(position, forward, leader, gap, dt);
        NoteWait(leader, gap, accel, stopLine, stopReason, stopFor);
        DebugState = $"{behaviour}{(passing ? " passing" : "")} v={SpeedKph:F0} lat={lateral:+0.0;-0.0}" +
            (leader != null ? $" leader={(leader.transform != null ? leader.transform.name : "?")}({leader.kind}) gap={gap:F1}" : "") +
            (stopLine >= 0f ? $" junction-stop={stopLine:F1}" : "") + $" at=({transform.position.x:F0},{transform.position.z:F0})";

        // ---- Lateral planning a few times a second ----
        if (SimClock.Now >= nextPlanTime)
        {
            nextPlanTime = SimClock.Now + 0.25f;
            // Make way for an ambulance running its siren behind us (rule "nearjunction": if it is really coming).
            if (behaviour == Behaviour.Normal && kind != ActorKind.Emergency &&
                TrafficWorld.EmergencyBehind(position, forward, 45f, this) is TrafficActor siren && (!RuleSwitch.NearJunction || ReallyComing(siren)))
                Yield(4f);
            if (way.Count == 0)   // (squeezing past somebody: the way is laid down)
                PlanLateral(position, forward, gap, leader, leaderSpeed, desired);
        }

        float lateralRate = canFilter ? 2.0f : kind == ActorKind.Bus ? 0.7f : Mathf.Lerp(0.9f, 1.6f, aggressiveness);
        float previousLateral = lateral;
        // Never slide sideways into something alongside (filtering bikes, cut-ins, pull-overs).
        float sideStep = lateralTarget - lateral;
        if (Mathf.Abs(sideStep) > 0.02f && way.Count == 0 && !SideClear(position, forward, Mathf.Sign(sideStep)))
            sideStep = 0f;
        float mostSideways = RuleSwitch.StandOff && reverse > 0f ? MaxSideways(reverse * dt) : SidewaysStep(dt);
        lateral = Mathf.MoveTowards(lateral, lateral + sideStep, Mathf.Min(lateralRate * dt, mostSideways));
        ClampLateral(dt);

        float travelled = reverse > 0f ? -reverse * dt : speed * dt;
        // Squeezing past something: never into anything.
        bool turning = true;
        bool held = (way.Count > 0 || SimClock.Now < guardedUntil) && !TakeStep(previousLateral, RuleSwitch.StandOff && reverse > 0f, ref travelled, ref turning);
        distance = loop ? Mathf.Repeat(distance + travelled, length) : Mathf.Clamp(distance + travelled, 0f, length);
        if (!loop && distance >= length - 0.01f)
        {
            // Open paths (e.g. the wrong-way scooter) start over, but only out of the ego car's sight.
            if (EgoWithin(Sample(0f), 70f) || EgoWithin(Sample(length), 70f))
            {
                speed = 0f;
                travelled = 0f;
                actor.NoteWait(WaitReason.OwnStop);
            }
            else
            {
                distance = 0f;
                lateral = lateralTarget = 0f;
                passing = false;
            }
        }
        // (Backing towards the kerb the tail leads, so the nose points the other way.)
        if (!held)
            Place(RuleSwitch.StandOff && reverse > 0f ? previousLateral - lateral : lateral - previousLateral, Mathf.Abs(travelled), turning);

        Vector3 moved = transform.position - lastPosition;
        actor.velocity = moved / Mathf.Max(dt, 0.0001f);
        lastPosition = transform.position;

        HandleStuck(dt, stopLine >= 0f);
    }

    /// <summary>
    /// For JamMeter: what keeps us from driving on, read off what this step has just decided (`accel`; the leader and its
    /// gap; the stop line, why it is there and for whom). Decides nothing itself.
    /// </summary>
    private void NoteWait(TrafficActor leader, float gap, float accel, float stopLine, WaitReason stopReason, TrafficActor stopFor)
    {
        if (GivingWay || SimClock.Now < squeezedUntil)
            actor.NoteWait(WaitReason.GivingWay, backingFor ?? TrafficWorld.Actors.Find(other => other.kind == ActorKind.Ego));
        else if (behaviour == Behaviour.SuddenStop || (behaviour == Behaviour.PullOver && Mathf.Abs(lateral - lateralTarget) < 0.4f))
            actor.NoteWait(WaitReason.OwnStop);
        else if (accel > 0.5f)
            actor.NoteWait(WaitReason.Nothing);   // pulling away
        else if (stopLine >= 0f && stopLine < gap)
            actor.NoteWait(stopReason, stopFor);
        else if (leader != null && leader.IsParked && actor.passBlocker != null)
            actor.NoteWait(WaitReason.NoGap, actor.passBlocker);
        else
            actor.NoteWait(leader != null ? WaitReason.Leader : WaitReason.Nothing, leader);
    }

    private float DesiredSpeed(Vector3 position, Vector3 forward)
    {
        float kph = cruiseKph;
        if (behaviour == Behaviour.Emergency)
            kph = cruiseKph * 1.6f;
        else
            kph = Mathf.Min(kph, TrafficWorld.ZoneSpeedLimit(position, out _) * Mathf.Lerp(0.9f, 1.25f, aggressiveness));
        if (behaviour == Behaviour.Yield)
            kph = Mathf.Min(kph, 6f);

        // Corners.
        float turn = TurnAngleAhead(Mathf.Max(12f, speed * 2.5f));
        kph = Mathf.Lerp(kph, Mathf.Min(kph, kind == ActorKind.TwoWheeler ? 18f : 14f), Mathf.InverseLerp(15f, 70f, turn));

        // Approaching a junction without a working signal: slow down to look both ways.
        foreach (JunctionEntry entry in junctionEntries)
        {
            float ahead = Forward(distance, entry.entry);
            if (ahead < 25f && entry.junction.EffectiveMode != JunctionControl.Mode.Signal && (!loop || ahead < length * 0.5f))
                kph = Mathf.Min(kph, Mathf.Lerp(kind == ActorKind.TwoWheeler ? 22f : 18f, kph, ahead / 25f));
        }

        // Speed breakers: everyone slows (two-wheelers a bit less).
        if (TrafficWorld.HazardAhead(position, forward, lateral * 0f, halfWidth + 6f, 14f, HazardKind.SpeedBreaker, out float breaker) != null)
            kph = Mathf.Min(kph, Mathf.Lerp(kind == ActorKind.TwoWheeler ? 12f : 8f, kph, Mathf.InverseLerp(3f, 14f, breaker)));
        // Potholes we cannot steer round.
        if (TrafficWorld.HazardAhead(position, forward, 0f, halfWidth + 0.2f, 12f, HazardKind.Pothole, out _) != null)
            kph = Mathf.Min(kph, 12f);
        return kph / 3.6f;
    }

    private float Idm(float desired, float gap, float leaderSpeed)
    {
        float headway = Mathf.Lerp(1.6f, 0.8f, aggressiveness);
        float minGap = canFilter ? 1.0f : Mathf.Lerp(2.5f, 1.5f, aggressiveness);
        float free = MaxAccel * (1f - Mathf.Pow(speed / Mathf.Max(desired, 0.1f), 4f));
        if (float.IsInfinity(gap))
            return Mathf.Clamp(free, -MaxDecel, MaxAccel);
        float approach = speed - leaderSpeed;
        float wanted = minGap + Mathf.Max(0f, speed * headway + speed * approach / (2f * Mathf.Sqrt(MaxAccel * ComfortDecel)));
        float interaction = -MaxAccel * Mathf.Pow(wanted / Mathf.Max(gap, 0.1f), 2f);
        return Mathf.Clamp(free + interaction, -MaxDecel, MaxAccel);
    }

    // =========================================================
    // LATERAL PLANNING
    // =========================================================

    private void PlanLateral(Vector3 position, Vector3 forward, float gap, TrafficActor leader, float leaderSpeed, float desired)
    {
        actor.passBlocker = null;
        int index = IndexAt(distance);
        float kerbRoom = KerbRoom(index);
        float kerbSign = kerbIsLeft ? -1f : 1f;
        bool staticLeader = leader != null && (leader.kind == ActorKind.Static || leader.owner is StaticObstacle);
        bool nearJunction = RuleSwitch.NearJunction ? JunctionInTheWay(position, forward, staticLeader || (passing && passingParked))
            : InOrNearJunction(position, staticLeader ? 3f : 10f);

        switch (behaviour)
        {
            case Behaviour.PullOver:
            case Behaviour.SuddenStop when kind == ActorKind.AutoRickshaw:
                lateralTarget = kerbSign * kerbRoom * 0.9f;
                return;
            case Behaviour.Yield:
                lateralTarget = kerbSign * kerbRoom;
                return;
            case Behaviour.CutIn:
                lateralTarget = cutInTarget;
                return;
            case Behaviour.Filter:
                // Overtake on the kerb side (left in India) through the gap next to the kerb.
                lateralTarget = kerbSign * kerbRoom;
                return;
        }
        if (SimClock.Now < giveWayUntil)
        {
            passing = false;
            lateralTarget = -RoomLeft(index);
            return;
        }
        // Head-on with an oncoming vehicle in our line (wrong-way rider, someone overtaking):
        // both edge to their own left, as Indian drivers do, so they can squeeze past.
        if (leader != null && leader.IsVehicle && gap < 15f && Vector3.Dot(leader.Forward, forward) < -0.5f)
        {
            passing = false;
            lateralTarget = -RoomLeft(index);
            return;
        }
        if (nearJunction)
        {
            passing = false;
            lateralTarget = 0f;
            return;
        }

        // Blocked by something slow or stopped?
        bool slowLeader = leader != null && gap < 22f &&
            (leaderSpeed < 1.5f || leader.kind >= ActorKind.Pedestrian || leaderSpeed < desired * 0.5f);
        if (slowLeader)
        {
            if (blockedSince < 0f)
                blockedSince = SimClock.Now;
        }
        else
        {
            blockedSince = -1f;
        }

        float patience = Mathf.Lerp(2.0f, 0.5f, aggressiveness) * (canFilter ? 0.5f : 1f);
        // No overtaking in the run-up to a junction (it ends in a swerve across the box).
        bool junctionAhead = false;
        foreach (JunctionEntry entry in junctionEntries)
            junctionAhead |= Forward(distance, entry.entry) < 35f && (!loop || Forward(distance, entry.entry) < length * 0.5f);
        // Rule "nearjunction": stuck behind something parked for 8 s, it goes round it there too, if it is past it before the line.
        float spare = float.PositiveInfinity;
        if (RuleSwitch.NearJunction && junctionAhead && staticLeader && blockedSince >= 0f && SimClock.Now - blockedSince > 8f)
        {
            spare = RoomBeforeLine(forward, gap, leader);
            junctionAhead = spare < 0f;
        }
        // (SideClear does not see what stands beside the front half of a bus or lorry: rule "nearjunction" finds it a way past, StandOff.cs.)
        bool tooLong = RuleSwitch.NearJunction && staticLeader && halfLength > 3f;
        if (allowPassing && !passing && !junctionAhead && !tooLong && blockedSince >= 0f && SimClock.Now - blockedSince > patience)
        {
            TryStartPass(position, forward, gap, index, spare);
            passingParked = passing && staticLeader;
        }

        if (passing && speed < 0.3f && gap < 3f)
        {
            if (passBlockedSince < 0f)
                passBlockedSince = SimClock.Now;
            else if (SimClock.Now - passBlockedSince > 4f)
            {
                passing = false;   // dead end: re-plan (another side, or the oncoming lane)
                passBlockedSince = -1f;
            }
        }
        else
        {
            passBlockedSince = -1f;
        }

        if (passing)
        {
            // Return to the lane once the obstacle is behind us and the lane ahead is clear.
            TrafficWorld.FindLeader(position, forward, -lateral, halfWidth + 0.3f, 20f, halfLength, this, out float laneGap, out _);
            bool laneClear = laneGap > 8f && TrafficWorld.CorridorClear(position, forward, -lateral, halfWidth + 0.3f, 6f, 4f, this, 1f);
            bool stillBlocked = slowLeader && gap < 8f;
            // Something blocking the passing lane too, with more room back in our own lane: go back.
            bool passingLaneBlocked = staticLeader && gap < 12f && laneGap > gap + 3f;
            if (laneClear && (passingLaneBlocked || (!stillBlocked && (blockedSince < 0f || gap > 18f))))
            {
                passing = false;
                lateralTarget = 0f;
            }
            else
            {
                lateralTarget = passOffset;
            }
            return;
        }

        // Steer round a pothole in our wheel path if there is room in the lane.
        RoadHazardInfo pothole = TrafficWorld.HazardAhead(position, forward, lateral, halfWidth + 0.3f, 18f, HazardKind.Pothole, out _);
        if (pothole != null)
        {
            float side = Vector3.Dot(pothole.position - position, Vector3.Cross(Vector3.up, forward)) - lateral;
            float dodge = side > 0f ? -(pothole.radius + halfWidth + 0.3f) : (pothole.radius + halfWidth + 0.3f);
            float target = lateral + (side > 0f ? dodge + side : dodge + side);
            target = Mathf.Clamp(target, -RoomLeft(index), RoomRight(index));
            if (TrafficWorld.CorridorClear(position, forward, target - lateral, halfWidth + 0.2f, 5f, 15f, this, 1f))
            {
                lateralTarget = target;
                return;
            }
        }
        lateralTarget = Mathf.MoveTowards(lateralTarget, 0f, 0.5f);
    }

    /// <summary>
    /// Rule "nearjunction": does a junction keep us in our lane here? As InOrNearJunction, but one that we are leaving, our nose
    /// already out of the box, does not keep us behind something parked, nor break off the pass round it.
    /// </summary>
    private bool JunctionInTheWay(Vector3 position, Vector3 forward, bool parkedThing)
    {
        foreach (JunctionControl junction in TrafficWorld.Junctions)
            if (junction.Contains(position, parkedThing ? 3f : 10f) &&
                !(parkedThing && Vector3.Dot(position - junction.Centre, forward) + halfLength > junction.halfSize))
                return true;
        return false;
    }

    /// <summary>
    /// Rule "nearjunction": metres left between our nose and the stop line of the next junction once our tail is past the parked
    /// thing `gap` metres ahead. Below 0: we would still be beside it at the line.
    /// </summary>
    private float RoomBeforeLine(Vector3 forward, float gap, TrafficActor parked)
    {
        float toLine = float.PositiveInfinity;
        foreach (JunctionEntry entry in junctionEntries)
        {
            float ahead = Forward(distance, entry.entry);
            if (ahead >= 0f && (!loop || ahead < length * 0.5f))
                toLine = Mathf.Min(toLine, ahead - 1.5f);
        }
        Vector3 body = parked.transform.forward;
        float thing = 2f * (Mathf.Abs(Vector3.Dot(body, forward)) * parked.halfLength + Mathf.Abs(Vector3.Cross(body, forward).y) * parked.halfWidth);
        return toLine - (gap + thing + 1f + 3f * halfLength);
    }

    /// <summary>`spare`: metres left before the stop line once we are past (rule "nearjunction"); the oncoming lane is only used if we are back out of it by then.</summary>
    private void TryStartPass(Vector3 position, Vector3 forward, float gap, int index, float spare = float.PositiveInfinity)
    {
        var candidates = new List<(float offset, bool oncoming)>();
        float left = RoomLeft(index), right = RoomRight(index);
        if (right >= laneWidth * 0.8f) candidates.Add((laneWidth, false));
        if (left >= laneWidth * 0.8f) candidates.Add((-laneWidth, false));
        if (canFilter)
        {
            float kerb = kerbIsLeft ? -left : right;
            candidates.Add((kerb, false));                                   // overtake on the kerb side
            candidates.Add((Mathf.Min(right, laneWidth * 0.5f), false));     // ride the lane line
            candidates.Add((-Mathf.Min(left, laneWidth * 0.5f), false));
        }
        float oncoming = passRight != null && index < passRight.Length ? passRight[index] : 0f;
        if (oncoming > 0.5f)
            candidates.Add((Mathf.Min(right + oncoming, laneWidth), true));

        foreach ((float offset, bool isOncoming) in candidates)
        {
            if (Mathf.Abs(offset) < 0.5f)
                continue;
            if (isOncoming && spare < offset / MaxSideways(1f))
                continue;
            float relative = offset - lateral;
            float corridor = halfWidth + (canFilter ? 0.3f : 0.4f);   // room to pull away beside a neighbour
            TrafficWorld.FindLeader(position, forward, relative, corridor, 40f, halfLength, this, out float newGap, out TrafficActor inTheWay);
            if (newGap < Mathf.Max(gap + 4f, 8f))
            {
                actor.NotePassBlocker(inTheWay);
                continue;
            }
            float clearAhead = isOncoming ? 45f : 6f;
            if (!TrafficWorld.CorridorClear(position, forward, relative, corridor, 6f, clearAhead, this, isOncoming ? 2.5f : 1f, out inTheWay))
            {
                actor.NotePassBlocker(inTheWay);
                continue;
            }
            actor.passBlocker = null;
            passOffset = offset;
            passing = true;
            lateralTarget = offset;
            return;
        }
    }

    /// <summary>True if the strip just beside our body on `side` (+1 right, -1 left) is free.</summary>
    private bool SideClear(Vector3 position, Vector3 forward, float side) => SideClear(position, forward, side, out _);

    private bool SideClear(Vector3 position, Vector3 forward, float side, out TrafficActor beside)
    {
        // Wide enough to cover the nose swinging out as the body yaws into the move. Anyone
        // coming up behind in that strip needs about a second of room (moving back into the
        // lane a metre in front of a car pulling away from the stop line ends in a crash).
        const float strip = 0.7f;
        return TrafficWorld.CorridorClear(position, forward, side * (halfWidth + strip), strip,
            halfLength + 0.5f, halfLength + 1.0f, this, 1.0f, out beside);
    }

    /// <summary>
    /// Sideways metres allowed while rolling `travelled` metres forward: no more than the heading
    /// lean Place() can show (12 degrees, 25 for two-wheelers). A vehicle moves sideways only by
    /// steering while it rolls, so a stopped one never slides.
    /// </summary>
    private float MaxSideways(float travelled) =>
        travelled * Mathf.Tan((kind == ActorKind.TwoWheeler ? 25f : 12f) * Mathf.Deg2Rad);

    /// <summary>
    /// Sideways metres a lane change, filter or cut-in may cover this step: none when stopped
    /// (no sliding), otherwise what the heading lean shows, but at least a slow 0.25 m/s once
    /// rolling (queues must still be able to untangle at a crawl).
    /// </summary>
    private float SidewaysStep(float dt)
    {
        // Two-wheelers really do sidestep in a queue (feet down, a push sideways): keep their
        // old freedom; it is four-wheelers drifting sideways that looks wrong.
        if (kind == ActorKind.TwoWheeler)
            return (0.1f + speed * 0.45f) * dt;
        // Stopped close behind something it must get round (a stall, a table, a parked car):
        // edge out slowly with the wheel turned, as a driver does; Place() leans the body into
        // it. Never otherwise: a car waiting in its lane stays put.
        if (speed < 0.3f)
            return passing || blockedSince >= 0f || way.Count > 0 ? 0.12f * dt : 0f;
        return Mathf.Max(MaxSideways(speed * dt), 0.25f * dt);
    }

    private void ClampLateral(float dt)
    {
        int index = IndexAt(distance);
        float maxRight = RoomRight(index) + ((passing || way.Count > 0) && passRight != null && index < passRight.Length ? passRight[index] : 0f);
        float maxLeft = RoomLeft(index);
        if (way.Count > 0)   // (squeezing past something: as far as the way may go)
        {
            KerbsAt(0f, halfWidth, StandOff.LaneOver, out float kerb, out maxRight, out _);
            maxLeft = -kerb;
        }
        // Ease back inside when the usable width narrows instead of jumping sideways.
        float clamped = Mathf.Clamp(lateral, -maxLeft, maxRight);
        // Back inside the usable width: with the lane change's limit once rolling, and only a
        // barely visible 0.15 m/s when stopped (it was 0.6 m/s, an obvious slide).
        float limit = kind == ActorKind.TwoWheeler ? (0.6f + speed * 0.25f) * dt
            : speed < 0.3f ? 0.15f * dt : Mathf.Min((0.6f + speed * 0.25f) * dt, Mathf.Max(MaxSideways(speed * dt), 0.3f * dt));
        float step = Mathf.MoveTowards(lateral, clamped, limit) - lateral;
        // ...but never into the ego car alongside (a car that queued beside it at a light and is
        // squeezed back into line in the junction): hold the line and drop back. Only the ego:
        // other traffic overlapping for a moment is harmless, and waiting for every road user
        // alongside jammed traffic returning to its lane past stalls and closed lanes.
        if (Mathf.Abs(step) > 0.0001f && EgoAlongside(transform.position, TangentAt(distance), Mathf.Sign(step)))
        {
            squeezedUntil = SimClock.Now + 0.5f;
            return;
        }
        lateral += step;
    }

    private float squeezedUntil = -1f;

    private bool EgoAlongside(Vector3 position, Vector3 forward, float side)
    {
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        foreach (TrafficActor other in TrafficWorld.Actors)
        {
            if (other.kind != ActorKind.Ego || other.transform == null)
                continue;
            Vector3 offset = other.Position - position;
            float along = Vector3.Dot(offset, forward);
            float across = Vector3.Dot(offset, right);
            return Mathf.Sign(across) == Mathf.Sign(side) && Mathf.Abs(across) < halfWidth + other.halfWidth + 1.2f &&
                along > -(halfLength + other.halfLength + 2f) && along < halfLength + other.halfLength + 1f;
        }
        return false;
    }

    private float RoomLeft(int i) => Mathf.Max(0f, (roomLeft != null && i < roomLeft.Length ? roomLeft[i] : 1f) - halfWidth - 0.2f);
    private float RoomRight(int i) => Mathf.Max(0f, (roomRight != null && i < roomRight.Length ? roomRight[i] : 1f) - halfWidth - 0.2f);
    private float KerbRoom(int i) => kerbIsLeft ? RoomLeft(i) : RoomRight(i);

    // =========================================================
    // JUNCTIONS
    // =========================================================

    private void IndexJunctions()
    {
        junctionEntries.Clear();
        int n = path.Length;
        foreach (JunctionControl junction in TrafficWorld.Junctions)
        {
            // Walk the path starting from a point outside this junction, so a path that
            // happens to start inside it still gets its true entry and exit.
            int first = 0;
            while (first < n && junction.Contains(path[first]))
                first++;
            if (first == n)
                continue;
            bool inside = false;
            float entry = 0f;
            int steps = loop ? n : n - first - 1;
            for (int k = 1; k <= steps; k++)
            {
                int i = (first + k) % n;
                int previous = (first + k - 1) % n;
                bool now = junction.Contains(path[i]);
                if (now && !inside)
                    entry = cumulative[previous];
                if (!now && inside)
                    junctionEntries.Add(new JunctionEntry { junction = junction, entry = entry, exit = cumulative[i], direction = TangentAt(entry) });
                inside = now;
            }
        }
    }

    /// <summary>
    /// Metres to the stop line of the next junction we may not enter yet (-1 if free to go). `reason` and `who` say
    /// why that line is there (for JamMeter).
    /// </summary>
    private float JunctionStopDistance(Vector3 position, float leaderGap, float leaderSpeed, out WaitReason reason, out TrafficActor who)
    {
        reason = WaitReason.Nothing;
        who = null;
        float best = -1f;
        bool held = false;
        foreach (JunctionEntry entry in junctionEntries)
        {
            float ahead = Forward(distance, entry.entry);
            float behind = Forward(entry.exit, distance);   // how far past the exit we are
            // Entry already behind us: on a loop the forward distance wraps past half the loop,
            // on an open path it goes negative. Release the junction once past its exit.
            bool through = loop ? ahead > length * 0.5f : ahead < 0f;
            if (through)
            {
                if (loop ? behind < length * 0.5f : behind >= 0f)
                    entry.junction.Release(this);
                continue;
            }
            if (behaviour == Behaviour.Emergency)
                continue;
            bool signalled = entry.junction.EffectiveMode == JunctionControl.Mode.Signal;
            // Signals are watched from a distance; informal junctions are negotiated at the entry.
            if (ahead > (signalled ? 30f : 12f))
                continue;

            bool allowed = entry.junction.MayEnter(this, entry.direction, aggressiveness);
            // An amber we cannot stop for: go through.
            if (!allowed && signalled && entry.junction.LightFor(entry.direction) == TrafficSignal.Light.Amber &&
                ahead < speed * speed / 8f + 1f)
                allowed = true;
            TrafficActor refusedBy = allowed ? null : entry.junction.RefusedBy(this);
            WaitReason refusal = refusedBy != null ? WaitReason.Junction : WaitReason.RedLight;
            // Don't block the box: wait if the vehicle ahead is stopped in or just past the junction.
            float span = Forward(entry.entry, entry.exit);
            // (Rule "green": whoever turns off minds somebody straight ahead only inside the box; for the road it turns into
            // JunctionControl has looked already.)
            if (allowed && ahead > 1f && leaderSpeed < 1f && (RuleSwitch.Green && Vector3.Angle(entry.direction, TangentAt(entry.exit + 4f)) > 45f
                    ? leaderGap < Vector3.Dot(entry.junction.Centre - position, entry.direction) + entry.junction.halfSize - halfLength
                    : leaderGap < ahead + span + halfLength * 2f + 2f) && !WayPastBeyond())
            {
                entry.junction.Release(this);
                allowed = false;
                (refusal, refusedBy) = (WaitReason.Leader, CurrentLeader);
            }
            if (!allowed)
            {
                held = true;
                float line = ahead - (RuleSwitch.Green && signalled ? Mathf.Max(1.5f, halfLength - 2.4f) : 1.5f);   // (`ahead` counts from the middle: a bus stood 1.2 m over the line)
                if (best < 0f || line < best)
                {
                    best = Mathf.Max(0f, line);
                    (reason, who) = (refusal, refusedBy);
                }
            }
            else if (wasHeldAtJunction && speed < 0.5f && ahead < 6f)
            {
                // The way just opened: start moving after a human reaction time.
                if (goAt < 0f)
                    goAt = SimClock.Now + reactionDelay;
                if (SimClock.Now < goAt)
                {
                    held = true;
                    best = Mathf.Max(0f, ahead - 1.5f);
                    (reason, who) = (WaitReason.OwnStop, null);   // slow to react
                }
            }
        }
        if (held)
            wasHeldAtJunction = true;
        else if (best < 0f)
        {
            wasHeldAtJunction = false;
            goAt = -1f;
        }
        return best;
    }

    /// <summary>For JunctionControl (rule "green"): where our lane path leaves the box of `junction` the next time, and which way it goes from there.</summary>
    internal bool WayOutOf(JunctionControl junction, out Vector3 point, out Vector3 direction)
    {
        point = direction = Vector3.zero;
        float nearest = float.PositiveInfinity;
        foreach (JunctionEntry entry in junctionEntries)
        {
            float ahead = Forward(distance, entry.entry);
            if (entry.junction != junction || ahead < 0f || ahead >= nearest)
                continue;
            nearest = ahead;
            point = Sample(entry.exit);
            direction = TangentAt(entry.exit + 4f);   // (past the end of the bend)
        }
        return !float.IsInfinity(nearest);
    }

    private bool InOrNearJunction(Vector3 position, float margin)
    {
        foreach (JunctionControl junction in TrafficWorld.Junctions)
            if (junction.Contains(position, margin))
                return true;
        return false;
    }

    // =========================================================
    // RANDOM EVENTS, SIREN, STUCK GUARD
    // =========================================================

    private void MaybeSpontaneousStop(float dt)
    {
        if (spontaneousStopsPerMinute <= 0f || behaviour != Behaviour.Normal)
            return;
        if (random.value < spontaneousStopsPerMinute / 60f * dt)
        {
            if (kind == ActorKind.Bus) PullOver(random.Range(6f, 12f));
            else if (random.value < 0.5f) SuddenStop(random.Range(2f, 6f));
            else PullOver(random.Range(3f, 8f));
        }
    }

    private void UpdateSiren()
    {
        if (sirenLamps == null || sirenLamps.Length == 0)
            return;
        bool on = actor != null && actor.emergencyActive;
        bool phase = Mathf.Repeat(SimClock.Now * 4f, 2f) < 1f;
        for (int i = 0; i < sirenLamps.Length; i++)
        {
            if (sirenLamps[i] == null) continue;
            Material wanted = !on ? lampOff : ((i % 2 == 0) == phase ? sirenRed : sirenBlue);
            if (sirenLamps[i].sharedMaterial != wanted)
                sirenLamps[i].sharedMaterial = wanted;
        }
    }

    /// <summary>
    /// Narrow-street standoff: we wait behind something parked on our side, the ego car waits facing
    /// us behind something parked on its side, and only one of us fits through the gap between them.
    /// After 5 s we give way: back off up to 10 m, tuck in to our kerb and hold until the ego car has
    /// gone by. Returns the reversing speed (m/s, 0 when not reversing); sets speed to 0 while giving way.
    /// </summary>
    private float UpdateGiveWay(Vector3 position, Vector3 forward, TrafficActor leader, float gap, float dt)
    {
        TrafficActor ego = null;
        foreach (TrafficActor other in TrafficWorld.Actors)
            if (other.kind == ActorKind.Ego && other.transform != null)
            {
                Vector3 to = other.Position - position;
                to.y = 0f;
                if (to.magnitude < 30f && Vector3.Dot(to, forward) > 0f && Vector3.Dot(other.Forward, forward) < -0.5f)
                    ego = other;
            }
        if (SimClock.Now < giveWayUntil)
        {
            if (ego == null)
            {
                giveWayUntil = -1f;   // it has gone by
                return 0f;
            }
            speed = 0f;
            if (backedOff >= GiveWayBackOff)
                return 0f;
            TrafficWorld.FindLeader(position, -forward, 0f, halfWidth + 0.3f, 6f, halfLength, this, out float rearGap, out _);
            if (rearGap < 2f)
                return 0f;
            backedOff += 1.5f * dt;
            return 1.5f;
        }
        // Queued behind someone who is giving way: give way too (the back of the queue reverses
        // first, which frees room for the ones in front).
        if (leader != null && leader.owner is TrafficAgent ahead && ahead.GivingWay && gap < 8f && ego != null)
        {
            giveWayUntil = SimClock.Now + 25f;
            backedOff = 0f;
            passing = false;
            speed = 0f;
            return 0f;
        }
        bool parkedLeader = leader != null && gap < 5f && leader.kind != ActorKind.Ego && !(leader.owner is TrafficAgent) &&
            (leader.kind == ActorKind.Static || leader.owner is StaticObstacle || (leader.IsVehicle && leader.velocity.sqrMagnitude < 0.01f));
        bool standoff = parkedLeader && speed < 0.3f && ego != null && ego.velocity.sqrMagnitude < 1f &&
            Vector3.Distance(ego.Position, position) < 25f && behaviour == Behaviour.Normal;
        standoffSince = standoff ? (standoffSince < 0f ? SimClock.Now : standoffSince) : -1f;
        if (standoffSince >= 0f && SimClock.Now - standoffSince > 5f)
        {
            standoffSince = -1f;
            giveWayUntil = SimClock.Now + 25f;
            backedOff = 0f;
            passing = false;
            speed = 0f;
        }
        return 0f;
    }

    private void HandleStuck(float dt, bool atJunctionStop)
    {
        if (speed > 0.3f || atJunctionStop || behaviour != Behaviour.Normal)
        {
            stuckSince = -1f;
            return;
        }
        if (stuckSince < 0f)
            stuckSince = SimClock.Now;
        if (SimClock.Now - stuckSince < 30f)
            return;
        // Skip ahead only where the ego car cannot see it happen.
        if (EgoWithin(transform.position, 90f))
            return;
        // ...and only onto a free stretch of lane outside any junction (busy streets: look further).
        float target = -1f;
        Vector3 spot = Vector3.zero;
        for (float skip = 25f; skip <= (loop ? 85f : 25f); skip += 15f)
        {
            float candidate = loop ? Mathf.Repeat(distance + skip, length) : 0f;
            Vector3 at = Sample(candidate);
            if (InOrNearJunction(at, 2f) || EgoWithin(at, 90f))
                continue;
            bool free = true;
            foreach (TrafficActor other in TrafficWorld.Actors)
                if (other.owner != (object)this && other.transform != null && Vector3.Distance(other.Position, at) < halfLength + other.halfLength + 4f)
                {
                    free = false;
                    break;
                }
            if (free)
            {
                target = candidate;
                spot = at;
                break;
            }
        }
        if (target < 0f)
            return;
        distance = target;
        way.Clear();
        lateral = lateralTarget = 0f;
        transform.position = spot;   // visible to the next agent's check this same step
        passing = false;
        stuckSince = -1f;
        Place(0f, 0f);
        lastPosition = transform.position;
    }

    /// <summary>
    /// RL validation: jumps ahead along the path to the first free stretch of lane (outside junctions) that
    /// is at least `radius` from every given point, so a seeded scenario can use those points whatever the
    /// traffic was doing. False: no such stretch (the agent stays where it is).
    /// </summary>
    public bool MoveClearOf(IReadOnlyList<Vector3> points, float radius)
    {
        if (path == null || path.Length < 2 || length <= 0f)
            return false;
        for (float skip = 15f; skip < (loop ? length : 15.5f); skip += 15f)
        {
            float candidate = loop ? Mathf.Repeat(distance + skip, length) : 0f;
            Vector3 at = Sample(candidate);
            if (InOrNearJunction(at, 2f))
                continue;
            bool free = true;
            foreach (Vector3 p in points)
                free &= Vector3.Distance(new Vector3(p.x, at.y, p.z), at) >= radius;
            if (!free)
                continue;
            foreach (TrafficActor other in TrafficWorld.Actors)
                if (other.owner != (object)this && other.transform != null && Vector3.Distance(other.Position, at) < halfLength + other.halfLength + 4f)
                {
                    free = false;
                    break;
                }
            if (!free)
                continue;
            distance = candidate;
            lateral = lateralTarget = 0f;
            speed = 0f;
            transform.position = at;
            passing = false;
            stuckSince = -1f;
            Place(0f, 0f);
            lastPosition = transform.position;
            return true;
        }
        return false;
    }

    // =========================================================
    // SEEDED DRIVES (SeededDrive)
    // =========================================================

    public void BeginSeededDrive(int seed, int stream)
    {
        random.Seed(seed, stream);
        DrawReactionDelay();
        passingParked = false;
        ForgetStandOff();
    }

    /// <summary>
    /// Puts the vehicle on a free stretch of its lane, picked at random: its whole body outside junctions, 4 m
    /// or more from everything in `others`, and 14 m or more from every point in `keepClear`. False: there is none
    /// (it stays where it is).
    /// </summary>
    public bool StartAnywhere(IReadOnlyList<Vector3> keepClear, IReadOnlyList<TrafficActor> others)
    {
        if (path == null || path.Length < 2 || length <= 0f)
            return false;
        float span = loop ? length : length * 0.8f;   // an open path ends: leave some of it to drive
        float at = 0f;
        bool free = false;
        for (int attempt = 0; attempt < 30 && !free; attempt++)
        {
            at = random.Range(0f, span);
            free = FreeToStart(Sample(at), keepClear, others);
        }
        // A crowded lane: take the first free stretch after the last try.
        for (float tried = 0f; tried < span && !free; tried += 3f)
        {
            at = Mathf.Repeat(at + 3f, span);
            free = FreeToStart(Sample(at), keepClear, others);
        }
        if (!free)
            return false;
        distance = at;
        SeededDrive.MoveTo(this, Sample(at), Quaternion.LookRotation(TangentAt(at), Vector3.up));
        lastPosition = transform.position;
        return true;
    }

    private bool FreeToStart(Vector3 at, IReadOnlyList<Vector3> keepClear, IReadOnlyList<TrafficActor> others)
    {
        if (InOrNearJunction(at, halfLength + 1f))
            return false;
        foreach (Vector3 p in keepClear)
            if (Vector3.Distance(new Vector3(p.x, at.y, p.z), at) < 14f + halfLength)
                return false;
        foreach (TrafficActor other in others)
            if (Vector3.Distance(other.Position, at) < halfLength + other.halfLength + 4f)
                return false;
        return true;
    }

    private static bool EgoWithin(Vector3 point, float range)
    {
        foreach (TrafficActor other in TrafficWorld.Actors)
            if (other.kind == ActorKind.Ego && Vector3.Distance(other.Position, point) < range)
                return true;
        return false;
    }

    // =========================================================
    // PATH GEOMETRY
    // =========================================================

    private float leanYaw;

    private void Place(float lateralDelta, float travelled, bool turn = true)
    {
        Vector3 tangent = TangentAt(distance);
        Vector3 right = Vector3.Cross(Vector3.up, tangent);
        Vector3 position = Sample(distance) + right * lateral;
        // Lean the heading into sideways moves so lane changes look like steering.
        // Small for long vehicles: the lean swings the tail out sideways.
        float maxYaw = kind == ActorKind.TwoWheeler ? 25f : 12f;
        float yaw = travelled > 0.001f ? Mathf.Atan2(lateralDelta, travelled) * Mathf.Rad2Deg
            : Mathf.Abs(lateralDelta) > 0.00001f ? Mathf.Sign(lateralDelta) * maxYaw * 0.7f : 0f;
        // Eased, so the body turns into a sideways move (steering) instead of snapping or sliding.
        if (turn)
            leanYaw = Mathf.MoveTowards(leanYaw, Mathf.Clamp(yaw, -maxYaw, maxYaw), 40f * Time.deltaTime);
        Quaternion rotation = Quaternion.LookRotation(tangent, Vector3.up) * Quaternion.Euler(0f, leanYaw, 0f);
        if (body != null && Application.isPlaying)
        {
            body.MovePosition(position);
            body.MoveRotation(rotation);
        }
        else
        {
            transform.SetPositionAndRotation(position, rotation);
        }
    }

    private float Forward(float from, float to) => loop ? Mathf.Repeat(to - from, length) : to - from;

    private int IndexAt(float at)
    {
        at = loop ? Mathf.Repeat(at, length) : Mathf.Clamp(at, 0f, length);
        int low = 0, high = cumulative.Length - 1;
        while (high - low > 1)
        {
            int mid = (low + high) / 2;
            if (cumulative[mid] <= at) low = mid;
            else high = mid;
        }
        return Mathf.Min(low, path.Length - 1);
    }

    private Vector3 Sample(float at)
    {
        at = loop ? Mathf.Repeat(at, length) : Mathf.Clamp(at, 0f, length);
        int low = IndexAt(at);
        int next = loop ? (low + 1) % path.Length : Mathf.Min(low + 1, path.Length - 1);
        float segment = cumulative[Mathf.Min(low + 1, cumulative.Length - 1)] - cumulative[low];
        float t = segment > 0f ? (at - cumulative[low]) / segment : 0f;
        return Vector3.Lerp(path[low], path[next], t);
    }

    private Vector3 TangentAt(float at)
    {
        Vector3 d = Sample(at + 2.5f) - Sample(at - 1f);
        d.y = 0f;
        return d.sqrMagnitude > 0.0001f ? d.normalized : transform.forward;
    }

    private float TurnAngleAhead(float ahead)
    {
        return Vector3.Angle(TangentAt(distance), TangentAt(distance + ahead));
    }

    void OnDrawGizmosSelected()
    {
        if (path == null)
            return;
        Gizmos.color = kind == ActorKind.TwoWheeler ? Color.cyan : Color.yellow;
        int count = path.Length - (loop ? 0 : 1);
        for (int i = 0; i < count; i++)
            Gizmos.DrawLine(path[i] + Vector3.up * 0.3f, path[(i + 1) % path.Length] + Vector3.up * 0.3f);
    }
}
