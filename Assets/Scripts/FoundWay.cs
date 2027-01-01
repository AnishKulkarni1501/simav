using System;

/// <summary>
/// A way for our car as WayRound found it: the rear axle every quarter of a metre, forwards and backwards. It knows how to
/// steer along it, how fast, and what our outline would meet on the rest of it.
/// </summary>
public sealed class FoundWay
{
    public const int Most = 1024;
    public int Count { get; private set; }
    /// <summary>Ends in our own lane, but not beyond everything that is in the way.</summary>
    public bool partial;

    // Point i is reached from point i - 1 with this wheel angle (its tangent, + = right), forwards or backwards.
    public readonly float[] x = new float[Most], z = new float[Most], dirX = new float[Most], dirZ = new float[Most], tan = new float[Most];
    public readonly bool[] back = new bool[Most];
    public readonly float[] space = new float[Most];   // smallest free space to anything that stands there
    public readonly float[] along = new float[Most];   // our centre along the route, metres
    public readonly float[] side = new float[Most];    // our centre, metres to the right of the lane line
    public readonly float[] over = new float[Most];    // how far our outline reaches over the centre line of the road

    public const float Spacing = 0.25f;
    private const float Tight = 6f / 3.6f, Close = 9.5f / 3.6f, Roomy = 12f / 3.6f, Sharp = 8f / 3.6f, Backing = 5f / 3.6f;   // m/s
    private const float TightBelow = 0.4f;             // free space on the narrower side below which it is tight,
    public const float RoomyFrom = 0.5f;               // and from which there is room to spare
    private const float Settle = 1.3f;                 // metres in which the car comes back onto the way
    public const float ThingMargin = 0.05f;
    private const float PersonMargin = 0.3f;

    public void Clear()
    {
        Count = 0;
        partial = false;
    }

    public void Add(float px, float pz, float dx, float dz, float tangent, bool backwards, float free, float metres, float right, float overCentre)
    {
        if (Count == Most)
            return;
        x[Count] = px; z[Count] = pz; dirX[Count] = dx; dirZ[Count] = dz; tan[Count] = tangent;
        back[Count] = backwards; space[Count] = free; along[Count] = metres; side[Count] = right; over[Count] = overCentre;
        Count++;
    }

    /// <summary>Metres along the route from the start of the way to its end.</summary>
    public float Gain => Count > 0 ? along[Count - 1] - along[0] : 0f;

    /// <summary>The last point before the next change of direction (or the end), from point `at` on.</summary>
    public int PieceEnd(int at)
    {
        int end = Math.Min(at + 1, Count - 1);
        while (end + 1 < Count && back[end + 1] == back[end])
            end++;
        return end;
    }

    /// <summary>
    /// Wheel angle (its tangent) that keeps the car on the way or brings it back: the angle the way was made with, plus a
    /// correction for being beside it and for pointing off it. Moves `at`, the last point passed, on; never past a change
    /// of direction. `rest`: metres to there; `beside`: metres the rear axle is to the right of the way.
    /// </summary>
    public float SteerTan(in Footprint car, ref int at, out float rest, out float beside)
    {
        float rx = car.x - car.dirX * OutlineCheck.RearAxle, rz = car.z - car.dirZ * OutlineCheck.RearAxle;
        int end = PieceEnd(at);
        while (at + 1 < end && Left(at + 1, rx, rz) <= 0f)
            at++;
        int next = Math.Min(at + 1, Count - 1);
        float left = Left(next, rx, rz), sign = back[next] ? -1f : 1f;
        rest = left + (end - next) * Spacing;
        beside = (rx - x[next]) * dirZ[next] - (rz - z[next]) * dirX[next];
        // The way still turns by left * tan / wheelbase up to the next point.
        float off = car.dirX * dirZ[next] - car.dirZ * dirX[next] + sign * left * tan[next] / OutlineCheck.Wheelbase;
        float angle = tan[next] - OutlineCheck.Wheelbase * (beside / (Settle * Settle) + sign * 2f * off / Settle);
        return Math.Max(-OutlineCheck.FullLockTan, Math.Min(OutlineCheck.FullLockTan, angle));
    }

    /// <summary>Metres still to drive to a point, measured along the way at that point (below zero: passed).</summary>
    private float Left(int i, float rx, float rz)
    {
        float ahead = (x[i] - rx) * dirX[i] + (z[i] - rz) * dirZ[i];
        return back[i] ? -ahead : ahead;
    }

    /// <summary>Speed (m/s) for the metre and a half after a point: slow where it is tight, where the wheels are far over, and backwards.</summary>
    public float SpeedAt(int at)
    {
        float speed = Roomy;
        for (int i = Math.Min(at + 1, Count - 1); i < Count && i <= at + 6; i++)
            speed = Math.Min(speed, back[i] ? Backing : space[i] < TightBelow ? Tight : Math.Abs(tan[i]) > 0.3f ? Sharp : space[i] < RoomyFrom ? Close : Roomy);
        return speed;
    }

    /// <summary>Seconds the car needs from one point to another: a second to get going and one for every change of direction are included.</summary>
    public float Seconds(int from, int to, float mostSpeed)
    {
        float seconds = 1f;
        for (int i = from + 1; i <= to; i++)
        {
            seconds += Spacing / Math.Min(mostSpeed, SpeedAt(i - 1));
            if (i > from + 1 && back[i] != back[i - 1])
                seconds += 1f;
        }
        return seconds;
    }

    private static readonly float[] margins = new float[256];

    /// <summary>
    /// The exact check along the rest of the way: how many metres the car gets from where it stands now, steering as SteerTan
    /// does, before its outline touches somebody (at most `horizon`; -1 for `hit` when nobody). Forwards and backwards alike,
    /// and beyond the end of the way along the lane line. `comingMargin`: metres kept to vehicles that come towards us.
    /// </summary>
    public float FreeDistance(in Footprint car, int at, LaneLine lane, Neighbour[] near, int count, float horizon, float comingMargin, out int hit)
    {
        for (int k = 0; k < count; k++)
            margins[k] = OutlineCheck.MarginNow(car, near[k].box, near[k].onFoot ? PersonMargin :
                near[k].vehicle && near[k].velocityX * car.dirX + near[k].velocityZ * car.dirZ < -0.3f ? comingMargin : ThingMargin);
        Footprint us = car;
        float x = car.x - car.dirX * OutlineCheck.RearAxle, z = car.z - car.dirZ * OutlineCheck.RearAxle, seconds = 0f;
        hit = -1;
        for (float done = 0f; done < horizon; done += OutlineCheck.Step)
        {
            float tangent = SteerTan(us, ref at, out float rest, out _);
            if (rest < 0.5f * OutlineCheck.Step)
            {
                at = PieceEnd(at);
                if (at >= Count - 1)
                    return partial ? horizon : done + OutlineCheck.FreeDistance(us, SpeedAt(at), lane, lane.Nearest(us.x, us.z, 0),
                        side[at], 0f, 1f, false, near, count, horizon - done, out hit, seconds);
                seconds += 1f;
                tangent = SteerTan(us, ref at, out rest, out _);
            }
            bool backwards = back[Math.Min(at + 1, Count - 1)];
            OutlineCheck.Move(ref x, ref z, ref us.dirX, ref us.dirZ, backwards ? -OutlineCheck.Step : OutlineCheck.Step, tangent);
            us.x = x + us.dirX * OutlineCheck.RearAxle;
            us.z = z + us.dirZ * OutlineCheck.RearAxle;
            seconds += OutlineCheck.Step / SpeedAt(at);
            hit = OutlineCheck.Touches(us, near, count, margins, seconds, backwards);
            if (hit >= 0)
                return done;
        }
        return horizon;
    }
}
