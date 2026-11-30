using UnityEngine;

/// <summary>
/// Pedestrians and animals on and beside the road:
///  * Wander  - market crowds walking between random spots in an area (including the road);
///  * Cross   - jaywalkers / animals crossing back and forth between two points; careful ones
///              wait for a gap, careless ones just go; cows may stop in the middle of the road;
///  * Patrol  - walking a loop of points (sidewalks);
///  * Idle    - vendors and road workers who stay put;
///  * Ambush  - hidden (e.g. in front of a stopped bus) until the ego car approaches, then
///              steps out across its path ("pedestrian hiding behind a bus").
/// Nobody walks into a moving vehicle: they stop if one is right in front of them.
/// </summary>
public class StreetWalker : MonoBehaviour
{
    public enum Mode { Wander, Cross, Patrol, Idle, Ambush }

    public Mode mode = Mode.Cross;
    public ActorKind kind = ActorKind.Pedestrian;
    public float walkSpeed = 1.3f;
    public float hurrySpeed = 2.2f;
    [Range(0f, 1f)] public float carefulness = 0.5f;
    [Tooltip("Chance (per crossing) of stopping in the middle of the road for a while (cows).")]
    [Range(0f, 1f)] public float standInRoadChance;
    public Vector2 waitSeconds = new Vector2(2f, 8f);
    public float halfLength = 0.3f, halfWidth = 0.3f;

    [Header("Points")]
    public Vector3[] points;
    [Tooltip("Wander area (world-space bounds, y ignored).")]
    public Bounds area;

    [Header("Ambush")]
    public float triggerDistance = 28f;

    [Header("Animation")]
    public Animator animator;
    [Tooltip("Procedural bob for models without a walk animation (animals).")]
    public float bobHeight;
    public float bobRate = 6f;
    public Transform model;

    public TrafficActor Actor => actor;

    private TrafficActor actor;
    private int index;
    private Vector3 target;
    private float waitUntil;
    private bool waiting = true;
    private bool standingInRoad;
    private bool resumingFromMiddle;
    private bool ambushTriggered;
    private float ambushReadyAt;
    private Vector3 lastPosition;
    private Vector3 modelBase;
    private float groundY;
    private float closestToTarget = float.PositiveInfinity;
    private float lastProgressTime;

    void Start()
    {
        actor = TrafficWorld.Register(transform, kind, halfLength, halfWidth, this);
        groundY = transform.position.y;
        groundY = GroundAt(transform.position);
        transform.position = new Vector3(transform.position.x, groundY, transform.position.z);
        if (model != null)
            modelBase = model.localPosition;
        lastPosition = transform.position;
        target = transform.position;
        waitUntil = Time.time + Random.Range(0f, waitSeconds.y);
        if (mode == Mode.Wander)
            target = RandomPointInArea();
    }

    void OnDestroy() => TrafficWorld.Unregister(actor);

    // Physics step, not rendered frame: walkers draw from the shared random stream and move by dt, so
    // per-frame updates made seeded scenarios play out differently from run to run.
    void FixedUpdate()
    {
        float dt = Time.deltaTime;
        float speed = 0f;

        switch (mode)
        {
            case Mode.Idle:
                break;
            case Mode.Wander:
                speed = StepTowards(dt, walkSpeed, () => { target = RandomPointInArea(); return true; });
                break;
            case Mode.Patrol:
                speed = StepTowards(dt, walkSpeed, () => { index = (index + 1) % points.Length; target = points[index]; return true; });
                break;
            case Mode.Cross:
                speed = UpdateCross(dt);
                break;
            case Mode.Ambush:
                speed = UpdateAmbush(dt);
                break;
        }

        Vector3 moved = transform.position - lastPosition;
        actor.velocity = moved / Mathf.Max(dt, 0.0001f);
        lastPosition = transform.position;
        Animate(speed);
    }

    /// <summary>Walk towards `target`; when there (and the pause is over) ask `next` for a new target.</summary>
    private float StepTowards(float dt, float speed, System.Func<bool> next)
    {
        if (waiting)
        {
            if (Time.time < waitUntil)
                return 0f;
            waiting = false;
            next();
            closestToTarget = float.PositiveInfinity;
            lastProgressTime = Time.time;
        }
        Vector3 to = target - transform.position;
        to.y = 0f;
        if (to.magnitude < 0.3f)
        {
            waiting = true;
            waitUntil = Time.time + Random.Range(waitSeconds.x, waitSeconds.y);
            return 0f;
        }
        // Boxed in by vehicles and getting nowhere: pick somewhere else to go.
        if (to.magnitude < closestToTarget - 0.5f)
        {
            closestToTarget = to.magnitude;
            lastProgressTime = Time.time;
        }
        else if (Time.time - lastProgressTime > 10f && mode != Mode.Cross)
        {
            next();
            closestToTarget = float.PositiveInfinity;
            lastProgressTime = Time.time;
            return 0f;
        }
        Vector3 direction = SidestepIfBlocked(to.normalized);
        if (direction == Vector3.zero)
            return 0f;
        float step = Mathf.Min(speed * dt, to.magnitude);
        Vector3 position = transform.position + direction * step;
        position.y = GroundAt(position);
        transform.SetPositionAndRotation(position, Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(direction), 8f * dt));
        return speed;
    }

    private float UpdateCross(float dt)
    {
        if (points == null || points.Length < 2)
            return 0f;
        if (waiting)
        {
            if (Time.time < waitUntil)
                return 0f;
            Vector3 next = points[(index + 1) % points.Length];
            // Careful walkers wait for a gap; careless ones (and most animals) just go.
            if (Random.value < carefulness && TrafficApproaching(transform.position, next))
            {
                waitUntil = Time.time + 0.5f;
                return 0f;
            }
            waiting = false;
            index = (index + 1) % points.Length;
            target = points[index];
            // Only decide to stop mid-road when setting off from the kerb, not when resuming.
            standingInRoad = !resumingFromMiddle && Random.value < standInRoadChance;
            resumingFromMiddle = false;
        }

        if (standingInRoad)
        {
            Vector3 mid = (points[(index + points.Length - 1) % points.Length] + target) * 0.5f;
            Vector3 toMid = mid - transform.position;
            toMid.y = 0f;
            if (toMid.magnitude < 0.4f)
            {
                standingInRoad = false;
                resumingFromMiddle = true;
                waitUntil = Time.time + Random.Range(10f, 30f);   // a cow parked in the lane
                waiting = true;
                index = (index + points.Length - 1) % points.Length;   // resume towards the same target
                return 0f;
            }
            return Walk(dt, mid, walkSpeed);
        }
        return StepTowards(dt, walkSpeed, () => true);
    }

    private float UpdateAmbush(float dt)
    {
        if (points == null || points.Length < 2)
            return 0f;
        TrafficActor ego = Ego();
        if (!ambushTriggered)
        {
            if (Time.time < ambushReadyAt || ego == null)
                return 0f;
            Vector3 toMe = transform.position - ego.Position;
            toMe.y = 0f;
            bool approaching = Vector3.Dot(ego.velocity, toMe) > 1f;
            if (approaching && toMe.magnitude < triggerDistance)
            {
                ambushTriggered = true;
                target = points[1];
            }
            return 0f;
        }

        Vector3 to = target - transform.position;
        to.y = 0f;
        if (to.magnitude < 0.3f)
        {
            // Across: wait until the ego car is well past, then slip back to the hiding spot.
            if (ego != null && Vector3.Distance(ego.Position, transform.position) > 60f)
            {
                transform.position = new Vector3(points[0].x, GroundAt(points[0]), points[0].z);
                ambushTriggered = false;
                ambushReadyAt = Time.time + 20f;
            }
            return 0f;
        }
        return Walk(dt, target, hurrySpeed);
    }

    private float Walk(float dt, Vector3 destination, float speed)
    {
        Vector3 to = destination - transform.position;
        to.y = 0f;
        Vector3 direction = SidestepIfBlocked(to.normalized);
        if (direction == Vector3.zero)
            return 0f;
        Vector3 position = transform.position + direction * Mathf.Min(speed * dt, to.magnitude);
        position.y = GroundAt(position);
        transform.SetPositionAndRotation(position, Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(direction), 8f * dt));
        return speed;
    }

    /// <summary>Height of the walkable surface under `position` (road, kerb, sidewalk), ignoring moving things.</summary>
    private float GroundAt(Vector3 position)
    {
        float best = float.PositiveInfinity, y = groundY;
        foreach (RaycastHit hit in Physics.RaycastAll(position + Vector3.up * 2f, Vector3.down, 4f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider.attachedRigidbody != null || hit.collider.transform.IsChildOf(transform))
                continue;
            // Kerbs (20 cm) can be stepped up; tables, carts and barriers cannot.
            if (hit.point.y > transform.position.y + 0.4f)
                continue;
            if (hit.distance < best)
            {
                best = hit.distance;
                y = hit.point.y;
            }
        }
        return y;
    }

    /// <summary>
    /// Direction to walk this frame: zero (wait) for a moving vehicle right in front, a sideways
    /// step along a stopped vehicle (people walk round parked or queued cars), else unchanged.
    /// </summary>
    private Vector3 SidestepIfBlocked(Vector3 direction)
    {
        TrafficWorld.FindLeader(transform.position, direction, 0f, halfWidth + 0.2f, 3f, halfLength, this, out float gap, out TrafficActor leader);
        // The strip ahead misses a car whose nose corner we are about to clip while crossing in
        // front of it (dogs and shoppers walked into stopped cars): check the footprints too.
        TrafficActor touching = VehicleAtNextStep(direction);
        if (touching != null && (leader == null || !(leader.IsVehicle || leader.kind == ActorKind.Static)))
        {
            leader = touching;
            gap = 0f;
        }
        if (leader == null || !(leader.IsVehicle || leader.kind == ActorKind.Static))
            return direction;
        bool moving = leader.velocity.sqrMagnitude > 0.5f;
        if (moving)
            return gap < 1.2f ? Vector3.zero : direction;
        // Keep a berth (more for a long animal, whose body swings as it turns).
        if (gap > 0.4f + halfLength * 0.5f)
            return direction;
        // Walk towards whichever end of the stopped vehicle is nearer, drifting away from its side.
        Vector3 along = leader.transform != null ? leader.transform.forward : Vector3.Cross(Vector3.up, direction);
        along.y = 0f;
        along.Normalize();
        Vector3 offset = transform.position - leader.Position;
        offset.y = 0f;
        Vector3 across = Vector3.Cross(Vector3.up, along);
        Vector3 away = across * Mathf.Sign(Vector3.Dot(offset, across));
        return ((Vector3.Dot(offset, along) >= 0f ? along : -along) + away * 0.6f).normalized;
    }

    /// <summary>A vehicle whose footprint (plus a small berth) the next half-metre step would enter.</summary>
    private TrafficActor VehicleAtNextStep(Vector3 direction)
    {
        Vector3 next = transform.position + direction * (0.5f + halfLength * 0.5f);
        foreach (TrafficActor other in TrafficWorld.Actors)
        {
            if (!other.IsVehicle || other.transform == null || other.owner == (object)this)
                continue;
            Vector3 offset = next - other.Position;
            offset.y = 0f;
            if (offset.sqrMagnitude > 64f)
                continue;
            Vector3 forward = other.Forward;
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            if (Mathf.Abs(Vector3.Dot(offset, forward)) < other.halfLength + halfWidth + 0.35f &&
                Mathf.Abs(Vector3.Dot(offset, right)) < other.halfWidth + halfWidth + 0.35f)
                return other;
        }
        return null;
    }

    /// <summary>Any vehicle that would reach the crossing line within ~4 s.</summary>
    private bool TrafficApproaching(Vector3 from, Vector3 to)
    {
        Vector3 mid = (from + to) * 0.5f;
        foreach (TrafficActor other in TrafficWorld.Actors)
        {
            if (!other.IsVehicle || other.transform == null)
                continue;
            Vector3 toCrossing = mid - other.Position;
            toCrossing.y = 0f;
            float distance = toCrossing.magnitude;
            if (distance > 45f)
                continue;
            float closing = Vector3.Dot(other.velocity, toCrossing.normalized);
            if (distance < 8f || (closing > 1f && distance / closing < 4f))
                return true;
        }
        return false;
    }

    private Vector3 RandomPointInArea()
    {
        return new Vector3(Random.Range(area.min.x, area.max.x), groundY, Random.Range(area.min.z, area.max.z));
    }

    private static TrafficActor Ego()
    {
        foreach (TrafficActor actor in TrafficWorld.Actors)
            if (actor.kind == ActorKind.Ego)
                return actor;
        return null;
    }

    private void Animate(float speed)
    {
        if (animator != null)
            animator.speed = speed > 0.05f ? speed / Mathf.Max(walkSpeed, 0.1f) : 0f;
        if (model != null && bobHeight > 0f)
        {
            float bob = speed > 0.05f ? Mathf.Abs(Mathf.Sin(Time.time * bobRate)) * bobHeight : 0f;
            model.localPosition = modelBase + Vector3.up * bob;
        }
    }
}
