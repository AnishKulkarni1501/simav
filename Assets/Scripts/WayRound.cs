using System;
using System.Collections.Generic;

/// <summary>The asphalt, as straight strips along the road centre lines (each reaches over the junctions at its ends).</summary>
public sealed class Street
{
    private struct Strip { public float x, z, dirX, dirZ, length, half; }
    private readonly List<Strip> strips = new List<Strip>();
    private readonly Strip[] near = new Strip[32];                 // nearest first
    private readonly float[] nearSquare = new float[32];
    private int nearCount;

    public int Count => strips.Count;

    /// <summary>A piece of road from one point to another, `half` metres of asphalt to each side, `beyond` metres more at both ends.</summary>
    public void Add(float fromX, float fromZ, float toX, float toZ, float half, float beyond)
    {
        float dx = toX - fromX, dz = toZ - fromZ, length = (float)Math.Sqrt(dx * dx + dz * dz);
        if (length < 0.01f)
            return;
        dx /= length;
        dz /= length;
        strips.Add(new Strip { x = fromX - dx * beyond, z = fromZ - dz * beyond, dirX = dx, dirZ = dz, length = length + 2f * beyond, half = half });
    }

    /// <summary>Keeps the strips within `reach` metres at hand for the questions that follow.</summary>
    public void Around(float x, float z, float reach)
    {
        nearCount = 0;
        for (int i = 0; i < strips.Count; i++)
        {
            Strip s = strips[i];
            float along = Math.Max(0f, Math.Min(s.length, (x - s.x) * s.dirX + (z - s.z) * s.dirZ));
            float dx = s.x + s.dirX * along - x, dz = s.z + s.dirZ * along - z, square = dx * dx + dz * dz;
            if (square > (reach + s.half) * (reach + s.half) || nearCount == near.Length)
                continue;
            int at = nearCount++;
            for (; at > 0 && nearSquare[at - 1] > square; at--)
            {
                near[at] = near[at - 1];
                nearSquare[at] = nearSquare[at - 1];
            }
            near[at] = s;
            nearSquare[at] = square;
        }
    }

    /// <summary>How far a point lies beyond the edge of the asphalt; zero or less = on it (exact up to `inside` metres from the edge).</summary>
    public float Beyond(float x, float z, float inside = 0f)
    {
        float least = 99f;
        for (int i = 0; i < nearCount; i++)
        {
            ref Strip s = ref near[i];
            float dx = x - s.x, dz = z - s.z, along = dx * s.dirX + dz * s.dirZ;
            float side = Math.Abs(dx * s.dirZ - dz * s.dirX) - s.half;
            float beyond = Math.Max(side, Math.Max(-along, along - s.length));
            if (beyond <= -inside)
                return beyond;
            least = Math.Min(least, beyond);
        }
        return least;
    }
}

/// <summary>
/// A way round whatever stands in front of the car, found by a small hybrid A* search (Dolgov, Thrun, Montemerlo, Diebel 2010):
/// arcs of half a metre with five wheel angles, forwards and backwards, cheapest first. On the whole way our outline keeps its
/// margin to everything that stands, and all four corners stay on the asphalt. What moves is not looked at here: the exact
/// check brakes for it while the car follows the way.
/// </summary>
public sealed class WayRound
{
    public enum Aim
    {
        BeyondObstacle,   // back on our lane line where it is free again
        OnLane,           // on our lane line and facing along it, at the nearest place (turning round)
        BackOut           // so many metres back and in to our kerb, so that somebody can get by
    }

    /// <summary>States the last search looked at (what it cost).</summary>
    public int Opened { get; private set; }

    // ---- Costs, all in metres driven forwards. ----
    private const float BackwardsCost = 2f;                  // a metre backwards counts double
    private const float ChangeCost = 2f;                     // stopping to change direction
    private const float WheelCost = 0.1f;                    // turning the wheel from straight to full lock (per step)
    private const float CloseCost = 1f, CloseRange = 0.25f;  // extra per metre right at the margin, fading out 0.25 m further off
    private const float OncomingCost = 0.15f;                // extra per metre with our side over the centre line
    private const float SwingCost = 2f;                      // extra per metre right beside a vehicle that can drive off, fading out
    private const float TailSwing = 0.15f;                   // where its tail comes out when it sets off (so much per metre of half its length)
    private const float KerbCost = 0.5f;                       // extra per metre with a corner still off the asphalt (only if we start there)

    private const float ArcLength = 0.5f;
    private const float Cell = 0.3f;
    private const int Headings = 48;                         // 7.5 degrees
    private const float CellsPerRadian = Headings / (2f * (float)Math.PI);
    private const float Eagerness = 1.4f;                    // weight of the estimate: at most this much longer than the best way
    private const int MostStates = 40000;
    private const float Reach = 42f;                         // metres along the route within which the way must be back on our lane line

    private const float FullLock = OutlineCheck.FullLockTan, HalfLock = 0.26795f;   // 30 and 15 degrees
    private static readonly float[] arcTan = { 0f, -HalfLock, HalfLock, -FullLock, FullLock };
    private readonly float[] arcAhead = new float[5], arcSide = new float[5], arcCos = new float[5], arcSin = new float[5], arcTurn = new float[5];

    // States of the search.
    private readonly float[] stateX = new float[MostStates], stateZ = new float[MostStates], stateDirX = new float[MostStates], stateDirZ = new float[MostStates];
    private readonly float[] stateHeading = new float[MostStates];                  // clockwise from +z, in cells of 7.5 degrees
    private readonly float[] stateCost = new float[MostStates], stateSpace = new float[MostStates];
    private readonly int[] stateFrom = new int[MostStates], stateCell = new int[MostStates], stateLane = new int[MostStates];
    private readonly sbyte[] stateArc = new sbyte[MostStates];   // 0-4 forwards, 5-9 backwards, -1 the start
    private readonly bool[] stateDone = new bool[MostStates];
    private int states;
    private readonly int[] cellState = new int[1 << 17];         // which state holds a cell (hash table; 0 = none)
    private readonly float[] heapCost = new float[MostStates + 1];
    private readonly int[] heapState = new int[MostStates + 1];
    private int heapCount;

    // What stands near by.
    private const int MostThings = 128;
    private readonly Footprint[] things = new Footprint[MostThings];
    private readonly float[] thingMargin = new float[MostThings], thingSwing = new float[MostThings], thingReach = new float[MostThings];
    private int thingCount;
    private float edgeSlack;

    private Street street;
    private LaneLine lane;
    private float originX, originZ;

    public WayRound()
    {
        for (int i = 0; i < arcTan.Length; i++)
        {
            float turn = ArcLength * arcTan[i] / OutlineCheck.Wheelbase;
            arcTurn[i] = turn * CellsPerRadian;
            arcCos[i] = (float)Math.Cos(turn);
            arcSin[i] = (float)Math.Sin(turn);
            arcAhead[i] = i == 0 ? ArcLength : arcSin[i] * OutlineCheck.Wheelbase / arcTan[i];
            arcSide[i] = i == 0 ? 0f : (1f - arcCos[i]) * OutlineCheck.Wheelbase / arcTan[i];
        }
    }

    /// <summary>
    /// Looks for a way from where the car stands and puts it into `way`. `centreSide`: how far the road's centre line is to the
    /// right of our lane line (below zero: to the left); `roadHalf`: half the asphalt of this road; `margin`: space to keep to
    /// things (to vehicles at least 0.15 m, to people 0.5 m); `wall`: metres from our front to something solid that is not in the list; `backOut`: metres back for
    /// that aim. False when there is no way, or none within `mostOpened` states.
    /// </summary>
    public bool Search(in Footprint car, Street asphalt, LaneLine laneLine, Neighbour[] near, int count, Aim aim,
        float centreSide, float roadHalf, float margin, int mostOpened, FoundWay way, float wall = float.PositiveInfinity, float backOut = 0f)
    {
        way.Clear();
        Opened = 0;
        street = asphalt;
        lane = laneLine;
        if (lane.count < 3)
            return false;
        street.Around(car.x, car.z, Reach + 10f);
        CollectThings(car, near, count, margin);
        if (wall < 5f)
            AddWall(car, Math.Max(0.02f, wall));
        edgeSlack = Math.Max(0f, CornersBeyond(car.x, car.z, car.dirX, car.dirZ) + 0.01f);

        int startLane = lane.Nearest(car.x, car.z, 0);
        Project(car.x, car.z, ref startLane, out float startAlong, out float startSide);
        LookAlongLane(startAlong);
        bool backwards = aim == Aim.BackOut;
        float goalAlong = backwards ? startAlong - backOut : aim == Aim.OnLane ? startAlong : BeyondObstacle(startAlong);
        if (float.IsInfinity(goalAlong) && !RoomFrom(startAlong + LeastGain))
            return false;                                      // taken as far as we look: nowhere to go
        float side = Math.Sign(centreSide), goalAcross = 0f;
        if (backwards)
        {
            // In to the kerb with 0.2 m to spare, as far as a car gets sideways while it backs up so far; at least onto the lane line.
            float room = roadHalf - Math.Abs(centreSide) - OutlineCheck.HalfWidth - 0.2f;
            goalAcross = -side * Math.Max(0f, Math.Min(room, 0.2f * backOut - side * startSide));
            FillEstimate(car.x, car.z, goalAlong - 4f, goalAlong, goalAcross);
        }
        else
        {
            float from = float.IsInfinity(goalAlong) ? startAlong + Reach : goalAlong;
            FillEstimate(car.x, car.z, from - 1f, from + 12f, 0f);
        }
        EmptyStreet empty = EmptyStreet.For(centreSide, roadHalf);

        states = 0;
        heapCount = 0;
        Array.Clear(cellState, 0, cellState.Length);
        originX = car.x - Cell * 256f;
        originZ = car.z - Cell * 256f;
        float rearX = car.x - car.dirX * OutlineCheck.RearAxle, rearZ = car.z - car.dirZ * OutlineCheck.RearAxle;
        float startHeading = Wrap((float)Math.Atan2(car.dirX, car.dirZ) * CellsPerRadian);
        for (int i = 0; i < lane.count; i++)
            laneHeading[i] = (float)Math.Atan2(lane.dirX[i], lane.dirZ[i]) * CellsPerRadian;
        Push(NewState(rearX, rearZ, car.dirX, car.dirZ, startHeading, 0f, SpaceAt(car.x, car.z, car.dirX, car.dirZ, out _, out _), -1, -1, startLane, CellOf(rearX, rearZ, startHeading, false)), 0f);

        float overCentre = Math.Abs(centreSide) - OutlineCheck.HalfWidth + 0.2f;   // our side is 0.2 m over the centre line
        int found = -1, bestPart = -1;
        float bestPartValue = 0f;
        while (heapCount > 0 && Opened < mostOpened)
        {
            int s = Pop();
            if (stateDone[s])
                continue;
            stateDone[s] = true;
            Opened++;
            float x = stateX[s], z = stateZ[s], dirX = stateDirX[s], dirZ = stateDirZ[s];
            bool wasBack = stateArc[s] >= 5;

            // Arrived? On our lane line, facing along it, with 3 m free ahead.
            int at = stateLane[s];
            Project(x + dirX * OutlineCheck.RearAxle, z + dirZ * OutlineCheck.RearAxle, ref at, out float along, out float across);
            float straight = dirX * lane.dirX[at] + dirZ * lane.dirZ[at];
            if (backwards && straight >= 0.978f && along <= goalAlong + 0.3f && Math.Abs(across - goalAcross) <= 0.3f)
            {
                found = s;
                break;
            }
            if (!backwards && !wasBack && straight > 0.94f && s != 0)
            {
                if (straight >= 0.978f && Math.Abs(across) <= 0.4f && along >= goalAlong && FreeRun(along) >= 3f)
                {
                    found = s;
                    break;
                }
                float value = along - startAlong - 0.2f * stateCost[s];
                if (across * side < overCentre - 0.2f && along - startAlong >= LeastGain && value > bestPartValue && GoodToStop(x, z, dirX, dirZ))
                {
                    bestPart = s;
                    bestPartValue = value;
                }
            }

            for (int arc = 0; arc < 10; arc++)
            {
                int wheel = arc % 5;
                bool back = arc >= 5;
                bool change = stateArc[s] >= 0 && back != wasBack;
                float ahead = back ? -arcAhead[wheel] : arcAhead[wheel], right = arcSide[wheel], sin = back ? -arcSin[wheel] : arcSin[wheel];
                float nx = x + dirX * ahead + dirZ * right, nz = z + dirZ * ahead - dirX * right;
                float ndx = dirX * arcCos[wheel] + dirZ * sin, ndz = dirZ * arcCos[wheel] - dirX * sin;
                float heading = Wrap(stateHeading[s] + (back ? -arcTurn[wheel] : arcTurn[wheel]));
                int cell = CellOf(nx, nz, heading, back);
                if (cell < 0)
                    continue;
                int slot = Slot(cell);
                int known = cellState[slot] - 1;
                if (known >= 0 && stateDone[known])
                    continue;
                float cost = stateCost[s] + ArcLength * (back ? BackwardsCost : 1f) + (change ? ChangeCost : 0f);
                if (known >= 0 && stateCost[known] <= cost)
                    continue;                                  // (the small extras below can only add)
                float cx = nx + ndx * OutlineCheck.RearAxle, cz = nz + ndz * OutlineCheck.RearAxle;
                float space = SpaceAt(cx, cz, ndx, ndz, out float beyondMargin, out float inSwing);
                if (beyondMargin < 0f)
                    continue;
                float outside = CornersBeyond(cx, cz, ndx, ndz);
                if (outside > edgeSlack)
                    continue;
                int nl = stateLane[s];
                Project(cx, cz, ref nl, out along, out across);
                if (along < startAlong - 13f - backOut || along > startAlong + Reach + 5f)
                    continue;
                if (stateArc[s] >= 0)
                    cost += WheelCost * Math.Abs(arcTan[wheel] - arcTan[stateArc[s] % 5]) / FullLock;
                if (beyondMargin < CloseRange)
                    cost += CloseCost * ArcLength * (1f - beyondMargin / CloseRange);
                cost += SwingCost * ArcLength * inSwing;
                if (across * side > overCentre)
                    cost += OncomingCost * ArcLength;
                if (outside > 0f)
                    cost += KerbCost * ArcLength;
                if (known >= 0 && stateCost[known] <= cost)
                    continue;
                float estimate = backwards ? BackwardsCost * Estimate(cx, cz) : Math.Max(Estimate(cx, cz),
                    empty.Cost(across, ndx * lane.dirZ[nl] - ndz * lane.dirX[nl], Wrap(heading - laneHeading[nl]), back));
                if (estimate > 900f)
                    continue;
                if (states == MostStates || heapCount == MostStates)
                    break;
                int n = NewState(nx, nz, ndx, ndz, heading, cost, space, s, (sbyte)arc, nl, cell);
                cellState[slot] = n + 1;
                Push(n, cost + Eagerness * estimate);
            }
        }

        way.partial = found < 0 && bestPart >= 0 && aim == Aim.BeyondObstacle;
        if (way.partial)
            found = bestPart;
        if (found < 0)
            return false;
        Trace(found, way, centreSide);
        return true;
    }

    // ---- What is in the way ----

    private void CollectThings(in Footprint car, Neighbour[] near, int count, float margin)
    {
        thingCount = 0;
        for (int k = 0; k < count && thingCount < MostThings; k++)
        {
            float vx = near[k].velocityX, vz = near[k].velocityZ;
            float dx = near[k].box.x - car.x, dz = near[k].box.z - car.z;
            if (vx * vx + vz * vz > 0.09f || dx * dx + dz * dz > 60f * 60f)
                continue;                                      // on the move, or out of reach
            things[thingCount] = near[k].box;
            // Whoever is nearer already must only not come nearer still.
            float wanted = near[k].onFoot ? Math.Max(margin, 0.5f) : near[k].vehicle ? Math.Max(margin, 0.15f) : margin;
            thingSwing[thingCount] = near[k].vehicle && margin >= 0.15f ? TailSwing * near[k].box.halfLength : 0f;   // (not when there is no way otherwise)
            thingMargin[thingCount] = Math.Min(wanted, OutlineCheck.NotNearer(Footprint.Gap(car, near[k].box)));
            thingReach[thingCount] = 2.57f + (float)Math.Sqrt(near[k].box.halfLength * near[k].box.halfLength + near[k].box.halfWidth * near[k].box.halfWidth) + Math.Max(wanted + Math.Max(CloseRange, thingSwing[thingCount]), FoundWay.RoomyFrom);
            thingCount++;
        }
    }

    /// <summary>Something solid across our front: as wide as we are, since nothing more is known of it.</summary>
    private void AddWall(in Footprint car, float metres)
    {
        if (thingCount == MostThings)
            return;
        Footprint box = car;
        box.halfLength = 0.1f;
        box.x += (OutlineCheck.HalfLength + metres + 0.1f) * car.dirX;
        box.z += (OutlineCheck.HalfLength + metres + 0.1f) * car.dirZ;
        things[thingCount] = box;
        thingMargin[thingCount] = Math.Min(0.15f, OutlineCheck.NotNearer(metres));
        thingSwing[thingCount] = 0f;
        thingReach[thingCount++] = 2.57f + 1f + FoundWay.RoomyFrom;
    }

    /// <summary>
    /// Free space round our outline at a place (9 = nobody near), how much of it is left beyond the margins, and how far we are
    /// (0 to 1) where the tail of a vehicle comes out that sets off.
    /// </summary>
    private float SpaceAt(float cx, float cz, float dirX, float dirZ, out float beyondMargin, out float inSwing)
    {
        float least = 9f;
        beyondMargin = 9f;
        inSwing = 0f;
        Footprint us = default;
        us.x = cx; us.z = cz; us.dirX = dirX; us.dirZ = dirZ; us.halfLength = OutlineCheck.HalfLength; us.halfWidth = OutlineCheck.HalfWidth;
        for (int k = 0; k < thingCount; k++)
        {
            float dx = things[k].x - cx, dz = things[k].z - cz;
            if (dx * dx + dz * dz > thingReach[k] * thingReach[k])
                continue;
            float gap = Footprint.Gap(us, things[k]);
            if (gap < least)
                least = gap;
            if (gap - thingMargin[k] < beyondMargin)
                beyondMargin = gap - thingMargin[k];
            if (gap - thingMargin[k] < thingSwing[k])
                inSwing = Math.Max(inSwing, 1f - (gap - thingMargin[k]) / thingSwing[k]);
        }
        return least;
    }

    /// <summary>A place (rear axle) on the asphalt with two metres free straight ahead: enough to pull out again from there.</summary>
    private bool GoodToStop(float rearX, float rearZ, float dirX, float dirZ)
    {
        const float ahead = OutlineCheck.RearAxle + 2f;
        SpaceAt(rearX + ahead * dirX, rearZ + ahead * dirZ, dirX, dirZ, out float beyondMargin, out _);
        return beyondMargin >= 0f && CornersBeyond(rearX + OutlineCheck.RearAxle * dirX, rearZ + OutlineCheck.RearAxle * dirZ, dirX, dirZ) <= 0.05f;
    }

    private float CornersBeyond(float cx, float cz, float dirX, float dirZ)
    {
        float ax = dirX * OutlineCheck.HalfLength, az = dirZ * OutlineCheck.HalfLength;
        float bx = dirZ * OutlineCheck.HalfWidth, bz = -dirX * OutlineCheck.HalfWidth;
        return Math.Max(Math.Max(street.Beyond(cx + ax + bx, cz + az + bz), street.Beyond(cx + ax - bx, cz + az - bz)),
            Math.Max(street.Beyond(cx - ax + bx, cz - az + bz), street.Beyond(cx - ax - bx, cz - az - bz)));
    }

    // ---- Our lane line ----

    private const int LaneSteps = (int)(2f * Reach) + 24;         // every half metre from 2 m behind the start
    private readonly bool[] laneFree = new bool[LaneSteps];
    private readonly float[] laneHeading = new float[LaneLine.Most];
    private float laneFrom;

    private void Project(float px, float pz, ref int at, out float along, out float across)
    {
        at = lane.Nearest(px, pz, at);
        float dx = px - lane.x[at], dz = pz - lane.z[at];
        along = lane.along[at] + dx * lane.dirX[at] + dz * lane.dirZ[at];
        across = dx * lane.dirZ[at] - dz * lane.dirX[at];
    }

    /// <summary>Where along the lane line our outline would fit.</summary>
    private void LookAlongLane(float startAlong)
    {
        laneFrom = startAlong - 2f;
        int i = 0;
        for (int k = 0; k < LaneSteps; k++)
        {
            float along = laneFrom + 0.5f * k;
            while (i + 2 < lane.count && lane.along[i + 1] < along)
                i++;
            float t = (along - lane.along[i]) / Math.Max(0.01f, lane.along[i + 1] - lane.along[i]);
            if (t < 0f || t > 1.01f)
            {
                laneFree[k] = false;                               // before its start or past its end
                continue;
            }
            float dirX = lane.dirX[i] + t * (lane.dirX[i + 1] - lane.dirX[i]), dirZ = lane.dirZ[i] + t * (lane.dirZ[i + 1] - lane.dirZ[i]);
            float length = (float)Math.Sqrt(dirX * dirX + dirZ * dirZ);
            SpaceAt(lane.x[i] + t * (lane.x[i + 1] - lane.x[i]), lane.z[i] + t * (lane.z[i + 1] - lane.z[i]), dirX / length, dirZ / length, out float beyondMargin, out _);
            laneFree[k] = beyondMargin >= 0f;
        }
    }

    /// <summary>Metres our outline could go on along the lane line from a place on it.</summary>
    private float FreeRun(float along)
    {
        int k = Math.Max(0, (int)Math.Ceiling((along - laneFrom) * 2f));
        int from = k;
        while (k < LaneSteps && laneFree[k])
            k++;
        return (k - from) * 0.5f;
    }

    /// <summary>The first place along the lane line, past whatever is on it, where our outline has 3 m free again; none within reach: far away.</summary>
    private float BeyondObstacle(float startAlong)
    {
        int k = 4;                                                 // our own place
        while (k < LaneSteps && laneFree[k] && k < 4 + 24)
            k++;                                                   // free up to here, at most 12 m
        if (k == 4 + 24)
            return startAlong + 3f;                                // nothing on the lane line: just get going along it
        for (; k < 4 + (int)(2f * Reach); k++)
            if (laneFree[k] && FreeRun(laneFrom + 0.5f * k) >= 3f)
                return laneFrom + 0.5f * k;
        return float.PositiveInfinity;
    }

    /// <summary>
    /// The first place along the route, from `from` metres on, where our outline has 3 m free on the lane line; infinity when
    /// there is none within 40 m. For passes the car begins while rolling.
    /// </summary>
    public float FreeFrom(in Footprint car, LaneLine laneLine, Neighbour[] near, int count, float margin, float from)
    {
        lane = laneLine;
        CollectThings(car, near, count, margin);
        int at = lane.Nearest(car.x, car.z, 0);
        Project(car.x, car.z, ref at, out float startAlong, out _);
        LookAlongLane(startAlong);
        for (int k = Math.Max(4, (int)Math.Ceiling((from - laneFrom) * 2f)); k < LaneSteps - 6; k++)
            if (laneFree[k] && FreeRun(laneFrom + 0.5f * k) >= 3f)
                return laneFrom + 0.5f * k;
        return float.PositiveInfinity;
    }

    private const float LeastGain = 6f;                            // metres a way that does not get beyond everything must gain

    private bool RoomFrom(float along)
    {
        for (int k = Math.Max(0, (int)((along - laneFrom) * 2f)); k < LaneSteps; k++)
            if (laneFree[k])
                return true;
        return false;
    }

    // ---- Estimate of what is left: the shortest way for a point as wide as the car, by a flood from the goal ----

    private const float FloodCell = 0.5f;
    private const int FloodSize = 200;                             // 100 m square round the car
    private readonly float[] flood = new float[FloodSize * FloodSize];
    private const float NotSeen = -1f, NoRoom = -2f;
    private float floodX, floodZ;

    /// <summary>The goal: our lane line between two places along the route, moved sideways by `across`.</summary>
    private void FillEstimate(float carX, float carZ, float from, float to, float across)
    {
        floodX = carX - FloodSize * FloodCell * 0.5f;
        floodZ = carZ - FloodSize * FloodCell * 0.5f;
        for (int i = 0; i < flood.Length; i++)
            flood[i] = NotSeen;
        heapCount = 0;
        for (int i = 0; i < lane.count; i++)
        {
            int c = lane.along[i] < from || lane.along[i] > to ? -1 : FloodIndex(lane.x[i] + across * lane.dirZ[i], lane.z[i] - across * lane.dirX[i]);
            if (c < 0 || flood[c] == 0f)
                continue;
            flood[c] = 0f;
            Push(c, 0f);
        }
        int car = FloodIndex(carX, carZ);
        float furthest = 1000f;
        while (heapCount > 0)
        {
            float here = heapCost[1];
            int c = Pop(), cx = c % FloodSize, cz = c / FloodSize;
            if (here > flood[c])
                continue;                                          // reached on a shorter way meanwhile
            if (here > furthest)
                break;
            if (c == car)
                furthest = here + 15f;                             // room to back up is known now
            for (int k = 0; k < 8; k++)
            {
                int nx = cx + stepX[k], nz = cz + stepZ[k];
                if (nx < 0 || nz < 0 || nx >= FloodSize || nz >= FloodSize)
                    continue;
                int n = nz * FloodSize + nx;
                float there = here + (k < 4 ? FloodCell : FloodCell * 1.4142f), known = flood[n];
                if (known == NotSeen && !PointFits(floodX + (nx + 0.5f) * FloodCell, floodZ + (nz + 0.5f) * FloodCell))
                    flood[n] = NoRoom;
                else if (known == NotSeen || known > there + 0.001f)
                {
                    if (heapCount == MostStates)
                        return;
                    flood[n] = there;
                    Push(n, there);
                }
            }
        }
        heapCount = 0;
    }

    private static readonly int[] stepX = { 1, -1, 0, 0, 1, 1, -1, -1 }, stepZ = { 0, 0, 1, -1, 1, -1, 1, -1 };

    /// <summary>Could the middle of the car be here at all, whichever way it stands? (With half a cell of doubt in its favour.)</summary>
    private bool PointFits(float px, float pz)
    {
        const float half = OutlineCheck.HalfWidth - 0.3f;
        if (street.Beyond(px, pz, half) > edgeSlack - half)
            return false;
        for (int k = 0; k < thingCount; k++)
        {
            float dx = px - things[k].x, dz = pz - things[k].z;
            float along = Math.Max(0f, Math.Abs(dx * things[k].dirX + dz * things[k].dirZ) - things[k].halfLength);
            float across = Math.Max(0f, Math.Abs(dx * things[k].dirZ - dz * things[k].dirX) - things[k].halfWidth);
            float keep = half + thingMargin[k];
            if (keep > 0f && along * along + across * across < keep * keep)
                return false;
        }
        return true;
    }

    private int FloodIndex(float px, float pz)
    {
        int cx = (int)((px - floodX) / FloodCell), cz = (int)((pz - floodZ) / FloodCell);
        return cx < 0 || cz < 0 || cx >= FloodSize || cz >= FloodSize ? -1 : cz * FloodSize + cx;
    }

    private float Estimate(float px, float pz)
    {
        int c = FloodIndex(px, pz);
        float value = c >= 0 ? flood[c] : -1f;
        return value >= 0f ? 0.92f * value : 1000f;                // the flood goes in eighths of a turn: up to 8% long; not reached = no way from there
    }

    // ---- Bookkeeping ----

    private static float Wrap(float heading) => heading < 0f ? heading + Headings : heading >= Headings ? heading - Headings : heading;

    private int CellOf(float x, float z, float heading, bool back)
    {
        int cx = (int)((x - originX) / Cell), cz = (int)((z - originZ) / Cell);
        if (cx < 0 || cz < 0 || cx >= 512 || cz >= 512)
            return -1;
        return (((cx << 9) | cz) * Headings + (int)(heading + 0.5f) % Headings) * 2 + (back ? 1 : 0);
    }

    private int Slot(int cell)
    {
        int slot = (int)((uint)cell * 2654435761u >> 15);
        while (cellState[slot] != 0 && stateCell[cellState[slot] - 1] != cell)
            slot = (slot + 1) & (cellState.Length - 1);
        return slot;
    }

    private int NewState(float x, float z, float dirX, float dirZ, float heading, float cost, float space, int from, sbyte arc, int laneAt, int cell)
    {
        int n = states++;
        stateX[n] = x; stateZ[n] = z; stateDirX[n] = dirX; stateDirZ[n] = dirZ; stateHeading[n] = heading;
        stateCost[n] = cost; stateSpace[n] = space;
        stateFrom[n] = from; stateArc[n] = arc; stateLane[n] = laneAt; stateCell[n] = cell;
        stateDone[n] = false;
        return n;
    }

    private void Push(int state, float cost)
    {
        int i = ++heapCount;
        while (i > 1 && heapCost[i >> 1] > cost)
        {
            heapCost[i] = heapCost[i >> 1];
            heapState[i] = heapState[i >> 1];
            i >>= 1;
        }
        heapCost[i] = cost;
        heapState[i] = state;
    }

    private int Pop()
    {
        int top = heapState[1];
        float cost = heapCost[heapCount];
        int state = heapState[heapCount--];
        int i = 1;
        while (2 * i <= heapCount)
        {
            int child = 2 * i;
            if (child < heapCount && heapCost[child + 1] < heapCost[child])
                child++;
            if (heapCost[child] >= cost)
                break;
            heapCost[i] = heapCost[child];
            heapState[i] = heapState[child];
            i = child;
        }
        heapCost[i] = cost;
        heapState[i] = state;
        return top;
    }

    private readonly int[] chain = new int[FoundWay.Most / 2];
    private int pointLane;

    private void Trace(int end, FoundWay way, float centreSide)
    {
        int n = 0;
        for (int s = end; s >= 0 && n < chain.Length; s = stateFrom[s])
            chain[n++] = s;
        for (int i = n - 1; i >= 0; i--)
        {
            int s = chain[i];
            bool back = stateArc[s] >= 5;
            if (i < n - 1)
            {
                // the middle of the arc as well, so that the points lie a quarter of a metre apart
                int p = chain[i + 1];
                float tan = arcTan[stateArc[s] % 5], x = stateX[p], z = stateZ[p], dx = stateDirX[p], dz = stateDirZ[p];
                OutlineCheck.Move(ref x, ref z, ref dx, ref dz, back ? -0.5f * ArcLength : 0.5f * ArcLength, tan);
                AddPoint(way, x, z, dx, dz, back, Math.Min(stateSpace[p], stateSpace[s]), tan, centreSide);
                AddPoint(way, stateX[s], stateZ[s], stateDirX[s], stateDirZ[s], back, stateSpace[s], tan, centreSide);
            }
            else
                AddPoint(way, stateX[s], stateZ[s], stateDirX[s], stateDirZ[s], false, stateSpace[s], 0f, centreSide);
        }
    }

    private void AddPoint(FoundWay way, float x, float z, float dirX, float dirZ, bool back, float space, float tan, float centreSide)
    {
        int at = way.Count > 0 ? pointLane : lane.Nearest(x, z, 0);
        Project(x + dirX * OutlineCheck.RearAxle, z + dirZ * OutlineCheck.RearAxle, ref at, out float along, out float across);
        pointLane = at;
        float cos = Math.Abs(dirX * lane.dirX[at] + dirZ * lane.dirZ[at]), sin = Math.Abs(dirX * lane.dirZ[at] - dirZ * lane.dirX[at]);
        float over = across * Math.Sign(centreSide) - Math.Abs(centreSide) + cos * OutlineCheck.HalfWidth + sin * OutlineCheck.HalfLength;
        way.Add(x, z, dirX, dirZ, tan, back, space, along, across, over);
    }

    // ---- Second estimate: what it costs to get onto the lane line on this street if it were empty ----

    /// <summary>Works out the table for one width of street beforehand, so that the first search in it is not slow.</summary>
    public static void Prepare(float centreSide, float roadHalf) => EmptyStreet.For(centreSide, roadHalf);

    /// <summary>
    /// Cost of getting onto the lane line and facing along it, by sideways place and heading, on an empty straight street with
    /// kerbs. Worked out once per width of street. It tells the search what a turn round costs, which the flood cannot.
    /// </summary>
    private sealed class EmptyStreet
    {
        private const float SideStep = 0.2f;
        private static readonly List<EmptyStreet> known = new List<EmptyStreet>();
        private float centreSide, roadHalf, lowest;
        private int sides;
        private float[] cost;

        public static EmptyStreet For(float centreSide, float roadHalf)
        {
            centreSide = (float)Math.Round(centreSide * 4f) / 4f;
            roadHalf = (float)Math.Round(roadHalf * 4f) / 4f;
            foreach (EmptyStreet e in known)
                if (e.centreSide == centreSide && e.roadHalf == roadHalf)
                    return e;
            var made = new EmptyStreet { centreSide = centreSide, roadHalf = roadHalf };
            made.Work();
            known.Add(made);
            return made;
        }

        private void Work()
        {
            // Rear axle from kerb to kerb; a cell is out when a corner would be off the asphalt.
            lowest = centreSide - roadHalf;
            sides = (int)(2f * roadHalf / SideStep) + 1;
            cost = new float[sides * Headings * 2];
            const float turn = 2f * (float)Math.PI / Headings;
            var length = new[] { 0.5f, turn * OutlineCheck.Wheelbase / HalfLock, turn * OutlineCheck.Wheelbase / HalfLock, turn * OutlineCheck.Wheelbase / FullLock, turn * OutlineCheck.Wheelbase / FullLock };
            var move = new float[Headings * 10];
            for (int h = 0; h < Headings; h++)
                for (int arc = 0; arc < 10; arc++)
                {
                    int w = arc % 5;
                    float metres = arc >= 5 ? -length[w] : length[w];
                    float half = w == 0 ? 0f : (w % 2 == 1 ? -0.5f : 0.5f) * turn * (arc >= 5 ? -1f : 1f);
                    move[h * 10 + arc] = metres * (float)Math.Sin(h * turn + half);
                }
            for (int i = 0; i < sides; i++)
                for (int h = 0; h < Headings; h++)
                {
                    float sin = (float)Math.Sin(h * turn), cos = (float)Math.Cos(h * turn), side = lowest + i * SideStep;
                    float front = side + (OutlineCheck.HalfLength + OutlineCheck.RearAxle) * sin, rear = side - (OutlineCheck.HalfLength - OutlineCheck.RearAxle) * sin;
                    float wide = OutlineCheck.HalfWidth * Math.Abs(cos);
                    bool fits = Math.Min(front, rear) - wide >= lowest - 0.05f && Math.Max(front, rear) + wide <= centreSide + roadHalf + 0.05f;
                    bool there = cos > 0.978f && Math.Abs(side + OutlineCheck.RearAxle * sin) <= 0.4f;
                    cost[Index(i, h, false)] = !fits ? 2000f : there ? 0f : 1000f;
                    cost[Index(i, h, true)] = !fits ? 2000f : there ? ChangeCost : 1000f;
                }
            for (int sweep = 0; sweep < 200; sweep++)
            {
                float change = 0f;
                for (int k = 0; k < sides * Headings; k++)
                {
                    int i = sweep % 2 == 0 ? k / Headings : sides - 1 - k / Headings, h = k % Headings;
                    for (int back = 0; back < 2; back++)
                    {
                        int at = Index(i, h, back == 1);
                        float best = cost[at];
                        if (best > 1500f)
                            continue;
                        for (int arc = 0; arc < 10; arc++)
                        {
                            int w = arc % 5;
                            int turned = w == 0 ? 0 : (w % 2 == 1 ? -1 : 1) * (arc >= 5 ? -1 : 1);
                            float next = At(lowest + i * SideStep + move[h * 10 + arc], (h + turned + Headings) % Headings, arc >= 5);
                            next += length[w] * (arc >= 5 ? BackwardsCost : 1f) + (arc >= 5 != (back == 1) ? ChangeCost : 0f);
                            if (next < best)
                                best = next;
                        }
                        change = Math.Max(change, cost[at] - best);
                        cost[at] = best;
                    }
                }
                if (change < 0.01f)
                    break;
            }
        }

        private int Index(int side, int heading, bool back) => (side * Headings + heading) * 2 + (back ? 1 : 0);

        private float At(float side, int heading, bool back)
        {
            float s = (side - lowest) / SideStep;
            int i = (int)s;
            if (s < 0f || i + 1 >= sides)
                return 2000f;
            float a = cost[Index(i, heading, back)], b = cost[Index(i + 1, heading, back)];
            if (a > 900f || b > 900f)
                return s - i < 0.5f ? a : b;
            return a + (s - i) * (b - a);
        }

        /// <summary>Cost from here (our centre `across` metres right of the lane line; heading against the lane in cells, and its sine); 0 when the table does not know.</summary>
        public float Cost(float across, float sin, float heading, bool back)
        {
            int h = (int)heading;
            float t = heading - h, side = across - OutlineCheck.RearAxle * sin;
            float a = At(side, h % Headings, back), b = At(side, (h + 1) % Headings, back);
            if (a > 900f || b > 900f)
                return Math.Min(a, b) > 900f ? 0f : Math.Min(a, b);
            return a + t * (b - a);
        }
    }
}
