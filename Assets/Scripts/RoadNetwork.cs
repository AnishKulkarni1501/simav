using System.Collections.Generic;
using Barmetler.RoadSystem;
using UnityEngine;

/// <summary>
/// Shared helpers for the MB Road System: material classification, a one-time
/// measurement of the drivable road width, and a geometric "is this point on the
/// road" test that does not depend on wheel-contact materials.
/// </summary>
public static class RoadNetwork
{
    public enum Surface { Unknown, Road, Sidewalk, Other }

    private const float FallbackHalfWidth = 7f;   // 4 lanes x 3.5 m / 2
    private static RoadSystem cachedSystem;
    private static float cachedHalfWidth = -1f;

    public static RoadSystem System
    {
        get
        {
            if (cachedSystem == null)
                cachedSystem = Object.FindFirstObjectByType<RoadSystem>();
            return cachedSystem;
        }
    }

    /// <summary>Half-width (m) of the asphalt, excluding sidewalks. Measured once by raycasting.</summary>
    public static float RoadHalfWidth
    {
        get
        {
            if (cachedHalfWidth < 0f)
                cachedHalfWidth = MeasureRoadHalfWidth(System);
            return cachedHalfWidth;
        }
    }

    /// <summary>Lane width when the asphalt carries two lanes in each direction.</summary>
    public static float LaneWidth => RoadHalfWidth * 0.5f;

    public static Surface Classify(string materialName)
    {
        if (string.IsNullOrWhiteSpace(materialName) || materialName == "Unknown")
            return Surface.Unknown;
        string name = materialName.Trim().ToLowerInvariant();
        const string instanceSuffix = " (instance)";
        if (name.EndsWith(instanceSuffix))
            name = name.Substring(0, name.Length - instanceSuffix.Length);
        if (name == "road" || name == "asphalt" || name == "rs_road_mat" || name.StartsWith("road_") ||
            name.Contains("asphalt") || name.Contains("road"))
            return Surface.Road;
        if (name.Contains("concrete") || name.Contains("sidewalk") || name.Contains("curb") || name.Contains("kerb"))
            return Surface.Sidewalk;
        return Surface.Other;
    }

    /// <summary>Material name of the submesh hit at a raycast point (handles multi-material road meshes).</summary>
    public static string MaterialAt(RaycastHit hit)
    {
        Collider collider = hit.collider;
        if (collider == null)
            return "Unknown";
        Renderer renderer = collider.GetComponent<Renderer>();
        if (renderer == null)
            renderer = collider.GetComponentInParent<Renderer>();
        if (renderer == null)
            return "Unknown";

        Material[] materials = renderer.sharedMaterials;
        if (materials == null || materials.Length == 0)
            return "Unknown";
        if (materials.Length == 1)
            return materials[0] != null ? materials[0].name : "Unknown";
        if (!(collider is MeshCollider meshCollider) || meshCollider.sharedMesh == null || hit.triangleIndex < 0)
            return "Unknown";

        int subMesh = SubMeshIndex(meshCollider.sharedMesh, hit.triangleIndex);
        return subMesh >= 0 && subMesh < materials.Length && materials[subMesh] != null
            ? materials[subMesh].name
            : "Unknown";
    }

    public static int SubMeshIndex(Mesh mesh, int triangleIndex)
    {
        if (mesh == null || triangleIndex < 0)
            return -1;
        long firstTriangle = 0;
        for (int subMesh = 0; subMesh < mesh.subMeshCount; subMesh++)
        {
            long triangleCount = mesh.GetIndexCount(subMesh) / 3;
            if (triangleIndex >= firstTriangle && triangleIndex < firstTriangle + triangleCount)
                return subMesh;
            firstTriangle += triangleCount;
        }
        return -1;
    }

    /// <summary>Surface directly below a world point (raycast down, ignoring triggers).</summary>
    public static Surface SurfaceBelow(Vector3 point, Transform ignore = null)
    {
        Vector3 origin = point + Vector3.up * 3f;
        RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, 8f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        float nearest = float.PositiveInfinity;
        RaycastHit best = default;
        foreach (RaycastHit hit in hits)
        {
            if ((ignore != null && hit.collider.transform.IsChildOf(ignore)) || hit.collider.attachedRigidbody != null)
                continue;
            if (hit.distance < nearest)
            {
                nearest = hit.distance;
                best = hit;
            }
        }
        return float.IsInfinity(nearest) ? Surface.Unknown : Classify(MaterialAt(best));
    }

    /// <summary>
    /// Distance (m) from a point to the nearest road centreline, and whether the point is
    /// inside an intersection. Returns false when there is no road system.
    /// </summary>
    public static bool TryGetRoadDistance(Vector3 position, out float centrelineDistance, out bool insideIntersection)
    {
        centrelineDistance = float.PositiveInfinity;
        insideIntersection = false;
        RoadSystem system = System;
        if (system == null || system.Roads == null)
            return false;

        centrelineDistance = system.GetMinDistance(position, 2f, 1f, out _, out _, out _);
        if (system.Intersections != null)
        {
            foreach (Intersection intersection in system.Intersections)
            {
                if (intersection == null)
                    continue;
                Vector3 offset = intersection.transform.position - position;
                offset.y = 0f;
                if (offset.magnitude <= intersection.Radius + RoadHalfWidth * 0.5f)
                {
                    insideIntersection = true;
                    break;
                }
            }
        }
        return true;
    }

    private static readonly Dictionary<Road, float> roadHalfWidths = new Dictionary<Road, float>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetCaches()
    {
        cachedSystem = null;
        cachedHalfWidth = -1f;
        roadHalfWidths.Clear();
    }

    /// <summary>
    /// Like TryGetRoadDistance, plus the asphalt half-width of that particular road (narrow
    /// residential streets are narrower than the main 4-lane roads).
    /// </summary>
    public static bool TryGetRoadInfo(Vector3 position, out float centrelineDistance, out float halfWidth, out bool insideIntersection)
    {
        halfWidth = RoadHalfWidth;
        centrelineDistance = float.PositiveInfinity;
        insideIntersection = false;
        RoadSystem system = System;
        if (system == null || system.Roads == null)
            return false;
        centrelineDistance = system.GetMinDistance(position, 2f, 1f, out Road road, out _, out _);
        if (road != null)
            halfWidth = HalfWidthOf(road);
        TryGetRoadDistance(position, out _, out insideIntersection);
        return true;
    }

    public static float HalfWidthOf(Road road)
    {
        if (road == null)
            return RoadHalfWidth;
        if (roadHalfWidths.TryGetValue(road, out float cached))
            return cached;
        float width = RoadHalfWidth;
        Bezier.OrientedPoint[] points = road.GetEvenlySpacedPoints(10f);
        if (points != null && points.Length >= 3)
        {
            float best = 0f;
            foreach (float fraction in new[] { 0.3f, 0.5f, 0.7f })
            {
                Bezier.OrientedPoint point = points[Mathf.Clamp(Mathf.RoundToInt((points.Length - 1) * fraction), 0, points.Length - 1)].ToWorldSpace(road.transform);
                Vector3 forward = point.forward;
                forward.y = 0f;
                if (forward.sqrMagnitude < 0.01f)
                    continue;
                Vector3 right = Vector3.Cross(Vector3.up, forward.normalized);
                best = Mathf.Max(best, Mathf.Min(MeasureSide(point.position, right), MeasureSide(point.position, -right)));
            }
            if (best > 1f)
                width = best;
        }
        roadHalfWidths[road] = width;
        return width;
    }

    private static float MeasureRoadHalfWidth(RoadSystem system)
    {
        if (system == null || system.Roads == null || system.Roads.Length == 0)
            return FallbackHalfWidth;

        var samples = new List<float>();
        foreach (Road road in system.Roads)
        {
            if (road == null)
                continue;
            Bezier.OrientedPoint[] points = road.GetEvenlySpacedPoints(10f);
            if (points == null || points.Length < 3)
                continue;
            Bezier.OrientedPoint point = points[points.Length / 2].ToWorldSpace(road.transform);
            Vector3 forward = point.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.01f)
                continue;
            Vector3 right = Vector3.Cross(Vector3.up, forward.normalized);

            float width = Mathf.Min(MeasureSide(point.position, right), MeasureSide(point.position, -right));
            if (width > 1f)
                samples.Add(width);
        }

        if (samples.Count == 0)
            return FallbackHalfWidth;
        samples.Sort();
        float measured = samples[samples.Count / 2];
        Debug.Log($"RoadNetwork: measured drivable half-width {measured:F2} m from {samples.Count} roads.");
        return measured;
    }

    private static float MeasureSide(Vector3 centre, Vector3 direction)
    {
        const float step = 0.25f;
        for (float offset = 0f; offset <= 20f; offset += step)
        {
            if (SurfaceBelow(centre + direction * offset) != Surface.Road)
                return Mathf.Max(0f, offset - step * 0.5f);
        }
        return 20f;
    }
}
