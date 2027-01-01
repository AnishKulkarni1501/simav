using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

/// <summary>
/// The time that traffic, signals and the ego car's own timers go by. Normally Unity's game time. In a
/// seeded drive (SeededDrive) it is 0 when the drive starts and counts whole physics steps, so a red light
/// or a wait plays out the same however long the simulator has already been running.
/// </summary>
public static class SimClock
{
    private static bool driveTime;
    private static double origin;

    public static float Now => driveTime ? (float)(Steps * (double)Time.fixedDeltaTime) : Time.time;

    /// <summary>Physics steps since the seeded drive began: 0 in the step it was set up in, -1 when there is none.</summary>
    public static int Steps => driveTime ? (int)Math.Round((Time.fixedTimeAsDouble - origin) / Time.fixedDeltaTime) : -1;

    internal static void StartDrive()
    {
        driveTime = true;
        origin = Time.fixedTimeAsDouble;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics() => driveTime = false;
}

/// <summary>
/// One road user's own random numbers. In the game and in training they come from Unity's shared stream. In a
/// seeded drive every road user has its own stream made from the drive's seed, so whatever the ego car makes one
/// of them do does not change the luck of all the others.
/// </summary>
public sealed class DriveRandom
{
    private bool seeded;
    private ulong state;

    public void Seed(int seed, int stream)
    {
        seeded = true;
        state = Mix((uint)seed + 0x9E3779B97F4A7C15UL) ^ Mix((uint)stream + 0xD1B54A32D192ED03UL);
    }

    /// <summary>0 to 1.</summary>
    public float value => seeded ? Next() : UnityEngine.Random.value;

    public float Range(float min, float max) => seeded ? min + (max - min) * Next() : UnityEngine.Random.Range(min, max);

    private float Next()
    {
        state += 0x9E3779B97F4A7C15UL;
        return (Mix(state) >> 40) * (1f / 16777216f);   // the top 24 bits, as many as a float holds
    }

    private static ulong Mix(ulong z)   // SplitMix64
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public override string ToString() => seeded ? state.ToString("x16") : "shared";
}

/// <summary>A private field that a seeded drive leaves alone: a setting, not memory of the last drive.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class KeptBetweenDrivesAttribute : Attribute { }

/// <summary>Traffic that makes random choices: gets its own stream, and new starting choices, for every seeded drive.</summary>
public interface ISeededTraffic
{
    void BeginSeededDrive(int seed, int stream);
}

/// <summary>
/// Starts a test drive from scratch, so its result depends on its seed and its driver only. Without this the
/// traffic carries on from the drive before: a jam left by one drive blocked later ones, so they were not
/// independent and no two drivers met the same traffic.
///
///   Begin         puts the clock back to 0 and makes the ego car, every road user, the junction queues and the
///                 event director forget everything since the scene started;
///   (the caller then sets up the scenario: route, start point, obstacles)
///   PlaceTraffic  the seed decides where each vehicle starts on its lane, where the signals are in their
///                 cycle, and everyone's luck (waits, reaction times, stops).
///
/// What is put back is every private field, as it was when the component called Remember at the end of its Start.
/// A new timer or flag is therefore covered without adding it anywhere. Used by CarRLAgent.
/// </summary>
public static class SeededDrive
{
    private sealed class Memory
    {
        public Component owner;
        public string key;   // same in every run: type, name and place in the scene
        public readonly List<KeyValuePair<FieldInfo, object>> fields = new List<KeyValuePair<FieldInfo, object>>();
        public readonly List<KeyValuePair<IList, object[]>> lists = new List<KeyValuePair<IList, object[]>>();
        public readonly List<KeyValuePair<IDictionary, DictionaryEntry[]>> maps = new List<KeyValuePair<IDictionary, DictionaryEntry[]>>();
        public bool moves;
        public Vector3 position;
        public Quaternion rotation;
    }

    private static readonly List<Memory> memories = new List<Memory>();

    /// <summary>Counts seeded drives, so an answer to something asked in an earlier drive can be recognised and dropped.</summary>
    public static int Number { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        memories.Clear();
        Number = 0;
    }

    /// <summary>
    /// Call at the end of Start. Notes every private field of `owner` (public ones are settings) and, for road
    /// users that move, where they stand.
    /// </summary>
    public static void Remember(Component owner, bool moves = false)
    {
        var memory = new Memory { owner = owner, moves = moves, position = owner.transform.position, rotation = owner.transform.rotation };
        string key = $"{owner.GetType().Name}|{owner.name}|{Mathf.RoundToInt(memory.position.x * 100f)}|{Mathf.RoundToInt(memory.position.z * 100f)}";
        memory.key = key;
        for (int copy = 2; memories.Exists(m => m.key == memory.key); copy++)
            memory.key = key + "|" + copy;

        for (Type type = owner.GetType(); type != null && type != typeof(MonoBehaviour); type = type.BaseType)
            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (field.IsDefined(typeof(KeptBetweenDrivesAttribute), false))
                    continue;
                object value = field.GetValue(owner);
                if (!field.IsInitOnly)
                    memory.fields.Add(new KeyValuePair<FieldInfo, object>(field, value));
                if (value is Array)
                    continue;   // paths and look-up tables: replaced as a whole, never written into
                if (value is IDictionary map)
                {
                    var entries = new DictionaryEntry[map.Count];
                    map.CopyTo(entries, 0);
                    memory.maps.Add(new KeyValuePair<IDictionary, DictionaryEntry[]>(map, entries));
                }
                else if (value is IList list)
                {
                    var items = new object[list.Count];
                    list.CopyTo(items, 0);
                    memory.lists.Add(new KeyValuePair<IList, object[]>(list, items));
                }
                else if (value is IEnumerable && !(value is string) && !(value is Transform))
                    Debug.LogError($"SeededDrive: {owner.GetType().Name}.{field.Name} is a kind of collection it cannot put back; drives would share it.");
            }
        memories.Add(memory);
    }

    /// <summary>First half of starting a seeded drive (see the class comment). Then set up the scenario and call PlaceTraffic.</summary>
    public static void Begin()
    {
        Number++;
        SimClock.StartDrive();
        memories.RemoveAll(m => m.owner == null);
        foreach (Memory memory in memories)
        {
            foreach (KeyValuePair<FieldInfo, object> field in memory.fields)
                field.Key.SetValue(memory.owner, field.Value);
            foreach (KeyValuePair<IList, object[]> list in memory.lists)
            {
                list.Key.Clear();
                foreach (object item in list.Value)
                    list.Key.Add(item);
            }
            foreach (KeyValuePair<IDictionary, DictionaryEntry[]> map in memory.maps)
            {
                map.Key.Clear();
                foreach (DictionaryEntry entry in map.Value)
                    map.Key.Add(entry.Key, entry.Value);
            }
            if (memory.moves)
                MoveTo(memory.owner, memory.position, memory.rotation);
        }
        foreach (TrafficActor actor in TrafficWorld.Actors)
        {
            actor.velocity = Vector3.zero;
            actor.emergencyActive = false;
            actor.passBlocker = null;
            actor.NoteWait(WaitReason.Nothing);
        }
    }

    /// <summary>
    /// Second half: places the traffic of this seed. Vehicles start on a free stretch of their own lane: outside
    /// junctions, apart from each other, and well clear of the points in `keepClear` (the ego car and this
    /// drive's obstacles). Returns how many found no such place and stayed at their usual start.
    /// </summary>
    public static int PlaceTraffic(int seed, IReadOnlyList<Vector3> keepClear)
    {
        // Always in the same order, whatever order the scene loaded in.
        memories.Sort((a, b) => string.CompareOrdinal(a.key, b.key));

        var signals = new DriveRandom();
        signals.Seed(seed, StableHash("signals"));
        float cycle = signals.value;   // one shift for all of them keeps their timing relative to each other
        foreach (JunctionControl junction in TrafficWorld.Junctions)
            if (junction != null && junction.signal != null)
                junction.signal.StartCycleAt(cycle);

        var vehicles = new List<TrafficAgent>();
        foreach (Memory memory in memories)
        {
            if (memory.owner is ISeededTraffic user)
                user.BeginSeededDrive(seed, StableHash(memory.key));
            if (memory.owner is TrafficAgent agent && agent.Actor != null)
                vehicles.Add(agent);
        }

        var standing = new List<TrafficActor>();
        foreach (TrafficActor actor in TrafficWorld.Actors)
            if (actor.transform != null && actor.kind != ActorKind.Ego && !(actor.owner is TrafficAgent))
                standing.Add(actor);
        int left = 0;
        // Long vehicles first: they need the most room. (Stable: equal lengths keep the order above.)
        foreach (TrafficAgent vehicle in StableByLength(vehicles))
        {
            if (!vehicle.StartAnywhere(keepClear, standing))
                left++;
            standing.Add(vehicle.Actor);
        }
        Physics.SyncTransforms();
        return left;
    }

    private static List<TrafficAgent> StableByLength(List<TrafficAgent> vehicles)
    {
        var sorted = new List<TrafficAgent>(vehicles.Count);
        foreach (TrafficAgent vehicle in vehicles)
        {
            int at = sorted.Count;
            while (at > 0 && sorted[at - 1].halfLength < vehicle.halfLength)
                at--;
            sorted.Insert(at, vehicle);
        }
        return sorted;
    }

    /// <summary>
    /// Puts a road user somewhere at once. A kinematic body may already have been told to move this physics step,
    /// which would carry it back towards the old place, so that move is replaced too.
    /// </summary>
    public static void MoveTo(Component owner, Vector3 position, Quaternion rotation)
    {
        owner.transform.SetPositionAndRotation(position, rotation);
        if (!owner.TryGetComponent(out Rigidbody body))
            return;
        body.position = position;
        body.rotation = rotation;
        if (body.isKinematic)
        {
            body.MovePosition(position);
            body.MoveRotation(rotation);
        }
    }

    /// <summary>
    /// 16 hex digits that sum up the whole traffic: every place, timer, queue, light and random stream (not the
    /// ego car). Two drives with the same digits started from exactly the same traffic.
    /// </summary>
    public static string Fingerprint()
    {
        ulong hash = 14695981039346656037UL;
        Add(ref hash, SimClock.Now);
        foreach (TrafficActor actor in TrafficWorld.Actors)   // in list order, which decides ties
            if (actor.kind != ActorKind.Ego && actor.transform != null)
            {
                Add(ref hash, actor.transform.name);
                Add(ref hash, actor.transform.position);
                Add(ref hash, actor.transform.rotation);
                Add(ref hash, actor.velocity);
                Add(ref hash, actor.emergencyActive);
            }
        foreach (JunctionControl junction in TrafficWorld.Junctions)
        {
            Add(ref hash, junction.LightFor(Vector3.forward));
            Add(ref hash, junction.LightFor(Vector3.right));
        }
        var ordered = new List<Memory>(memories);
        ordered.Sort((a, b) => string.CompareOrdinal(a.key, b.key));
        foreach (Memory memory in ordered)
        {
            if (memory.owner == null || memory.owner is CarsController || memory.owner is LLMPlannerClient)
                continue;
            Add(ref hash, memory.key);
            foreach (KeyValuePair<FieldInfo, object> field in memory.fields)
                Add(ref hash, field.Key.GetValue(memory.owner));
            foreach (FieldInfo field in memory.owner.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (field.FieldType == typeof(DriveRandom))
                    Add(ref hash, field.GetValue(memory.owner).ToString());
            foreach (KeyValuePair<IList, object[]> list in memory.lists)
                Add(ref hash, list.Key.Count);
            foreach (KeyValuePair<IDictionary, DictionaryEntry[]> map in memory.maps)
                Add(ref hash, map.Key.Count);
        }
        return hash.ToString("x16");
    }

    private static void Add(ref ulong hash, object value)
    {
        switch (value)
        {
            case float f: AddBits(ref hash, BitConverter.SingleToInt32Bits(f)); break;
            case Vector3 v: for (int i = 0; i < 3; i++) AddBits(ref hash, BitConverter.SingleToInt32Bits(v[i])); break;
            case Quaternion q: for (int i = 0; i < 4; i++) AddBits(ref hash, BitConverter.SingleToInt32Bits(q[i])); break;
            case int n: AddBits(ref hash, n); break;
            case bool b: AddBits(ref hash, b ? 1 : 0); break;
            case string s: AddBits(ref hash, StableHash(s)); break;
            case Enum e: AddBits(ref hash, Convert.ToInt32(e)); break;
            case TrafficActor actor: AddBits(ref hash, StableHash(actor.transform != null ? actor.transform.name : "gone")); break;
            case UnityEngine.Object o: AddBits(ref hash, StableHash(o != null ? o.name : "gone")); break;
            case null: AddBits(ref hash, -1); break;
        }
    }

    private static void AddBits(ref ulong hash, int bits)   // FNV-1a
    {
        for (int shift = 0; shift < 32; shift += 8)
            hash = (hash ^ (byte)(bits >> shift)) * 1099511628211UL;
    }

    /// <summary>A hash that is the same in every run and on every machine (string.GetHashCode need not be).</summary>
    private static int StableHash(string text)
    {
        uint hash = 2166136261u;
        foreach (char c in text)
            hash = (hash ^ c) * 16777619u;
        return (int)hash;
    }
}
