using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;

/// <summary>
/// Validation only (CarRLAgent): how close our car came to others without touching them. Collisions are too rare to compare
/// two drivers by; near misses are not. The meter is called every physics step, only looks, and writes when a drive ends.
/// No driver reads anything from it, and it knows nothing of rule switches or of who is driving.
///
/// It looks at our car and one vehicle, person, animal or parked thing at a time, by their real outlines:
///   decel  m/s2 that would be needed now to avoid a touch: by our car alone or by the other alone, whichever is less, and
///          by both when one alone cannot do it. People and animals are not expected to brake.
///   ttc    s to the touch if both keep their speed, when they close at 1.5 m/s or more. It counts only while more than a
///          comfortable stop (2 m/s2) would be needed and the braking under way is not enough; otherwise every queue that
///          closes up would be a near miss.
///   pet    s between one leaving a place and the other getting there at 1.5 m/s or more. Only for paths that differ by more
///          than 30 degrees, never for somebody who follows the other; with people only when our car comes second. Taken
///          between outlines 0.15 m narrower on each side, so it is too long by 0.15 m / speed of each (0.04 s in all at
///          30 km/h, 0.2 s at 1.5 m/s).
///   gap    m between the outlines while they move past each other at more than 1 m/s.
/// decel and ttc need a touch in both predictions, straight on and on round the present curve, for 0.1 s: bends and turns
/// are no conflict. Touches predicted to be under 0.3 m deep, and vehicles that already drive side by side, are left to gap.
///
/// Near miss: decel over 3, ttc under 1.5, pet under 1.5 or gap under 0.3. Serious: decel over 4.5, ttc under 1 or pet
/// under 1. Nothing counts while both are under 1 m/s, nor people on the footpath, nor people while our car is under 1 m/s.
///
/// nearmiss_(process id).csv in the result folder. The first column says what a line is, and a line of names stands before
/// every block of the same kind. Metres, seconds, m/s and m/s2; empty: nothing to report.
///   event     one pair of road users; moments less than 3 s apart are one event. near = 0 marks those that only went beyond
///             wider limits (decel over 2, pet under 3, gap under 0.5), kept so that other limits can be tried later: they
///             are not near misses. start and end: first and last moment beyond the limits. ttc, pet, decel and gap are the
///             worst values, each for itself, closing and rel_speed the speeds at the worst ttc and gap. t, speeds, place
///             and status line (doing) are those of the worst moment. our_braking and their_braking: hardest real braking
///             from start to 1 s after the end. v_us under 0.5: our car stood, the other one did it (a line of its own).
///             over_line: m our outline reaches over the centre line (below zero: on our side), empty in junctions.
///   held      a scripted vehicle that looks at our car (its leader, or the one it waits for) lost more than 1.5 m/s within
///             0.5 s (how = brake) or came to a stand (how = stand), not by its own choice. behind = 1: it was following us,
///             0: our car was in its way from somewhere else
///   junction  the step in which our front edge (backwards = 1: our tail, driving backwards) went into a junction box: the
///             light for our way in and for how long it had shown that (at most since the drive began), what the junction
///             last answered our car (yes, no and why, or not asked), and whether our car had its place in the box
///   pass      the smallest gap while we drove past something at 2 km/h or more, if under 1 m
///   drive     one line per drive, its last: km, seconds, near misses and serious ones of our moving car with road users, near
///             misses with parked things, near misses while we stood, how often others braked hard or stood because of us, and
///             plain_ttc: ttc under 1.5 with road users whatever the braking, so closing queues are in it
/// </summary>
public class NearMissMeter
{
    private const float FootpathHeight = 0.08f;   // the asphalt is at 0, the footpath at 0.15 m
    private const float LaneToLine = 1.98f;       // from the lane our route runs in to the centre line

    // JunctionControl tells nobody who has a place in its box; asking MayEnter would change who goes first.
    private static readonly FieldInfo OccupantsOf = typeof(JunctionControl).GetField("occupants", BindingFlags.Instance | BindingFlags.NonPublic);

    private class Crossing
    {
        public JunctionControl junction;
        public bool frontOut, tailOut;                  // has been outside (0.3 m) since the last time it went in
        public TrafficSignal.Light northSouth, eastWest;
        public float northSouthSince, eastWestSince;    // s of the drive
    }

    private readonly string file;
    private readonly CarsController car;
    private readonly NearMissCore core;
    private readonly Dictionary<TrafficActor, NearMissCore.Other> others = new Dictionary<TrafficActor, NearMissCore.Other>();
    private readonly List<Crossing> crossings = new List<Crossing>();
    private TrafficActor us;
    private bool off;   // the drive is over, or something went wrong in here

    public NearMissMeter(string folder, int seed, CarsController car)
    {
        file = Path.Combine(folder, $"nearmiss_{System.Diagnostics.Process.GetCurrentProcess().Id}.csv");
        this.car = car;
        core = new NearMissCore(seed, Time.fixedDeltaTime) { overLine = OverLine };
    }

    /// <summary>Every physics step, with the seconds since the drive began. A fault in here must not change the drive.</summary>
    public void Step(float now)
    {
        if (off)
            return;
        try { Look(now); }
        catch (Exception e)
        {
            off = true;   // this drive gets no line
            Debug.LogWarning("Near-miss meter: " + e);
        }
    }

    private void Look(float now)
    {
        if (us == null || us.transform == null)
            us = TrafficWorld.Actors.Find(actor => actor.kind == ActorKind.Ego);
        if (us == null || us.transform == null)
            return;
        Vector3 place = us.transform.position, front = us.transform.forward;
        core.Begin(now, place.x, place.z, front.x, front.z, us.velocity.x, us.velocity.z, car.SelfDrivingStatus);
        LookAtJunctions(now);
        bool onRoad = car.IsOnRoad;
        List<TrafficActor> actors = TrafficWorld.Actors;
        for (int i = 0; i < actors.Count; i++)
        {
            TrafficActor actor = actors[i];
            if (actor == us || actor.transform == null)
                continue;
            place = actor.transform.position;
            if (!core.InReach(place.x, place.z, actor.velocity.x, actor.velocity.z, actor.halfLength))
                continue;
            if (!others.TryGetValue(actor, out NearMissCore.Other other))
                others[actor] = other = new NearMissCore.Other(actor.IsParked ? "Parked" : actor.kind.ToString(), actor.transform.name,
                    actor.halfLength, actor.halfWidth, actor.IsPerson, actor.IsParked);
            front = actor.transform.forward;
            bool looksAtUs = actor.owner is TrafficAgent agent && agent.CurrentBehaviour != TrafficAgent.Behaviour.SuddenStop &&
                             (agent.CurrentLeader == us || actor.waitsFor == us);
            core.Add(other, place.x, place.z, front.x, front.z, actor.velocity.x, actor.velocity.z,
                actor.IsPerson && onRoad && place.y > FootpathHeight, looksAtUs);
        }
    }

    /// <summary>At the end of a drive: writes its lines.</summary>
    public void Finish()
    {
        if (off)
            return;
        off = true;
        try
        {
            string lines = core.Finish();
            if (lines.Length > 0)
                File.AppendAllText(file, lines);
        }
        catch (Exception e) { Debug.LogWarning("Near-miss meter: " + e.Message); }
    }

    /// <summary>Metres our outline reaches over the centre line; infinity in junctions and while we face away from our route.</summary>
    private float OverLine()
    {
        RoadRoute route = car.Route;
        if (route == null || car.InsideIntersection)
            return float.PositiveInfinity;
        Vector3 way = route.TangentAtProgress, front = us.transform.forward;
        float length = Mathf.Sqrt((way.x * way.x + way.z * way.z) * (front.x * front.x + front.z * front.z));
        float cos = (way.x * front.x + way.z * front.z) / Mathf.Max(0.001f, length);
        if (cos < 0.5f)
            return float.PositiveInfinity;
        return route.LateralError(us.transform.position) - LaneToLine + NearMissCore.HalfWidth * cos +
               NearMissCore.HalfLength * Mathf.Sqrt(Mathf.Max(0f, 1f - cos * cos));
    }

    private void LookAtJunctions(float now)
    {
        if (crossings.Count == 0)
            foreach (JunctionControl junction in TrafficWorld.Junctions)
                crossings.Add(new Crossing { junction = junction, northSouth = junction.LightFor(Vector3.forward), eastWest = junction.LightFor(Vector3.right) });
        foreach (Crossing crossing in crossings)
        {
            JunctionControl junction = crossing.junction;
            if (junction == null)
                continue;
            if (junction.mode == JunctionControl.Mode.Signal)
            {
                TrafficSignal.Light light = junction.LightFor(Vector3.forward);
                if (light != crossing.northSouth)
                    (crossing.northSouth, crossing.northSouthSince) = (light, now);
                light = junction.LightFor(Vector3.right);
                if (light != crossing.eastWest)
                    (crossing.eastWest, crossing.eastWestSince) = (light, now);
            }
            Vector3 centre = junction.Centre;
            if (core.EdgeGoesIn(centre.x, centre.z, junction.halfSize, false, ref crossing.frontOut, out bool northSouth) ||
                core.EdgeGoesIn(centre.x, centre.z, junction.halfSize, true, ref crossing.tailOut, out northSouth))
                NoteEntry(crossing, northSouth, now);
        }
    }

    private void NoteEntry(Crossing crossing, bool northSouth, float now)
    {
        JunctionControl junction = crossing.junction;
        var occupants = OccupantsOf?.GetValue(junction) as IDictionary;
        bool inside = occupants != null && occupants.Contains(car);
        string refusal = junction.RefusalFor(car);
        core.NoteJunction(junction.name, junction.Centre.x, junction.Centre.z, junction.EffectiveMode.ToString(),
            (northSouth ? crossing.northSouth : crossing.eastWest).ToString(), now - (northSouth ? crossing.northSouthSince : crossing.eastWestSince),
            refusal.Length > 0 ? "no: " + refusal : inside ? "yes" : "not asked", occupants == null ? "" : inside ? "1" : "0", junction.OccupantCount);
    }
}

/// <summary>The measures of NearMissMeter without Unity, so that they can be tried on made-up scenes.</summary>
public sealed class NearMissCore
{
    // RL/nearmiss_report.py goes by these names. Every kind but event has km and seconds: driven and passed so far.
    private const string EventNames = "event,seed,t,class,v_us,v_them,ttc,closing,pet,decel,gap,rel_speed,over_line,doing," +
        "name,geometry,near,serious,start,end,who_brakes,gap_fast,our_braking,their_braking,x,z";
    private const string HeldNames = "held,seed,km,seconds,t,class,name,how,behind,geometry,decel,v_us,v_them,gap,x,z,doing";
    private const string JunctionNames = "junction,seed,km,seconds,t,name,jx,jz,mode,light,light_s,answer,place,occupants,v_us,backwards,over_line,x,z,doing";
    private const string PassNames = "pass,seed,km,seconds,t,class,name,gap,v_us,v_them,rel_speed,geometry,over_line,x,z,doing";
    private const string DriveNames = "drive,seed,km,seconds,near_misses,serious_ones,near_parked,while_stood,made_brake_hard,made_stand,made_stand_not_behind,plain_ttc";

    private const float NearDecel = 3f, SeriousDecel = 4.5f, NearSeconds = 1.5f, SeriousSeconds = 1f, NearGap = 0.3f;
    private const float WideDecel = 2f, WideSeconds = 3f, WideGap = 0.5f, PassGap = 1f, PassSpeed = 2f / 3.6f;
    private const float Merge = 3f;                      // s: moments closer together are one event
    private const float Slow = 1f, Standing = 0.5f, Arriving = 1.5f, Closing = 1.5f, Fast = 10f / 3.6f;   // m/s
    private const float Shave = 0.15f;                   // m off either side of an outline in the predictions
    private const float Horizon = 3.5f;                  // s the predictions look ahead
    private const float MostDecel = 12f;                 // no road vehicle brakes harder
    private const float Cos30 = 0.866f, Never = float.PositiveInfinity;
    private const int Window = 10, HalfSecond = 25;      // steps over which turning, braking and hard braking are measured
    private const int Course = 5;                        // steps in a row on a collision course
    private const int SampleEvery = 5;                   // steps between two places of the past (0.1 s)
    public const float HalfLength = 2.38f, HalfWidth = 0.97f;    // our car, as in OutlineCheck

    internal struct Box { public float x, z, dirX, dirZ, halfLength, halfWidth; }

    internal struct Mover
    {
        public Box box;
        public float vx, vz, speed;
        public float turning;   // rad/s, clockwise from above
        public float braking;   // m/s2 over the last 0.2 s, 0 when not slowing down
    }

    internal struct Place
    {
        public float x, z, dirX, dirZ, moveX, moveZ, speed;   // the way it moved, 0/0 when it stood
        public bool offRoad;
    }

    /// <summary>Where somebody was: every step for 0.5 s, every 0.1 s for 6 s.</summary>
    internal sealed class Past
    {
        private const int Steps = HalfSecond + 3, Places = 61;
        private readonly float[] dirX = new float[Steps], dirZ = new float[Steps], speed = new float[Steps];
        private readonly Place[] places = new Place[Places];
        private int step, steps, place;
        public int count;

        public void Clear() => steps = count = 0;

        public void AddStep(float x, float z, float v)
        {
            step = (step + 1) % Steps;
            dirX[step] = x; dirZ[step] = z; speed[step] = v;
            steps = Math.Min(steps + 1, Steps);
        }

        public void AddPlace(in Place p)
        {
            place = (place + 1) % Places;
            places[place] = p;
            count = Math.Min(count + 1, Places);
        }

        public ref readonly Place At(int back) => ref places[(place - back + Places) % Places];

        /// <summary>
        /// The speed so many steps ago: the middle one of three steps, because a scripted vehicle whose step is refused, or
        /// that is shifted a little, has an odd speed for one step without braking.
        /// </summary>
        public float Speed(int back)
        {
            float a = speed[(step - back + Steps) % Steps], b = speed[(step - back - 1 + Steps) % Steps], c = speed[(step - back - 2 + Steps) % Steps];
            return Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));
        }

        /// <summary>m/s lost since so many steps ago.</summary>
        public float Lost(int back) => steps > back + 2 ? Speed(back) - Speed(0) : 0f;

        /// <summary>Radians turned clockwise since so many steps ago.</summary>
        public float Turned(int back)
        {
            if (steps <= back)
                return 0f;
            int then = (step - back + Steps) % Steps;
            return (float)Math.Asin(Math.Max(-1f, Math.Min(1f, dirZ[then] * dirX[step] - dirX[then] * dirZ[step])));
        }
    }

    /// <summary>One event under way.</summary>
    internal sealed class Row
    {
        public bool open, near, serious, behind;
        public float first, last, firstNear, lastNear, at;   // at: the worst moment
        public float decel, ttc, closing, pet, gap, gapSpeed, gapFast, ourBraking, theirBraking;
        public float score, ourSpeed, theirSpeed, x, z, km, overLine;
        public string who, geometry, status;

        public void Open(float now)
        {
            open = true;
            near = serious = false;
            first = now;
            decel = closing = gapSpeed = ourBraking = theirBraking = score = 0f;
            ttc = pet = gap = gapFast = Never;
            who = geometry = status = "";
        }
    }

    /// <summary>What the meter remembers of somebody near our car.</summary>
    public sealed class Other
    {
        internal readonly string kind, name;
        internal readonly bool onFoot, parked;
        internal readonly Past past = new Past();
        internal readonly Row moving = new Row(), standing = new Row();   // while we move, while we stand
        internal readonly Row braked = new Row(), passed = new Row();
        internal Mover body;
        internal int lastStep = -2, course;
        internal bool rolling;
        internal float lastPlain = -9f;

        public Other(string kind, string name, float halfLength, float halfWidth, bool onFoot, bool parked)
        {
            this.kind = kind;
            this.name = name;
            this.onFoot = onFoot;
            this.parked = parked;
            body.box.halfLength = halfLength;
            body.box.halfWidth = halfWidth;
        }
    }

    /// <summary>Asked only when a line needs it.</summary>
    public Func<float> overLine;

    private readonly int seed;
    private readonly float dt;
    private readonly StringBuilder events = new StringBuilder(), held = new StringBuilder(), junctions = new StringBuilder(), passes = new StringBuilder();
    private readonly List<Other> seen = new List<Other>();
    private readonly Past ourPast = new Past();
    private Mover us;
    private string status;
    private float now, metres, sampledAt;
    private int steps, nearMisses, seriousOnes, nearParked, whileStood, madeBrake, madeStand, madeStandNotBehind, plainTtc;
    private bool finished, backwards;

    public NearMissCore(int seed, float dt)
    {
        this.seed = seed;
        this.dt = dt;
        us.box.halfLength = HalfLength;
        us.box.halfWidth = HalfWidth;
    }

    // ---- one step ----

    public void Begin(float time, float x, float z, float dirX, float dirZ, float vx, float vz, string statusLine)
    {
        now = time;
        status = statusLine;
        if (steps > 0)
        {
            float moved = Length(x - us.box.x, z - us.box.z);
            if (moved < 1f)
                metres += moved;
            else
                ourPast.Clear();   // put somewhere else
        }
        steps++;
        Move(ref us, ourPast, x, z, dirX, dirZ, vx, vz, false);
        if (steps % SampleEvery == 0)
        {
            sampledAt = now;
            ourPast.AddPlace(PlaceOf(us, false, false));
        }
    }

    /// <summary>Within 25 m, or closer than what both can drive within the time the predictions look ahead.</summary>
    public bool InReach(float x, float z, float vx, float vz, float halfLength)
    {
        float dx = x - us.box.x, dz = z - us.box.z, square = dx * dx + dz * dz;
        float speed = Length(vx, vz);
        if (speed > 30f)
            return false;   // just put somewhere else
        float reach = Math.Max(25f, Horizon * (us.speed + speed)) + HalfLength + halfLength;
        return square < reach * reach;
    }

    /// <summary>
    /// Somebody in reach, after Begin. offRoad: a person on the footpath. looksAtUs: a scripted vehicle that drives by what
    /// our car does, and is not stopping by its own choice.
    /// </summary>
    public void Add(Other other, float x, float z, float dirX, float dirZ, float vx, float vz, bool offRoad, bool looksAtUs)
    {
        if (other.lastStep != steps - 1)
        {
            if (other.lastStep < 0)
                seen.Add(other);
            other.past.Clear();
            other.course = 0;
        }
        other.lastStep = steps;
        Move(ref other.body, other.past, x, z, dirX, dirZ, vx, vz, other.onFoot);
        if (steps % SampleEvery == 0)
            other.past.AddPlace(PlaceOf(other.body, other.onFoot, offRoad));
        Close(other, false);
        if (steps <= Window)
            return;   // a drive that has just been set up

        // Two outlines: how far apart, and how fast they pass each other where they are closest.
        ref Mover them = ref other.body;
        bool open = other.moving.open || other.standing.open || other.braked.open || other.passed.open;
        float gap = Length(them.box.x - us.box.x, them.box.z - us.box.z) - Radius(us.box) - Radius(them.box), gapSpeed = 0f;
        if (gap < 2f || open)
        {
            gap = Gap(us.box, them.box, out float atX, out float atZ);
            gapSpeed = SpeedAt(us, them, other.onFoot, atX, atZ);
        }

        bool counts = !offRoad && us.speed >= Slow || !other.onFoot && them.speed >= Slow;
        float decel = 0f, ttc = Never, closing = 0f;
        string who = "";
        if (counts && gap > 0.01f && !Beside(us.box, them.box, other.onFoot) && OnCourse(us, them, other.onFoot, out float touch))
        {
            if (++other.course >= Course)
            {
                gap = Gap(us.box, them.box, out _, out _);
                closing = gap / Math.Max(touch, 0.01f);
                if (touch < NearSeconds && closing >= Closing && us.speed >= Standing && !other.parked)
                {
                    if (now - other.lastPlain > Merge)
                        plainTtc++;
                    other.lastPlain = now;
                }
                if (Math.Max(us.speed, them.speed) > 1.9f * 2f * touch)   // less cannot need 2 m/s2
                {
                    decel = Needed(us, them, !other.onFoot && !other.parked, touch, out who);
                    if (touch < WideSeconds && decel >= WideDecel && closing >= Closing && !BrakingEnough(us, them, touch))
                        ttc = touch;
                }
            }
        }
        else
            other.course = 0;

        float pet = Never;
        bool headOn = false;
        float speedThen = 0f;
        if (gap > 0.01f && !other.parked && (us.speed >= Arriving || them.speed >= Arriving))
            pet = TimeGap(other, out headOn, out speedThen);

        // Compared with the limits as they will be written, so that a line always says the same as its values.
        decel = Rounded(decel);
        ttc = Rounded(ttc);
        pet = Rounded(pet);
        gap = Rounded(Math.Max(0f, gap));
        gapSpeed = Rounded(gapSpeed);

        // What happens while our car stands is the other's doing and gets a line of its own (if we have just left the place
        // where the other one is now, our speed there counts).
        float ourSpeed = Rounded(Math.Max(us.speed, speedThen));
        Row row = ourSpeed < Standing ? other.standing : other.moving;
        bool passing = counts && gapSpeed > Slow, close = passing && gap < NearGap;
        if (decel > WideDecel || ttc < WideSeconds || pet < WideSeconds || passing && gap < WideGap)
        {
            if (!row.open)
                row.Open(now);
            row.last = now;
            if (decel > NearDecel || ttc < NearSeconds || pet < NearSeconds || close)
            {
                if (!row.near)
                    row.firstNear = now;
                row.near = true;
                row.lastNear = now;
                row.serious |= decel > SeriousDecel || ttc < SeriousSeconds || pet < SeriousSeconds;
            }
            if (decel > row.decel)
            {
                row.decel = decel;
                row.who = who;
            }
            if (ttc < row.ttc)
            {
                row.ttc = ttc;
                row.closing = closing;
            }
            row.pet = Math.Min(row.pet, pet);
            float byTimeGap = NearSeconds / Math.Max(pet, 0.01f);
            float score = Math.Max(Math.Max(decel / NearDecel, NearSeconds / Math.Max(ttc, 0.01f)), passing ? NearGap / Math.Max(gap, 0.01f) : 0f);
            if (Math.Max(score, byTimeGap) > row.score)
            {
                row.score = Math.Max(score, byTimeGap);
                Remember(row, other, ourSpeed);
                if (byTimeGap > score)
                    row.geometry = headOn ? "head-on" : "crossing";
            }
        }
        if (row.open && passing)
        {
            if (gap < row.gap)
            {
                row.gap = gap;
                row.gapSpeed = gapSpeed;
            }
            if (gapSpeed > Fast)
                row.gapFast = Math.Min(row.gapFast, gap);
        }
        Brake(other.moving, them.braking);
        Brake(other.standing, them.braking);

        // How close did we pass it?
        if (!offRoad && us.speed >= PassSpeed && gap < PassGap && Level(us.box, them.box))
        {
            Row passed = other.passed;
            if (!passed.open)
                passed.Open(now);
            passed.last = now;
            if (gap < passed.gap)
            {
                passed.gap = gap;
                passed.gapSpeed = gapSpeed;
                Remember(passed, other, us.speed);
            }
        }

        // Did it brake hard or stop because of us?
        Row braked = other.braked;
        float lost = other.past.Lost(HalfSecond);
        if (looksAtUs && lost > NearDecel * HalfSecond * dt)
        {
            if (!braked.open)
            {
                braked.Open(now);
                Remember(braked, other, us.speed);
                braked.theirSpeed += lost;   // before it braked
            }
            braked.last = now;
        }
        if (braked.open)
        {
            braked.gap = Math.Min(braked.gap, gap);
            Brake(braked, them.braking);
        }
        float speedNow = other.past.Speed(0);
        if (speedNow > 1.5f)
            other.rolling = true;
        else if (speedNow < 0.3f && other.rolling)
        {
            other.rolling = false;
            if (looksAtUs)
                NoteStand(other, gap);
        }
    }

    /// <summary>Keeps what the present moment looks like.</summary>
    private void Remember(Row row, Other other, float ourSpeed)
    {
        row.at = now;
        row.geometry = Geometry(us, other);
        row.behind = row.geometry == "same way" &&
                     (us.box.x - other.body.box.x) * other.body.box.dirX + (us.box.z - other.body.box.z) * other.body.box.dirZ > 0f;
        row.ourSpeed = ourSpeed;
        row.theirSpeed = other.body.speed;
        row.x = us.box.x;
        row.z = us.box.z;
        row.km = metres / 1000f;
        row.overLine = overLine != null ? overLine() : Never;
        row.status = status;
    }

    private void NoteStand(Other other, float gap)
    {
        Row stand = new Row();
        stand.Open(now);
        Remember(stand, other, us.speed);
        stand.gap = gap;
        madeStand++;
        madeStandNotBehind += stand.behind ? 0 : 1;
        WriteHeld(other, stand, "stand");
    }

    // ---- junctions ----

    /// <summary>
    /// Does our front edge (or our tail, driving backwards) go into a junction box in this step, having been 0.3 m outside
    /// before? northSouth: it goes in over the edge where traffic runs along z.
    /// </summary>
    public bool EdgeGoesIn(float x, float z, float halfSize, bool tail, ref bool wasOut, out bool northSouth)
    {
        float reach = tail ? -HalfLength : HalfLength;
        float dx = Math.Abs(us.box.x + us.box.dirX * reach - x), dz = Math.Abs(us.box.z + us.box.dirZ * reach - z);
        float deep = halfSize - Math.Max(dx, dz);
        northSouth = dz > dx;
        if (deep < -0.3f)
            wasOut = true;
        if (deep < 0f || !wasOut)
            return false;
        wasOut = false;
        float along = us.vx * us.box.dirX + us.vz * us.box.dirZ;
        backwards = tail;
        return tail ? along < -0.1f : along > 0.1f;
    }

    public void NoteJunction(string name, float x, float z, string mode, string light, float lightSeconds, string answer, string place, int occupants) =>
        Start(junctions, JunctionNames, "junction", now, metres / 1000f).Append(Clean(name)).Append(',').Append(Text(x, "F1")).Append(',')
            .Append(Text(z, "F1")).Append(',').Append(mode).Append(',').Append(light).Append(',').Append(Text(lightSeconds, "F2")).Append(',')
            .Append(Clean(answer)).Append(',').Append(place).Append(',').Append(occupants).Append(',').Append(Text(us.speed, "F2")).Append(',')
            .Append(backwards ? "1," : "0,").Append(Text(overLine != null ? overLine() : Never, "F2")).Append(',').Append(Text(us.box.x, "F1")).Append(',')
            .Append(Text(us.box.z, "F1")).Append(',').Append(Clean(status)).AppendLine();

    /// <summary>At the end of the drive: everything as text, once.</summary>
    public string Finish()
    {
        if (finished || steps == 0)
            return "";
        finished = true;
        foreach (Other other in seen)
            Close(other, true);
        return events.ToString() + held + junctions + passes + DriveNames + Environment.NewLine + "drive," + seed + "," + Text(metres / 1000f, "F4") + "," +
               Text(now, "F2") + "," + nearMisses + "," + seriousOnes + "," + nearParked + "," + whileStood + "," + madeBrake + "," + madeStand + "," +
               madeStandNotBehind + "," + plainTtc + Environment.NewLine;
    }

    private void Move(ref Mover mover, Past past, float x, float z, float dirX, float dirZ, float vx, float vz, bool onFoot)
    {
        float length = Math.Max(0.001f, Length(dirX, dirZ));
        mover.box.x = x;
        mover.box.z = z;
        mover.box.dirX = dirX / length;
        mover.box.dirZ = dirZ / length;
        mover.vx = vx;
        mover.vz = vz;
        mover.speed = Length(vx, vz);
        past.AddStep(mover.box.dirX, mover.box.dirZ, mover.speed);
        mover.turning = onFoot || mover.speed < Standing ? 0f : past.Turned(Window) / (Window * dt);
        mover.braking = onFoot ? 0f : Math.Max(0f, past.Lost(Window) / (Window * dt));
    }

    private static Place PlaceOf(in Mover mover, bool onFoot, bool offRoad)
    {
        var place = new Place { x = mover.box.x, z = mover.box.z, dirX = mover.box.dirX, dirZ = mover.box.dirZ, speed = mover.speed, offRoad = offRoad };
        if (mover.speed > 0.3f)
            Way(mover.box.dirX, mover.box.dirZ, mover.vx / mover.speed, mover.vz / mover.speed, onFoot, out place.moveX, out place.moveZ);
        return place;
    }

    /// <summary>
    /// The way somebody goes. People: as they move. Vehicles: as they point, or the opposite when they reverse; a scooter
    /// that moves out of its lane slides to the side and still drives the way it points.
    /// </summary>
    private static void Way(float dirX, float dirZ, float moveX, float moveZ, bool onFoot, out float x, out float z)
    {
        float sign = moveX * dirX + moveZ * dirZ < 0f ? -1f : 1f;
        x = onFoot ? moveX : dirX * sign;
        z = onFoot ? moveZ : dirZ * sign;
    }

    private void Brake(Row row, float theirs)
    {
        if (!row.open || now - (row.near ? row.lastNear : row.last) > 1f)
            return;
        row.ourBraking = Math.Max(row.ourBraking, us.braking);
        row.theirBraking = Math.Max(row.theirBraking, theirs);
    }

    // ---- lines ----

    private void Close(Other other, bool all)
    {
        if (Over(other.moving, all))
            WriteEvent(other, other.moving, false);
        if (Over(other.standing, all))
            WriteEvent(other, other.standing, true);
        if (Over(other.braked, all))
        {
            madeBrake++;
            WriteHeld(other, other.braked, "brake");
        }
        if (Over(other.passed, all))
            WritePass(other, other.passed);
    }

    private bool Over(Row row, bool all) => row.open && (all || now - (row.near ? row.lastNear : row.last) > Merge);

    private void WriteEvent(Other other, Row row, bool stood)
    {
        row.open = false;
        if (row.near && stood)
            whileStood++;
        else if (row.near && other.parked)
            nearParked++;
        else if (row.near)
        {
            nearMisses++;
            seriousOnes += row.serious ? 1 : 0;
        }
        if (events.Length == 0)
            events.AppendLine(EventNames);
        events.Append("event,").Append(seed).Append(',').Append(Text(row.at, "F2")).Append(',').Append(other.kind).Append(',')
            .Append(Text(row.ourSpeed, "F3")).Append(',').Append(Text(row.theirSpeed, "F3")).Append(',').Append(Text(row.ttc, "F3")).Append(',')
            .Append(row.ttc < Never ? Text(row.closing, "F3") : "").Append(',').Append(Text(row.pet, "F3")).Append(',')
            .Append(row.decel > 0f ? Text(row.decel, "F3") : "").Append(',').Append(Text(row.gap, "F3")).Append(',')
            .Append(row.gap < Never ? Text(row.gapSpeed, "F3") : "").Append(',').Append(Text(row.overLine, "F2")).Append(',')
            .Append(Clean(row.status)).Append(',').Append(Clean(other.name)).Append(',').Append(row.geometry).Append(',')
            .Append(row.near ? "1," : "0,").Append(row.serious ? "1," : "0,").Append(Text(row.near ? row.firstNear : row.first, "F2")).Append(',')
            .Append(Text(row.near ? row.lastNear : row.last, "F2")).Append(',').Append(row.who).Append(',').Append(Text(row.gapFast, "F3")).Append(',')
            .Append(Text(row.ourBraking, "F1")).Append(',').Append(Text(row.theirBraking, "F1")).Append(',').Append(Text(row.x, "F1")).Append(',')
            .Append(Text(row.z, "F1")).AppendLine();
    }

    private void WriteHeld(Other other, Row row, string how)
    {
        row.open = false;
        Start(held, HeldNames, "held", row.at, row.km).Append(other.kind).Append(',').Append(Clean(other.name)).Append(',').Append(how).Append(',')
            .Append(row.behind ? "1," : "0,").Append(row.geometry).Append(',').Append(row.theirBraking > 0f ? Text(row.theirBraking, "F1") : "").Append(',')
            .Append(Text(row.ourSpeed, "F2")).Append(',').Append(Text(row.theirSpeed, "F2")).Append(',').Append(Text(row.gap, "F2")).Append(',')
            .Append(Text(row.x, "F1")).Append(',').Append(Text(row.z, "F1")).Append(',').Append(Clean(row.status)).AppendLine();
    }

    private void WritePass(Other other, Row row)
    {
        row.open = false;
        Start(passes, PassNames, "pass", row.at, row.km).Append(other.kind).Append(',').Append(Clean(other.name)).Append(',')
            .Append(Text(row.gap, "F3")).Append(',').Append(Text(row.ourSpeed, "F2")).Append(',').Append(Text(row.theirSpeed, "F2")).Append(',')
            .Append(Text(row.gapSpeed, "F2")).Append(',').Append(row.geometry).Append(',').Append(Text(row.overLine, "F2")).Append(',')
            .Append(Text(row.x, "F1")).Append(',').Append(Text(row.z, "F1")).Append(',').Append(Clean(row.status)).AppendLine();
    }

    private StringBuilder Start(StringBuilder lines, string names, string kind, float at, float km)
    {
        if (lines.Length == 0)
            lines.AppendLine(names);
        return lines.Append(kind).Append(',').Append(seed).Append(',').Append(Text(km, "F4")).Append(',').Append(Text(at, "F2")).Append(',')
            .Append(Text(at, "F2")).Append(',');
    }

    private static string Text(float value, string format) => value < Never ? value.ToString(format, CultureInfo.InvariantCulture) : "";

    private static float Rounded(float value) => value < Never ? (float)Math.Round(value, 3) : value;

    private static string Clean(string text) =>
        (text ?? "").Replace(',', ';').Replace('"', '\'').Replace('\r', ' ').Replace('\n', ' ');

    /// <summary>How the two meet: beside, same way, head-on or crossing. What is parked or stands on foot has no way of its own.</summary>
    private static string Geometry(in Mover a, Other other)
    {
        ref Mover b = ref other.body;
        if (Beside(a.box, b.box, other.onFoot))
            return "beside";
        if (b.speed < Standing && (other.parked || other.onFoot))
            return "same way";
        bool weMove = a.speed >= Standing, theyMove = b.speed >= Standing;
        Way(a.box.dirX, a.box.dirZ, weMove ? a.vx : 0f, weMove ? a.vz : 0f, false, out float ax, out float az);
        Way(b.box.dirX, b.box.dirZ, theyMove ? b.vx / b.speed : 0f, theyMove ? b.vz / b.speed : 0f, other.onFoot, out float bx, out float bz);
        float cos = ax * bx + az * bz;
        return cos > Cos30 ? "same way" : cos < -Cos30 ? "head-on" : "crossing";
    }

    /// <summary>Side by side: roughly parallel (or a person at our side), level with each other, and apart only sideways.</summary>
    private static bool Beside(in Box a, in Box b, bool onFoot)
    {
        return (onFoot || Math.Abs(a.dirX * b.dirX + a.dirZ * b.dirZ) >= Cos30) && Level(a, b);
    }

    /// <summary>Is it level with our car, and apart from it sideways rather than lengthwise?</summary>
    private static bool Level(in Box a, in Box b)
    {
        float dx = b.x - a.x, dz = b.z - a.z;
        float ahead = Math.Abs(dx * a.dirX + dz * a.dirZ) - a.halfLength - Extent(b, a.dirX, a.dirZ, 0f);
        float side = Math.Abs(dx * a.dirZ - dz * a.dirX) - a.halfWidth - Extent(b, a.dirZ, -a.dirX, 0f);
        return ahead < 0.05f && side > ahead;
    }

    // ---- predictions ----

    /// <summary>
    /// Will they touch if both go on as they are, straight on as well as round their present curves? Then `touch` is when
    /// (the later of the two). A person only counts when our front would reach him, not when he walks up to our side.
    /// </summary>
    private static bool OnCourse(in Mover a, in Mover b, bool onFoot, out float touch)
    {
        touch = Sweep(a, b, 0f);
        if (Sweep(a, b, Shave) > Horizon)
            return false;
        if (onFoot)
        {
            float x = b.box.x - a.box.x + (b.vx - a.vx) * touch, z = b.box.z - a.box.z + (b.vz - a.vz) * touch;
            float ahead = x * a.box.dirX + z * a.box.dirZ;
            if (a.vx * a.box.dirX + a.vz * a.box.dirZ < 0f)
                ahead = -ahead;   // we reverse
            if (ahead < a.box.halfLength - 1f)
                return false;
        }
        if (Math.Abs(a.turning) < 0.001f && Math.Abs(b.turning) < 0.001f)
            return true;
        if (FirstTouch(a, b, 0f, 0f, Shave, Horizon, 0.05f) > Horizon)
            return false;
        touch = Math.Max(touch, FirstTouch(a, b, 0f, 0f, 0f, Horizon, 0.05f));
        return true;
    }

    /// <summary>The least constant braking that avoids the touch.</summary>
    private static float Needed(in Mover a, in Mover b, bool theyBrake, float touch, out string who)
    {
        float ours = a.speed > Standing ? Least(a, b, 1f, 0f, touch) : Never;
        float theirs = theyBrake && b.speed > Standing ? Least(a, b, 0f, 1f, touch) : Never;
        who = ours <= theirs && a.speed > Standing ? "us" : "them";
        float least = Math.Min(ours, theirs);
        if (least < Never)
            return least;
        if (a.speed > Standing && theyBrake && b.speed > Standing)
        {
            who = "both";
            least = Least(a, b, 1f, 1f, touch);
        }
        return Math.Min(least, MostDecel);
    }

    private static float Least(in Mover a, in Mover b, float ours, float theirs, float touch)
    {
        float horizon = 2f * touch + 1f, low = 0f, high = MostDecel;
        if (FirstTouch(a, b, ours * high, theirs * high, 0f, horizon, 0.1f) < Never)
            return Never;
        for (int i = 0; i < 8; i++)
        {
            float middle = (low + high) / 2f;
            if (FirstTouch(a, b, ours * middle, theirs * middle, 0f, horizon, 0.1f) < Never)
                low = middle;
            else
                high = middle;
        }
        return high;
    }

    /// <summary>Would the braking under way, kept up, avoid the touch?</summary>
    private static bool BrakingEnough(in Mover a, in Mover b, float touch) => (a.braking > 0.3f || b.braking > 0.3f) &&
        FirstTouch(a, b, a.braking, b.braking, 0f, 2f * touch + 1f, 0.1f) == Never;

    /// <summary>When two outlines that only slide along first touch; infinity when they pass each other.</summary>
    private static float Sweep(in Mover a, in Mover b, float shave)
    {
        float enter = 0f, leave = Never;
        return Axis(a.box.dirX, a.box.dirZ, a, b, shave, ref enter, ref leave) && Axis(a.box.dirZ, -a.box.dirX, a, b, shave, ref enter, ref leave) &&
               Axis(b.box.dirX, b.box.dirZ, a, b, shave, ref enter, ref leave) && Axis(b.box.dirZ, -b.box.dirX, a, b, shave, ref enter, ref leave)
            ? enter : Never;
    }

    /// <summary>Narrows the time in which both overlap as seen along one direction.</summary>
    private static bool Axis(float nx, float nz, in Mover a, in Mover b, float shave, ref float enter, ref float leave)
    {
        float reach = Extent(a.box, nx, nz, shave) + Extent(b.box, nx, nz, shave);
        float apart = (b.box.x - a.box.x) * nx + (b.box.z - a.box.z) * nz, speed = (b.vx - a.vx) * nx + (b.vz - a.vz) * nz;
        if (Math.Abs(speed) < 0.00001f)
            return Math.Abs(apart) < reach;
        float one = (-reach - apart) / speed, two = (reach - apart) / speed;
        enter = Math.Max(enter, Math.Min(one, two));
        leave = Math.Min(leave, Math.Max(one, two));
        return enter < leave;
    }

    /// <summary>When two outlines first touch on their present curves, each with its own constant braking until it stands.</summary>
    private static float FirstTouch(in Mover a, in Mover b, float brakeA, float brakeB, float shave, float horizon, float step)
    {
        float before = 0f;
        for (float t = 0f; t <= horizon; before = t, t += step)
        {
            if (!Touch(Ahead(a, t, brakeA), Ahead(b, t, brakeB), shave))
                continue;
            for (int i = 0; i < 4 && t > 0f; i++)
            {
                float middle = (before + t) / 2f;
                if (Touch(Ahead(a, middle, brakeA), Ahead(b, middle, brakeB), shave))
                    t = middle;
                else
                    before = middle;
            }
            return t;
        }
        return Never;
    }

    /// <summary>Where an outline is after t seconds: round its present curve (a quarter turn at most), then straight on.</summary>
    private static Box Ahead(in Mover mover, float t, float brake)
    {
        if (brake > 0f && mover.speed > 0.01f)
        {
            float stops = mover.speed / brake;
            t = t >= stops ? stops / 2f : t - brake * t * t / (2f * mover.speed);   // as if at the present speed
        }
        Box box = mover.box;
        float w = mover.turning;
        if (Math.Abs(w) < 0.001f)
        {
            box.x += mover.vx * t;
            box.z += mover.vz * t;
            return box;
        }
        float curve = Math.Min(t, 1.5708f / Math.Abs(w)), sin = (float)Math.Sin(w * curve), cos = (float)Math.Cos(w * curve);
        float vx = mover.vx * cos + mover.vz * sin, vz = mover.vz * cos - mover.vx * sin;
        box.x += (mover.vx * sin + mover.vz * (1f - cos)) / w + vx * (t - curve);
        box.z += (mover.vz * sin - mover.vx * (1f - cos)) / w + vz * (t - curve);
        box.dirX = mover.box.dirX * cos + mover.box.dirZ * sin;
        box.dirZ = mover.box.dirZ * cos - mover.box.dirX * sin;
        return box;
    }

    // ---- who was there before ----

    /// <summary>
    /// The time between one leaving a place and the other getting there now; infinity when it is over 3 s, when the paths
    /// run the same way, when the second one follows the first, and when they had already passed each other head-on.
    /// </summary>
    private float TimeGap(Other other, out bool headOn, out float speedThen)
    {
        float best = Never;
        headOn = false;
        speedThen = 0f;   // ours, if it was our car that left the place
        if (us.speed >= Arriving)
            best = Since(us, ourPast, other.body, other.past, other.onFoot, out headOn, out _);
        if (other.body.speed >= Arriving && !other.onFoot)
        {
            float since = Since(other.body, other.past, us, ourPast, false, out bool facing, out float ours);
            if (since < best)
            {
                best = since;
                headOn = facing;
                speedThen = ours;
            }
        }
        return best;
    }

    private float Since(in Mover second, Past secondPast, in Mover first, Past firstPast, bool firstOnFoot, out bool headOn, out float speedThen)
    {
        Way(second.box.dirX, second.box.dirZ, second.vx, second.vz, false, out float comesX, out float comesZ);
        headOn = false;
        speedThen = 0f;
        float reach = Radius(second.box) + Radius(first.box);
        for (int back = 0; back < firstPast.count; back++)
        {
            float since = now - sampledAt + back * SampleEvery * dt;
            if (since > WideSeconds)
                break;
            ref readonly Place place = ref firstPast.At(back);
            float dx = place.x - second.box.x, dz = place.z - second.box.z;
            if (place.offRoad || dx * dx + dz * dz > reach * reach || !Touch(second.box, BoxAt(place, first.box), Shave))
                continue;

            // The way the first one went there, against the way the second one comes.
            float wayX = place.moveX, wayZ = place.moveZ;
            if (wayX == 0f && wayZ == 0f)
            {
                wayX = first.box.x - place.x;
                wayZ = first.box.z - place.z;
                float length = Length(wayX, wayZ);
                if (length < 0.3f)
                    return Never;
                Way(place.dirX, place.dirZ, wayX / length, wayZ / length, firstOnFoot, out wayX, out wayZ);
            }
            float cos = wayX * comesX + wayZ * comesZ;
            if (cos > Cos30 || Follows(second, comesX, comesZ, firstPast))
                return Never;
            headOn = cos < -Cos30;
            if (headOn)
            {
                // Only if the second one was then still ahead of it and bound for that place. Pulling out behind somebody
                // who has driven by is no conflict.
                if (back >= secondPast.count)
                    return Never;
                ref readonly Place then = ref secondPast.At(back);
                Box one = BoxAt(place, first.box), two = BoxAt(then, second.box);
                float ahead = (then.x - place.x) * wayX + (then.z - place.z) * wayZ;
                float beside = Math.Abs((then.x - place.x) * then.dirZ - (then.z - place.z) * then.dirX);
                if (ahead < Extent(one, wayX, wayZ, 0f) + Extent(two, wayX, wayZ, 0f) - 0.5f ||
                    beside > Extent(one, then.dirZ, -then.dirX, 0f) + two.halfWidth + 0.1f)
                    return Never;
            }
            speedThen = place.speed;

            // Between this place and the next one, which no longer touches.
            Box old = BoxAt(place, first.box), young = back > 0 ? BoxAt(firstPast.At(back - 1), first.box) : first.box;
            float from = 0f, to = 1f, span = back > 0 ? SampleEvery * dt : since;
            for (int i = 0; i < 5; i++)
            {
                float middle = (from + to) / 2f;
                if (Touch(second.box, Between(old, young, middle), Shave))
                    from = middle;
                else
                    to = middle;
            }
            return Math.Max(0f, since - from * span);
        }
        return Never;
    }

    /// <summary>Did the first one drive along here before, the same way? Before the oldest place it is taken to have come straight.</summary>
    private static bool Follows(in Mover second, float wayX, float wayZ, Past first)
    {
        for (int back = 1; back < first.count; back++)
        {
            ref readonly Place to = ref first.At(back - 1);
            ref readonly Place from = ref first.At(back);
            float x = to.x - from.x, z = to.z - from.z, length = Length(x, z);
            if (length < 0.02f)
                continue;
            x /= length;
            z /= length;
            float dx = second.box.x - from.x, dz = second.box.z - from.z, along = dx * x + dz * z;
            if (along > -0.1f && along < length + 0.1f && Math.Abs(dx * z - dz * x) < 1.5f && x * wayX + z * wayZ > Cos30)
                return true;
        }
        ref readonly Place oldest = ref first.At(Math.Max(0, first.count - 1));
        float offX = second.box.x - oldest.x, offZ = second.box.z - oldest.z;
        return offX * oldest.dirX + offZ * oldest.dirZ < 0f && Math.Abs(offX * oldest.dirZ - offZ * oldest.dirX) < 1.5f &&
               oldest.dirX * wayX + oldest.dirZ * wayZ > Cos30;
    }

    private static Box BoxAt(in Place place, in Box size) => new Box
    {
        x = place.x, z = place.z, dirX = place.dirX, dirZ = place.dirZ, halfLength = size.halfLength, halfWidth = size.halfWidth
    };

    private static Box Between(in Box a, in Box b, float share)
    {
        Box box = a;
        box.x += (b.x - a.x) * share;
        box.z += (b.z - a.z) * share;
        box.dirX += (b.dirX - a.dirX) * share;
        box.dirZ += (b.dirZ - a.dirZ) * share;
        float length = Math.Max(0.001f, Length(box.dirX, box.dirZ));
        box.dirX /= length;
        box.dirZ /= length;
        return box;
    }

    // ---- outlines ----

    private static float Length(float x, float z) => (float)Math.Sqrt(x * x + z * z);

    private static float Radius(in Box box) => Length(box.halfLength, box.halfWidth);

    /// <summary>Half the size of an outline as seen along a direction.</summary>
    private static float Extent(in Box box, float nx, float nz, float shave) =>
        Math.Abs(box.dirX * nx + box.dirZ * nz) * box.halfLength + Math.Abs(box.dirZ * nx - box.dirX * nz) * (box.halfWidth - shave);

    private static bool Touch(in Box a, in Box b, float shave)
    {
        float dx = b.x - a.x, dz = b.z - a.z, reach = Radius(a) + Radius(b);
        return dx * dx + dz * dz < reach * reach && !Apart(a.dirX, a.dirZ, a, b, shave) && !Apart(a.dirZ, -a.dirX, a, b, shave) &&
               !Apart(b.dirX, b.dirZ, a, b, shave) && !Apart(b.dirZ, -b.dirX, a, b, shave);
    }

    private static bool Apart(float nx, float nz, in Box a, in Box b, float shave) =>
        Math.Abs((b.x - a.x) * nx + (b.z - a.z) * nz) >= Extent(a, nx, nz, shave) + Extent(b, nx, nz, shave);

    /// <summary>Metres between two outlines, and the corner where they are closest. Below zero they overlap.</summary>
    private static float Gap(in Box a, in Box b, out float x, out float z)
    {
        x = (a.x + b.x) / 2f;
        z = (a.z + b.z) / 2f;
        if (Touch(a, b, 0f))
            return -0.001f;
        float best = Never;
        Corners(a, b, ref best, ref x, ref z);
        Corners(b, a, ref best, ref x, ref z);
        return (float)Math.Sqrt(best);
    }

    private static void Corners(in Box a, in Box b, ref float best, ref float x, ref float z)
    {
        for (int i = 0; i < 4; i++)
        {
            float along = i < 2 ? a.halfLength : -a.halfLength, side = i % 2 == 0 ? a.halfWidth : -a.halfWidth;
            float px = a.x + a.dirX * along + a.dirZ * side, pz = a.z + a.dirZ * along - a.dirX * side;
            float dx = px - b.x, dz = pz - b.z;
            float over = Math.Max(0f, Math.Abs(dx * b.dirX + dz * b.dirZ) - b.halfLength);
            float beside = Math.Max(0f, Math.Abs(dx * b.dirZ - dz * b.dirX) - b.halfWidth);
            float square = over * over + beside * beside;
            if (square < best)
            {
                best = square;
                x = px;
                z = pz;
            }
        }
    }

    /// <summary>How fast the two pass each other at a place, turning included; of people only our own speed counts.</summary>
    private static float SpeedAt(in Mover a, in Mover b, bool onFoot, float x, float z)
    {
        float ax = a.vx + a.turning * (z - a.box.z), az = a.vz - a.turning * (x - a.box.x);
        return onFoot ? Length(ax, az)
            : Length(b.vx + b.turning * (z - b.box.z) - ax, b.vz - b.turning * (x - b.box.x) - az);
    }
}
