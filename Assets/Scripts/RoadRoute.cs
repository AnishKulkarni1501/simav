using System.Collections.Generic;
using Barmetler.RoadSystem;
using UnityEngine;

/// <summary>
/// A drivable path along the MB Road System network, offset into a driving lane.
/// Built with RoadSystem.FindPath through each goal in order, resampled every
/// couple of metres, and tracked with a forward-only progress index so a vehicle can
/// ask for a look-ahead point (pure-pursuit steering) and the curvature ahead.
/// </summary>
public class RoadRoute
{
    private const float Spacing = 2f;
    private const float ProgressSearchMetres = 30f;

    private readonly List<Vector3> points = new List<Vector3>();
    private readonly List<Vector3> tangents = new List<Vector3>();
    private readonly List<float> cumulative = new List<float>();
    private readonly List<int> goalPointIndices = new List<int>();
    private int progressIndex;

    /// <summary>How many of the planned goals the vehicle has passed.</summary>
    public int GoalsPassed
    {
        get
        {
            int passed = 0;
            foreach (int index in goalPointIndices)
            {
                if (index <= progressIndex + 3)
                    passed++;
            }
            return passed;
        }
    }

    public int PointCount => points.Count;
    public float Length => cumulative.Count > 0 ? cumulative[cumulative.Count - 1] : 0f;
    public float DistanceTravelled => progressIndex < cumulative.Count ? cumulative[progressIndex] : Length;
    public float RemainingDistance => Mathf.Max(0f, Length - DistanceTravelled);
    public Vector3 Destination => points.Count > 0 ? points[points.Count - 1] : Vector3.zero;
    public IReadOnlyList<Vector3> Points => points;

    /// <summary>
    /// Plans a route from start through the goals. laneOffset is the distance from the
    /// road centreline to the lane centre; keepLeft picks the side of the road.
    /// Returns null if the road system cannot connect the points.
    /// </summary>
    public static RoadRoute Plan(Vector3 start, IList<Vector3> goals, float laneOffset, bool keepLeft)
    {
        RoadSystem system = RoadNetwork.System;
        if (system == null || goals == null || goals.Count == 0)
            return null;

        var raw = new List<Vector3>();
        Vector3 from = start;
        foreach (Vector3 goal in goals)
        {
            List<Bezier.OrientedPoint> path;
            try
            {
                path = system.FindPath(from, goal, stepSize: 1f, minDstToRoadToConnect: 40f);
            }
            catch (System.Exception exception)
            {
                Debug.LogWarning($"RoadRoute: path finding failed: {exception.Message}");
                return null;
            }
            if (path == null || path.Count < 2)
                return null;
            foreach (Bezier.OrientedPoint point in path)
            {
                if (raw.Count == 0 || (raw[raw.Count - 1] - point.position).sqrMagnitude > 0.04f)
                    raw.Add(point.position);
            }
            from = goal;
        }

        var route = new RoadRoute();
        route.Build(raw, laneOffset, keepLeft ? -1f : 1f);
        if (route.points.Count < 2)
            return null;

        // Where each goal lands on the path (closest point, searching forward from the previous goal).
        int searchFrom = 0;
        foreach (Vector3 goal in goals)
        {
            int best = searchFrom;
            float bestDistance = float.PositiveInfinity;
            for (int i = searchFrom; i < route.points.Count; i++)
            {
                float distance = FlatSqrDistance(route.points[i], goal);
                if (distance < bestDistance)
                {
                    best = i;
                    bestDistance = distance;
                }
            }
            route.goalPointIndices.Add(best);
            searchFrom = best;
        }
        return route;
    }

    private void Build(List<Vector3> centreline, float laneOffset, float side)
    {
        // Path finding turns at intersection centres with sharp corners. Straighten the
        // centreline into segments, offset each into the lane, and round every corner with a
        // circular arc that starts at the junction edge: the vehicle keeps its lane up to the
        // junction and arcs into the matching lane of the new road, instead of cutting across
        // the kerb-side lane early (as a moving-average smoothing did).
        List<Vector3> corners = MergeShortSegments(Simplify(centreline, 0.35f), 8f);
        List<Vector3> lane = LanePath(corners, laneOffset, side);

        // Resample evenly.
        var even = new List<Vector3> { lane[0] };
        float carry = 0f;
        for (int i = 1; i < lane.Count; i++)
        {
            Vector3 a = lane[i - 1], b = lane[i];
            float segment = Vector3.Distance(a, b);
            if (segment < 0.0001f)
                continue;
            float t = Spacing - carry;
            while (t <= segment)
            {
                even.Add(Vector3.Lerp(a, b, t / segment));
                t += Spacing;
            }
            carry = segment - (t - Spacing);
        }
        if ((even[even.Count - 1] - lane[lane.Count - 1]).sqrMagnitude > 0.25f)
            even.Add(lane[lane.Count - 1]);

        for (int i = 0; i < even.Count; i++)
        {
            Vector3 tangent = even[Mathf.Min(i + 1, even.Count - 1)] - even[Mathf.Max(i - 1, 0)];
            tangent.y = 0f;
            tangent = tangent.sqrMagnitude > 0.0001f ? tangent.normalized : (tangents.Count > 0 ? tangents[i - 1] : Vector3.forward);
            points.Add(even[i]);
            tangents.Add(tangent);
            cumulative.Add(i == 0 ? 0f : cumulative[i - 1] + Vector3.Distance(points[i - 1], points[i]));
        }
    }

    /// <summary>Ramer-Douglas-Peucker: the corners of a polyline, within `tolerance` metres.</summary>
    private static List<Vector3> Simplify(List<Vector3> line, float tolerance)
    {
        var keep = new bool[line.Count];
        keep[0] = keep[line.Count - 1] = true;
        var stack = new Stack<(int, int)>();
        stack.Push((0, line.Count - 1));
        while (stack.Count > 0)
        {
            (int first, int last) = stack.Pop();
            Vector3 a = Flat(line[first]), b = Flat(line[last]);
            float worst = 0f;
            int index = -1;
            for (int i = first + 1; i < last; i++)
            {
                Vector3 p = Flat(line[i]);
                Vector3 ab = b - a;
                float t = ab.sqrMagnitude > 0.0001f ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
                float distance = Vector3.Distance(p, a + ab * t);
                if (distance > worst)
                {
                    worst = distance;
                    index = i;
                }
            }
            if (index >= 0 && worst > tolerance)
            {
                keep[index] = true;
                stack.Push((first, index));
                stack.Push((index, last));
            }
        }
        var result = new List<Vector3>();
        for (int i = 0; i < line.Count; i++)
            if (keep[i])
                result.Add(line[i]);
        return result;
    }

    private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

    /// <summary>
    /// Path finding enters and leaves a junction through its anchors, which leaves short
    /// kinked segments around the centre; each would cap the turn's arc. Replace an interior
    /// segment shorter than `minLength` and its two corners by one corner where the
    /// neighbouring segments' lines meet (or its midpoint when they are parallel).
    /// </summary>
    private static List<Vector3> MergeShortSegments(List<Vector3> corners, float minLength)
    {
        var result = new List<Vector3>(corners);
        bool merged = true;
        while (merged && result.Count > 3)
        {
            merged = false;
            for (int i = 1; i + 2 < result.Count; i++)
            {
                if (Vector3.Distance(Flat(result[i]), Flat(result[i + 1])) >= minLength)
                    continue;
                Vector3 p = Flat(result[i - 1]), a = Flat(result[i]) - p;
                Vector3 q = Flat(result[i + 2]), b = Flat(result[i + 1]) - q;
                Vector3 meet = (result[i] + result[i + 1]) * 0.5f;
                float cross = a.x * b.z - a.z * b.x;
                if (Mathf.Abs(cross) > 0.0001f)
                {
                    // p + a t = q + b u
                    Vector3 qp = q - p;
                    float t = (qp.x * b.z - qp.z * b.x) / cross;
                    Vector3 hit = p + a * t;
                    // Only when the meeting point stays near the short segment (not a far-off miter).
                    if (Vector3.Distance(hit, Flat(meet)) < minLength * 1.5f)
                        meet = new Vector3(hit.x, meet.y, hit.z);
                }
                result[i] = meet;
                result.RemoveAt(i + 1);
                merged = true;
                break;
            }
        }
        return result;
    }

    /// <summary>
    /// The lane path for a corner polyline: segments shifted `laneOffset` to `side` (-1 left),
    /// corners rounded. A junction turn's arc starts where the junction box begins (the road's
    /// half-width out from the centre): radius about junction - offset on the inside of the turn
    /// (keep-left left turns) and junction + offset on the outside (right turns, which then go
    /// round the junction centre). Gentle bends get a 20 m radius.
    /// </summary>
    private static List<Vector3> LanePath(List<Vector3> corners, float laneOffset, float side)
    {
        int n = corners.Count;
        var directions = new Vector3[n - 1];
        var lengths = new float[n - 1];
        for (int k = 0; k < n - 1; k++)
        {
            Vector3 d = Flat(corners[k + 1] - corners[k]);
            lengths[k] = d.magnitude;
            directions[k] = lengths[k] > 0.0001f ? d / lengths[k] : (k > 0 ? directions[k - 1] : Vector3.forward);
        }
        Vector3 Shift(int k) => Vector3.Cross(Vector3.up, directions[k]) * side * laneOffset;

        var lane = new List<Vector3> { corners[0] + Shift(0) };
        for (int i = 1; i < n - 1; i++)
        {
            Vector3 a = directions[i - 1], b = directions[i];
            float angle = Vector3.Angle(a, b);
            Vector3 c = corners[i];
            if (angle < 3f)
            {
                lane.Add(c + (Shift(i - 1) + Shift(i)) * 0.5f);
                continue;
            }
            angle = Mathf.Min(angle, 170f);
            // Where the two shifted lines meet.
            Vector3 vertex = c + (Shift(i - 1) + Shift(i)) / (1f + Vector3.Dot(a, b));
            bool rightTurn = Vector3.Cross(a, b).y > 0f;
            bool inside = rightTurn == (side > 0f);
            float half = Mathf.Tan(angle * 0.5f * Mathf.Deg2Rad);
            float tangent;
            if (angle >= 45f)
            {
                // The junction box is sized for the wider of the two roads.
                float junction = Mathf.Max(RoadHalfWidthNear(c - a * 15f), RoadHalfWidthNear(c + b * 15f)) + 0.5f;
                tangent = Mathf.Max(2f, inside ? junction - laneOffset : junction + laneOffset);
            }
            else
            {
                tangent = 20f * half;
            }
            // Leave room for the neighbouring corners' arcs.
            float before = i - 1 == 0 ? lengths[i - 1] - 1f : lengths[i - 1] * 0.5f;
            float after = i + 1 == n - 1 ? lengths[i] - 1f : lengths[i] * 0.5f;
            tangent = Mathf.Clamp(tangent, 0.5f, Mathf.Max(0.5f, Mathf.Min(before, after)));
            float radius = tangent / half;

            Vector3 start = vertex - a * tangent;
            Vector3 inward = Vector3.Cross(Vector3.up, a) * (rightTurn ? 1f : -1f);
            Vector3 centre = start + inward * radius;
            float signedAngle = rightTurn ? angle : -angle;
            int steps = Mathf.Max(2, Mathf.CeilToInt(radius * angle * Mathf.Deg2Rad / 0.5f));
            for (int s = 0; s <= steps; s++)
                lane.Add(centre + Quaternion.AngleAxis(signedAngle * s / steps, Vector3.up) * (start - centre));
        }
        lane.Add(corners[n - 1] + Shift(n - 2));
        return lane;
    }

    private static float RoadHalfWidthNear(Vector3 position) =>
        RoadNetwork.TryGetRoadInfo(position, out _, out float half, out _) ? half : RoadNetwork.RoadHalfWidth;

    /// <summary>Advances the progress index to the closest point ahead (never moves backwards).</summary>
    public void UpdateProgress(Vector3 position)
    {
        if (points.Count == 0)
            return;
        int best = progressIndex;
        float bestDistance = FlatSqrDistance(points[progressIndex], position);
        int searchEnd = Mathf.Min(points.Count - 1, progressIndex + Mathf.CeilToInt(ProgressSearchMetres / Spacing));
        for (int i = progressIndex + 1; i <= searchEnd; i++)
        {
            float distance = FlatSqrDistance(points[i], position);
            if (distance < bestDistance)
            {
                best = i;
                bestDistance = distance;
            }
        }
        progressIndex = best;
    }

    /// <summary>Point on the path roughly `lookahead` metres beyond the current progress.</summary>
    public Vector3 LookaheadPoint(float lookahead)
    {
        if (points.Count == 0)
            return Vector3.zero;
        float target = DistanceTravelled + lookahead;
        for (int i = progressIndex; i < points.Count; i++)
        {
            if (cumulative[i] >= target)
                return points[i];
        }
        return points[points.Count - 1];
    }

    /// <summary>Signed sideways distance from the path (positive = vehicle is right of it).</summary>
    public float LateralError(Vector3 position)
    {
        if (points.Count == 0)
            return 0f;
        Vector3 offset = position - points[progressIndex];
        offset.y = 0f;
        return Vector3.Dot(offset, Vector3.Cross(Vector3.up, tangents[progressIndex]));
    }

    /// <summary>Largest heading change (degrees) along the next `distance` metres.</summary>
    public float TurnAngleAhead(float distance)
    {
        if (points.Count < 2)
            return 0f;
        Vector3 start = tangents[progressIndex];
        float maxAngle = 0f;
        float limit = DistanceTravelled + distance;
        for (int i = progressIndex + 1; i < points.Count && cumulative[i] <= limit; i++)
            maxAngle = Mathf.Max(maxAngle, Vector3.Angle(start, tangents[i]));
        return maxAngle;
    }

    public Vector3 TangentAtProgress => tangents.Count > 0 ? tangents[progressIndex] : Vector3.forward;

    /// <summary>Route points from the current progress up to `maxDistance` ahead, with their distance and direction.</summary>
    public IEnumerable<(Vector3 point, float distance, Vector3 tangent)> PointsAhead(float maxDistance)
    {
        float start = DistanceTravelled;
        for (int i = progressIndex; i < points.Count; i++)
        {
            float d = cumulative[i] - start;
            if (d > maxDistance)
                yield break;
            yield return (points[i], d, tangents[i]);
        }
    }

    /// <summary>
    /// Copies the path into `line`, from `before` points behind the place nearest to `position` (which can lie behind the
    /// progress, as that never goes back) and a few points straight on past the destination. Returns the progress in it.
    /// </summary>
    public int CopyTo(LaneLine line, Vector3 position, int before)
    {
        line.Clear();
        if (points.Count < 2)
            return 0;
        int nearest = progressIndex;
        while (nearest > 0 && FlatSqrDistance(points[nearest - 1], position) < FlatSqrDistance(points[nearest], position))
            nearest--;
        int from = Mathf.Max(0, nearest - before), last = points.Count - 1;
        for (int i = from; i <= last && line.count < LaneLine.Most; i++)
            line.Add(points[i].x, points[i].z, tangents[i].x, tangents[i].z, cumulative[i]);
        for (float on = Spacing; on <= 14f && line.count < LaneLine.Most; on += Spacing)
            line.Add(points[last].x + tangents[last].x * on, points[last].z + tangents[last].z * on, tangents[last].x, tangents[last].z, cumulative[last] + on);
        return Mathf.Min(progressIndex - from, line.count - 1);
    }

    /// <summary>Road direction at the point `lookahead` metres ahead.</summary>
    public Vector3 TangentAt(float lookahead)
    {
        if (points.Count == 0)
            return Vector3.forward;
        float target = DistanceTravelled + lookahead;
        for (int i = progressIndex; i < points.Count; i++)
            if (cumulative[i] >= target)
                return tangents[i];
        return tangents[tangents.Count - 1];
    }

    public bool IsComplete(Vector3 position, float radius)
    {
        return points.Count == 0 || (RemainingDistance < radius && FlatSqrDistance(Destination, position) < radius * radius * 4f);
    }

    private static float FlatSqrDistance(Vector3 a, Vector3 b)
    {
        a.y = 0f;
        b.y = 0f;
        return (a - b).sqrMagnitude;
    }

    public void DrawGizmos(Color color)
    {
        Gizmos.color = color;
        for (int i = Mathf.Max(1, progressIndex); i < points.Count; i++)
            Gizmos.DrawLine(points[i - 1] + Vector3.up * 0.3f, points[i] + Vector3.up * 0.3f);
    }
}
