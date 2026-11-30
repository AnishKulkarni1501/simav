using UnityEngine;

/// <summary>
/// Traffic vehicle that drives a closed loop baked onto a lane centreline (by the
/// Test Town builder). It moves along the path by distance, so it can never leave
/// its lane, and slows down / stops when anything (another vehicle, the ego car)
/// is in front of it.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
public class LaneLoopVehicle : MonoBehaviour
{
    [Tooltip("Closed loop of world positions along the lane centre (last point connects to the first).")]
    public Vector3[] path;
    public float speedKph = 25f;
    [Tooltip("Where on the loop (metres from the first point) this vehicle starts.")]
    public float startDistance;
    [Tooltip("Stop if something is closer than this in front of the bumper.")]
    public float stopGap = 5f;
    public float acceleration = 2.5f;
    public float braking = 7f;
    [Tooltip("Half the vehicle length, so the obstacle ray starts at the front bumper.")]
    public float halfLength = 2.2f;

    public float SpeedKph => speed * 3.6f;

    private float[] cumulative;
    private float loopLength;
    private float distance;
    private float speed;
    private Rigidbody body;

    void Start()
    {
        body = GetComponent<Rigidbody>();
        body.isKinematic = true;
        body.interpolation = RigidbodyInterpolation.Interpolate;
        if (path == null || path.Length < 2)
        {
            enabled = false;
            return;
        }

        cumulative = new float[path.Length + 1];
        for (int i = 1; i <= path.Length; i++)
            cumulative[i] = cumulative[i - 1] + Vector3.Distance(path[i - 1], path[i % path.Length]);
        loopLength = cumulative[path.Length];
        distance = Mathf.Repeat(startDistance, loopLength);
        speed = speedKph / 3.6f;
        Place();
    }

    void FixedUpdate()
    {
        float dt = Time.fixedDeltaTime;
        float target = speedKph / 3.6f;
        float gap = GapAhead(stopGap + 4f + speed * 2.5f);
        if (gap < stopGap)
            target = 0f;
        else if (!float.IsInfinity(gap))
            target *= Mathf.InverseLerp(stopGap, stopGap + 4f + speed * 2.5f, gap);

        speed = Mathf.MoveTowards(speed, target, (target < speed ? braking : acceleration) * dt);
        distance = Mathf.Repeat(distance + speed * dt, loopLength);
        Place();
    }

    private void Place()
    {
        Vector3 position = Sample(distance);
        Vector3 ahead = Sample(distance + 3f) - Sample(distance - 1f);
        ahead.y = 0f;
        Quaternion rotation = ahead.sqrMagnitude > 0.001f ? Quaternion.LookRotation(ahead.normalized, Vector3.up) : transform.rotation;
        if (body != null && Application.isPlaying)
        {
            body.MovePosition(position);
            body.MoveRotation(rotation);
        }
        else
        {
            transform.SetPositionAndRotation(position, rotation);
        }
    }

    private Vector3 Sample(float at)
    {
        at = Mathf.Repeat(at, loopLength);
        int low = 0, high = path.Length;
        while (high - low > 1)
        {
            int mid = (low + high) / 2;
            if (cumulative[mid] <= at) low = mid;
            else high = mid;
        }
        float segment = cumulative[low + 1] - cumulative[low];
        float t = segment > 0f ? (at - cumulative[low]) / segment : 0f;
        return Vector3.Lerp(path[low], path[(low + 1) % path.Length], t);
    }

    /// <summary>Free distance in front of the bumper (infinity if clear within range).</summary>
    private float GapAhead(float range)
    {
        Vector3 forward = transform.forward;
        Vector3 origin = transform.position + Vector3.up * 0.9f + forward * halfLength;
        float nearest = float.PositiveInfinity;
        foreach (RaycastHit hit in Physics.RaycastAll(origin, forward, range, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider.transform.IsChildOf(transform))
                continue;
            nearest = Mathf.Min(nearest, hit.distance);
        }
        return nearest;
    }

    void OnDrawGizmosSelected()
    {
        if (path == null)
            return;
        Gizmos.color = Color.yellow;
        for (int i = 0; i < path.Length; i++)
            Gizmos.DrawLine(path[i] + Vector3.up * 0.3f, path[(i + 1) % path.Length] + Vector3.up * 0.3f);
    }
}
