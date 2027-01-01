using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Rule "standoff" (RuleSwitch): two vehicles that face each other, both standing, each in the other one's way. A scripted
/// driver first looks whether it can squeeze by, using only as much of the road as it needs (TrafficAgent, below). If
/// neither can, one of the two backs out: the one for which that costs less, or, when nothing has come of that for a while,
/// the other one. The sums are the same for every vehicle; our car asks the same question (RuleSwitch.BackOut).
/// </summary>
public static class StandOff
{
    // The cheaper one backs out after 3 s; the other one after 8 s and a quarter of its own cost, at most 15 s.
    private const float FirstWait = 3f, SecondWait = 8f, LongestWait = 15f;
    // What backing out costs: walking pace, and 6 s for every vehicle waiting behind that has to back out too.
    private const float BackingSpeed = 1.5f, PerVehicleBehind = 6f, Farthest = 30f;

    /// <summary>
    /// True when `me` is the one that has to back out now. `waitedSeconds`: how long both have been standing.
    /// `metres`: how far back along its own way, and in to its kerb, before `other` can get by (0 when the answer is no).
    /// One of the two has to be a scripted vehicle (its lane path tells where the kerbs are). If `other` stands in a queue,
    /// the first vehicle of the queue that is not past `me` yet is meant.
    /// </summary>
    public static bool MustBackOut(TrafficActor me, TrafficActor other, float waitedSeconds, out float metres)
    {
        metres = 0f;
        if (me == null || other == null || me.transform == null || other.transform == null || waitedSeconds < FirstWait ||
            !(me.owner is TrafficAgent || other.owner is TrafficAgent))
            return false;
        other = HeadOfQueue(other, me);
        Judgement judgement = Judge(me, other);
        if (float.IsInfinity(judgement.mine))
            return false;
        // Somebody only has to drive on: both give that 5 s more. If it has not happened by then, it will not.
        if (judgement.canGetBy)
            waitedSeconds -= SecondWait - FirstWait;
        bool cheaper = Mathf.Abs(judgement.mine - judgement.theirs) > 0.5f ? judgement.mine < judgement.theirs
            : judgement.myQueue != judgement.theirQueue ? judgement.myQueue < judgement.theirQueue
            : TrafficWorld.Actors.IndexOf(me) > TrafficWorld.Actors.IndexOf(other);
        if (waitedSeconds < (cheaper ? FirstWait : Mathf.Min(LongestWait, SecondWait + judgement.mine / 4f)))
            return false;
        metres = judgement.metres;
        return true;
    }

    // =========================================================
    // WHAT IT COSTS
    // =========================================================

    private class Judgement
    {
        public float at, mine, theirs, metres;
        public int myQueue, theirQueue;
        public bool canGetBy;
        public Vector3 myPlace, otherPlace;
    }

    // Worked out once and kept for 2 s while neither moves: our car asks at every step.
    private static readonly Dictionary<(TrafficActor, TrafficActor), Judgement> judgements = new Dictionary<(TrafficActor, TrafficActor), Judgement>();
    private static int judgedDrive = -1;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        judgements.Clear();
        judgedDrive = -1;
    }

    private static Judgement Judge(TrafficActor me, TrafficActor other)
    {
        if (judgedDrive != SeededDrive.Number)
        {
            judgements.Clear();
            judgedDrive = SeededDrive.Number;
        }
        if (judgements.TryGetValue((me, other), out Judgement known) && SimClock.Now - known.at < 2f && SimClock.Now >= known.at &&
            (known.myPlace - me.Position).sqrMagnitude < 0.1f && (known.otherPlace - other.Position).sqrMagnitude < 0.1f)
            return known;

        var street = (TrafficAgent)(me.owner is TrafficAgent ? me.owner : other.owner);
        List<TrafficActor> myQueue = QueueBehind(me), theirQueue = QueueBehind(other);
        var judgement = new Judgement
        {
            at = SimClock.Now, myPlace = me.Position, otherPlace = other.Position, myQueue = myQueue.Count, theirQueue = theirQueue.Count,
            canGetBy = CanGetBy(street, me, other, theirQueue, 0f, null) || CanGetBy(street, other, me, myQueue, 0f, null),
        };
        judgement.mine = CostOfBackingOut(street, me, myQueue, other, out judgement.metres);
        judgement.theirs = CostOfBackingOut(street, other, theirQueue, me, out _);
        judgements[(me, other)] = judgement;
        return judgement;
    }

    /// <summary>How hard it is to drive this kind of vehicle backwards (car = 1).</summary>
    private static float Clumsiness(ActorKind kind) => kind switch
    {
        ActorKind.TwoWheeler => 0.3f,
        ActorKind.AutoRickshaw => 0.7f,
        ActorKind.Emergency => 1.5f,   // a van
        ActorKind.Bus => 2.5f,
        ActorKind.Truck => 2.5f,
        _ => 1f,
    };

    /// <summary>
    /// Seconds it costs `backer` and those behind it to back out until `passer` can get by; infinite if that is not possible
    /// within 30 m: something solid behind them, or a junction.
    /// </summary>
    private static float CostOfBackingOut(TrafficAgent street, TrafficActor backer, List<TrafficActor> queue, TrafficActor passer, out float metres)
    {
        metres = 0f;
        TrafficActor last = queue.Count > 0 ? queue[queue.Count - 1] : backer;
        int back = -street.DirectionOf(backer);
        // Where it can be after so many metres, as close to its own kerb as it gets.
        CollectThings(street.transform.position, backer, queue);
        street.Project(backer.Position, out float from, out float lateral);
        int stations = Spread(street, backer, from, lateral, back, Mathf.RoundToInt(Farthest), Coarse, false, true);
        var kerbside = new float[stations + 1];
        for (int k = 0; k <= stations; k++)
            kerbside[k] = OutermostCell(k, back) * Coarse * Slope;
        if (last != backer)
        {
            street.Project(last.Position, out float lastFrom, out float lastLateral);
            stations = Mathf.Min(stations, Spread(street, last, lastFrom, lastLateral, back, stations, Coarse, false, true));
        }
        for (int k = 2; k <= stations; k += 2)
        {
            if (!CanGetBy(street, passer, backer, queue, back * k * Coarse, kerbside))
                continue;
            metres = k * Coarse + 1f;
            return Clumsiness(backer.kind) * metres / BackingSpeed + PerVehicleBehind * queue.Count;
        }
        return float.PositiveInfinity;
    }

    /// <summary>
    /// Can `passer` drive from where it is past `stander` and its queue? They stand where they are now or, with `kerbside`,
    /// `shift` metres farther along the street's path and at their kerb.
    /// </summary>
    private static bool CanGetBy(TrafficAgent street, TrafficActor passer, TrafficActor stander, List<TrafficActor> queue, float shift, float[] kerbside)
    {
        int direction = street.DirectionOf(passer);
        street.Project(passer.Position, out float from, out float lateral);
        CollectThings(street.transform.position, passer, kerbside != null ? queue : null, kerbside != null ? stander : null);
        float needed = 0f;
        for (int i = -1; i < queue.Count; i++)
        {
            TrafficActor vehicle = i < 0 ? stander : queue[i];
            street.Project(vehicle.Position, out float at, out _);
            needed = Mathf.Max(needed, (at + shift - from) * direction + vehicle.halfLength + passer.halfLength + 0.5f);
            if (kerbside != null)
                things.Add(street.BodyAt(at + shift, kerbside[Mathf.RoundToInt(Mathf.Abs(shift) / Coarse)], 0f, 1, vehicle.halfLength, vehicle.halfWidth));
        }
        if (needed <= 0f)
            return true;
        int stations = Mathf.CeilToInt(needed / Coarse);
        return stations < MaxStations && Spread(street, passer, from, lateral, direction, stations, Coarse, true, false, LittleOver) == stations;
    }

    /// <summary>The vehicles that stand or crawl in a row behind `head`, nearest first.</summary>
    private static List<TrafficActor> QueueBehind(TrafficActor head)
    {
        var queue = new List<TrafficActor>();
        for (TrafficActor at = head; at != null && queue.Count < 8;)
        {
            TrafficActor next = null;
            float nearest = 8f;
            Vector3 forward = at.transform.forward;
            foreach (TrafficActor other in TrafficWorld.Actors)
            {
                if (other == head || other.transform == null || !other.IsVehicle || other.IsParked || other.velocity.sqrMagnitude > 1f ||
                    Vector3.Dot(other.transform.forward, forward) < 0.7f || queue.Contains(other))
                    continue;
                Vector3 offset = other.Position - at.Position;
                float gap = -Vector3.Dot(offset, forward) - at.halfLength - other.halfLength;
                if (gap < -0.5f || gap >= nearest || Mathf.Abs(Vector3.Dot(offset, at.transform.right)) > 2.5f)
                    continue;
                (next, nearest) = (other, gap);
            }
            if (next != null)
                queue.Add(next);
            at = next;
        }
        return queue;
    }

    /// <summary>The first vehicle of the queue in which `actor` stands that is not past `facing` yet.</summary>
    private static TrafficActor HeadOfQueue(TrafficActor actor, TrafficActor facing)
    {
        for (int i = 0; i < 8 && actor.owner is TrafficAgent agent; i++)
        {
            TrafficActor ahead = agent.CurrentLeader;
            if (ahead == null || ahead == facing || !(ahead.owner is TrafficAgent) || ahead.velocity.sqrMagnitude > 0.1f ||
                Vector3.Dot(ahead.transform.forward, actor.transform.forward) < 0.5f ||
                Vector3.Dot(facing.Position - ahead.Position, ahead.transform.forward) < -(ahead.halfLength + facing.halfLength))
                break;
            actor = ahead;
        }
        return actor;
    }

    // =========================================================
    // THE FREE STRIP: a search along a scripted vehicle's lane path, with the vehicles' real outlines
    // =========================================================

    /// <summary>A body on the road, seen from above.</summary>
    internal struct Thing
    {
        public float x, z, forwardX, forwardZ, halfLength, halfWidth;
    }

    // Sideways per metre forwards: wheels turned as far as TrafficAgent.MaxSideways allows a car (12 degrees).
    private const float Slope = 0.2f;
    internal const float Fine = 0.5f, Coarse = 1f;   // metres from one station to the next
    // How far over the centre line of a wide road a scripted vehicle may be on its way: half a metre is in nobody's way;
    // half the oncoming lane where parked things leave no other way and nobody is coming.
    internal const float LittleOver = 0.5f, LaneOver = 2f;
    private const int MaxStations = 100, Cells = 161, Middle = 80;
    private const float Never = 1e9f;

    private static readonly List<Thing> things = new List<Thing>();
    // What it costs to get to a place going to the left, straight on or to the right (0, 1, 2), and which way it was going one station earlier (-1, 0, 1).
    private static readonly float[,,] effort = new float[MaxStations + 1, Cells, 3];
    private static readonly sbyte[,,] cameFrom = new sbyte[MaxStations + 1, Cells, 3];
    // Does the body fit at this station, and could it be turned like that at the one before? (0: not looked at yet, 1: yes, -1: no)
    private static readonly sbyte[,] fits = new sbyte[Cells, 3], fitted = new sbyte[Cells, 3];

    /// <summary>Everything on wheels or parked within 60 m of `around`, somebody who is moving also where it will be in 1 and 2 s.</summary>
    private static void CollectThings(Vector3 around, TrafficActor except, List<TrafficActor> exceptToo = null, TrafficActor andExcept = null, bool parkedOnly = false)
    {
        things.Clear();
        foreach (TrafficActor actor in TrafficWorld.Actors)
        {
            if (actor == except || actor == andExcept || actor.transform == null || !(actor.IsVehicle || actor.kind == ActorKind.Static) ||
                (actor.Position - around).sqrMagnitude > 3600f || (exceptToo != null && exceptToo.Contains(actor)) || (parkedOnly && !actor.IsParked))
                continue;
            Vector3 forward = actor.transform.forward, at = actor.Position;
            float speed = actor.velocity.magnitude, nearer = actor.IsParked ? 0.05f : 0f;   // (it stays where it is: 0.2 m will do)
            for (int second = 0; second <= (speed > 0.3f ? 2 : 0); second++)
                things.Add(new Thing
                {
                    x = at.x + actor.velocity.x * second, z = at.z + actor.velocity.z * second, forwardX = forward.x, forwardZ = forward.z,
                    halfLength = actor.halfLength - nearer, halfWidth = actor.halfWidth - nearer,
                });
        }
    }

    // What is near a vehicle that takes a step (TrafficAgent.TakeStep), as it stands now; people count as 0.15 m wider than they are.
    private static readonly List<Thing> near = new List<Thing>();

    internal static void CollectNear(TrafficAgent me)
    {
        near.Clear();
        Vector3 around = me.transform.position;
        foreach (TrafficActor actor in TrafficWorld.Actors)
        {
            if (actor == me.Actor || actor.transform == null || (actor.Position - around).sqrMagnitude > 400f)
                continue;
            Vector3 at = actor.Position, forward = actor.transform.forward;
            float wider = actor.IsPerson ? 0.15f : 0f;
            near.Add(new Thing
            {
                x = at.x, z = at.z, forwardX = forward.x, forwardZ = forward.z,
                halfLength = actor.halfLength + wider, halfWidth = actor.halfWidth + wider,
            });
        }
    }

    /// <summary>Does a step from `before` to `after` bring a body nearer than 5 cm to anything, or nearer still if it is that near already?</summary>
    internal static bool ComesTooNear(in Thing before, in Thing after)
    {
        foreach (Thing other in near)
        {
            float gap = Gap(after, other);
            if (gap < 0.05f && gap < Gap(before, other) - (gap >= 0f ? 0.0001f : 0.00002f))   // (the last digits are noise)
                return true;
        }
        return false;
    }

    internal static float Nearest(in Thing body)
    {
        float nearest = float.PositiveInfinity;
        foreach (Thing other in near)
            nearest = Mathf.Min(nearest, Gap(body, other));
        return nearest;
    }

    /// <summary>Metres between two bodies along the line that parts them best; below 0: that deep inside each other.</summary>
    private static float Gap(in Thing a, in Thing b)
    {
        float dx = b.x - a.x, dz = b.z - a.z;
        float cos = Mathf.Abs(a.forwardX * b.forwardX + a.forwardZ * b.forwardZ), sin = Mathf.Abs(a.forwardX * b.forwardZ - a.forwardZ * b.forwardX);
        return Mathf.Max(
            Mathf.Max(Mathf.Abs(dx * a.forwardX + dz * a.forwardZ) - a.halfLength - b.halfLength * cos - b.halfWidth * sin,
                Mathf.Abs(dx * a.forwardZ - dz * a.forwardX) - a.halfWidth - b.halfLength * sin - b.halfWidth * cos),
            Mathf.Max(Mathf.Abs(dx * b.forwardX + dz * b.forwardZ) - b.halfLength - a.halfLength * cos - a.halfWidth * sin,
                Mathf.Abs(dx * b.forwardZ - dz * b.forwardX) - b.halfWidth - a.halfLength * sin - a.halfWidth * cos));
    }

    private static bool Free(in Thing body)
    {
        foreach (Thing other in things)
            if (Overlap(body, other))
                return false;
        return true;
    }

    /// <summary>Degrees a scripted vehicle is turned while it creeps sideways on the spot (TrafficAgent.Place).</summary>
    private static float LeanOnTheSpot(ActorKind kind) => (kind == ActorKind.TwoWheeler ? 25f : 12f) * 0.7f;

    private static bool Overlap(in Thing a, in Thing b)
    {
        float dx = b.x - a.x, dz = b.z - a.z, reach = a.halfLength + a.halfWidth + b.halfLength + b.halfWidth;
        if (dx * dx + dz * dz > reach * reach)
            return false;
        float cos = Mathf.Abs(a.forwardX * b.forwardX + a.forwardZ * b.forwardZ), sin = Mathf.Abs(a.forwardX * b.forwardZ - a.forwardZ * b.forwardX);
        return Mathf.Abs(dx * a.forwardX + dz * a.forwardZ) < a.halfLength + b.halfLength * cos + b.halfWidth * sin &&
            Mathf.Abs(dx * a.forwardZ - dz * a.forwardX) < a.halfWidth + b.halfLength * sin + b.halfWidth * cos &&
            Mathf.Abs(dx * b.forwardX + dz * b.forwardZ) < b.halfLength + a.halfLength * cos + a.halfWidth * sin &&
            Mathf.Abs(dx * b.forwardZ - dz * b.forwardX) < b.halfWidth + a.halfLength * sin + a.halfWidth * cos;
    }

    /// <summary>
    /// Everywhere a vehicle can get to along `street`'s lane path from `from` (metres ahead of the street's owner) and `lateral`
    /// (metres to the right of the path), in `direction` (1: as the path runs, -1: against it), staying 0.25 m clear of the
    /// `things` (0.2 m while it is still turning) and 0.2 m of the kerbs. `edge`: it may creep sideways before it sets off.
    /// `backwards`: it does not back into a junction. `over`: metres the street's owner may be over the centre line of a wide road.
    /// Returns the number of stations it gets, at most `stations`; `effort` holds what every place costs.
    /// </summary>
    private static int Spread(TrafficAgent street, TrafficActor who, float from, float lateral, int direction, int stations, float step, bool edge, bool backwards,
        float over = 0f)
    {
        float cell = step * Slope;
        if (who != street.Actor)
            over = float.PositiveInfinity;   // it comes the other way: the whole road
        int start = Mathf.Clamp(Mathf.RoundToInt(lateral / cell), 1 - Middle, Middle - 1) + Middle;
        Clear(0);
        effort[0, start, 1] = 0f;
        int low = start, high = start;
        if (edge)
        {
            street.KerbsAt(from, who.halfWidth, over, out float left, out float right, out _);
            for (int side = -1; side <= 1; side += 2)
                for (int c = start + side; c > 0 && c < Cells - 1; c += side)
                {
                    float at = (c - Middle) * cell;
                    // (It is turned a little while it does that: Place() leans it into the move.)
                    float turned = side * Mathf.Tan(LeanOnTheSpot(who.kind) * Mathf.Deg2Rad);
                    if (at < left || at > right || !Free(street.BodyAt(from, at, turned, direction, who.halfLength, who.halfWidth + 0.1f)))
                        break;
                    effort[0, c, 1] = 3f * Mathf.Abs(c - start) * cell;
                    (low, high) = (Mathf.Min(low, c), Mathf.Max(high, c));
                }
            // Its nose is turned towards something right beside it: it cannot straighten up before it has edged away from that.
            if (who == street.Actor && Mathf.Abs(street.Lean) > 0.03f &&
                !Free(street.BodyAt(from, lateral, street.Lean, direction, who.halfLength + 0.1f, who.halfWidth + 0.1f)))
                for (int c = Mathf.Max(1, start - 2); c <= Mathf.Min(Cells - 2, start + 2); c++)
                    effort[0, c, 1] = Never;
        }

        for (int k = 1; k <= stations; k++)
        {
            // Turning takes it some of a stretch: it must also fit at the end of it as it was turned before, and at its beginning
            // as it is turned then (at the very beginning it may stand nearer to something than it would drive).
            float at = from + direction * k * step, spare = k == 1 ? 0.1f : 0.2f;
            bool Fits(int c, int side)
            {
                if (fits[c, side + 1] == 0)
                    fits[c, side + 1] = (sbyte)(Free(street.BodyAt(at, (c - Middle) * cell, side * Slope, direction, who.halfLength + 0.2f, who.halfWidth + 0.25f)) ? 1 : -1);
                return fits[c, side + 1] > 0;
            }
            bool Fitted(int c, int side)
            {
                if (fitted[c, side + 1] == 0)
                    fitted[c, side + 1] = (sbyte)(Free(street.BodyAt(at - direction * step, (c - Middle) * cell, side * Slope, direction, who.halfLength + spare, who.halfWidth + spare)) ? 1 : -1);
                return fitted[c, side + 1] > 0;
            }
            street.KerbsAt(at, who.halfWidth, over, out float left, out float right, out float centre);
            Clear(k);
            if (backwards && street.InJunction(at + direction * who.halfLength))
                return k - 1;
            bool any = false;
            for (int c = Mathf.Max(1, low - 1); c <= Mathf.Min(Cells - 2, high + 1); c++)
            {
                float offset = (c - Middle) * cell, place = Mathf.Abs(offset) * 0.02f * step;
                if (offset > centre + LittleOver + 0.05f)
                    place += 0.15f * step;   // in the oncoming lane of a wide road: rather not, if the own half will do
                for (int side = -1; side <= 1; side++)
                {
                    // Outside the kerbs only on the way back in (it may stand out there already).
                    if ((offset < left - 0.05f && side <= 0 && !(side == 0 && k < 4)) || (offset > right + 0.05f && side >= 0 && !(side == 0 && k < 4)))
                        continue;
                    for (int i = 0; i < 3; i++)   // which way it was going before: the same way first, kept unless another costs less
                    {
                        int was = i == 0 ? side : i == 1 ? (side == 0 ? -1 : 0) : side == 0 ? 1 : -side;
                        float total = effort[k - 1, c - side, was + 1] + (side == 0 ? 0f : cell) + place;
                        if (total >= effort[k, c, side + 1] || !Fits(c, side) || (was != side && (!Fits(c, was) || !Fitted(c - side, side))))
                            continue;
                        (effort[k, c, side + 1], cameFrom[k, c, side + 1]) = (total, (sbyte)was);
                        any = true;
                    }
                }
            }
            if (!any)
                return k - 1;
            low = Cells;
            high = 0;
            for (int c = 1; c < Cells - 1; c++)
                if (Reached(k, c))
                    (low, high) = (Mathf.Min(low, c), Mathf.Max(high, c));
        }
        return stations;
    }

    private static void Clear(int station)
    {
        for (int c = 0; c < Cells; c++)
            for (int side = 0; side < 3; side++)
            {
                effort[station, c, side] = Never;
                fits[c, side] = fitted[c, side] = 0;
            }
    }

    private static bool Reached(int station, int c) => Mathf.Min(effort[station, c, 0], Mathf.Min(effort[station, c, 1], effort[station, c, 2])) < Never;

    /// <summary>The outermost place reached at a station, on the kerb side of somebody who backs in `back` direction (kerb on the left).</summary>
    private static int OutermostCell(int station, int back)
    {
        int found = 0;
        for (int c = 1; c < Cells - 1; c++)
            if (Reached(station, c))
            {
                found = c - Middle;
                if (back < 0)
                    break;   // it drives along the path: its kerb is on the path's left
            }
        return found;
    }

    /// <summary>
    /// For a scripted vehicle: a way past `facing` and its queue and past what is `parked` in front of it (either may be null), as
    /// offsets from its lane path every half metre. Ends in its own lane if it gets back there within 12 m. `over`: see Spread;
    /// `parkedOnly`: as if there were no other traffic.
    /// </summary>
    internal static bool FindWay(TrafficAgent me, TrafficActor facing, TrafficActor parked, float lateral, bool edge, List<float> way,
        float over = LittleOver, bool parkedOnly = false)
    {
        way.Clear();
        float needed = 0f;
        List<TrafficActor> queue = facing != null ? QueueBehind(facing) : null;
        for (int i = -2; i < (queue?.Count ?? 0); i++)
        {
            TrafficActor vehicle = i == -2 ? parked : i == -1 ? facing : queue[i];
            if (vehicle == null)
                continue;
            me.Project(vehicle.Position, out float at, out _);
            needed = Mathf.Max(needed, at + vehicle.halfLength + me.halfLength + 0.5f);
        }
        int first = Mathf.CeilToInt(needed / Fine), most = Mathf.Min(MaxStations, first + 24);
        if (needed <= 0f || first >= MaxStations)
            return false;
        CollectThings(me.transform.position, me.Actor, parkedOnly: parkedOnly);
        int reached = Spread(me, me.Actor, 0f, lateral, 1, most, Fine, edge, false, over);
        if (reached < first)
            return false;
        // The first station past them where it is back in its own lane; otherwise as near to it as it gets.
        int endStation = -1, endCell = 0, endSide = 0;
        for (int k = first; k <= reached && endStation < 0; k++)
        {
            me.OwnLane(k * Fine, out float left, out float right);
            endCell = Cheapest(k, left - 0.05f, right + 0.05f, out endSide);
            if (endCell >= 0)
                endStation = k;
        }
        if (endStation < 0)
            (endStation, endCell) = (reached, Cheapest(reached, -100f, 100f, out endSide));
        for (int k = endStation, c = endCell, side = endSide; k >= 0; k--)
        {
            way.Add((c - Middle) * Fine * Slope);
            if (k > 0)
                (c, side) = (c - side, cameFrom[k, c, side + 1]);
        }
        way.Reverse();
        return true;
    }

    private static int Cheapest(int station, float left, float right, out int side)
    {
        int best = -1;
        side = 0;
        for (int c = 1; c < Cells - 1; c++)
        {
            float offset = (c - Middle) * Fine * Slope;
            for (int s = 0; s < 3 && offset >= left && offset <= right; s++)
                if (effort[station, c, s] < Never && (best < 0 || effort[station, c, s] < effort[station, best, side + 1]))
                    (best, side) = (c, s - 1);
        }
        return best;
    }

    /// <summary>Is the way still free over the next `stations`, with `margin` on both sides? `behind`: metres driven since station `index`.</summary>
    internal static bool StillFree(TrafficAgent me, List<float> way, int index, float behind, int stations, float margin)
    {
        CollectThings(me.transform.position, me.Actor);
        float was = index > 0 ? (way[index] - way[index - 1]) / Fine : 0f;
        for (int k = index + 1; k < way.Count && k <= index + stations; k++)
        {
            float ahead = (k - index) * Fine - behind, slope = (way[k] - way[k - 1]) / Fine;
            if (!Free(me.BodyAt(ahead, way[k], slope, 1, me.halfLength + 0.1f, me.halfWidth + margin)) ||
                (Mathf.Abs(slope - was) > 0.01f && !Free(me.BodyAt(ahead, way[k], was, 1, me.halfLength + 0.1f, me.halfWidth + margin))))   // (still turning)
                return false;
            was = slope;
        }
        return true;
    }
}

/// <summary>
/// Rules "standoff" and "nearjunction" (RuleSwitch): how a scripted vehicle gets past somebody who stands facing it, or past
/// something parked, by using only the width it needs; and how it backs out.
/// </summary>
public partial class TrafficAgent
{
    // The vehicle that stands facing us and since when; since when we have both been standing.
    [KeptBetweenDrives] private TrafficActor facing, backingFor;
    [KeptBetweenDrives] private float facingSince, bothSince = -1f, nextFacingLook, nextWaySearch, noWaySince = -1f;
    // The way past it: metres to the right of our path, every half metre from wayFrom on (empty: none). How far we back out for it.
    [KeptBetweenDrives] private readonly List<float> way = new List<float>();
    [KeptBetweenDrives] private float wayFrom, backOutMetres;
    // Since when TakeStep has not let us get on (-1: it does); until when it still has a say once the way is over.
    [KeptBetweenDrives] private float heldSince = -1f, guardedUntil = -1f;
    [KeptBetweenDrives] private bool wasPassing;
    // Since when something parked has been in front of us (also in front of whoever drives ahead of us); whether there is a way past
    // one that stands beyond the junction ahead.
    [KeptBetweenDrives] private float parkedSince = -1f, nextParkedLook, nextLookBeyond, wayBeyondUntil = -1f;
    [KeptBetweenDrives] private readonly List<float> wayBeyond = new List<float>();

    // 8 km/h where there is less than half a metre to spare, otherwise 13.
    private const float SqueezeSpeed = 2.2f, RoomySpeed = 3.5f;
    // One waits this much farther behind a parked thing, to be able to pull out in one go (on a narrow street, on a wide road).
    private const float PullOutRoom = 5f, PullOutRoomWide = 4f;
    // Pulling out with room in front one creeps on meanwhile (and so gets sideways at 0.25 m/s, as any vehicle that crawls, not at 0.12).
    private const float CreepSpeed = 0.35f, CreepRoom = 1.5f;

    /// <summary>On its way past something with as little as 0.15 m to spare, at up to 13 km/h: whoever stands beside it had better stand still.</summary>
    public bool SqueezingPast => way.Count > 0;

    private void ForgetStandOff()
    {
        facing = backingFor = null;
        facingSince = nextFacingLook = nextWaySearch = wayFrom = backOutMetres = 0f;
        bothSince = noWaySince = heldSince = guardedUntil = parkedSince = wayBeyondUntil = -1f;
        nextLookBeyond = nextParkedLook = 0f;
        wasPassing = false;
        way.Clear();
    }

    /// <summary>
    /// If there is a free strip past what holds us up, wide enough for us with 0.25 m to spare on both sides (0.2 m beside
    /// parked things), we take it slowly. (The normal pass wants a whole lane.) Two cases:
    ///  * rule "standoff": somebody has stood facing us for 3 s and we do not get on either;
    ///  * rule "nearjunction": something parked is in front of us and the normal pass has found no lane free. As every driver does
    ///    we move over while still rolling; if that was not possible, from where we stand after 3 s. A thing on the line between
    ///    two lanes used to hold up both of them for good, with 3 m of free road on either side. Also on an emergency run, and
    ///    when an ambulance behind us wants to get by.
    /// Changes what the car-following is told: `desired` speed, `gap` and `leader`.
    /// </summary>
    private void SqueezePast(Vector3 position, Vector3 forward, ref float desired, ref float gap, ref TrafficActor leader)
    {
        float now = SimClock.Now;
        if (RuleSwitch.StandOff && now >= nextFacingLook)
        {
            nextFacingLook = now + 0.2f;
            TrafficActor seen = StandingFacingUs(position, forward);
            if (seen != facing)
                (facing, facingSince) = (seen, now);
        }
        TrafficActor parked = leader != null && leader.IsParked ? leader : null;
        if (RuleSwitch.NearJunction && now >= nextParkedLook)
        {
            nextParkedLook = now + 0.2f;
            parkedSince = !SomethingParkedAhead(position, forward, 22f) ? -1f : parkedSince < 0f ? now : parkedSince;
        }
        // The normal pass is over or called off: back into line, but only as far as there is room (ClampLateral does not look).
        if (RuleSwitch.NearJunction && wasPassing && !passing && way.Count == 0 && Mathf.Abs(lateral) > 0.3f)
            guardedUntil = now + 60f;
        wasPassing = passing;
        float room = gap;
        if (way.Count == 0)
        {
            bool driving = behaviour == Behaviour.Normal || (RuleSwitch.NearJunction && (behaviour == Behaviour.Emergency || behaviour == Behaviour.Yield));
            if (now < nextWaySearch || !driving || !allowPassing || GivingWay)
                return;
            bool heldUp = speed < 0.3f ? !Queued(leader, gap, forward) && !wasHeldAtJunction : leader != null && gap < 15f && (parked != null || leader == facing);
            bool faced = heldUp && facing != null && now - facingSince >= 3f && !(facing.owner is TrafficAgent other && other.way.Count > 0);
            float waited = parkedSince >= 0f ? now - parkedSince : 0f, patience = Mathf.Lerp(2.0f, 0.5f, aggressiveness) * (canFilter ? 0.5f : 1f);
            bool stuck = RuleSwitch.NearJunction && parked != null && !passing && !JunctionInTheWay(position, forward, true) &&
                (speed < 1f ? gap < 12f && waited > 3f : gap < 20f && waited > patience + 0.3f);   // (first the normal pass has its chance)
            if (!faced && !stuck)
                return;
            nextWaySearch = now + (speed < 1f ? 1f : 0.4f);
            if (faced ? !StandOff.FindWay(this, facing, parked, lateral, speed < 0.3f, way) : !FindWayPast(position, forward, parked, waited))
            {
                way.Clear();
                return;
            }
            (wayFrom, noWaySince, heldSince, passing) = (distance, -1f, -1f, false);
        }

        float driven = Forward(wayFrom, distance);
        int index = Mathf.FloorToInt(driven / StandOff.Fine);
        if (index >= way.Count - 1)
        {
            LeaveWay();   // past it
            return;
        }
        float within = driven / StandOff.Fine - index;
        lateralTarget = Mathf.Lerp(way[index], way[index + 1], within);
        float held = heldSince >= 0f ? now - heldSince : 0f;
        bool free = StandOff.StillFree(this, way, index, within * StandOff.Fine,
            speed > SqueezeSpeed + 0.3f ? Mathf.Max(12, Mathf.CeilToInt(4f * speed)) : 8, 0.15f);
        if (free && held < 1f)
        {
            noWaySince = -1f;
        }
        else
        {
            // Somebody has moved into it, or we stand too near something to go on: look for another way from here, give up after 3 s
            // (after 10 s if nobody stands facing us: somebody is only driving by, and the parked thing stays where it is).
            if (noWaySince < 0f)
                noWaySince = now;
            if (now >= nextWaySearch)
            {
                nextWaySearch = now + 0.5f;
                var detour = new List<float>();
                TrafficActor thing = leader != null && leader.IsParked ? leader : null;
                if ((facing != null || thing != null) && StandOff.FindWay(this, facing, thing, lateral, speed < 0.3f, detour))
                {
                    way.Clear();
                    way.AddRange(detour);
                    (wayFrom, noWaySince) = (distance, -1f);
                    if (held < 4f)
                        return;
                }
            }
            if (held >= 4f || now - noWaySince > (facing != null || !RuleSwitch.NearJunction ? 3f : 10f))
            {
                float since = blockedSince;
                if (held >= 4f)
                    nextWaySearch = now + 5f;   // (from here it would only find the same way again)
                LeaveWay();
                (facingSince, blockedSince) = (now, since);
            }
            if (way.Count == 0 || !free)
            {
                // Not sideways either: somebody may be coming up beside us.
                (desired, gap, lateralTarget) = (0.05f, Mathf.Min(gap, 0.5f), lateral);
                return;
            }
        }
        // People in front of us still count; what is parked or stands beside the way does not.
        if (leader == null || !leader.IsPerson)
            (gap, leader) = (float.PositiveInfinity, null);
        if (Mathf.Abs(lateral - lateralTarget) > 0.12f)
        {
            // Not beside the thing yet: edge out first, then drive; with room in front creep on meanwhile, otherwise stand still.
            // (It used to roll on at 0.1 m/s, for half a minute, into the very thing it wanted to get past.)
            desired = RuleSwitch.NearJunction && room > CreepRoom ? CreepSpeed : -1f;
            return;
        }
        // (Still faster than that: ease off, do not stamp on the brake.)
        desired = Mathf.Min(desired, Mathf.Max(StandOff.StillFree(this, way, index, within * StandOff.Fine, 16, 0.5f) ? RoomySpeed : SqueezeSpeed, 0.8f * speed));
    }

    /// <summary>
    /// A way past something parked that we can take now: nobody is coming along it, and we are back in line before the next
    /// junction. Within our own half of the road if the parked things leave room for that.
    /// </summary>
    private bool FindWayPast(Vector3 position, Vector3 forward, TrafficActor parked, float waited)
    {
        bool edge = speed < 0.3f;
        // Over the centre line only where the parked things alone leave no way within our own half: other traffic moves on again.
        if (!StandOff.FindWay(this, null, parked, lateral, edge, way) &&
            (StandOff.FindWay(this, null, parked, lateral, edge, way, StandOff.LittleOver, true) ||
             !StandOff.FindWay(this, null, parked, lateral, edge, way, StandOff.LaneOver)))
            return false;
        return !SomebodyComing(position, forward) && InLineAtTheJunction(waited);
    }

    /// <summary>Is there anything parked in front of us within `range` metres, whoever drives in between?</summary>
    private bool SomethingParkedAhead(Vector3 position, Vector3 forward, float range)
    {
        Vector3 rightHand = Vector3.Cross(Vector3.up, forward);
        foreach (TrafficActor other in TrafficWorld.Actors)
        {
            if (!other.IsParked || other.transform == null)
                continue;
            Vector3 to = other.Position - position, body = other.transform.forward;
            float ahead = Vector3.Dot(to, forward), cos = Mathf.Abs(Vector3.Dot(body, forward)), sin = Mathf.Abs(Vector3.Dot(body, rightHand));
            if (ahead > 0f && ahead - halfLength - cos * other.halfLength - sin * other.halfWidth < range &&
                Mathf.Abs(Vector3.Dot(to, rightHand)) < halfWidth + 0.35f + sin * other.halfLength + cos * other.halfWidth)
                return true;
        }
        return false;
    }

    /// <summary>How we are turned towards our path: metres to the right per metre forwards.</summary>
    internal float Lean => Mathf.Tan(leanYaw * Mathf.Deg2Rad);

    /// <summary>
    /// Shall we be back in our lane when we come to the next junction? If the thing stands too near it for that: after 8 s we go
    /// all the same if we keep to our own half there.
    /// </summary>
    private bool InLineAtTheJunction(float waited)
    {
        float toLine = float.PositiveInfinity;
        foreach (JunctionEntry entry in junctionEntries)
        {
            float ahead = Forward(distance, entry.entry);
            if (ahead >= 0f && (!loop || ahead < length * 0.5f))
                toLine = Mathf.Min(toLine, ahead - 1.5f - halfLength);
        }
        if (toLine > (way.Count - 1) * StandOff.Fine + 5f * Mathf.Abs(way[way.Count - 1]))
            return true;
        if (waited < 8f)
            return false;
        for (int k = Mathf.Max(0, Mathf.FloorToInt(toLine / StandOff.Fine)); k < way.Count; k++)
        {
            KerbsAt(k * StandOff.Fine, halfWidth, 0f, out _, out _, out float centre);
            if (way[k] > centre + StandOff.LittleOver + 0.05f)
                return false;
        }
        return true;
    }

    /// <summary>
    /// Rule "nearjunction": what stands just beyond the junction ahead is parked, waiting for it to drive on is no use. Is there a
    /// way past it? (Looked up once a second. Without it a bus waited at the line for good behind a parked scooter 7 m past the box.)
    /// </summary>
    private bool WayPastBeyond()
    {
        TrafficActor thing = CurrentLeader;   // (what this step has found in front of us)
        if (!RuleSwitch.NearJunction || !allowPassing || thing == null || !thing.IsParked)
            return false;
        if (SimClock.Now >= nextLookBeyond)
        {
            nextLookBeyond = SimClock.Now + 1f;
            if (StandOff.FindWay(this, null, thing, lateral, false, wayBeyond))
                wayBeyondUntil = SimClock.Now + 3f;
        }
        return SimClock.Now < wayBeyondUntil;
    }

    /// <summary>
    /// Rule "nearjunction": is the ambulance behind us really coming? If it is driving, or held up by us or by our car. If it
    /// stands behind something parked, or behind others who do, it is no use pulling over in front of that.
    /// </summary>
    private bool ReallyComing(TrafficActor siren)
    {
        if (siren.velocity.sqrMagnitude > 0.25f)
            return true;
        for (int i = 0; i < 8 && siren.owner is TrafficAgent held; i++)
        {
            siren = held.CurrentLeader;
            if (siren == actor)
                return true;
            if (siren == null || siren.IsParked)
                return false;
        }
        return true;
    }

    /// <summary>
    /// The way is over, or given up. Still out of our lane: the normal pass keeps us there and takes us back when there is room.
    /// TakeStep has its say until we are clear of everything (ClampLateral does not look before it pushes us back into line).
    /// </summary>
    private void LeaveWay()
    {
        way.Clear();
        (heldSince, guardedUntil) = (-1f, SimClock.Now + 60f);
        int at = IndexAt(distance);
        passing = passingParked = lateral > RoomRight(at) + 0.05f || lateral < -RoomLeft(at) - 0.05f;
        (passOffset, lateralTarget, blockedSince) = (lateral, lateral, -1f);
    }

    /// <summary>
    /// The last word while we squeeze past something. Tests the body where it really is, turned as it really is, not where the
    /// way wants it: a step that brings it too near anything is not taken, only the part of it that does no harm: just
    /// forwards, just sideways, or none of the two, and each of them if need be without `turn`ing the body (it turns about
    /// its middle, so its tail swings out). False: not even that, we stay exactly as we are.
    /// </summary>
    private bool TakeStep(float previousLateral, bool backwards, ref float travelled, ref bool turn)
    {
        StandOff.CollectNear(this);
        StandOff.Thing body = BodyAfter(0f, previousLateral, leanYaw);
        int index = IndexAt(distance);
        if (way.Count == 0 && lateral <= RoomRight(index) + 0.05f && lateral >= -RoomLeft(index) - 0.05f && StandOff.Nearest(body) > 0.5f)
        {
            if (Mathf.Abs(lateral) < 0.3f || !RuleSwitch.NearJunction)
                guardedUntil = -1f;   // clear of everything and back in line
            return true;
        }
        float sideways = lateral, forwards = travelled, maxYaw = kind == ActorKind.TwoWheeler ? 25f : 12f;
        bool harmless = false;
        for (int attempt = 0; attempt < 7 && !harmless; attempt++)
        {
            lateral = attempt / 2 % 2 == 0 ? sideways : previousLateral;
            travelled = attempt < 4 ? forwards : 0f;
            turn = attempt % 2 == 0;
            // The same sums as in Place().
            float delta = backwards ? previousLateral - lateral : lateral - previousLateral, along = Mathf.Abs(travelled);
            float yaw = along > 0.001f ? Mathf.Atan2(delta, along) * Mathf.Rad2Deg : Mathf.Abs(delta) > 0.00001f ? Mathf.Sign(delta) * maxYaw * 0.7f : 0f;
            yaw = turn ? Mathf.MoveTowards(leanYaw, Mathf.Clamp(yaw, -maxYaw, maxYaw), 40f * Time.deltaTime) : leanYaw;
            harmless = !StandOff.ComesTooNear(body, BodyAfter(travelled, lateral, yaw));
        }
        if (!harmless)
            (lateral, travelled) = (previousLateral, 0f);
        if (travelled == 0f && forwards > 0f)
            speed = 0f;
        // Do we get on? (Less than 0.2 m/s forwards and 0.07 m/s sideways is only the start of a step that is not taken next time.)
        bool wanted = forwards != 0f || Mathf.Abs(sideways - previousLateral) > 0.00001f;
        bool moves = Mathf.Abs(travelled) > 0.004f || Mathf.Abs(lateral - previousLateral) > 0.0015f;
        heldSince = moves || !wanted ? -1f : heldSince < 0f ? SimClock.Now : heldSince;
        return harmless;
    }

    /// <summary>Our body `travelled` metres on, `across` metres to the right of our path and turned by `yaw` degrees: where Place() puts it.</summary>
    private StandOff.Thing BodyAfter(float travelled, float across, float yaw)
    {
        Vector3 tangent = TangentAt(distance + travelled), at = Sample(distance + travelled) + Vector3.Cross(Vector3.up, tangent) * across;
        Vector3 heading = Quaternion.LookRotation(tangent, Vector3.up) * Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
        return new StandOff.Thing { x = at.x, z = at.z, forwardX = heading.x, forwardZ = heading.z, halfLength = halfLength, halfWidth = halfWidth };
    }

    /// <summary>
    /// Would we get in the way of somebody on the strip we want to take: coming up from behind or, where it leads over the
    /// centre line, facing us within 45 m, also if it stands just now? (Whoever has stood for 3 s is a matter for "standoff".)
    /// On a wide road, where the oncoming lane is not ours to share, also whoever could get here before we are through.
    /// </summary>
    private bool SomebodyComing(Vector3 position, Vector3 forward)
    {
        float left = lateral, right = lateral;
        foreach (float at in way)
            (left, right) = (Mathf.Min(left, at), Mathf.Max(right, at));
        Vector3 rightHand = Vector3.Cross(Vector3.up, forward);
        KerbsAt(0f, halfWidth, 0f, out _, out _, out float centre);
        bool overCentre = right > (float.IsInfinity(centre) ? RoomRight(IndexAt(distance)) : centre) + 0.1f;
        float metres = (way.Count - 1) * StandOff.Fine;
        float seconds = float.IsInfinity(centre) ? 0f : metres / SqueezeSpeed + (way.Count > 0 ? Mathf.Abs(way[0] - lateral) / 0.12f : 0f);
        foreach (TrafficActor other in TrafficWorld.Actors)
        {
            if (other == actor || other.transform == null || !other.IsVehicle || other.IsParked)
                continue;
            Vector3 to = other.Position - position;
            float ahead = Vector3.Dot(to, forward), across = Vector3.Dot(to, rightHand) + lateral, speedAlong = Vector3.Dot(other.velocity, forward);
            // (Who faces us on a wide road keeps to its lane: 0.2 m beside it will do.)
            float reach = halfWidth + other.halfWidth + (ahead > 0f && !float.IsInfinity(centre) ? 0.2f : 0.3f), length = halfLength + other.halfLength;
            if (across < left - reach || across > right + reach || (across > lateral - reach && across < lateral + reach && ahead < 0f))
                continue;   // (behind us in our own lane it follows us anyway)
            if (ahead <= 0f ? speedAlong > 0.5f && -ahead - length < 4f + 2f * speedAlong
                : overCentre && Vector3.Dot(other.transform.forward, forward) < -0.5f &&
                    ahead - length < Mathf.Max(45f + 2.5f * Mathf.Max(0f, -speedAlong), metres + seconds * Mathf.Max(0f, -speedAlong)))
                return true;
        }
        return false;
    }

    /// <summary>
    /// The gap to `leader` that the car-following is to keep to: we stop well short of something parked if we cannot pass it at
    /// once. (On a wide road, rule "nearjunction", only where our tail is not left standing in a junction.)
    /// </summary>
    private float RoomToPullOut(float gap, TrafficActor leader)
    {
        if (leader == null || !leader.IsParked || passing || way.Count > 0 || !allowPassing)
            return gap;
        if (passRight[IndexAt(distance)] > 0f)
            return RuleSwitch.StandOff && behaviour == Behaviour.Normal ? Mathf.Max(0.1f, gap - PullOutRoom) : gap;
        if (!RuleSwitch.NearJunction || (behaviour != Behaviour.Normal && behaviour != Behaviour.Emergency) ||
            InOrNearJunction(Sample(distance + gap - PullOutRoomWide - 2.5f - halfLength), 0.5f))
            return gap;
        return Mathf.Max(0.1f, gap - PullOutRoomWide);
    }

    /// <summary>The nearest vehicle within 45 m that stands on our part of the road facing us, or stands beside us and is not past yet.</summary>
    private TrafficActor StandingFacingUs(Vector3 position, Vector3 forward)
    {
        TrafficActor nearest = null;
        float nearestAhead = 45f;
        int index = IndexAt(distance);
        bool inJunction = InOrNearJunction(position, 0f);
        float left = inJunction ? -6f : -roomLeft[index] - 0.5f, right = inJunction ? 6f : roomRight[index] + passRight[index] + 0.5f;
        Vector3 rightHand = Vector3.Cross(Vector3.up, forward);
        foreach (TrafficActor other in TrafficWorld.Actors)
        {
            if (other == actor || other.transform == null || !other.IsVehicle || other.IsParked || other.velocity.sqrMagnitude > 0.1f)
                continue;
            Vector3 to = other.Position - position;
            float ahead = Vector3.Dot(to, forward), across = Vector3.Dot(to, rightHand) + lateral;
            if (ahead >= nearestAhead || ahead < 1.5f - halfLength - other.halfLength || across < left || across > right ||
                Vector3.Dot(other.transform.forward, forward) > -0.5f)
                continue;
            (nearest, nearestAhead) = (other, ahead);
        }
        return nearest;
    }

    /// <summary>Is `leader` a vehicle standing in front of us in the same queue?</summary>
    private static bool Queued(TrafficActor leader, float gap, Vector3 forward) =>
        leader != null && leader.IsVehicle && !leader.IsParked && gap < 6f && Vector3.Dot(leader.transform.forward, forward) > 0.5f;

    /// <summary>
    /// Nose to nose and no way past: back out if it is on us (StandOff.MustBackOut), tuck in at our kerb and let the other one
    /// by, for at most 25 s; whoever queues behind backs out with us. Returns the reversing speed (0: not reversing).
    /// </summary>
    private float BackOut(Vector3 position, Vector3 forward, TrafficActor leader, float gap, float dt)
    {
        float now = SimClock.Now;
        if (now < giveWayUntil)
        {
            if (backingFor == null || backingFor.transform == null || GoneBy(backingFor, position, forward))
            {
                giveWayUntil = -1f;
                backingFor = null;
                return 0f;
            }
            speed = 0f;
            if (backedOff >= backOutMetres)
                return 0f;
            TrafficWorld.FindLeader(position, -forward, 0f, halfWidth + 0.2f, 6f, halfLength, this, out float rearGap, out _);
            if (rearGap < 1f)
                return 0f;
            backedOff += 1.5f * dt;
            return 1.5f;
        }
        backingFor = null;
        if (leader != null && leader.owner is TrafficAgent ahead && ahead.GivingWay && ahead.backingFor != null && gap < 8f &&
            ahead.backingFor != actor && Vector3.Dot(leader.Forward, forward) > 0.5f)   // (not the one it backs out for)
        {
            StartBackingOut(ahead.backingFor, ahead.backOutMetres - ahead.backedOff + 1f);
            return 0f;
        }
        bool noseToNose = speed < 0.3f && facing != null && way.Count == 0 && behaviour == Behaviour.Normal && !wasHeldAtJunction &&
            !Queued(leader, gap, forward) && Vector3.Distance(facing.Position, position) - halfLength - facing.halfLength < 12f;
        bothSince = !noseToNose ? -1f : bothSince < 0f ? now : bothSince;
        if (bothSince >= 0f && StandOff.MustBackOut(actor, facing, now - bothSince, out float metres))
            StartBackingOut(facing, metres);
        return 0f;
    }

    private void StartBackingOut(TrafficActor other, float metres)
    {
        if (way.Count > 0)
            LeaveWay();
        (backingFor, backOutMetres, backedOff, bothSince) = (other, metres, 0f, -1f);
        giveWayUntil = SimClock.Now + 25f;
        passing = false;
        speed = 0f;
    }

    private bool GoneBy(TrafficActor other, Vector3 position, Vector3 forward)
    {
        Vector3 to = other.Position - position;
        return Vector3.Dot(to, forward) < 1f - halfLength - other.halfLength || to.magnitude > 50f || Vector3.Dot(other.transform.forward, forward) > -0.3f;
    }

    // ---- What StandOff needs to know about our lane path (metres ahead of us, negative: behind; metres to its right) ----

    internal int DirectionOf(TrafficActor other)
    {
        Project(other.Position, out float ahead, out _);
        return Vector3.Dot(other.transform.forward, TangentAt(distance + ahead)) >= 0f ? 1 : -1;
    }

    internal void Project(Vector3 point, out float ahead, out float across)
    {
        ahead = 0f;
        float nearest = float.PositiveInfinity;
        for (float at = -48f; at <= 48f; at += 2f)
        {
            Vector3 to = Sample(distance + at) - point;
            to.y = 0f;
            if (to.sqrMagnitude < nearest)
                (nearest, ahead) = (to.sqrMagnitude, at);
        }
        Vector3 tangent = TangentAt(distance + ahead), offset = point - Sample(distance + ahead);
        ahead += Vector3.Dot(offset, tangent);
        across = Vector3.Dot(offset, Vector3.Cross(Vector3.up, tangent));
    }

    /// <summary>The body of a vehicle that drives along our path in `direction`, `across` metres to its right, moving `slope` metres to that side per metre.</summary>
    internal StandOff.Thing BodyAt(float ahead, float across, float slope, int direction, float bodyHalfLength, float bodyHalfWidth)
    {
        Vector3 at = Sample(distance + ahead), tangent = TangentAt(distance + ahead), right = Vector3.Cross(Vector3.up, tangent);
        Vector3 heading = (tangent * direction + right * slope).normalized;
        return new StandOff.Thing
        {
            x = at.x + right.x * across, z = at.z + right.z * across, forwardX = heading.x, forwardZ = heading.z,
            halfLength = bodyHalfLength, halfWidth = bodyHalfWidth,
        };
    }

    /// <summary>
    /// How far a vehicle may be from our path to either side there: up to the kerb on the left, and on the right as far as a
    /// pass may go (on a wide road `over` metres over the centre line, at most to the other kerb). `centre`: the limit of our own
    /// half on a wide road (none on a narrow one, where everybody passes over the middle).
    /// </summary>
    internal void KerbsAt(float ahead, float vehicleHalfWidth, float over, out float left, out float right, out float centre)
    {
        int i = StreetAt(IndexAt(distance + ahead));
        float half = roomLeft[i] + roomRight[i], beyond = passRight[i] > 0f ? passRight[i] : Mathf.Min(over, half);
        left = Mathf.Min(0f, vehicleHalfWidth + 0.2f - roomLeft[i]);
        right = Mathf.Max(0f, roomRight[i] + beyond - vehicleHalfWidth - 0.2f);
        centre = passRight[i] > 0f ? float.PositiveInfinity : Mathf.Max(0f, roomRight[i] - vehicleHalfWidth - 0.2f);
    }

    // For every point of our path the point whose widths count there (worked out once).
    [KeptBetweenDrives] private int[] streetAt;

    /// <summary>
    /// The town notes 2.5 m to either side for every point in a junction box. But where our path already runs along the street it
    /// goes into, or still along the one it comes from, the asphalt is as wide as that street: whoever had to stop behind a
    /// breakdown just after the box could never pull out.
    /// </summary>
    private int StreetAt(int index)
    {
        if (streetAt == null)
        {
            int n = path.Length;
            streetAt = new int[n];
            for (int i = 0; i < n; i++)
            {
                streetAt[i] = i;
                if (!InOrNearJunction(path[i], 0f))
                    continue;
                for (int way = 1; way >= -1 && streetAt[i] == i; way -= 2)
                {
                    int out_ = i;
                    for (int k = 1; k < 20 && InOrNearJunction(path[out_], 0f); k++)
                        out_ = loop ? (i + way * k + n) % n : Mathf.Clamp(i + way * k, 0, n - 1);
                    Vector3 across = path[out_] - path[i];
                    Vector3 street = TangentAt(cumulative[out_] + (way > 0 ? 1f : -2.5f));
                    if (!InOrNearJunction(path[out_], 0f) && Vector3.Angle(TangentAt(cumulative[i]), street) < 8f &&
                        Mathf.Abs(Vector3.Dot(across, Vector3.Cross(Vector3.up, street))) < 0.3f)
                        streetAt[i] = out_;
                }
            }
        }
        return streetAt[index];
    }

    internal void OwnLane(float ahead, out float left, out float right)
    {
        int i = IndexAt(distance + ahead);
        (left, right) = (-RoomLeft(i), RoomRight(i));
    }

    internal bool InJunction(float ahead) => InOrNearJunction(Sample(distance + ahead), 0.5f);
}
