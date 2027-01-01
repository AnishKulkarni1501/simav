using System;

/// <summary>
/// The rectangle a road user or thing covers on the ground: centre, unit vector of its front, half sizes (metres).
/// This file and WayRound.cs hold plain numbers and no Unity calls, so that they can be tested outside the game.
/// </summary>
public struct Footprint
{
    public float x, z, dirX, dirZ, halfLength, halfWidth;

    /// <summary>
    /// Free space between two rectangles: the widest gap seen along one of their sides (separating axes). Exact when a
    /// corner faces a side, a little too small when two corners face each other. Below zero they overlap.
    /// </summary>
    public static float Gap(in Footprint a, in Footprint b)
    {
        float dx = b.x - a.x, dz = b.z - a.z;
        float along = Math.Abs(a.dirX * b.dirX + a.dirZ * b.dirZ);      // how parallel and how crosswise they stand
        float across = Math.Abs(a.dirX * b.dirZ - a.dirZ * b.dirX);
        float gap = Math.Abs(dx * a.dirX + dz * a.dirZ) - a.halfLength - along * b.halfLength - across * b.halfWidth;
        gap = Math.Max(gap, Math.Abs(dx * a.dirZ - dz * a.dirX) - a.halfWidth - across * b.halfLength - along * b.halfWidth);
        gap = Math.Max(gap, Math.Abs(dx * b.dirX + dz * b.dirZ) - b.halfLength - along * a.halfLength - across * a.halfWidth);
        return Math.Max(gap, Math.Abs(dx * b.dirZ - dz * b.dirX) - b.halfWidth - across * a.halfLength - along * a.halfWidth);
    }
}

/// <summary>Somebody or something near our car, as the exact check and the search see it.</summary>
public struct Neighbour
{
    public Footprint box;
    public float velocityX, velocityZ;   // m/s
    public bool onFoot;                  // a person or an animal
    public bool vehicle;                 // can drive off by itself (not parked, not a barrier)
    public float stoodSeconds;           // how long it has not moved
    public bool atSignal;                // a working signal is close in front of it
    public float turn;                   // how fast it turns (radians a second, + = right); 0 when it does not
    public bool beside;                  // it drives our way beside us, level with us
    public int index;                    // its place in the caller's list of road users
}

/// <summary>The line our car wants to drive on: points every couple of metres, with their direction.</summary>
public sealed class LaneLine
{
    public const int Most = 64;
    public readonly float[] x = new float[Most], z = new float[Most], dirX = new float[Most], dirZ = new float[Most];
    public readonly float[] along = new float[Most];      // metres along the route
    public readonly float[] turnAhead = new float[Most];  // largest change of direction within the next 12 m, degrees
    public int count;

    public void Clear() => count = 0;

    public void Add(float px, float pz, float tangentX, float tangentZ, float metres)
    {
        if (count == Most)
            return;
        x[count] = px; z[count] = pz; dirX[count] = tangentX; dirZ[count] = tangentZ; along[count] = metres;
        turnAhead[count] = 0f;
        for (int i = count - 1; i >= 0 && metres - along[i] <= 12f; i--)
        {
            float cos = dirX[i] * tangentX + dirZ[i] * tangentZ;
            float angle = cos > 0.99995f ? 0f : (float)Math.Acos(Math.Max(-1f, cos)) * 57.29578f;
            turnAhead[i] = Math.Max(turnAhead[i], angle);
        }
        count++;
    }

    /// <summary>The point nearest to a place, searched from point `from` in both directions as long as it gets nearer.</summary>
    public int Nearest(float px, float pz, int from)
    {
        int best = Math.Max(0, Math.Min(from, count - 1));
        float distance = Square(best, px, pz);
        while (best + 1 < count && Square(best + 1, px, pz) < distance)
            distance = Square(++best, px, pz);
        while (best > 0 && Square(best - 1, px, pz) < distance)
            distance = Square(--best, px, pz);
        return best;
    }

    private float Square(int i, float px, float pz) => (x[i] - px) * (x[i] - px) + (z[i] - pz) * (z[i] - pz);

    /// <summary>
    /// Where somebody is, seen from the lane line: metres along the route and to the right of the line (centre), how far the
    /// rectangle reaches along and across it, and its nearest point. False when it is past the end of the line.
    /// </summary>
    public bool Locate(in Footprint box, out float metres, out float side, out float halfAlong, out float halfAcross, out int at)
    {
        at = 0;
        float nearest = float.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            float square = Square(i, box.x, box.z);
            if (square < nearest)
            {
                nearest = square;
                at = i;
            }
        }
        float dx = box.x - x[at], dz = box.z - z[at], ahead = dx * dirX[at] + dz * dirZ[at];
        metres = along[at] + ahead;
        side = dx * dirZ[at] - dz * dirX[at];
        float cos = Math.Abs(box.dirX * dirX[at] + box.dirZ * dirZ[at]), sin = Math.Abs(box.dirX * dirZ[at] - box.dirZ * dirX[at]);
        halfAlong = cos * box.halfLength + sin * box.halfWidth;
        halfAcross = sin * box.halfLength + cos * box.halfWidth;
        return at < count - 1 || ahead <= 5f;
    }

    /// <summary>1 when a direction is that of the lane at a point, -1 when it is the opposite.</summary>
    public float Facing(int at, float directionX, float directionZ) => directionX * dirX[at] + directionZ * dirZ[at];
}

/// <summary>
/// The exact check: drives our car's own steering rule ahead in small steps and tests our real rectangle against the real
/// rectangles of everybody near. It answers how far the car gets on the way it is really going to take. The distance
/// "straight ahead" does not: that one counts vehicles beside us as ahead and misses the corner we are about to touch.
/// </summary>
public static class OutlineCheck
{
    // Our car: half sizes of its collider, the rear axle behind its centre, and the wheelbase that gives the turning circle it
    // really drives (measured in the logs: 5.47 m at full lock, which is 3.06; a little more leaves something to correct with).
    public const float HalfLength = 2.38f, HalfWidth = 0.97f, RearAxle = 1.36f, Wheelbase = 3.1f;
    public const float FullLockTan = 0.57735f;            // 30 degrees
    public const float Step = 0.2f;

    private const float SteeringWheelbase = 2.7f;         // the number RouteSteering computes its steering with
    private const float TurningRoom = 0.2f;               // m more to somebody who turns: where its tail will be is less certain
    private static readonly float[] margins = new float[256];

    /// <summary>Space kept to the side: 0.12 m at walking pace, 0.3 m from 10 km/h on (speed in m/s).</summary>
    public static float SideMargin(float speed) => 0.12f + 0.18f * Clamp01((speed - 1.4f) / 1.4f);

    /// <summary>Moves the rear axle along the arc of a wheel angle (its tangent, + = right); backwards with metres below zero.</summary>
    public static void Move(ref float x, ref float z, ref float dirX, ref float dirZ, float metres, float tanSteer)
    {
        float half = 0.5f * metres * tanSteer / Wheelbase;
        float cos = 1f - 0.5f * half * half, sin = half - half * half * half / 6f;   // small angles
        float midX = dirX * cos + dirZ * sin, midZ = dirZ * cos - dirX * sin;
        x += midX * metres;
        z += midZ * metres;
        dirX = midX * cos + midZ * sin;
        dirZ = midZ * cos - midX * sin;
        float length = (float)Math.Sqrt(dirX * dirX + dirZ * dirZ);
        dirX /= length;
        dirZ /= length;
    }

    /// <summary>LookaheadDistance of the car, for a place further along (speed in m/s).</summary>
    public static float Lookahead(LaneLine lane, int at, float speed, bool besideLane)
    {
        if (besideLane && speed < 15f / 3.6f)
            return Math.Max(3f, Math.Min(5f, 2.5f + 0.6f * speed));
        float straight = Math.Max(6f, Math.Min(14f, 5f + 0.9f * speed));
        return straight + (Math.Min(straight, 4f) - straight) * Clamp01((lane.turnAhead[at] - 10f) / 50f);
    }

    /// <summary>
    /// How far the car gets on the way its own steering takes (lane line plus sideways offset) before its outline touches
    /// somebody; `hit` is that neighbour, -1 when the way is free up to `horizon`. People and animals count where they are
    /// and where they will be in a second; vehicles where they are and, unless they go our way in front of or behind us, where
    /// they will be when we get there. Whoever is nearer to our side than the margin already only counts if we would come nearer still.
    /// `later`: seconds from now until the car is where the check begins. `room`: if given, this much is wanted on both sides
    /// whatever the speed, and where we are nearer already it is not free.
    /// </summary>
    public static float FreeDistance(in Footprint car, float speed, LaneLine lane, int progress, float offset, float offsetTarget,
        float offsetRate, bool passing, Neighbour[] near, int count, float horizon, out int hit, float later = 0f, float room = 0f)
    {
        float margin = SideMargin(speed);
        for (int k = 0; k < count; k++)
            margins[k] = room > 0f ? room : MarginNow(car, near[k].box, margin);

        hit = -1;
        float pace = Math.Max(speed, 1.5f);               // from a stand the car is at walking pace almost at once
        bool besideLane = passing || Math.Abs(offsetTarget) > 0.5f;
        Footprint us = car;
        float x = car.x - car.dirX * RearAxle, z = car.z - car.dirZ * RearAxle;
        for (float done = 0f; done < horizon; done += Step)
        {
            while (progress + 1 < lane.count && Nearer(lane, progress + 1, progress, us.x, us.z))
                progress++;
            Move(ref x, ref z, ref us.dirX, ref us.dirZ, Step, SteerTan(us, lane, progress, offset, Lookahead(lane, progress, speed, besideLane)));
            us.x = x + us.dirX * RearAxle;
            us.z = z + us.dirZ * RearAxle;
            float change = offsetRate * Step / pace;
            offset += Math.Max(-change, Math.Min(change, offsetTarget - offset));
            hit = Touches(us, near, count, margins, later + (done + Step) / pace);
            if (hit >= 0)
                return done;
        }
        return horizon;
    }

    /// <summary>Does the car touch nobody, with a margin, when it backs up so many metres on this wheel angle (its tangent, + = right)?</summary>
    public static bool FreeToBack(in Footprint car, float tanSteer, float metres, float margin, Neighbour[] near, int count)
    {
        for (int k = 0; k < count; k++)
            margins[k] = MarginNow(car, near[k].box, margin);
        Footprint us = car;
        float x = car.x - car.dirX * RearAxle, z = car.z - car.dirZ * RearAxle;
        for (float done = 0f; done < metres; done += Step)
        {
            Move(ref x, ref z, ref us.dirX, ref us.dirZ, -Step, tanSteer);
            us.x = x + us.dirX * RearAxle;
            us.z = z + us.dirZ * RearAxle;
            if (Touches(us, near, count, margins, done + Step, true) >= 0)      // (at 1 m/s)
                return false;
        }
        return true;
    }

    /// <summary>RouteSteering of the car: pure pursuit to the lane line moved sideways by `offset`; tangent of the wheel angle.</summary>
    public static float SteerTan(in Footprint us, LaneLine lane, int progress, float offset, float lookahead)
    {
        int aim = progress;
        while (aim + 1 < lane.count && lane.along[aim] < lane.along[progress] + lookahead)
            aim++;
        float toX = lane.x[aim] + lane.dirZ[aim] * offset - us.x, toZ = lane.z[aim] - lane.dirX[aim] * offset - us.z;
        return PursuitTan(toX * us.dirX + toZ * us.dirZ, toX * us.dirZ - toZ * us.dirX);
    }

    private static float PursuitTan(float ahead, float right)
    {
        if (ahead < 0f && Math.Abs(right) < -5.67f * ahead)       // more than 100 degrees off: full lock
            return right < 0f ? -FullLockTan : FullLockTan;
        float distance = (float)Math.Sqrt(ahead * ahead + right * right);
        float tan = 2f * SteeringWheelbase * right / (Math.Max(0.01f, distance) * Math.Max(1f, distance));
        return Math.Max(-FullLockTan, Math.Min(FullLockTan, tan));
    }

    /// <summary>The margin to keep to somebody: the wanted one, or what there is now if we stand closer already.</summary>
    public static float MarginNow(in Footprint car, in Footprint other, float wanted)
    {
        Footprint wide = car;
        wide.halfWidth += wanted;
        return Footprint.Gap(wide, other) >= 0f ? wanted : Math.Min(wanted, NotNearer(Footprint.Gap(car, other)));
    }

    /// <summary>
    /// Whoever is nearer than the margin must not come nearer still: a centimetre at most (a car does not drive to the
    /// millimetre), and below four centimetres not even that, or many small steps would end in a touch.
    /// </summary>
    public static float NotNearer(float gap) => gap > 0.04f ? Math.Max(0.03f, gap - 0.01f) : gap - 0.001f;

    /// <summary>
    /// The first neighbour our outline (with a margin to each side) touches at this place, `seconds` from now; -1 = nobody.
    /// Whoever turns is expected to go on turning for a second while its middle goes on the way it goes now (not where it faces:
    /// a body turns into a bend before its middle does): its tail comes out beside us, also when we stand there by then.
    /// `backwards`: we are backing up.
    /// </summary>
    public static int Touches(in Footprint us, Neighbour[] near, int count, float[] sideMargins, float seconds, bool backwards = false)
    {
        float goX = backwards ? -us.dirX : us.dirX, goZ = backwards ? -us.dirZ : us.dirZ;
        for (int k = 0; k < count; k++)
        {
            float reach = 2.7f + near[k].box.halfLength + near[k].box.halfWidth;
            Footprint wide = us;
            wide.halfWidth += sideMargins[k];
            if (Close(us, near[k].box, reach) && Footprint.Gap(wide, near[k].box) < 0f)
                return k;
            float vx = near[k].velocityX, vz = near[k].velocityZ;
            for (float at = Math.Min(1f, seconds); near[k].turn != 0f; at = Math.Min(1f, at + 0.25f))
            {
                Footprint turned = near[k].box;
                turned.x += vx * at;
                turned.z += vz * at;
                Turn(ref turned, near[k].turn * at);
                if (Close(us, turned, reach) && Footprint.Gap(wide, turned) < TurningRoom)
                    return k;
                if (at >= 1f)
                    break;
            }
            if (vx * vx + vz * vz < 0.04f)
                continue;
            float later = near[k].onFoot ? 1f : seconds;
            if (!near[k].onFoot && !near[k].beside && vx * goX + vz * goZ > 0.5f * (float)Math.Sqrt(vx * vx + vz * vz))
                continue;                                 // goes our way: following distance is the matter, not a meeting
            Footprint then = near[k].box;
            then.x += vx * later;
            then.z += vz * later;
            if (Close(us, then, reach) && Footprint.Gap(wide, then) < 0f)
                return k;
        }
        return -1;
    }

    private static void Turn(ref Footprint box, float angle)
    {
        float cos = (float)Math.Cos(angle), sin = (float)Math.Sin(angle), x = box.dirX;
        box.dirX = x * cos + box.dirZ * sin;
        box.dirZ = box.dirZ * cos - x * sin;
    }

    private static bool Close(in Footprint a, in Footprint b, float reach)
    {
        float dx = b.x - a.x, dz = b.z - a.z;
        return dx * dx + dz * dz < reach * reach;
    }

    private static bool Nearer(LaneLine lane, int a, int b, float x, float z)
    {
        float ax = lane.x[a] - x, az = lane.z[a] - z, bx = lane.x[b] - x, bz = lane.z[b] - z;
        return ax * ax + az * az < bx * bx + bz * bz;
    }

    private static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
}

/// <summary>When could the first oncoming vehicle be where we are back on our own side? (rule "entry")</summary>
public static class Oncoming
{
    private const float Accel = 2f;            // m/s2: how briskly it may speed up
    private const float Reaction = 1f;         // s: before a standing one gets going
    private const float StoodLong = 5f;        // s: standing that long, it is an obstacle like any other
    private const float SignalCycle = 40f;     // s: in front of a signal only after that long: the light may change
    private const float SideRoom = 0.3f;       // m: closer than this to our outline it is in the way
    private const float PastThings = 5f;       // m/s: whoever has to go round something on its own side first is no faster (97 of 100 in the logs)
    private const float Comfortable = 2f;      // m/s2: how it brakes without hurry

    /// <summary>
    /// Seconds until the first vehicle that comes towards us could be at `endAlong` (metres along the lane line), if it drives
    /// as fast as the street allows from now on; infinity when there is none, 0 when it is already between us and that place.
    /// `mostOver`: how far our outline will reach over the centre line. Whoever stays clear of that beside us does not count,
    /// nor does a vehicle that has stood for 5 s (in front of a signal: for a whole cycle of the lights).
    /// Rule "taketurns" gives `untilItBrakes` (seconds): then whoever can brake that late and still stop comfortably `spare` metres
    /// before that place does not count either.
    /// </summary>
    public static float FirstArrival(LaneLine lane, float ourAlong, float endAlong, float mostOver, float centreSide, float roadHalf,
        float streetSpeed, Neighbour[] near, int count, out int who, float untilItBrakes = float.PositiveInfinity, float spare = 0f)
    {
        who = -1;
        float first = float.PositiveInfinity;
        float side = Math.Sign(centreSide), toCentre = Math.Abs(centreSide);
        for (int k = 0; k < count; k++)
        {
            if (!near[k].vehicle)
                continue;
            float speed = (float)Math.Sqrt(near[k].velocityX * near[k].velocityX + near[k].velocityZ * near[k].velocityZ);
            bool moves = speed > 0.3f;
            if (!moves && near[k].stoodSeconds >= (near[k].atSignal ? SignalCycle : StoodLong))
                continue;
            if (!lane.Locate(near[k].box, out float along, out float right, out float halfAlong, out float halfAcross, out int at))
                continue;                                             // beyond what we look at
            if ((moves ? lane.Facing(at, near[k].velocityX / speed, near[k].velocityZ / speed) : lane.Facing(at, near[k].box.dirX, near[k].box.dirZ)) > 0.5f)
                continue;                                             // goes our way
            float over = right * side - toCentre;                     // its centre, over the centre line
            if (Math.Abs(over) > roadHalf + 1f || over - halfAcross > mostOver + SideRoom)
                continue;
            if (along + halfAlong < ourAlong - OutlineCheck.HalfLength)
                continue;                                             // has gone by
            float metres = along - halfAlong - endAlong, seconds = 0f;
            if (metres > speed * untilItBrakes + speed * speed / (2f * Comfortable) + spare)
                continue;                                             // our turn
            if (metres > 0f)
            {
                float fastest = Math.Max(speed, HasToGoRound(lane, endAlong, along, side, toCentre, near, count) ? Math.Min(PastThings, streetSpeed) : streetSpeed), gaining = (fastest * fastest - speed * speed) / (2f * Accel);
                seconds = (moves ? 0f : Reaction) + (metres < gaining
                    ? ((float)Math.Sqrt(speed * speed + 2f * Accel * metres) - speed) / Accel
                    : (fastest - speed) / Accel + (metres - gaining) / fastest);
            }
            if (seconds < first)
            {
                first = seconds;
                who = k;
            }
        }
        return first;
    }

    /// <summary>Does something stand beyond the centre line between these two places (metres along the lane line)?</summary>
    private static bool HasToGoRound(LaneLine lane, float from, float to, float side, float toCentre, Neighbour[] near, int count)
    {
        for (int k = 0; k < count; k++)
            if (!near[k].vehicle && !near[k].onFoot && lane.Locate(near[k].box, out float along, out float right, out float halfAlong, out _, out _) &&
                right * side > toCentre && along + halfAlong > from && along < to)
                return true;
        return false;
    }
}
