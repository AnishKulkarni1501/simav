using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The driving rules added after the baseline of December 2026, each with a switch, so that one build can drive with and
/// without any of them (validation: "-rlValWithout green,standoff", RL/ppo_validate.py --without). In the game all are on.
/// With a rule off the code runs that was there before the rule, to the last digit. A rule belongs either to OUR car's
/// driver or to the scripted TRAFFIC: what a driver gains is only ever measured in the same traffic.
/// </summary>
public static class RuleSwitch
{
    public enum Part { Driver, Traffic }

    public sealed class Rule
    {
        public readonly string name, what;
        public readonly Part part;
        public bool On { get; internal set; } = true;

        internal Rule(Part part, string name, string what)
        {
            this.part = part;
            this.name = name;
            this.what = what;
            All.Add(this);
        }

        public static implicit operator bool(Rule rule) => rule.On;
    }

    private static readonly List<Rule> All = new List<Rule>();   // (above the rules: they add themselves to it)

    public static readonly Rule Outline = new Rule(Part.Driver, "outline",
        "room ahead is judged by the car's real outline along the path it will steer, not by boxes and a straight corridor");
    public static readonly Rule WayRound = new Rule(Part.Driver, "wayround",
        "held up by something that does not move, the car searches for a way round it, forwards and backwards, and drives it slowly");
    public static readonly Rule TurnRound = new Rule(Part.Driver, "turnround",
        "facing away from its route, the car turns round slowly within the asphalt");
    public static readonly Rule SafeEntry = new Rule(Part.Driver, "entry",
        "the car uses the oncoming lane only if it is out of it again before anybody could get there");
    public static readonly Rule TakeTurns = new Rule(Part.Driver, "taketurns",
        "after waiting for oncoming traffic the car takes its turn: whoever can still stop comfortably waits for it (needs entry)");
    public static readonly Rule StandBack = new Rule(Part.Driver, "standback",
        "behind a standing vehicle the car stops far enough back to be able to pull out");
    public static readonly Rule PastJunction = new Rule(Part.Driver, "pastjunction",
        "a junction that lies behind the car no longer forbids going round something");
    public static readonly Rule HandOver = new Rule(Part.Driver, "handover",
        "the policy hands the car to the rules sooner when it stands for no good reason");
    public static readonly Rule BackOut = new Rule(Part.Driver, "backout",
        "nose to nose, our car backs out when that costs less than the other one backing out");
    public static readonly Rule Ambulance = new Rule(Part.Driver, "ambulance",
        "the car makes way only for an ambulance that is coming, and only where there is a free place to move over to");

    public static readonly Rule Green = new Rule(Part.Traffic, "green",
        "on green, traffic from both ends of a street may drive at once unless their ways cross");
    public static readonly Rule NearJunction = new Rule(Part.Traffic, "nearjunction",
        "scripted vehicles go round parked things near a junction too");
    public static readonly Rule Walkers = new Rule(Part.Traffic, "walkers",
        "people who cannot get across the road stop trying on the spot");
    public static readonly Rule StandOff = new Rule(Part.Traffic, "standoff",
        "nose to nose, a scripted vehicle backs out for anybody when that costs less than the other one backing out");

    /// <summary>Switches rules off: names with commas between them, "driver", "traffic" or "all". Returns the names it does not know.</summary>
    public static string TurnOff(string names)
    {
        var unknown = new List<string>();
        foreach (string word in names.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string name = word.ToLowerInvariant();
            bool known = false;
            foreach (Rule rule in All)
                if (name == "all" || name == rule.name || name == rule.part.ToString().ToLowerInvariant())
                {
                    rule.On = false;
                    known = true;
                }
            if (!known)
                unknown.Add(name);
        }
        return string.Join(",", unknown);
    }

    /// <summary>One line per rule: name, part, on or off, what it does.</summary>
    public static string Describe()
    {
        var lines = new List<string>();
        foreach (Rule rule in All)
            lines.Add($"{rule.name} {rule.part.ToString().ToLowerInvariant()} {(rule.On ? "on" : "off")} {rule.what}");
        return string.Join("\n", lines) + "\n";
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void TurnAllOn()
    {
        foreach (Rule rule in All)
            rule.On = true;
    }
}
