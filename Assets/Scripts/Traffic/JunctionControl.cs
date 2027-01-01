using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Right-of-way at one intersection, used by traffic agents and the ego car alike.
/// The junction box is shared by one approach direction at a time: a vehicle is admitted only
/// if nobody from another approach is still inside. On top of that, signalled junctions admit
/// only on green; broken signals and uncontrolled junctions are negotiated informally - earlier
/// arrivals from other approaches go first, assertive drivers push in sooner, and anyone who
/// has waited long enough goes once the box is clear. Callers ask only when close to the entry
/// (about 12 m; earlier for signals) and call Release once through.
/// Rule "green" (RuleSwitch): at a working signal both ends of a street drive at once unless their
/// ways cross, and at any junction nobody is let into a box it cannot leave again.
/// </summary>
public class JunctionControl : MonoBehaviour
{
    public enum Mode { Uncontrolled, Signal, BrokenSignal }

    public Mode mode = Mode.Uncontrolled;
    [Tooltip("Half-size of the junction square (metres from the centre to each entry).")]
    public float halfSize = 11f;
    public TrafficSignal signal;

    private class Claim
    {
        public float since;
        public float lastSeen;
        public Vector3 approach;
        // Rule "green", at a working signal: which way it leaves the box (zero: not known), whether something other than
        // oncoming traffic keeps it out, and since when it has stood at the line waiting to turn right (-1: it does not).
        public Vector3 exit;
        public bool held;
        public float turnWaitSince = -1f;
    }

    private class Occupant
    {
        public Vector3 approach;
        public Transform transform;
        public float since;
        public bool entered;
        public Vector3 exit, exitPoint;   // rule "green": which way and where it leaves the box (zero: not known)
        public float length;
    }

    private readonly Dictionary<object, Claim> claims = new Dictionary<object, Claim>();
    private readonly Dictionary<object, Occupant> occupants = new Dictionary<object, Occupant>();
    private readonly Dictionary<object, (string reason, object by)> refusals = new Dictionary<object, (string reason, object by)>();

    /// <summary>Why the last MayEnter for `who` said no (for status lines and logs).</summary>
    public string RefusalFor(object who) => refusals.TryGetValue(who, out (string reason, object by) refusal) ? refusal.reason : "";

    /// <summary>The road user because of whom the last MayEnter for `who` said no; null when it was the signal (for JamMeter).</summary>
    public TrafficActor RefusedBy(object who) =>
        refusals.TryGetValue(who, out (string reason, object by) refusal) && refusal.by != null
            ? TrafficWorld.Actors.Find(actor => actor.owner == refusal.by) : null;

    private static string NameOf(object o) => o is Component c && c != null ? c.name : "?";

    public Vector3 Centre => transform.position;
    public Mode EffectiveMode => mode == Mode.Signal && signal != null && signal.broken ? Mode.BrokenSignal : mode;
    public int OccupantCount => occupants.Count;

    void OnEnable() => TrafficWorld.Junctions.Add(this);
    void OnDisable() => TrafficWorld.Junctions.Remove(this);
    void Start() => SeededDrive.Remember(this);

    public bool Contains(Vector3 position, float margin = 0f)
    {
        Vector3 d = position - Centre;
        return Mathf.Abs(d.x) <= halfSize + margin && Mathf.Abs(d.z) <= halfSize + margin;
    }

    /// <summary>Signal state for traffic arriving while travelling along `direction`.</summary>
    public TrafficSignal.Light LightFor(Vector3 direction)
    {
        return EffectiveMode == Mode.Signal ? signal.LightFor(direction) : TrafficSignal.Light.Off;
    }

    /// <summary>
    /// May `who` (travelling along `direction`) enter now? Once admitted it stays admitted
    /// until Release. `assertiveness` 0..1 shortens how long it waits its turn.
    /// </summary>
    public bool MayEnter(object who, Vector3 direction, float assertiveness)
    {
        direction.y = 0f;
        direction.Normalize();
        float now = SimClock.Now;
        PruneOccupants(now);
        if (occupants.ContainsKey(who))
        {
            if (!RuleSwitch.Green || !(NoRoomBeyond(who, direction) || LetsTurnerGo(who, direction, now) || TooLateFor(who, direction)))
                return true;
            occupants.Remove(who);   // it can still stop in front of the box
        }

        bool bothEnds = RuleSwitch.Green && EffectiveMode == Mode.Signal;
        if (bothEnds)
            NoteApproach(who, direction, now);
        if (EffectiveMode == Mode.Signal && signal.LightFor(direction) != TrafficSignal.Light.Green &&
            !(bothEnds && signal.LightFor(direction) == TrafficSignal.Light.Amber && claims[who].turnWaitSince >= 0f && signal.SecondsToRed(direction) > IntoTheBox))
        {
            refusals[who] = ("signal", null);
            return false;
        }
        if (RuleSwitch.Green && NoRoomBeyond(who, direction))
        {
            if (bothEnds)
                claims[who].held = true;
            else
                claims.Remove(who);   // others need not wait for it
            return false;
        }
        if (bothEnds)
            return MayEnterOnGreen(who, direction, now);

        // Informal junctions: everyone waiting registers, also while the box is busy (otherwise a
        // car held by a stream from another approach was never known to be waiting).
        Claim mine = null;
        if (EffectiveMode != Mode.Signal)
        {
            if (!claims.TryGetValue(who, out mine))
            {
                mine = new Claim { since = now, approach = direction };
                claims[who] = mine;
            }
            mine.lastSeen = now;
            PruneClaims(now);
        }

        bool ego = who is CarsController;
        // The ego car noses in after a while, as drivers do at Indian junctions: once it has
        // waited 5 s from another approach, everyone else holds back until it is through. Only
        // the ego gets this, so it cannot lock traffic up (a rule for everyone did).
        if (EffectiveMode != Mode.Signal && !ego)
            foreach (KeyValuePair<object, Claim> other in claims)
                if (other.Key is CarsController && Vector3.Dot(other.Value.approach, direction) < 0.9f && now - other.Value.since > 5f)
                {
                    refusals[who] = ("ego car's turn", other.Key);
                    return false;
                }

        // The box is used by one approach at a time.
        foreach (KeyValuePair<object, Occupant> occupant in occupants)
            // The ego car does not wait out a vehicle sitting in the box for 8 s or more (on a
            // green it would miss several cycles): its own gap and corridor checks keep it clear.
            if (Vector3.Dot(occupant.Value.approach, direction) < 0.9f && !(ego && now - occupant.Value.since > 8f))
            {
                Transform at = occupant.Value.transform;
                refusals[who] = ($"{NameOf(occupant.Key)} {(occupant.Value.entered ? "inside" : "admitted")}" +
                    (at != null ? $" at ({at.position.x:F0},{at.position.z:F0})" : ""), occupant.Key);
                return false;
            }

        if (EffectiveMode != Mode.Signal)
        {
            float waited = now - mine.since;
            float patience = Mathf.Lerp(3f, 0.8f, Mathf.Clamp01(assertiveness));
            foreach (KeyValuePair<object, Claim> other in claims)
            {
                if (other.Key == who || Vector3.Dot(other.Value.approach, direction) >= 0.9f)
                    continue;
                if (other.Value.since < mine.since - 0.3f && waited < patience)
                {
                    refusals[who] = ($"{NameOf(other.Key)} first", other.Key);
                    return false;   // they were here first
                }
            }
        }

        claims.Remove(who);
        refusals.Remove(who);
        Transform whoTransform = (who as Component)?.transform;
        occupants[who] = new Occupant { approach = direction, transform = whoTransform, since = now };
        if (RuleSwitch.Green)
            NoteWayOut(who);
        return true;
    }

    public void Release(object who)
    {
        claims.Remove(who);
        refusals.Remove(who);
        occupants.Remove(who);
    }

    // =========================================================
    // RULE "green"
    // =========================================================

    // How long somebody turning right lets oncoming traffic go first, once it stands at its line.
    private const float TurnWait = 5f;
    // How long it takes from standing at the line until the nose is in the box. (Who started late in the amber drove in on red.)
    private const float IntoTheBox = 2.2f;

    private static TrafficActor ActorOf(object who) =>
        who is TrafficAgent agent ? agent.Actor : TrafficWorld.Actors.Find(actor => actor.owner == who);

    /// <summary>Metres from the nose of a road user that comes along `direction` to the edge of the box.</summary>
    private float NoseToBox(TrafficActor actor, Vector3 direction) =>
        Vector3.Dot(Centre - actor.Position, direction) - halfSize - actor.halfLength;

    /// <summary>
    /// Where the road user's own way leaves this box, and in which direction: a scripted vehicle's lane path, our car's
    /// route. False if that is not known.
    /// </summary>
    private bool WayOut(object who, out Vector3 point, out Vector3 direction)
    {
        point = direction = Vector3.zero;
        if (who is TrafficAgent agent)
            return agent.WayOutOf(this, out point, out direction);
        if (!(who is CarsController car) || car.Route == null)
            return false;
        bool inside = false, left = false;
        float leftAt = 0f;
        foreach ((Vector3 at, float distance, Vector3 tangent) in car.Route.PointsAhead(80f))
        {
            if (Contains(at))
                (inside, left) = (true, false);
            else if (inside && !left)
                (left, leftAt, point) = (true, distance, at);
            if (left && distance >= leftAt + 4f)   // (past the end of the bend)
            {
                direction = new Vector3(tangent.x, 0f, tangent.z).normalized;
                return true;
            }
        }
        return false;
    }

    private static bool TurnsRight(Vector3 approach, Vector3 exit) => Vector3.SignedAngle(approach, exit, Vector3.up) > 45f;

    /// <summary>
    /// Do the ways of two road users through the box cross? Coming from opposite ends of the street only a right turn crosses
    /// anything: the way of those who go straight on or turn left (we drive on the left). Two right turns pass in front of
    /// each other, 5 m apart. From the side, or where a way is not known: yes.
    /// </summary>
    private static bool WaysCross(Vector3 approach, Vector3 exit, Vector3 otherApproach, Vector3 otherExit)
    {
        if (Vector3.Dot(approach, otherApproach) > -0.9f || exit == Vector3.zero || otherExit == Vector3.zero)
            return true;
        if (Vector3.Dot(approach, exit) < -0.7f || Vector3.Dot(otherApproach, otherExit) < -0.7f)
            return true;   // a U-turn
        return TurnsRight(approach, exit) != TurnsRight(otherApproach, otherExit);
    }

    /// <summary>Puts down who is on its way to the box and where it wants to go; at a red light too, so that both ends know of each other when it changes.</summary>
    private void NoteApproach(object who, Vector3 direction, float now)
    {
        if (!claims.TryGetValue(who, out Claim mine))
        {
            claims[who] = mine = new Claim { since = now, approach = direction };
            WayOut(who, out _, out mine.exit);
        }
        mine.lastSeen = now;
        mine.held = false;
        if (signal.LightFor(direction) == TrafficSignal.Light.Red)
            mine.turnWaitSince = -1f;
        PruneClaims(now);
    }

    /// <summary>
    /// The light is green. Both ends of the street drive at once unless their ways cross. Whoever turns right lets oncoming
    /// traffic go first, and has its turn after 5 s at the line or when the light changes to amber. Nobody drives in from the
    /// side before the box is clear, as without the rule. The place in the box is taken from about 12 m on (farther off when
    /// fast), not from 30 m.
    /// </summary>
    private bool MayEnterOnGreen(object who, Vector3 direction, float now)
    {
        Claim mine = claims[who];
        TrafficActor me = ActorOf(who);
        float nose = NoseToBox(me, direction), speed = me.velocity.magnitude;
        bool atTheLine = nose < 8f && speed < 1f;
        bool turnsRight = mine.exit != Vector3.zero && TurnsRight(direction, mine.exit);

        foreach (KeyValuePair<object, Occupant> occupant in occupants)
        {
            Occupant o = occupant.Value;
            if (Vector3.Dot(o.approach, direction) >= 0.9f || !WaysCross(direction, mine.exit, o.approach, o.exit) ||
                (who is CarsController && now - o.since > 8f))   // (as without the rule)
                continue;
            bool oncoming = Vector3.Dot(o.approach, direction) < -0.9f;
            mine.held = !oncoming;
            if (oncoming && turnsRight && atTheLine && mine.turnWaitSince < 0f)
                mine.turnWaitSince = now;
            refusals[who] = ($"{NameOf(occupant.Key)} {(o.entered ? "inside" : "admitted")}", occupant.Key);
            return false;
        }

        foreach (KeyValuePair<object, Claim> other in claims)
        {
            Claim o = other.Value;
            if (other.Key == who || o.held || mine.exit == Vector3.zero || o.exit == Vector3.zero ||
                Vector3.Dot(o.approach, direction) > -0.9f || !WaysCross(direction, mine.exit, o.approach, o.exit))
                continue;
            if (turnsRight)
            {
                if (atTheLine && mine.turnWaitSince < 0f)
                    mine.turnWaitSince = now;
                if (signal.LightFor(direction) == TrafficSignal.Light.Amber ? CanStop(other.Key, o.approach)
                    : mine.turnWaitSince >= 0f && now - mine.turnWaitSince > TurnWait)
                    continue;   // it is our turn
                refusals[who] = ($"{NameOf(other.Key)} oncoming", other.Key);
                return false;
            }
            if (o.turnWaitSince >= 0f && now - o.turnWaitSince > TurnWait)
            {
                refusals[who] = ($"{NameOf(other.Key)} turns right now", other.Key);
                return false;
            }
        }

        refusals.Remove(who);
        if (nose > Mathf.Max(12f, speed * speed / 6f + 3f))
            return true;   // free as it stands; it takes its place when it gets there
        claims.Remove(who);
        occupants[who] = new Occupant { approach = direction, transform = me.transform, since = now };
        NoteWayOut(who);
        return true;
    }

    /// <summary>Can it stop in front of the box without braking hard?</summary>
    private bool CanStop(object who, Vector3 direction)
    {
        TrafficActor actor = ActorOf(who);
        float speed = actor != null ? actor.velocity.magnitude : 0f;
        return actor == null || NoseToBox(actor, direction) > speed * speed / 6f + (speed > 0.5f ? 3f : 0f);
    }

    /// <summary>Somebody opposite has waited its 5 s to turn right across our way: whoever has its place in the box already, but can still stop, gives it up.</summary>
    private bool LetsTurnerGo(object who, Vector3 direction, float now)
    {
        Occupant mine = occupants[who];
        if (EffectiveMode != Mode.Signal || mine.entered || mine.exit == Vector3.zero)
            return false;
        foreach (Claim o in claims.Values)
            if (!o.held && o.turnWaitSince >= 0f && now - o.turnWaitSince > TurnWait && Vector3.Dot(o.approach, direction) < -0.9f &&
                WaysCross(direction, mine.exit, o.approach, o.exit))
                return CanStop(who, direction);
        return false;
    }

    /// <summary>It has had its place in the box since the light was green, but is still in front of it, can stop, and it is red now: it has to wait.</summary>
    private bool TooLateFor(object who, Vector3 direction) =>
        EffectiveMode == Mode.Signal && !occupants[who].entered && signal.LightFor(direction) == TrafficSignal.Light.Red && CanStop(who, direction);

    private void NoteWayOut(object who)
    {
        Occupant o = occupants[who];
        WayOut(who, out o.exitPoint, out o.exit);
        o.length = 2f * ActorOf(who).halfLength;
    }

    /// <summary>
    /// Nobody enters a box they cannot leave: true if a vehicle that stands on `who`'s own way just beyond the box leaves less
    /// room there than its length + 2 m, plus the same for everybody who is already on the way to that spot. Parked things do
    /// not count (one goes round them). Never for somebody who can no longer stop in front of the box.
    /// </summary>
    private bool NoRoomBeyond(object who, Vector3 direction)
    {
        TrafficActor me = ActorOf(who);
        if (me == null || !WayOut(who, out Vector3 point, out Vector3 way))
            return false;
        float nose = NoseToBox(me, direction), speed = me.velocity.magnitude;
        if (speed > 1f ? nose < speed * speed / 8f + 1f : nose < -3f)
            return false;
        float needed = 2f * me.halfLength + 2f;
        foreach (KeyValuePair<object, Occupant> occupant in occupants)
            if (occupant.Key != who && occupant.Value.exit != Vector3.zero && Vector3.Distance(occupant.Value.exitPoint, point) < 1.5f)
                needed += occupant.Value.length + 2f;
        Vector3 right = Vector3.Cross(Vector3.up, way);
        foreach (TrafficActor other in TrafficWorld.Actors)
        {
            if (other == me || !other.IsVehicle || other.IsParked || other.transform == null || other.velocity.sqrMagnitude > 1f)
                continue;
            Vector3 offset = other.Position - point;
            Vector3 body = other.transform.forward;
            float alongBody = Mathf.Abs(Vector3.Dot(body, way)), acrossBody = Mathf.Abs(Vector3.Dot(body, right));
            float along = Vector3.Dot(offset, way), halfAlong = alongBody * other.halfLength + acrossBody * other.halfWidth;
            if (along + halfAlong < -1f || along - halfAlong > needed ||
                Mathf.Abs(Vector3.Dot(offset, right)) > acrossBody * other.halfLength + alongBody * other.halfWidth + me.halfWidth + 0.2f)
                continue;
            refusals[who] = ($"no room beyond: {NameOf(other.owner)}", other.owner);
            return true;
        }
        return false;
    }

    private void PruneClaims(float now)
    {
        List<object> stale = null;
        foreach (KeyValuePair<object, Claim> claim in claims)
            if (now - claim.Value.lastSeen > 1.5f)
                (stale ??= new List<object>()).Add(claim.Key);
        if (stale != null)
            foreach (object key in stale)
                claims.Remove(key);
    }

    /// <summary>Drops occupants that left without releasing (destroyed, teleported, or far away).</summary>
    private void PruneOccupants(float now)
    {
        List<object> stale = null;
        foreach (KeyValuePair<object, Occupant> occupant in occupants)
        {
            Occupant o = occupant.Value;
            Transform t = o.transform;
            bool inside = t != null && Contains(t.position, 0.5f);
            // Through the box and out the other side: free it at once, released or not (a car
            // that stopped just past the exit held every other approach for up to 90 s).
            bool leftAgain = o.entered && !inside;
            if (inside)
                o.entered = true;
            // Admitted but held outside the box (by a pedestrian, the car ahead...): give the box
            // back to the other approaches after a while instead of blocking them all.
            bool stalledOutside = !o.entered && now - o.since > 8f;
            // (Someone stopped INSIDE keeps the box: letting the cross traffic in then turns a
            // jam into gridlock.)
            bool gone = t == null || leftAgain || !Contains(t.position, 25f) || now - o.since > 90f || stalledOutside;
            if (gone)
                (stale ??= new List<object>()).Add(occupant.Key);
        }
        if (stale != null)
            foreach (object key in stale)
                occupants.Remove(key);
    }

    void OnDrawGizmosSelected()
    {
        Gizmos.color = mode == Mode.Signal ? Color.green : mode == Mode.BrokenSignal ? new Color(1f, 0.6f, 0f) : Color.white;
        Gizmos.DrawWireCube(Centre + Vector3.up * 0.2f, new Vector3(halfSize * 2f, 0.1f, halfSize * 2f));
    }
}
