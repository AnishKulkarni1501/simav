using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

/// <summary>What keeps a road user from driving on, as it notes itself (TrafficActor.NoteWait).</summary>
public enum WaitReason
{
    /// <summary>Nothing it knows of, or it is just pulling away.</summary>
    Nothing,
    /// <summary>A red or amber light.</summary>
    RedLight,
    /// <summary>Somebody in the junction, somebody whose turn it is, or somebody beside it as it is about to turn.</summary>
    Junction,
    /// <summary>What is ahead of it. Our car names nobody when that is solid but no road user (a wall, a kerb).</summary>
    Leader,
    /// <summary>It is behind something parked, and this road user is in the way of going round.</summary>
    NoGap,
    /// <summary>It has backed off or dropped back to let our car go first.</summary>
    GivingWay,
    /// <summary>Its own choice: a sudden stop, pulled over, slow to react to a green light, the end of its path.</summary>
    OwnStop,
    /// <summary>A person or an animal.</summary>
    Person,
}

/// <summary>
/// Validation only (CarRLAgent): when our car stands, who is really holding it up? Every road user notes what it waits
/// for as a by-product of its own decisions (TrafficAgent.NoteWait, CarsController.NoteWait). Every 0.5 s the meter
/// follows those notes from our car to the one it waits for, on to the one THAT one waits for, and so on until the chain
/// ends. What it ends at is the root, and every root has one cause:
///
///   root           the chain ends at                                                                 cause
///   red_light      a vehicle, or our car, held by a red or amber light                               signal
///   nothing        our car itself: it can name nothing it waits for                                  driver
///   parked         something parked or solid ahead of our car, with nobody in the way of a pass      driver
///   cycle_us       somebody who waits, directly or through others, for our car                       shared
///   cycle_others   scripted vehicles that wait for each other                                        traffic
///   own_stop       a scripted vehicle that stands by its own choice                                  traffic
///   behind_parked  a scripted vehicle behind something parked, with nobody in the way of a pass      traffic
///   idle           a scripted vehicle that can name nothing it waits for                             traffic
///   moving         somebody who is moving (oncoming traffic, a queue that is closing up)             other
///   person         a person or an animal                                                             other
///
/// Standing means under 0.5 m/s. Our car is in a jam once it has stood for 3 s, counted from when it came to a stand, and
/// until it is 3 m away from there. The jam's root is the one that lasted longest, and its cause is that root's cause.
///
/// One line per jam goes to jams_(process id).csv in the result folder:
///   kind     "car": a jam of our car; "scripted": scripted vehicles anywhere in town that waited for each other in a circle
///            for more than 10 s, our car not among them (a fault in the traffic; gaps of up to 2 s are bridged)
///   seed, start, end, seconds   the drive, and when in it the car came to a stand and when it last stood
///   x, z     where our car stood; for a circle the middle of its members
///   cause, root, actor   as above; the actor is the road user at the end of the chain (cycle_us: the one that waits for us)
///   chain    the chain that lasted longest, from our car on, each with its reason: a [NoGap] > b [Leader] > ...
///   held_up  most scripted vehicles at any one time whose own chain led to our car
///   ended    "moved", or "drive" when the drive ended before that
///   roots    seconds per root while standing, longest first
/// </summary>
public class JamMeter
{
    public const float Interval = 0.5f;
    private const float StandingSpeed = 0.5f, JamAfter = 3f, JamOverAfter = 3f, CircleAfter = 10f, CircleGap = 2f;

    private static readonly Dictionary<string, string> CauseOf = new Dictionary<string, string>
    {
        ["red_light"] = "signal",
        ["nothing"] = "driver", ["parked"] = "driver",
        ["cycle_us"] = "shared",
        ["cycle_others"] = "traffic", ["own_stop"] = "traffic", ["behind_parked"] = "traffic", ["idle"] = "traffic",
        ["moving"] = "other", ["person"] = "other",
    };

    private readonly string file;
    private readonly int seed;
    private TrafficActor us;

    // The stand under way (a jam once it has lasted 3 s).
    private float stoodSince = -1f, lastStood;
    private Vector3 place;
    private int heldUp;
    private readonly Dictionary<string, float> rootSeconds = new Dictionary<string, float>();
    private readonly Dictionary<(string root, string actor), float> actorSeconds = new Dictionary<(string root, string actor), float>();
    private readonly Dictionary<string, float> chainSeconds = new Dictionary<string, float>();

    private class Circle
    {
        public float since, lastSeen;
        public Vector3 middle;
        public string members;
    }
    private readonly Dictionary<string, Circle> circles = new Dictionary<string, Circle>();   // by the names of the members

    /// <summary>One meter per drive.</summary>
    public JamMeter(string folder, int seed)
    {
        file = Path.Combine(folder, $"jams_{System.Diagnostics.Process.GetCurrentProcess().Id}.csv");
        this.seed = seed;
    }

    /// <summary>Call every Interval seconds; `now` is the time since the drive began.</summary>
    public void Sample(float now)
    {
        us ??= TrafficWorld.Actors.Find(actor => actor.kind == ActorKind.Ego);
        if (us == null)
            return;
        bool stands = Stands(us);
        // Over once the car is 3 m away; a stop that has not lasted 3 s yet is over as soon as the car moves.
        if (stoodSince >= 0f && (Vector3.Distance(us.Position, place) > JamOverAfter || (!stands && lastStood - stoodSince < JamAfter)))
            EndStand("moved");
        if (stands)
        {
            if (stoodSince < 0f)
            {
                stoodSince = now;
                place = us.Position;
            }
            lastStood = now;
            (string root, TrafficActor actor, string chain) = Follow();
            Add(rootSeconds, root);
            Add(actorSeconds, (root, actor != null ? Name(actor) : "something solid"));
            Add(chainSeconds, chain);
            heldUp = Mathf.Max(heldUp, TrafficWorld.Actors.Count(LedToUs));
        }
        FindCircles(now);
    }

    /// <summary>The drive is over: write down what was still going on.</summary>
    public void Finish()
    {
        EndStand("drive");
        foreach (Circle circle in circles.Values)
            WriteCircle(circle, "drive");
        circles.Clear();
    }

    private static bool Stands(TrafficActor actor) => actor.transform != null && actor.velocity.sqrMagnitude < StandingSpeed * StandingSpeed;

    private string Name(TrafficActor actor) => actor == us ? "our car" : actor.transform.name.Replace(",", ";");

    private static void Add<T>(Dictionary<T, float> seconds, T key) => seconds[key] = (seconds.TryGetValue(key, out float sum) ? sum : 0f) + Interval;

    /// <summary>Follows the chain from our car to its root (see the table above).</summary>
    private (string root, TrafficActor actor, string chain) Follow()
    {
        var chain = new List<TrafficActor> { us };
        string text = "";
        while (true)
        {
            TrafficActor at = chain[chain.Count - 1];
            bool ours = at == us;
            text += $"{(ours ? "" : " > ")}{Name(at)} [{at.waitReason}]";
            if (at.waitReason == WaitReason.RedLight)
                return ("red_light", at, text);
            if (at.waitReason == WaitReason.Nothing || at.waitReason == WaitReason.OwnStop)
                // (A car backing out of its drive notes nothing, but only ever stands by its own choice.)
                return (ours ? "nothing" : at.waitReason == WaitReason.OwnStop || !(at.owner is TrafficAgent) ? "own_stop" : "idle", at, text);

            TrafficActor next = at.waitsFor != null && at.waitsFor.transform != null ? at.waitsFor : null;   // (null: taken away since)
            if (next == null || next.IsParked)
                return (ours ? "parked" : "behind_parked", ours ? next : at, text + (next != null ? " > " + Name(next) : ""));
            if (chain.Contains(next))
                return (next == us ? "cycle_us" : "cycle_others", next == us ? at : next, text + " > " + Name(next));
            if (next.IsPerson || !Stands(next))
                return (next.IsPerson ? "person" : "moving", next, text + " > " + Name(next));
            chain.Add(next);
        }
    }

    /// <summary>Whether this vehicle stands because of our car, directly or through others.</summary>
    private bool LedToUs(TrafficActor actor)
    {
        if (actor == us)
            return false;
        for (int links = 0; links < 20 && actor != null && Stands(actor); links++)   // (20: it may lead into a circle)
        {
            actor = actor.waitsFor;
            if (actor == us)
                return true;
        }
        return false;
    }

    private void EndStand(string how)
    {
        if (stoodSince >= 0f && lastStood - stoodSince >= JamAfter)
        {
            string root = Longest(rootSeconds);
            string actor = actorSeconds.Where(a => a.Key.root == root).OrderByDescending(a => a.Value).First().Key.actor;
            Write("car", stoodSince, lastStood, place, CauseOf[root], root, actor, Longest(chainSeconds), heldUp, how,
                string.Join(";", rootSeconds.OrderByDescending(r => r.Value).Select(r => $"{r.Key} {r.Value:F1}")));
        }
        stoodSince = -1f;
        heldUp = 0;
        rootSeconds.Clear();
        actorSeconds.Clear();
        chainSeconds.Clear();
    }

    private static string Longest(Dictionary<string, float> seconds) => seconds.OrderByDescending(s => s.Value).First().Key;

    /// <summary>Circles of scripted vehicles that wait for each other, anywhere in town, without our car.</summary>
    private void FindCircles(float now)
    {
        var visited = new HashSet<TrafficActor>();
        foreach (TrafficActor start in TrafficWorld.Actors)
        {
            var path = new List<TrafficActor>();
            TrafficActor at = start;
            while (at != null && at != us && Stands(at) && visited.Add(at))
            {
                path.Add(at);
                at = at.waitsFor;
            }
            int first = at != null ? path.IndexOf(at) : -1;
            if (first < 0)
                continue;
            // Always told from the same member on, whichever one was found first.
            List<TrafficActor> members = path.GetRange(first, path.Count - first);
            int lead = members.IndexOf(members.OrderBy(Name, System.StringComparer.Ordinal).First());
            members = members.Skip(lead).Concat(members.Take(lead)).ToList();
            string key = string.Join(" > ", members.Select(Name));
            if (!circles.TryGetValue(key, out Circle circle))
                circles[key] = circle = new Circle { since = now };
            circle.lastSeen = now;
            circle.middle = members.Aggregate(Vector3.zero, (sum, member) => sum + member.Position) / members.Count;
            circle.members = string.Join(" > ", members.Select(member => $"{Name(member)} [{member.waitReason}]"));
        }
        foreach (string key in circles.Keys.Where(k => now - circles[k].lastSeen > CircleGap).ToList())
        {
            WriteCircle(circles[key], "moved");
            circles.Remove(key);
        }
    }

    private void WriteCircle(Circle circle, string how)
    {
        if (circle.lastSeen - circle.since > CircleAfter)
            Write("scripted", circle.since, circle.lastSeen, circle.middle, "traffic", "cycle_others", "", circle.members, 0, how, "");
    }

    private void Write(string kind, float start, float end, Vector3 at, string cause, string root, string actor, string chain,
        int held, string how, string roots)
    {
        string line = string.Join(",", kind, seed, start.ToString("F1"), end.ToString("F1"), (end - start).ToString("F1"),
            at.x.ToString("F1"), at.z.ToString("F1"), cause, root, actor, chain, held, how, roots);
        try
        {
            if (!File.Exists(file))
                line = "kind,seed,start,end,seconds,x,z,cause,root,actor,chain,held_up,ended,roots" + System.Environment.NewLine + line;
            File.AppendAllText(file, line + System.Environment.NewLine);
        }
        catch (System.Exception e) { Debug.LogWarning("Jam meter: " + e.Message); }
    }
}
