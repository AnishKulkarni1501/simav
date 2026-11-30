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
    }

    private class Occupant
    {
        public Vector3 approach;
        public Transform transform;
        public float since;
        public bool entered;
    }

    private readonly Dictionary<object, Claim> claims = new Dictionary<object, Claim>();
    private readonly Dictionary<object, Occupant> occupants = new Dictionary<object, Occupant>();
    private readonly Dictionary<object, string> refusals = new Dictionary<object, string>();

    /// <summary>Why the last MayEnter for `who` said no (for status lines and logs).</summary>
    public string RefusalFor(object who) => refusals.TryGetValue(who, out string reason) ? reason : "";

    private static string NameOf(object o) => o is Component c && c != null ? c.name : "?";

    public Vector3 Centre => transform.position;
    public Mode EffectiveMode => mode == Mode.Signal && signal != null && signal.broken ? Mode.BrokenSignal : mode;
    public int OccupantCount => occupants.Count;

    void OnEnable() => TrafficWorld.Junctions.Add(this);
    void OnDisable() => TrafficWorld.Junctions.Remove(this);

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
        float now = Time.time;
        PruneOccupants(now);
        if (occupants.ContainsKey(who))
            return true;

        if (EffectiveMode == Mode.Signal && signal.LightFor(direction) != TrafficSignal.Light.Green)
        {
            refusals[who] = "signal";
            return false;
        }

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
                    refusals[who] = "ego car's turn";
                    return false;
                }

        // The box is used by one approach at a time.
        foreach (KeyValuePair<object, Occupant> occupant in occupants)
            // The ego car does not wait out a vehicle sitting in the box for 8 s or more (on a
            // green it would miss several cycles): its own gap and corridor checks keep it clear.
            if (Vector3.Dot(occupant.Value.approach, direction) < 0.9f && !(ego && now - occupant.Value.since > 8f))
            {
                Transform at = occupant.Value.transform;
                refusals[who] = $"{NameOf(occupant.Key)} {(occupant.Value.entered ? "inside" : "admitted")}" +
                    (at != null ? $" at ({at.position.x:F0},{at.position.z:F0})" : "");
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
                    refusals[who] = $"{NameOf(other.Key)} first";
                    return false;   // they were here first
                }
            }
        }

        claims.Remove(who);
        refusals.Remove(who);
        Transform whoTransform = (who as Component)?.transform;
        occupants[who] = new Occupant { approach = direction, transform = whoTransform, since = now };
        return true;
    }

    public void Release(object who)
    {
        claims.Remove(who);
        refusals.Remove(who);
        occupants.Remove(who);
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
