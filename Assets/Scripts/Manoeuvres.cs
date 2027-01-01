using System.Collections.Generic;
using Barmetler.RoadSystem;
using UnityEngine;

/// <summary>
/// The slow manoeuvres of our car (driver rules of RuleSwitch). Every step: what its real outline meets on the way it is
/// steering ("outline") and what holds it up. When something does that does not move: a way round it ("wayround"); when it
/// faces away from its route: a way to turn round ("turnround"). Then it drives that way slowly, and uses the oncoming lane
/// only if it is out of it again before anybody could get there ("entry") or if it is its turn ("taketurns"). Nose to nose
/// with somebody it backs out if that is on us ("backout"). The autopilot has all this from CarsController; the policy hands the car over for it ("handover").
/// </summary>
public sealed class Manoeuvres
{
    private const float Range = 15f;                // m the exact check looks ahead: from 22 km/h the car stops in 6 to 7
    private const float HoldRange = 8f;             // m: what is farther off is not what the car stands behind (it stops 6 m behind parked things)
    private const float Margin = 0.15f;             // m kept to things and vehicles on a way round
    private const float TightMargin = 0.08f;        // the same when there was no way with that much
    private const int MostOpened = 8000;            // states of one search: 4 ms on average, under 40 at worst
    private const float AwayAngle = 60f;            // degrees off the route from which the car counts as facing away
    private const float TurnSpeed = 8f / 3.6f, NearPeople = 6f / 3.6f;
    private const float OverLine = 0.2f;            // m over the centre line that are not yet "using the oncoming lane"
    private const float StreetKph = 40f, OverLimit = 1.25f;   // what oncoming traffic may reach if its way is free; in a speed zone a quarter over its limit
    private const float RoomToPass = 2.6f;          // m beside our outline in which whoever comes drives by without squeezing
    private const float OurTurn = 5f;               // s of waiting for oncoming traffic after which it is our turn; or when one vehicle has gone by
    private const float ComingMargin = 0.25f;       // m kept to whoever comes on all the same while we are on our way round
    private const float WaitingLapses = 10f;        // s without anybody keeping us waiting: the next time the count begins afresh
    private const float MakesWayFor = 12f, MakesWayAgain = 10f;     // s at most for one ambulance; then drive on so long before trying again
    private const float MakeWayRoom = 18f;          // m of our way over to the side that have to be free
    // Whoever stands longer is not waiting for the junction: a cycle of the lights takes 38 s, and without lights nine out of
    // ten first vehicles of a queue wait less than 20 s.
    private const float WaitAtLights = 40f, WaitWithoutLights = 20f;

    /// <summary>What keeps the car from driving on.</summary>
    private enum Held { Nothing, MustWait, Thing, Vehicle, OnFoot, NoReason }

    private readonly CarsController car;
    private readonly WayRound search = new WayRound();
    private readonly Street street = new Street();
    private FoundWay way = new FoundWay(), spare = new FoundWay();

    // Filled anew every step.
    private readonly LaneLine lane = new LaneLine(), down = new LaneLine();
    private readonly Neighbour[] around = new Neighbour[256];
    private readonly TrafficActor[] actors = new TrafficActor[256];
    private int near, count;                        // the first `near` are within 48 m; then vehicles up to 180 m away
    private RoadRoute route;
    private Footprint us;
    private float along, side, offRoute, solidAhead;
    private int progress, nearest;
    private float free;                             // m our outline gets on the way we are steering (at most Range)
    private float overCentre, roadHalf;             // how far our outline reaches over the centre line of the road, and half its width
    private readonly List<(float from, float to, float edge)> farSide = new List<(float, float, float)>();   // what stands beyond the centre line, and how far from it
    private int hit;                                // whom it meets there, -1 = nobody
    /// <summary>
    /// Rule "outline": a vehicle that creeps past something with next to no room to spare (a driver sees that) comes close by
    /// us, beside us or within 6 m in front of it; or one that comes towards us moves past our side with less than 0.15 m.
    /// Then we stand still until it is by, or stands itself.
    /// </summary>
    public TrafficActor SqueezesPast { get; private set; }

    /// <summary>All that is remembered from one step to the next, in one piece, so that a new drive can forget it all at once.</summary>
    private struct Memory
    {
        public float creptFrom, creptSince;         // where the car was when it had last gained 1.5 m
        public Held held;
        public float blockedSince, awaySince;
        public bool driving, turning;               // on a way; it is one for turning round
        public int at;                              // the last point of the way that is behind us
        public float foundAt, nextSearch;
        public bool tight;                          // the next search accepts TightMargin
        public float heldSince;                     // somebody is in the way since
        public float entrySince;                    // waiting to use the oncoming lane since
        public bool granted;
        public TrafficActor comer;                  // whom we wait for
        public float refusedAt;                     // last time somebody coming kept us waiting
        public bool oneGone, ourTurn;               // one vehicle has gone by since we began to wait; we go because it is our turn
        public int tries;                           // searches since the car last got on
        public float triesAlong, triesAngle;
        public TrafficActor facing, letting;        // who stands nose to nose with us; whom we back out for
        public float facedSince, nextBackOut, backTo, tuckedSince;
        public TrafficActor wayFor;                 // the ambulance we make way for
        public float wayTo, wayUntil, nextWay;      // where to (m to the right of our lane line), until when at most, not again before
    }

    private Memory m;
    private readonly Dictionary<TrafficActor, (Vector3 place, float since)> stoodAt = new Dictionary<TrafficActor, (Vector3, float)>();
    private readonly Dictionary<TrafficActor, (float heading, float at, float rate)> headings = new Dictionary<TrafficActor, (float, float, float)>();

    public Manoeuvres(CarsController car)
    {
        this.car = car;
        Forget();
        if (RoadNetwork.System == null || RoadNetwork.System.Roads == null)
            return;
        foreach (Road road in RoadNetwork.System.Roads)
            AddRoad(road);
        Debug.Log($"Manoeuvres: the asphalt is {street.Count} straight pieces of road");
    }

    /// <summary>A new drive or a new route: nothing of the last one is kept.</summary>
    public void Forget()
    {
        m = new Memory { blockedSince = -1f, awaySince = -1f, heldSince = -1f, entrySince = -1f, tuckedSince = -1f, creptSince = SimClock.Now };
        stoodAt.Clear();
        headings.Clear();
        lane.Clear();
        near = count = 0;
        free = Range;
        hit = -1;
        SqueezesPast = null;
        BesideInBend = false;
    }

    /// <summary>The asphalt of one road, from junction centre to junction centre and across the junction squares at its ends.</summary>
    private void AddRoad(Road road)
    {
        Bezier.OrientedPoint[] points = road != null ? road.GetEvenlySpacedPoints(10f) : null;
        if (points == null || points.Length < 2)
            return;
        float half = RoadNetwork.HalfWidthOf(road);
        var line = new List<Vector3>();
        Vector3 At(int i) => points[i].ToWorldSpace(road.transform).position;
        Intersection from = road.start != null ? road.start.Intersection : null, to = road.end != null ? road.end.Intersection : null;
        if (from != null)
            line.Add(from.transform.position + Flat(from.transform.position - At(0)) * half);
        for (int i = 0; i < points.Length; i++)
            line.Add(At(i));
        if (to != null)
            line.Add(to.transform.position + Flat(to.transform.position - At(points.Length - 1)) * half);
        // One strip as long as the road runs straight.
        for (int start = 0; start < line.Count - 1;)
        {
            int end = start + 1;
            while (end + 1 < line.Count && Straight(line, start, end + 1))
                end++;
            street.Add(line[start].x, line[start].z, line[end].x, line[end].z, half, 0f);
            start = end;
        }
        WayRound.Prepare(CentreSide, half);
    }

    private static Vector3 Flat(Vector3 v)
    {
        v.y = 0f;
        return v.normalized;
    }

    private static bool Straight(List<Vector3> line, int from, int to)
    {
        Vector3 along = Flat(line[to] - line[from]);
        for (int i = from + 1; i < to; i++)
        {
            Vector3 off = line[i] - line[from];
            if (Mathf.Abs(off.x * along.z - off.z * along.x) > 0.1f)
                return false;
        }
        return true;
    }

    /// <summary>How far the centre line of the road is to the right of our lane line.</summary>
    private float CentreSide => (car.keepLeft ? 1f : -1f) * RoadNetwork.RoadHalfWidth * car.laneCentreFraction;

    // =========================================================
    // WHAT IS THERE
    // =========================================================

    /// <summary>
    /// Every step, before anything is decided. `solid`: metres from our front to something solid straight ahead that is no
    /// road user (a wall).
    /// </summary>
    public void Look(float solid)
    {
        float now = SimClock.Now, speed = car.CurrentSpeed / 3.6f;
        solidAhead = Mathf.Max(0f, solid);
        if (route != car.Route && m.driving)
            End(now);                               // planned anew: metres along the old route mean nothing any more
        route = car.Route;
        lane.Clear();
        free = Range;
        hit = -1;
        offRoute = 0f;
        SqueezesPast = null;
        BesideInBend = false;
        near = count = 0;
        Vector3 position = car.transform.position, forward = Flat(car.transform.forward);
        us = new Footprint { x = position.x, z = position.z, dirX = forward.x, dirZ = forward.z, halfLength = OutlineCheck.HalfLength, halfWidth = OutlineCheck.HalfWidth };
        if (route == null)
        {
            m.blockedSince = -1f;
            return;
        }
        progress = route.CopyTo(lane, position, 12);
        lane.Locate(us, out along, out side, out _, out _, out nearest);
        offRoute = Mathf.Acos(Mathf.Clamp(lane.Facing(nearest, us.dirX, us.dirZ), -1f, 1f)) * Mathf.Rad2Deg;
        Collect(position, now);
        BesideInBend = DrivesBesideUs(Bend());
        lane.Locate(us, out _, out _, out _, out float reach, out _);
        overCentre = side * Mathf.Sign(CentreSide) + reach - Mathf.Abs(CentreSide);
        if (car.InForce(RuleSwitch.SafeEntry) && car.CurrentSpeed < 12f)
            NoteFarSide();
        if (overCentre > OverLine || SimClock.Now - m.refusedAt > WaitingLapses)
        {
            m.comer = null;                         // after our turn the waiting begins afresh
            m.oneGone = false;
        }
        else if (m.comer != null && GoneBy(m.comer, false))
        {
            m.comer = null;
            m.oneGone = true;
        }
        for (int k = 0; k < near; k++)
            if (around[k].stoodSeconds < 3f && actors[k].owner is TrafficAgent { SqueezingPast: true } && Comes(around[k].box, 6f, 0.4f) && !Follows(around[k].box) ||
                around[k].vehicle && Moves(k) && SpeedOurWay(k) < 0f && Footprint.Gap(us, around[k].box) < 0.15f)
                SqueezesPast = actors[k];
        if (!m.driving)
            free = OutlineCheck.FreeDistance(us, speed, lane, progress, car.EgoLateralOffset, car.EgoLateralTarget, CarsController.SidewaysSpeed,
                car.IsPassing, around, near, Range, out hit);

        // Held up: standing, or less than 1.5 m gained in 8 s.
        if (Mathf.Abs(along - m.creptFrom) > 1.5f)
        {
            m.creptFrom = along;
            m.creptSince = now;
        }
        m.held = !m.driving && (car.CurrentSpeed < 1f || now - m.creptSince > 8f) ? WhatHoldsUs() : Held.Nothing;
        if (m.held == Held.Nothing || m.held == Held.MustWait)
            m.blockedSince = -1f;
        else if (m.blockedSince < 0f)
            m.blockedSince = now;
        if (car.InForce(RuleSwitch.BackOut))
        {
            int opposite = NoseToNose();
            if (opposite < 0 || actors[opposite] != m.facing)
                (m.facing, m.facedSince) = (opposite < 0 ? null : actors[opposite], now);
        }
    }

    private void Collect(Vector3 position, float now)
    {
        foreach (TrafficActor actor in TrafficWorld.Actors)
        {
            if (actor.transform == null || actor.owner == (object)car || count == around.Length)
                continue;
            Vector3 at = actor.transform.position;
            float dx = at.x - position.x, dz = at.z - position.z, square = dx * dx + dz * dz;
            bool parked = actor.IsParked, vehicle = actor.IsVehicle && !parked, close = square < 48f * 48f;
            if (!close && !(vehicle && square < 180f * 180f))
                continue;
            Vector3 facing = Flat(actor.transform.forward), velocity = Vector3.zero;
            float stood = 999f;
            if (!parked)
            {
                // Vehicles stand below 0.3 m/s (whoever creeps like that goes on like one that stands); people who walk on the spot do too.
                if (!stoodAt.TryGetValue(actor, out (Vector3 place, float since) noted) ||
                    (vehicle ? actor.velocity : at - noted.place).sqrMagnitude > 0.09f)
                    stoodAt[actor] = noted = (at, now);
                stood = now - noted.since;
                if (stood < 2f)
                    velocity = actor.velocity;
                else if (actor.owner is TrafficAgent { GivingWay: true })
                    stood = Mathf.Max(stood, 5f);   // it has backed out and tucked in for somebody: no oncoming traffic
            }
            var seen = new Neighbour
            {
                box = new Footprint { x = at.x, z = at.z, dirX = facing.x, dirZ = facing.z, halfLength = actor.halfLength, halfWidth = actor.halfWidth },
                velocityX = velocity.x, velocityZ = velocity.z, onFoot = actor.IsPerson, vehicle = vehicle, stoodSeconds = stood,
                atSignal = vehicle && stood > 1f && FacesSignal(at, facing),
            };
            if (vehicle && square < 12f * 12f && car.InForce(RuleSwitch.Outline))
            {
                seen.turn = TurnRate(actor, Mathf.Atan2(facing.x, facing.z), now);
                seen.beside = velocity.x * us.dirX + velocity.z * us.dirZ > 0.3f && Mathf.Abs(Ahead(seen.box)) < us.halfLength + actor.halfLength &&
                    Mathf.Abs(ToTheRight(seen.box)) > us.halfWidth + actor.halfWidth - 0.3f;
            }
            int place = count++;
            if (close)
            {
                around[place] = around[near];       // the near ones come first
                actors[place] = actors[near];
                place = near++;
            }
            around[place] = seen;
            actors[place] = actor;
        }
    }

    /// <summary>A junction with working lights begins within 40 m in front of somebody.</summary>
    private static bool FacesSignal(Vector3 at, Vector3 facing)
    {
        foreach (JunctionControl junction in TrafficWorld.Junctions)
        {
            if (junction.EffectiveMode != JunctionControl.Mode.Signal)
                continue;
            Vector3 to = junction.Centre - at;
            float ahead = to.x * facing.x + to.z * facing.z;
            if (ahead > 0f && ahead < junction.halfSize + 40f && Mathf.Abs(to.x * facing.z - to.z * facing.x) < junction.halfSize)
                return true;
        }
        return false;
    }

    /// <summary>
    /// How fast a vehicle near us turns in a junction (radians a second, over about a tenth of a second); 0 when it is next to
    /// nothing, and elsewhere: there a body only leans into a shift to the side for a moment.
    /// </summary>
    private float TurnRate(TrafficActor actor, float heading, float now)
    {
        float rate = 0f;
        if (headings.TryGetValue(actor, out (float heading, float at, float rate) last) && now > last.at && now - last.at < 0.1f)
            rate = Mathf.Lerp(last.rate, Mathf.DeltaAngle(last.heading * Mathf.Rad2Deg, heading * Mathf.Rad2Deg) * Mathf.Deg2Rad / (now - last.at), 0.2f);
        headings[actor] = (heading, now, rate);
        return Mathf.Abs(rate) < 0.15f || !InJunction(actor.Position, 3f) ? 0f : Mathf.Clamp(rate, -1.5f, 1.5f);
    }

    private static bool InJunction(Vector3 place, float margin)
    {
        foreach (JunctionControl junction in TrafficWorld.Junctions)
            if (junction.Contains(place, margin))
                return true;
        return false;
    }

    /// <summary>To which side our own way bends by more than 30 degrees within the next 12 m: +1 right, -1 left, 0 = to none.</summary>
    private float Bend()
    {
        if (lane.count < 3 || lane.turnAhead[nearest] < 30f)
            return 0f;
        int last = nearest;
        while (last + 1 < lane.count && lane.along[last + 1] <= lane.along[nearest] + 12f)
            last++;
        return Mathf.Sign(lane.dirX[last] * lane.dirZ[nearest] - lane.dirZ[last] * lane.dirX[nearest]);
    }

    /// <summary>Does a vehicle drive our way beside us, level with us, on this side (+1 right, -1 left)?</summary>
    private bool DrivesBesideUs(float way)
    {
        for (int k = 0; k < near && way != 0f; k++)
        {
            float right = ToTheRight(around[k].box) * way;
            if (around[k].beside && right > 0f && right < 6f)
                return true;
        }
        return false;
    }

    /// <summary>How far (metres) its middle is ahead of ours, and to the right of it.</summary>
    private float Ahead(in Footprint box) => (box.x - us.x) * us.dirX + (box.z - us.z) * us.dirZ;
    private float ToTheRight(in Footprint box) => (box.x - us.x) * us.dirZ - (box.z - us.z) * us.dirX;

    private bool Moves(int k) => around[k].velocityX * around[k].velocityX + around[k].velocityZ * around[k].velocityZ > 0.09f;

    // =========================================================
    // RULE "outline"
    // =========================================================

    /// <summary>Somebody drives beside us on the side to which our own way bends just ahead: he may turn there too, with his tail out to us.</summary>
    public bool BesideInBend { get; private set; }

    /// <summary>Metres our outline gets on the way the car is steering, at most 15.</summary>
    public float Free => lane.count < 3 ? 0f : free;

    /// <summary>
    /// Where the corridor check, or the exact one, says that somebody is close (4 m; 15 m for parked things, which cannot
    /// surprise us), what our outline really meets on the way it is steering takes the place of the corridor's answer.
    /// </summary>
    public void Correct(ref float gap, ref TrafficActor leader, ref float leaderSpeed)
    {
        if (lane.count < 3 || m.driving || (gap >= (leader != null && leader.IsParked ? Range : 4f) && (hit < 0 || free >= 4f)))
            return;
        leader = hit >= 0 ? actors[hit] : null;
        gap = hit >= 0 ? free : float.PositiveInfinity;
        leaderSpeed = hit >= 0 ? LeaderSpeed(hit) : 0f;
        if (solidAhead < gap)
        {
            gap = solidAhead;
            leaderSpeed = 0f;
        }
    }

    /// <summary>Does our outline have so much room on both sides for so many metres when we drive them at this speed (m/s)?</summary>
    public bool RoomAt(float speed, float metres, float room) => lane.count >= 3 && OutlineCheck.FreeDistance(us, Mathf.Max(speed, car.CurrentSpeed / 3.6f),
        lane, progress, car.EgoLateralOffset, car.EgoLateralTarget, CarsController.SidewaysSpeed, car.IsPassing, around, near, metres, out _, 0f, room) >= metres;

    private float SpeedOurWay(int k) => around[k].velocityX * us.dirX + around[k].velocityZ * us.dirZ;

    /// <summary>How fast somebody in our way gets on; 0 for one that turns while it is still beside us: we let it go first.</summary>
    private float LeaderSpeed(int k) => around[k].turn != 0f && Ahead(around[k].box) - around[k].box.halfLength < us.halfLength ? 0f : Mathf.Max(0f, SpeedOurWay(k));

    /// <summary>Can we back up a metre on this wheel angle (degrees) without touching anybody beside or behind us?</summary>
    public bool FreeToBack(float steering) => OutlineCheck.FreeToBack(us, Mathf.Tan(steering * Mathf.Deg2Rad), 1f, 0.25f, around, near);

    /// <summary>Braking (m/s2) it takes to stop half a metre before our outline meets somebody; 0 when it meets nobody.</summary>
    public float BrakingNeeded(float speed)
    {
        float theirs = hit >= 0 ? LeaderSpeed(hit) : speed;
        return speed <= theirs ? 0f : (speed * speed - theirs * theirs) / (2f * Mathf.Max(0.1f, free - 0.5f));
    }

    /// <summary>
    /// Out of our lane, with the way back into it blocked by somebody beside us while the way straight on is free: true, stay
    /// out until we are past.
    /// </summary>
    public bool StayOut(float actual, float target)
    {
        if (lane.count < 3 || Mathf.Abs(actual) < 0.5f || (target * actual > 0f && Mathf.Abs(target) > Mathf.Abs(actual) - 0.3f))
            return false;
        float speed = car.CurrentSpeed / 3.6f;
        float back = OutlineCheck.FreeDistance(us, speed, lane, progress, car.EgoLateralOffset, target, CarsController.SidewaysSpeed, false, around, near, HoldRange, out int beside);
        return beside >= 0 && !Moves(beside) &&
            OutlineCheck.FreeDistance(us, speed, lane, progress, actual, actual, CarsController.SidewaysSpeed, false, around, near, HoldRange, out _) > back + 2f;
    }

    // =========================================================
    // WHAT HOLDS US
    // =========================================================

    /// <summary>Held up long enough by something that does not move: 1 s; 8 s when nothing explains it.</summary>
    public bool Blocked => m.blockedSince >= 0f && SimClock.Now - m.blockedSince > (m.held == Held.NoReason ? 8f : 1f);
    public bool ForNoReason => m.held == Held.NoReason;
    public bool FacingAway => lane.count >= 3 && offRoute > AwayAngle && car.CurrentSpeed < 3f * 3.6f;
    /// <summary>A manoeuvre is under way.</summary>
    public bool Driving => m.driving;

    /// <summary>Judged by what a driver can see: our own stop line, who is on our way within 8 m, whether and how long they have stood.</summary>
    private Held WhatHoldsUs()
    {
        if (car.AwarenessJunctionGap <= Mathf.Min(free, HoldRange))
            return Held.MustWait;                   // a red light, or the junction is taken
        if (hit < 0 || free > HoldRange)
            return solidAhead < 4f ? Held.Thing : Held.NoReason;
        if (actors[hit].IsParked)
            return Held.Thing;
        if (around[hit].onFoot)
            return around[hit].stoodSeconds > 6f ? Held.OnFoot : Held.MustWait;
        return around[hit].stoodSeconds > 4f && !InQueue(hit) ? Held.Vehicle : Held.MustWait;
    }

    /// <summary>Is this standing vehicle waiting in a line of traffic? (see the other InQueue)</summary>
    public bool InQueue(TrafficActor vehicle)
    {
        for (int k = 0; k < near; k++)
            if (actors[k] == vehicle)
                return InQueue(k);
        return false;
    }

    /// <summary>
    /// True when the line of vehicles in front of this one, none more than 10 m behind the next, is on the move or reaches up
    /// to a junction. Not when something parked or somebody on foot holds it up, when we stand in front of it ourselves, when
    /// it faces another way, or when one of them has stood longer than anybody waits at a junction.
    /// </summary>
    private bool InQueue(int k)
    {
        for (int cars = 0; cars < 10; cars++)
        {
            if (around[k].stoodSeconds > (around[k].atSignal ? WaitAtLights : WaitWithoutLights))
                return false;
            lane.Locate(around[k].box, out float metres, out float right, out float length, out float width, out int at);
            if (lane.Facing(at, around[k].box.dirX, around[k].box.dirZ) < 0.5f || Comes(around[k].box, 3f, 0f))
                return false;
            int next = -1;
            float gap = 10f;
            for (int j = 0; j < near; j++)
            {
                if (j == k || !lane.Locate(around[j].box, out float itsMetres, out float itsRight, out float itsLength, out float itsWidth, out _) ||
                    itsMetres <= metres || Mathf.Abs(itsRight - right) > width + itsWidth)
                    continue;
                float between = itsMetres - itsLength - metres - length;
                if (between < gap)
                {
                    gap = between;
                    next = j;
                }
            }
            if (next < 0)
                return JunctionWithin(metres + length, 15f);
            if (!around[next].vehicle)
                return false;
            if (Moves(next))
                return true;
            k = next;
        }
        return true;
    }

    /// <summary>Would somebody come nearer to us than `margin` if it went on straight for so many metres?</summary>
    private bool Comes(Footprint box, float metres, float margin)
    {
        box.x += 0.5f * metres * box.dirX;
        box.z += 0.5f * metres * box.dirZ;
        box.halfLength += 0.5f * metres;
        box.halfWidth += margin;
        return Footprint.Gap(us, box) < 0f;
    }

    /// <summary>Is somebody behind us and going our way? Then we are the one to get on.</summary>
    private bool Follows(in Footprint box) =>
        (box.x - us.x) * us.dirX + (box.z - us.z) * us.dirZ < -us.halfLength - box.halfLength && box.dirX * us.dirX + box.dirZ * us.dirZ > 0f;

    private bool JunctionWithin(float from, float metres)
    {
        for (int i = 0; i < lane.count; i++)
            if (lane.along[i] > from - 2f && lane.along[i] < from + metres && InJunction(new Vector3(lane.x[i], 0f, lane.z[i]), 0f))
                return true;
        return false;
    }

    // =========================================================
    // THE WAY AND HOW IT IS DRIVEN (rules "wayround" and "turnround")
    // =========================================================

    /// <summary>
    /// What a manoeuvre wants in this step: wheel angle (its tangent, + = right) and speed (m/s, below zero backwards). False
    /// when there is none and none begins: the car drives as usual. `mayPass`: going round something is allowed just now.
    /// </summary>
    public bool Drive(bool mayPass, out float tan, out float speed, out string note)
    {
        tan = speed = 0f;
        note = "";
        if (lane.count < 3 || street.Count == 0)
            return false;
        float now = SimClock.Now;
        if (m.letting == null)
            BackOut(now);
        else if (GoneBy(m.letting, true))
            End(now);
        if (!m.driving && !Begin(mayPass, now))
        {
            // Facing away and no way to turn, because somebody is there: stand and look again rather than swing round over the footpath.
            bool away = FacingAway && car.InForce(RuleSwitch.TurnRound);
            m.awaySince = !away ? -1f : m.awaySince < 0f ? now : m.awaySince;
            note = "no room to turn round yet";
            return away && now - m.awaySince < 10f;
        }

        tan = way.SteerTan(us, ref m.at, out float rest, out float beside);
        if (rest < 0.05f && way.PieceEnd(m.at) >= way.Count - 1)
        {
            if (m.letting != null && LetBy(now))
            {
                note = $"Backed out for {m.letting.kind}";
                return true;
            }
            End(now + 0.5f);
            return false;                           // there; the usual driving goes on in this same step
        }
        if (rest < 0.05f && car.CurrentSpeed < 0.5f)
        {
            m.at = way.PieceEnd(m.at);              // stopped where the direction changes
            tan = way.SteerTan(us, ref m.at, out rest, out beside);
        }
        bool back = way.back[Mathf.Min(m.at + 1, way.Count - 1)];
        float pace = Mathf.Abs(car.SignedSpeedKph) / 3.6f;

        // As fast as the way and the place allow, so that the car can stop before anybody who gets in the way, where the
        // direction changes, and where it has to wait.
        float room = way.FreeDistance(us, m.at, lane, around, near, 6f,
            car.InForce(RuleSwitch.SafeEntry) && car.InForce(RuleSwitch.TakeTurns) ? ComingMargin : FoundWay.ThingMargin, out int inTheWay), solid = (back ? car.SolidBehind() : solidAhead) - 0.1f;
        if (solid < rest && solid < room)
        {
            room = solid;
            inTheWay = -1;
        }
        room -= inTheWay >= 0 && around[inTheWay].onFoot ? 0.8f : 0.4f;   // kept in front of the bumper
        speed = Mathf.Min(way.SpeedAt(m.at), MostSpeed);
        speed = Mathf.Min(speed, StopIn(room));
        bool last = way.PieceEnd(m.at) >= way.Count - 1;
        if (!last || way.partial || m.letting != null)
            speed = Mathf.Min(speed, rest < 0.05f ? 0f : Mathf.Max(0.25f, StopIn(rest - 0.05f)));
        float wait = WaitingPoint(pace, now, out TrafficActor who, out note);
        speed = Mathf.Min(speed, pace < 0.3f && wait < 1f ? 0f : StopIn(wait - 0.3f));
        if (!back && pace < 0.3f && BeingPassed(ref who))
        {
            speed = 0f;
            note = "somebody is passing us";
        }
        if (SqueezesPast != null && SqueezesPast != m.letting && car.InForce(RuleSwitch.Outline))
        {
            speed = 0f;
            note = "somebody squeezes past us";
        }
        car.NotePassBlocker(who);

        // Off the way, or somebody has been in it for 2 s: look again from here. Three times without getting on: leave it for a
        // while. Also near the end of a way that leads only part of the way: it may go on from here.
        bool lost = Mathf.Abs(beside) > 0.4f, held = lost || room < 0.05f;
        if (held)
        {
            speed = lost ? 0f : speed;
            note = lost ? "off the way" : inTheWay >= 0 ? $"{actors[inTheWay].kind} in the way" : "something solid in the way";
        }
        m.heldSince = !held ? -1f : m.heldSince < 0f ? now : m.heldSince;
        bool waiting = who != null && now - m.foundAt > 4f;     // things may have changed since
        if ((lost || waiting || (last && way.partial && rest < 6f) || (held && now - m.heldSince > 2f)) && now >= m.nextSearch)
        {
            if (along > m.triesAlong + 1.5f || offRoute < m.triesAngle - 30f)
                StartCounting();
            if (held && ++m.tries > 3)
            {
                End(now + 8f);
                return false;
            }
            if (Find(m.turning, now))
                speed = 0f;                         // (its first step is the next one)
        }
        if (back)
            speed = -speed;
        note = (m.letting != null ? "Backing out" : m.turning ? "Turning round" : "Way round") + (note.Length > 0 ? ": " + note : back ? ", backwards" : "") +
            $" | {(way.Count - m.at) * FoundWay.Spacing:F0} m to go{(way.partial ? " (part of the way)" : "")}";
        return true;
    }

    private static float StopIn(float metres) => Mathf.Sqrt(4f * Mathf.Max(0f, metres));   // speed from which 2 m/s2 stop the car in time

    /// <summary>The fastest (m/s) the place allows: zones, bumps, people beside us; slower too when somebody on foot is within 3 m.</summary>
    private float MostSpeed
    {
        get
        {
            float most = Mathf.Min(m.turning ? TurnSpeed : float.PositiveInfinity, car.MostKph / 3.6f);
            for (int k = 0; k < near && most > NearPeople; k++)
                if (around[k].onFoot && Footprint.Gap(us, around[k].box) < 3f)
                    most = NearPeople;
            return most;
        }
    }

    private bool Begin(bool mayPass, float now)
    {
        bool turn = FacingAway && car.InForce(RuleSwitch.TurnRound);
        if (now < m.nextSearch || !(turn || (mayPass && Blocked && car.InForce(RuleSwitch.WayRound))) || !Find(turn, now))
            return false;
        m.driving = true;
        m.turning = turn;
        m.heldSince = m.entrySince = -1f;
        m.tries = 0;
        StartCounting();
        return true;
    }

    private void StartCounting()
    {
        m.tries = 0;
        m.triesAlong = along;
        m.triesAngle = offRoute;
    }

    private void End(float nextSearch)
    {
        m.driving = false;
        m.letting = null;
        m.tuckedSince = -1f;
        m.blockedSince = m.awaySince = -1f;
        m.creptFrom = along;
        m.creptSince = SimClock.Now;
        m.nextSearch = nextSearch;
    }

    /// <summary>Looks for a way from here; what is not found is looked for once more with less room to the sides, then again after 2 s.</summary>
    private bool Find(bool turn, float now)
    {
        WayRound.Aim aim = m.letting != null ? WayRound.Aim.BackOut : turn ? WayRound.Aim.OnLane : WayRound.Aim.BeyondObstacle;
        bool found = search.Search(us, street, lane, around, near, aim, CentreSide, RoadHalf, m.tight ? TightMargin : Margin, MostOpened, spare,
            solidAhead, m.letting != null ? Mathf.Max(1f, along - m.backTo) : 0f);
        m.nextSearch = now + (found || m.tight ? 2f : 0.1f);
        m.tight = !found && !m.tight;
        if (!found)
            return false;
        (way, spare) = (spare, way);
        m.at = 0;
        m.foundAt = now;
        m.granted = false;
        return true;
    }

    private float StreetSpeed => Mathf.Min(StreetKph, OverLimit * TrafficWorld.ZoneSpeedLimit(car.transform.position, out _)) / 3.6f;

    private float RoadHalf => RoadNetwork.TryGetRoadInfo(route.LookaheadPoint(0f), out _, out float half, out _) ? half : RoadNetwork.RoadHalfWidth;

    // =========================================================
    // RULE "ambulance"
    // =========================================================

    /// <summary>The ambulance we make way for just now, null = none.</summary>
    public TrafficActor MakingWayFor => m.wayFor;
    /// <summary>Where we make way: metres to the right of our lane line.</summary>
    public float MakeWayTo => m.wayTo;
    /// <summary>Over to the side at 15 km/h; there at walking pace until it is by.</summary>
    public float MakeWayKph => Mathf.Abs(m.wayTo - side) > 0.5f ? 15f : 5f;

    /// <summary>
    /// Do we make way for an ambulance? We begin when one is coming that has us in its way and there is a free place beside
    /// its way for us, not in or shortly before a junction; we end when it is by or stands, or after 12 s. Everywhere else we
    /// drive on, which gets it on best.
    /// </summary>
    public bool MakeWay()
    {
        float now = SimClock.Now;
        int coming = -1;
        for (int k = 0; k < near && lane.count >= 3 && !m.driving; k++)
            if (actors[k].emergencyActive && IsComing(k) && (coming < 0 || actors[k] == m.wayFor))
                coming = k;
        if (m.wayFor != null)
        {
            bool stuck = hit >= 0 && free < 3f && !Moves(hit) && Mathf.Abs(m.wayTo - side) > 0.5f;
            if (coming >= 0 && actors[coming] == m.wayFor && now < m.wayUntil && !stuck && !JunctionWithin(along, 5f))
                return true;
            m.nextWay = now + (now < m.wayUntil ? 2f : MakesWayAgain);
            m.wayFor = null;
            return false;
        }
        if (coming < 0 || now < m.nextWay || !Comes(around[coming].box, 50f, 0.2f) || JunctionWithin(along, 20f) || !PlaceBeside(coming, out m.wayTo))
            return false;
        m.wayFor = actors[coming];
        m.wayUntil = now + MakesWayFor;
        return true;
    }

    /// <summary>It heads our way, is less than 45 m behind us and not by yet, and it moves or it is we who hold it up: it stands right behind us.</summary>
    private bool IsComing(int k)
    {
        Footprint it = around[k].box;
        float behind = -Ahead(it), apart = behind - us.halfLength - it.halfLength;
        if (it.dirX * us.dirX + it.dirZ * us.dirZ < 0.6f || behind > 45f || behind < -us.halfLength - it.halfLength)
            return false;
        if (around[k].velocityX * around[k].velocityX + around[k].velocityZ * around[k].velocityZ > 1f)
            return true;
        if (apart < 0f || apart > 10f || !Comes(it, 50f, 0.2f))
            return false;
        it.x += (it.halfLength + 0.5f * apart) * it.dirX;       // the ground between it and us
        it.z += (it.halfLength + 0.5f * apart) * it.dirZ;
        it.halfLength = 0.5f * apart;
        for (int j = 0; j < near; j++)
            if (j != k && Footprint.Gap(it, around[j].box) < 0f)
                return false;
        return true;
    }

    /// <summary>A place on our kerb side where it can go by: at the kerb, or as far over as it needs.</summary>
    private bool PlaceBeside(int k, out float to)
    {
        float toKerb = -Mathf.Sign(CentreSide), kerb = Mathf.Max(0f, RoadHalf - Mathf.Abs(CentreSide) - OutlineCheck.HalfWidth - 0.25f);
        lane.Locate(around[k].box, out _, out float itsSide, out _, out float itsWidth, out _);
        float enough = itsSide * toKerb + itsWidth + OutlineCheck.HalfWidth + 0.4f;
        to = kerb * toKerb;
        if (FreeAtSide(to, k))
            return true;
        to = enough * toKerb;
        return enough < kerb && enough > 0f && FreeAtSide(to, k);
    }

    /// <summary>Is our way over to this offset free, whether we go on as fast as now or at walking pace, and does nobody else come up from behind there?</summary>
    private bool FreeAtSide(float to, int ambulance)
    {
        float speed = car.CurrentSpeed / 3.6f;
        if (!FreeOver(to, speed) || !FreeOver(to, 0f))
            return false;
        Footprint place = us;
        place.x += (to - side) * lane.dirZ[nearest];
        place.z -= (to - side) * lane.dirX[nearest];
        for (int k = 0; k < near; k++)
        {
            float faster = SpeedOurWay(k) - speed;
            if (k == ambulance || !around[k].vehicle || !Moves(k) || SpeedOurWay(k) < 0f)
                continue;
            Footprint it = around[k].box;
            float metresOn = 2f + 4f * Mathf.Max(0f, faster);
            it.x += 0.5f * metresOn * it.dirX;
            it.z += 0.5f * metresOn * it.dirZ;
            it.halfLength += 0.5f * metresOn;
            it.halfWidth += 0.2f;
            if (Footprint.Gap(place, it) < 0f)
                return false;
        }
        return true;
    }

    private bool FreeOver(float to, float speed) => OutlineCheck.FreeDistance(us, speed, lane, progress, car.EgoLateralOffset, to,
        CarsController.SidewaysSpeed, false, around, near, MakeWayRoom, out int who) >= MakeWayRoom || (SpeedOurWay(who) > 1f && Ahead(around[who].box) > us.halfLength);

    // =========================================================
    // RULE "backout"
    // =========================================================

    /// <summary>
    /// The nearest vehicle that stands facing us, less than 12 m in front of us or beside us and not past yet, while we stand
    /// too and one of us is in the other's way: we are over the centre line, or it is on the way we are steering, or it does
    /// not fit between us and what stands on its side; -1 = none.
    /// </summary>
    private int NoseToNose()
    {
        if (car.CurrentSpeed > 1f || offRoute > AwayAngle || car.AwarenessJunctionGap <= HoldRange)
            return -1;
        float strip = car.InForce(RuleSwitch.SafeEntry) ? Strip(along, overCentre) : float.PositiveInfinity;
        int nearest = -1;
        float least = 12f;
        for (int k = 0; k < near; k++)
        {
            if (!around[k].vehicle || Moves(k) || around[k].box.dirX * us.dirX + around[k].box.dirZ * us.dirZ > -0.5f ||
                !(overCentre > OverLine || k == hit || strip < 2f * around[k].box.halfWidth + 0.3f))
                continue;
            lane.Locate(around[k].box, out float metres, out float right, out float length, out _, out _);
            float gap = metres - along - length - OutlineCheck.HalfLength;
            if (gap >= least || gap < 1.5f - 2f * (length + OutlineCheck.HalfLength) || Mathf.Abs(right - CentreSide) > RoadHalf)
                continue;
            least = gap;
            nearest = k;
        }
        return nearest;
    }

    /// <summary>
    /// Nobody can get by, and it is cheaper for us to back out, or the other one has not done it (StandOff judges that for
    /// everybody alike): look for a way back, as far as the other one needs and in to our kerb. Otherwise we stand and wait.
    /// </summary>
    private void BackOut(float now)
    {
        if (m.facing == null || now < m.nextBackOut || !car.InForce(RuleSwitch.BackOut) ||
            !StandOff.MustBackOut(car.Actor, m.facing, now - m.facedSince, out float metres))
            return;
        float nextSearch = m.nextSearch;
        m.letting = m.facing;
        m.backTo = along - metres;
        m.nextBackOut = now + 2f;
        if (!Find(false, now) && !Find(false, now))     // (the second time with less room to the sides)
        {
            m.letting = null;
            m.nextSearch = nextSearch;                  // the search for a way round goes on as before
            return;
        }
        m.driving = true;
        m.turning = false;
        m.heldSince = m.entrySince = -1f;
        StartCounting();
    }

    /// <summary>Is it wholly behind us? `outOfSight`: the answer when it is not near any more.</summary>
    private bool GoneBy(TrafficActor who, bool outOfSight)
    {
        for (int k = 0; k < near; k++)
            if (actors[k] == who)
            {
                lane.Locate(around[k].box, out float metres, out _, out float length, out _, out _);
                return metres + length < along - OutlineCheck.HalfLength;
            }
        return outOfSight;
    }

    /// <summary>At our kerb: wait there until the one we backed out for is by; 25 s at most, 10 s if it just stands there.</summary>
    private bool LetBy(float now)
    {
        if (m.tuckedSince < 0f)
            m.tuckedSince = now;
        float waited = now - m.tuckedSince;
        return waited < 25f && (waited < 10f || m.letting.velocity.sqrMagnitude > 0.09f);
    }

    // =========================================================
    // RULES "entry" AND "taketurns"
    // =========================================================

    /// <summary>Notes what stands on the far side of the road: from where to where along the route, and how far from the centre line.</summary>
    private void NoteFarSide()
    {
        farSide.Clear();
        roadHalf = RoadHalf;
        float towards = Mathf.Sign(CentreSide), centre = Mathf.Abs(CentreSide);
        for (int k = 0; k < near; k++)
            if (!around[k].vehicle && !around[k].onFoot &&
                lane.Locate(around[k].box, out float metres, out float right, out float length, out float width, out _) && right * towards > centre)
                farSide.Add((metres - length, metres + length, right * towards - width - centre));
    }

    /// <summary>
    /// How wide a strip (metres) whoever comes has beside us when our middle is at `at` along the route and our outline reaches
    /// `over` over the centre line: to the far kerb, or to what stands there from 2 m behind us to 4 m in front of us.
    /// </summary>
    private float Strip(float at, float over)
    {
        float edge = roadHalf;
        foreach ((float from, float to, float itsEdge) in farSide)
            if (to > at - OutlineCheck.HalfLength - 2f && from < at + OutlineCheck.HalfLength + 4f)
                edge = Mathf.Min(edge, itsEdge);
        return edge - over;
    }

    /// <summary>
    /// The point of the way at which to wait for oncoming traffic: as far along as it leaves whoever comes room to drive by;
    /// where we are if there is no such place before point `first`, where the way leads over the centre line.
    /// </summary>
    private int WaitingPlace(int first)
    {
        int place = -1;
        for (int i = m.at; i < first; i++)
            if (Strip(way.along[i], way.over[i]) >= RoomToPass)
                place = i;
            else if (place >= 0)
                break;
        return place < 0 ? m.at : place;
    }

    /// <summary>
    /// Metres along the way to where the car has to wait for now: our own stop line or, while oncoming traffic could arrive
    /// before we are back on our side, a place where it can drive by. Decided before the car sets off and asked again until it
    /// crosses the centre line; after that it gets on. (Without rule "entry" it goes to the centre line and decides there.)
    /// </summary>
    private float WaitingPoint(float pace, float now, out TrafficActor who, out string note)
    {
        who = null;
        note = "";
        bool safe = car.InForce(RuleSwitch.SafeEntry) && m.letting == null;     // (backing out for somebody we get on with it)
        float line = along + car.AwarenessJunctionGap, mostOver = 0f;
        int stop = -1, first = -1, last = -1, back = 0;
        for (int i = m.at + 1; i < way.Count; i++)
        {
            if (stop < 0 && !way.back[i] && way.along[i] > line)
                stop = i;
            // Back on our side for 2 m with room for whoever comes: about what follows after that we decide there.
            if (safe && first >= 0 && back < 8)
                back = way.over[i] <= OverLine && Strip(way.along[i], way.over[i]) >= RoomToPass ? back + 1 : 0;
            if (way.over[i] <= OverLine || back >= 8)
                continue;
            first = first < 0 ? i : first;
            last = i;
            mostOver = Mathf.Max(mostOver, way.over[i]);
        }
        float wait = stop < 0 ? float.PositiveInfinity : (stop - m.at) * FoundWay.Spacing;
        if (stop >= 0)
            note = "our stop line" + (car.JunctionStatus.Length > 0 ? ": " + car.JunctionStatus : "");
        if (first < 0 || way.over[m.at] > OverLine)
        {
            m.entrySince = -1f;
            return wait;
        }
        float toCentre = (first - m.at) * FoundWay.Spacing;
        if (!safe && toCentre > 1f + pace * pace / 4f)
            return wait;                            // decided when we get there
        if (m.entrySince < 0f)
            m.entrySince = now;
        float most = Mathf.Max(1f, MostSpeed);
        m.granted = (stop < 0 || stop > last) && NobodyComes(way.along[last] + OutlineCheck.HalfLength, mostOver, way.Seconds(m.at, last, most),
            way.Seconds(m.at, first, most), now - m.entrySince, m.granted, out who);
        if (m.granted)
        {
            note = m.ourTurn ? "our turn" : note;
            return wait;
        }
        note = who != null ? $"{(who.transform != null ? who.transform.name : "?")} is coming" : note;
        return Mathf.Min(wait, safe ? (WaitingPlace(first) - m.at) * FoundWay.Spacing : toCentre);
    }

    /// <summary>
    /// Will we be back on our side `needed` seconds from now, before the first oncoming vehicle can be at `end` (metres along
    /// the route)? With 1.5 s to spare, and up to 1.5 s more that wear off while we wait; half a second once we have begun.
    /// Rule "taketurns": when we have waited 5 s, or one has gone by, it is our turn, and whoever can still stop comfortably (2 m/s2)
    /// 2 m before `end`, 1 s after it sees us come over the centre line (`crossing` seconds from now), no longer holds us.
    /// </summary>
    private bool NobodyComes(float end, float mostOver, float needed, float crossing, float waited, bool begun, out TrafficActor who)
    {
        who = null;
        if (!car.InForce(RuleSwitch.SafeEntry))     // as passes are judged without the rule: nobody in the oncoming lane for 50 m and 2.5 s
            return TrafficWorld.CorridorClear(car.transform.position, new Vector3(lane.dirX[nearest], 0f, lane.dirZ[nearest]),
                Mathf.Sign(CentreSide) * RoadNetwork.LaneWidth - side, OutlineCheck.HalfWidth + 0.3f, 0f, 50f, car, 2.5f, out who);
        LookDownTheStreet();
        float half = RoadHalf, enough = needed + (begun ? 0.5f : 1.5f + 1.5f * Mathf.Exp(-waited / 3f));
        bool turn = car.InForce(RuleSwitch.TakeTurns) && (waited > OurTurn || m.oneGone || (begun && m.ourTurn));
        m.ourTurn = false;
        if (Oncoming.FirstArrival(down, along, end, mostOver, CentreSide, half, StreetSpeed, around, count, out int first) > enough)
            return true;
        if (turn && Oncoming.FirstArrival(down, along, end, mostOver, CentreSide, half, StreetSpeed, around, count, out first,
                crossing + (begun ? 0.5f : 1f), begun ? 1f : 2f) > enough)
        {
            m.ourTurn = true;
            return true;
        }
        m.comer = who = first >= 0 ? actors[first] : null;
        m.refusedAt = SimClock.Now;
        return false;
    }

    /// <summary>The street we are in, straight on where our route turns off: that is where oncoming traffic comes from.</summary>
    private void LookDownTheStreet()
    {
        down.Clear();
        int straight = 0;
        for (int i = 0; i < lane.count; i++)
        {
            float same = i > 0 ? lane.Facing(i, lane.dirX[i - 1], lane.dirZ[i - 1]) : 1f;
            if (i > nearest && straight >= 3 && same < 0.9995f)
                break;
            straight = same > 0.9995f ? straight + 1 : 0;
            down.Add(lane.x[i], lane.z[i], lane.dirX[i], lane.dirZ[i], lane.along[i]);
        }
        for (int i = down.count - 1; down.count < LaneLine.Most; i++)
            down.Add(down.x[i] + 2f * down.dirX[i], down.z[i] + 2f * down.dirZ[i], down.dirX[i], down.dirZ[i], down.along[i] + 2f);
    }

    /// <summary>Somebody who drives our way is about to pass us on the side our way leads to (whoever is right behind us will wait).</summary>
    private bool BeingPassed(ref TrafficActor who)
    {
        float left = 0f, right = 0f;
        for (int i = m.at + 1; i < way.Count && i <= m.at + 32 && !way.back[i]; i++)
        {
            left = Mathf.Min(left, way.side[i] - side);
            right = Mathf.Max(right, way.side[i] - side);
        }
        for (int k = 0; k < near; k++)
        {
            float ourWay = around[k].velocityX * lane.dirX[nearest] + around[k].velocityZ * lane.dirZ[nearest];
            if (!around[k].vehicle || ourWay < 0.5f)
                continue;
            lane.Locate(around[k].box, out float metres, out float itsSide, out float length, out float width, out _);
            float behind = along - metres, beside = itsSide - side, clear = Mathf.Abs(beside) - width - OutlineCheck.HalfWidth;
            float reach = OutlineCheck.HalfLength + length;
            if (behind > reach + 4f + 1.5f * ourWay || behind < -reach || clear < 0f)
                continue;
            if (beside > 0f ? clear < right + 0.3f : clear < 0.3f - left)
            {
                who = actors[k];
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The same rule for a pass that the car begins while rolling (PlanEgoLateral): refused when our outline would touch
    /// somebody before we are past `leader`, or when the pass leads over the centre line and we might not be back in time.
    /// `offset`: where the pass runs, metres right of the lane line. Returns the reason, null when the pass is fine.
    /// </summary>
    public string PassRefused(float offset, TrafficActor leader, float gap, bool squeezing, bool begun, float waited, out TrafficActor by)
    {
        by = null;
        if (lane.count < 3)
            return "no lane";
        // Three passes in four are at least that fast from beginning to end: 15 km/h begun while rolling, 9 from a stand (6 when squeezing).
        float speed = (squeezing ? 6f : car.CurrentSpeed > 2f ? 15f : 9f) / 3.6f;
        float theirs = leader != null ? Mathf.Max(0f, Vector3.Dot(leader.velocity, new Vector3(lane.dirX[nearest], 0f, lane.dirZ[nearest]))) : 0f;
        float metres;                               // from here to where our lane is free again
        if (theirs > 0.3f)
        {
            if (speed - theirs < 0.8f)
                return "too fast to pass";
            metres = speed * (gap + 2f * leader.halfLength + 2f * OutlineCheck.HalfLength + 2f) / (speed - theirs);
        }
        else
            metres = search.FreeFrom(us, lane, around, near, Margin, along + (leader != null ? gap + OutlineCheck.HalfLength : 0f)) - along;
        float over = offset * Mathf.Sign(CentreSide) - Mathf.Abs(CentreSide) + OutlineCheck.HalfWidth;
        if (float.IsInfinity(metres) && over > OverLine)
            return "no end";
        float past = OutlineCheck.FreeDistance(us, Mathf.Max(car.CurrentSpeed / 3.6f, NearPeople), lane, progress, car.EgoLateralOffset, offset,
            CarsController.SidewaysSpeed, true, around, near, Mathf.Min(metres, 40f), out int touched);
        if (touched >= 0)
        {
            by = actors[touched];
            return $"touches {(by.transform != null ? by.transform.name : "?")} in {past:F0} m";
        }
        if (over <= OverLine)
            return null;
        float tuckIn = (over - OverLine) / CarsController.SidewaysSpeed, crossing = Mathf.Max(0f, OverLine - overCentre) / CarsController.SidewaysSpeed;
        return NobodyComes(along + metres + tuckIn * speed + OutlineCheck.HalfLength, over, metres / speed + tuckIn, crossing, waited, begun, out by)
            ? null : "oncoming";
    }
}
