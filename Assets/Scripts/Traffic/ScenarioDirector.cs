using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Stages Indian-road situations around the ego car using the traffic that is actually
/// there: an auto-rickshaw ahead stopping suddenly, a vehicle in the next lane cutting in,
/// a two-wheeler behind overtaking on the left, a bus ahead stopping anywhere, an ambulance
/// coming up behind (others yield). Only events whose preconditions hold are considered,
/// then one is picked at random every few seconds.
/// </summary>
public class ScenarioDirector : MonoBehaviour, ISeededTraffic
{
    public bool eventsEnabled = true;
    public Vector2 intervalSeconds = new Vector2(6f, 12f);

    public static ScenarioDirector Instance { get; private set; }
    public string LastEvent { get; private set; } = "No events yet";
    public int EventCount { get; private set; }
    public readonly List<string> EventLog = new List<string>();

    private float nextEventAt;
    // When events come and what they are: apart, so in seeded drives they come at the same times for every driver.
    private readonly DriveRandom timing = new DriveRandom(), choice = new DriveRandom();

    private struct Option
    {
        public string name;
        public TrafficAgent agent;
        public float weight;
        public System.Action run;
    }

    void Awake() => Instance = this;

    void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
    }

    void Start()
    {
        nextEventAt = SimClock.Now + 8f;
        SeededDrive.Remember(this);
    }

    public void BeginSeededDrive(int seed, int stream)
    {
        timing.Seed(seed, stream);
        choice.Seed(seed, stream + 1);
        EventLog.Clear();
    }

    // Physics step (see StreetWalker): events draw from the shared random stream.
    void FixedUpdate()
    {
        if (!eventsEnabled || SimClock.Now < nextEventAt)
            return;
        nextEventAt = SimClock.Now + timing.Range(intervalSeconds.x, intervalSeconds.y);

        TrafficActor ego = null;
        foreach (TrafficActor actor in TrafficWorld.Actors)
            if (actor.kind == ActorKind.Ego) { ego = actor; break; }
        if (ego == null || ego.transform == null)
            return;

        List<Option> options = BuildOptions(ego);
        if (options.Count == 0)
            return;
        float total = 0f;
        foreach (Option option in options) total += option.weight;
        float roll = choice.value * total;
        foreach (Option option in options)
        {
            roll -= option.weight;
            if (roll > 0f) continue;
            option.run();
            EventCount++;
            LastEvent = $"{option.name}: {option.agent.name}";
            EventLog.Add($"{SimClock.Now:F0}s {LastEvent}");
            Debug.Log("ScenarioDirector: " + LastEvent);
            return;
        }
    }

    private List<Option> BuildOptions(TrafficActor ego)
    {
        var options = new List<Option>();
        Vector3 egoForward = ego.transform.forward;
        egoForward.y = 0f;
        egoForward.Normalize();
        Vector3 egoRight = Vector3.Cross(Vector3.up, egoForward);
        float egoSpeed = ego.velocity.magnitude;
        if (egoSpeed < 1.5f)
            return options;   // nothing dramatic while the ego car is stopped

        TrafficAgent ambulance = null;
        foreach (TrafficActor actor in TrafficWorld.Actors)
        {
            if (!(actor.owner is TrafficAgent agent) || agent.CurrentBehaviour != TrafficAgent.Behaviour.Normal)
                continue;
            if (Vector3.Dot(agent.TravelDirection, egoForward) < 0.8f)
                continue;   // only traffic going our way
            Vector3 offset = actor.Position - ego.Position;
            offset.y = 0f;
            float ahead = Vector3.Dot(offset, egoForward);
            float side = Vector3.Dot(offset, egoRight);
            bool ourLane = Mathf.Abs(side) < 1.8f;
            bool nextLane = Mathf.Abs(side) > 2.5f && Mathf.Abs(side) < 5.5f;

            if (agent.kind == ActorKind.AutoRickshaw && ourLane && ahead > 10f && ahead < 35f)
                options.Add(new Option { name = "Auto-rickshaw sudden stop", agent = agent, weight = 3f, run = () => agent.SuddenStop(choice.Range(3f, 6f)) });
            if (nextLane && ahead > 7f && ahead < 25f && agent.kind != ActorKind.Bus)
            {
                float into = agent.Lateral - side;   // move by -side to line up with the ego car
                options.Add(new Option { name = "Cut-in", agent = agent, weight = 3f, run = () => agent.CutIn(into, 10f) });
            }
            if (agent.kind == ActorKind.TwoWheeler && ahead < -4f && ahead > -40f)
                options.Add(new Option { name = "Bike overtaking from the left", agent = agent, weight = 2f, run = () => agent.Filter(12f) });
            if (agent.kind == ActorKind.Bus && ahead > 12f && ahead < 60f)
                options.Add(new Option { name = "Bus stopping anywhere", agent = agent, weight = 2f, run = () => agent.PullOver(choice.Range(8f, 14f)) });
            if (agent.kind == ActorKind.Emergency && ahead < -15f && ahead > -120f)
                ambulance = agent;
        }
        if (ambulance != null)
        {
            TrafficAgent chosen = ambulance;
            options.Add(new Option { name = "Emergency vehicle approaching", agent = chosen, weight = 2f, run = () => chosen.EmergencyRun(25f) });
        }
        return options;
    }
}
