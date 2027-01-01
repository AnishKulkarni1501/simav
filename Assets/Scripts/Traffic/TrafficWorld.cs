using System.Collections.Generic;
using UnityEngine;

/// <summary>What kind of road user an actor is (affects behaviour and how others treat it).</summary>
public enum ActorKind
{
    Car,
    Bus,
    Truck,
    AutoRickshaw,
    TwoWheeler,
    Emergency,
    Ego,
    Pedestrian,
    Animal,
    Static,
}

/// <summary>Anything other road users must not hit: vehicles, people, animals, parked cars, barriers.</summary>
public class TrafficActor
{
    public Transform transform;
    public ActorKind kind;
    public float halfLength = 2.2f;
    public float halfWidth = 0.9f;
    public Vector3 velocity;
    public bool emergencyActive;
    public object owner;

    public Vector3 Position => transform != null ? transform.position : Vector3.zero;
    public Vector3 Forward
    {
        get
        {
            Vector3 f = velocity.sqrMagnitude > 0.05f ? velocity : (transform != null ? transform.forward : Vector3.forward);
            f.y = 0f;
            return f.sqrMagnitude > 0.0001f ? f.normalized : Vector3.forward;
        }
    }
    public bool IsVehicle => kind <= ActorKind.Ego;
    public bool IsPerson => kind == ActorKind.Pedestrian || kind == ActorKind.Animal;
    public bool IsParked => kind == ActorKind.Static || owner is StaticObstacle;

    // Notes for JamMeter: each vehicle writes down what it has just decided. Nobody drives by them.
    /// <summary>What keeps it from driving on, and who that is (null: nobody in particular).</summary>
    public WaitReason waitReason;
    public TrafficActor waitsFor;
    /// <summary>Who was in the way of the last pass it planned round something parked (null: nobody but parked things).</summary>
    public TrafficActor passBlocker;

    public void NoteWait(WaitReason reason, TrafficActor who = null)
    {
        waitReason = who != null && who.IsPerson ? WaitReason.Person : reason;
        waitsFor = who;
    }

    public void NotePassBlocker(TrafficActor who)
    {
        if (passBlocker == null && who != null && !who.IsParked)
            passBlocker = who;
    }
}

public enum HazardKind { Pothole, SpeedBreaker }

/// <summary>A spot on the road that vehicles should slow for or steer around.</summary>
public class RoadHazardInfo
{
    public HazardKind kind;
    public Vector3 position;
    public float radius;
}

/// <summary>An area with its own speed limit (market, residential street, construction).</summary>
public class SpeedZoneInfo
{
    public string name;
    public Bounds bounds;
    public float speedLimitKph;
}

/// <summary>
/// Shared, static registry of everything on the road (vehicles including the ego car,
/// pedestrians, animals, static obstacles), plus road hazards, speed zones and junctions.
/// Traffic agents and the ego autopilot query it for car-following, yielding and avoidance.
/// </summary>
public static class TrafficWorld
{
    public static readonly List<TrafficActor> Actors = new List<TrafficActor>();
    public static readonly List<RoadHazardInfo> Hazards = new List<RoadHazardInfo>();
    public static readonly List<SpeedZoneInfo> Zones = new List<SpeedZoneInfo>();
    public static readonly List<JunctionControl> Junctions = new List<JunctionControl>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Actors.Clear();
        Hazards.Clear();
        Zones.Clear();
        Junctions.Clear();
    }

    public static TrafficActor Register(Transform transform, ActorKind kind, float halfLength, float halfWidth, object owner)
    {
        var actor = new TrafficActor { transform = transform, kind = kind, halfLength = halfLength, halfWidth = halfWidth, owner = owner };
        Actors.Add(actor);
        return actor;
    }

    public static void Unregister(TrafficActor actor)
    {
        if (actor != null)
            Actors.Remove(actor);
    }

    /// <summary>
    /// Nearest actor whose footprint overlaps a corridor ahead of `position` along `forward`.
    /// The corridor is centred `corridorOffset` metres to the right of `position` and is
    /// `corridorHalfWidth` wide on each side. `gap` is bumper-to-bumper (front of `selfHalfLength`).
    /// With `predictSeconds` > 0, actors are also tested at where they will be by then
    /// (catches pedestrians and animals stepping into the lane; with `predictVehicles`, also
    /// vehicles cutting in or turning across).
    /// </summary>
    public static bool FindLeader(Vector3 position, Vector3 forward, float corridorOffset, float corridorHalfWidth,
        float range, float selfHalfLength, object self, out float gap, out TrafficActor leader, float predictSeconds = 0f,
        bool predictVehicles = false)
    {
        gap = float.PositiveInfinity;
        leader = null;
        forward.y = 0f;
        forward.Normalize();
        Vector3 right = Vector3.Cross(Vector3.up, forward);

        foreach (TrafficActor actor in Actors)
        {
            if (actor.transform == null || actor.owner == self)
                continue;
            float candidate = GapTo(actor, actor.Position, position, forward, right, corridorOffset, corridorHalfWidth, range, selfHalfLength);
            if (predictSeconds > 0f && actor.velocity.sqrMagnitude > 0.04f && (!actor.IsVehicle || predictVehicles))
            {
                // Vehicles are predicted over a shorter horizon (catches one cutting across us).
                Vector3 future = actor.Position + actor.velocity * (actor.IsVehicle ? predictSeconds * 0.6f : predictSeconds);
                candidate = Mathf.Min(candidate, GapTo(actor, future, position, forward, right, corridorOffset, corridorHalfWidth, range, selfHalfLength));
            }
            if (candidate < gap)
            {
                gap = candidate;
                leader = actor;
            }
        }
        return leader != null;
    }

    private static float GapTo(TrafficActor actor, Vector3 actorPosition, Vector3 position, Vector3 forward, Vector3 right,
        float corridorOffset, float corridorHalfWidth, float range, float selfHalfLength)
    {
        Vector3 offset = actorPosition - position;
        offset.y = 0f;
        float ahead = Vector3.Dot(offset, forward);
        if (ahead <= 0f || ahead > range + actor.halfLength + selfHalfLength)
            return float.PositiveInfinity;

        // Project the actor's footprint onto our axes.
        Vector3 actorForward = actor.transform != null ? actor.transform.forward : forward;
        actorForward.y = 0f;
        actorForward = actorForward.sqrMagnitude > 0.0001f ? actorForward.normalized : forward;
        Vector3 actorRight = Vector3.Cross(Vector3.up, actorForward);
        float alongExtent = Mathf.Abs(Vector3.Dot(actorForward, forward)) * actor.halfLength + Mathf.Abs(Vector3.Dot(actorRight, forward)) * actor.halfWidth;
        float lateralExtent = Mathf.Abs(Vector3.Dot(actorForward, right)) * actor.halfLength + Mathf.Abs(Vector3.Dot(actorRight, right)) * actor.halfWidth;

        float lateral = Vector3.Dot(offset, right) - corridorOffset;
        if (Mathf.Abs(lateral) > corridorHalfWidth + lateralExtent)
            return float.PositiveInfinity;
        return Mathf.Max(0f, ahead - alongExtent - selfHalfLength);
    }

    /// <summary>True if no actor (other than `self`) is within the corridor between `behind` metres back and `ahead` metres forward.</summary>
    public static bool CorridorClear(Vector3 position, Vector3 forward, float corridorOffset, float corridorHalfWidth,
        float behind, float ahead, object self, float closingSpeedMargin = 0f) =>
        CorridorClear(position, forward, corridorOffset, corridorHalfWidth, behind, ahead, self, closingSpeedMargin, out _);

    /// <summary>As above; `blocker` is the first one found in the corridor (null when it is clear).</summary>
    public static bool CorridorClear(Vector3 position, Vector3 forward, float corridorOffset, float corridorHalfWidth,
        float behind, float ahead, object self, float closingSpeedMargin, out TrafficActor blocker)
    {
        blocker = null;
        forward.y = 0f;
        forward.Normalize();
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        foreach (TrafficActor actor in Actors)
        {
            if (actor.transform == null || actor.owner == self)
                continue;
            Vector3 offset = actor.Position - position;
            offset.y = 0f;
            float along = Vector3.Dot(offset, forward);
            // Stationary things clearly ahead are the leader check's job (it also gives their
            // distance); anything alongside or behind must be clear before moving over.
            bool stationary = !actor.IsVehicle || actor.velocity.sqrMagnitude < 0.25f;
            if (stationary && along > actor.halfLength + 2f)
                continue;
            // A stopped vehicle well behind cannot run into us (lets one of two cars facing each
            // other past parked cars on a narrow street pull out first).
            if (stationary && actor.IsVehicle && along < -(actor.halfLength + 1.5f))
                continue;
            // Faster vehicles coming up from behind need extra room.
            float approach = Vector3.Dot(actor.velocity, forward);
            float back = behind + Mathf.Max(0f, approach) * closingSpeedMargin;
            // Oncoming vehicles ahead need extra room too.
            float front = ahead + Mathf.Max(0f, -approach) * closingSpeedMargin;
            if (along < -back - actor.halfLength || along > front + actor.halfLength)
                continue;
            float lateral = Vector3.Dot(offset, right) - corridorOffset;
            if (Mathf.Abs(lateral) < corridorHalfWidth + actor.halfWidth)
            {
                blocker = actor;
                return false;
            }
        }
        return true;
    }

    /// <summary>Nearest hazard of `kind` within `range` ahead and within `lateralTolerance` of the path line.</summary>
    public static RoadHazardInfo HazardAhead(Vector3 position, Vector3 forward, float lateralCentre, float lateralTolerance, float range, HazardKind kind, out float distance)
    {
        distance = float.PositiveInfinity;
        RoadHazardInfo best = null;
        forward.y = 0f;
        forward.Normalize();
        Vector3 right = Vector3.Cross(Vector3.up, forward);
        foreach (RoadHazardInfo hazard in Hazards)
        {
            if (hazard.kind != kind)
                continue;
            Vector3 offset = hazard.position - position;
            offset.y = 0f;
            float along = Vector3.Dot(offset, forward);
            if (along < -hazard.radius || along > range)
                continue;
            float lateral = Vector3.Dot(offset, right) - lateralCentre;
            if (Mathf.Abs(lateral) > lateralTolerance + hazard.radius)
                continue;
            if (along < distance)
            {
                distance = along;
                best = hazard;
            }
        }
        return best;
    }

    /// <summary>Lowest speed limit of any zone containing `position` (infinity if none).</summary>
    public static float ZoneSpeedLimit(Vector3 position, out string zoneName)
    {
        float limit = float.PositiveInfinity;
        zoneName = null;
        foreach (SpeedZoneInfo zone in Zones)
        {
            Vector3 p = position;
            p.y = zone.bounds.center.y;
            if (zone.bounds.Contains(p) && zone.speedLimitKph < limit)
            {
                limit = zone.speedLimitKph;
                zoneName = zone.name;
            }
        }
        return limit;
    }

    /// <summary>Closest emergency vehicle running its siren behind `position` in the same direction.</summary>
    public static TrafficActor EmergencyBehind(Vector3 position, Vector3 forward, float range, object self)
    {
        foreach (TrafficActor actor in Actors)
        {
            if (!actor.emergencyActive || actor.owner == self || actor.transform == null)
                continue;
            Vector3 offset = actor.Position - position;
            float along = Vector3.Dot(offset, forward);
            if (along < 0f && along > -range && Vector3.Dot(actor.Forward, forward) > 0.6f &&
                Mathf.Abs(Vector3.Dot(offset, Vector3.Cross(Vector3.up, forward))) < 10f)
                return actor;
        }
        return null;
    }
}
