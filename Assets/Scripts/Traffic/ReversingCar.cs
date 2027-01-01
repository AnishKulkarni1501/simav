using UnityEngine;

/// <summary>
/// A car parked in a driveway that reverses out into the street when the ego car comes
/// along ("vehicle reversing unexpectedly / parking exit"), waits, then pulls back in.
/// </summary>
[RequireComponent(typeof(Rigidbody))]
public class ReversingCar : MonoBehaviour
{
    [Tooltip("World position the car reverses to (in the street).")]
    public Vector3 outPosition;
    public float triggerDistance = 32f;
    public float reverseSpeed = 1.6f;
    public float halfLength = 2.2f, halfWidth = 0.9f;
    public Renderer[] reverseLamps;
    public Material lampOn, lampOff;

    private enum State { Parked, Reversing, Waiting, Returning, Cooldown }
    private State state = State.Parked;
    private Vector3 parkedPosition;
    private Quaternion parkedRotation;
    private float stateUntil;
    private Rigidbody body;
    private TrafficActor actor;
    private Vector3 lastPosition;

    void Start()
    {
        body = GetComponent<Rigidbody>();
        body.isKinematic = true;
        body.interpolation = RigidbodyInterpolation.Interpolate;
        parkedPosition = transform.position;
        parkedRotation = transform.rotation;
        actor = TrafficWorld.Register(transform, ActorKind.Car, halfLength, halfWidth, this);
        lastPosition = transform.position;
        SeededDrive.Remember(this, moves: true);
    }

    void OnDestroy() => TrafficWorld.Unregister(actor);

    void FixedUpdate()
    {
        float dt = Time.fixedDeltaTime;
        switch (state)
        {
            case State.Parked:
                if (EgoApproaching())
                    state = State.Reversing;
                break;
            case State.Reversing:
                if (MoveTowards(outPosition, reverseSpeed, dt))
                {
                    state = State.Waiting;
                    stateUntil = SimClock.Now + 4f;
                }
                break;
            case State.Waiting:
                // Pull back in after the pause (moving away from the street), unless the ego
                // car is right up against us.
                if (SimClock.Now > stateUntil && !EgoWithin(halfLength + 2.5f))
                    state = State.Returning;
                break;
            case State.Returning:
                if (MoveTowards(parkedPosition, reverseSpeed * 0.8f, dt))
                {
                    state = State.Cooldown;
                    stateUntil = SimClock.Now + 25f;
                }
                break;
            case State.Cooldown:
                if (SimClock.Now > stateUntil && !EgoWithin(50f))
                    state = State.Parked;
                break;
        }

        bool reversing = state == State.Reversing;
        foreach (Renderer lamp in reverseLamps)
            if (lamp != null)
                lamp.sharedMaterial = reversing ? lampOn : lampOff;
        actor.velocity = (transform.position - lastPosition) / Mathf.Max(dt, 0.0001f);
        lastPosition = transform.position;
    }

    private bool MoveTowards(Vector3 destination, float speed, float dt)
    {
        Vector3 next = Vector3.MoveTowards(transform.position, destination, speed * dt);
        body.MovePosition(next);
        body.MoveRotation(parkedRotation);
        return (next - destination).sqrMagnitude < 0.01f;
    }

    private bool EgoApproaching()
    {
        foreach (TrafficActor other in TrafficWorld.Actors)
        {
            if (other.kind != ActorKind.Ego)
                continue;
            Vector3 toMe = outPosition - other.Position;
            toMe.y = 0f;
            return toMe.magnitude < triggerDistance && toMe.magnitude > 10f && Vector3.Dot(other.velocity, toMe) > 0.5f;
        }
        return false;
    }

    private bool EgoWithin(float range)
    {
        foreach (TrafficActor other in TrafficWorld.Actors)
            if (other.kind == ActorKind.Ego && Vector3.Distance(other.Position, transform.position) < range)
                return true;
        return false;
    }
}
