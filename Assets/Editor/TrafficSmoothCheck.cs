using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Does traffic move smoothly in normal play? The autopilot drives from A to B while every road user is watched frame by
/// frame: jumps (further than it can drive in that time), sudden turns, and vehicles inside each other. Changes nothing.
/// Writes TestTownPreviews/traffic_smooth_check.txt.
/// Command line (Unity closed): Unity.exe -batchmode -projectPath . -executeMethod TrafficSmoothCheck.RunFromCommandLine [-seconds 400] [-scene path]
/// </summary>
[InitializeOnLoad]
public static class TrafficSmoothCheck
{
    private const string ActiveKey = "TrafficSmoothCheck.Active", SecondsKey = "TrafficSmoothCheck.Seconds";

    private struct Seen { public Vector3 position; public float yaw, time; }
    private static readonly Dictionary<TrafficActor, Seen> last = new Dictionary<TrafficActor, Seen>();
    private static readonly List<string> events = new List<string>();
    private static readonly Dictionary<string, int> counts = new Dictionary<string, int>();
    private static readonly Dictionary<string, float> inside = new Dictionary<string, float>();
    private static float begunAt = -1f, lastTime;

    static TrafficSmoothCheck()
    {
        if (SessionState.GetBool(ActiveKey, false))
            EditorApplication.update += Tick;   // entering Play mode reloads scripts
    }

    public static void RunFromCommandLine()
    {
        string[] args = System.Environment.GetCommandLineArgs();
        string Arg(string name, string otherwise) { int i = System.Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : otherwise; }
        EditorSceneManager.OpenScene(Arg("-scene", "Assets/Scenes/TestTown.unity"));
        SessionState.SetFloat(SecondsKey, float.Parse(Arg("-seconds", "400"), System.Globalization.CultureInfo.InvariantCulture));
        SessionState.SetBool(ActiveKey, true);
        EditorApplication.update += Tick;
        EditorApplication.EnterPlaymode();
    }

    private static void Tick()
    {
        if (!EditorApplication.isPlaying || Time.time < 1f)
            return;
        if (begunAt < 0f)
        {
            begunAt = Time.time;
            CarsController car = Object.FindFirstObjectByType<CarsController>();
            if (car != null)
                car.SetDriveMode(DriveMode.Heuristic);
            Time.timeScale = 3f;
        }
        if (Time.time > lastTime + 0.019f)   // not more often than the physics steps: between them nobody moves
        {
            lastTime = Time.time;
            Watch();
        }
        if (Time.time - begunAt < SessionState.GetFloat(SecondsKey, 400f))
            return;
        SessionState.SetBool(ActiveKey, false);
        EditorApplication.update -= Tick;
        Report();
        EditorApplication.Exit(0);
    }

    private static void Watch()
    {
        TrafficActor ego = TrafficWorld.Actors.Find(a => a.kind == ActorKind.Ego);
        Camera view = Camera.main;
        foreach (TrafficActor actor in TrafficWorld.Actors)
        {
            if (actor.transform == null || actor.kind == ActorKind.Ego || actor.owner is StaticObstacle)
                continue;
            Vector3 now = actor.transform.position;
            float yaw = actor.transform.eulerAngles.y;
            if (last.TryGetValue(actor, out Seen seen))
            {
                float dt = Time.time - seen.time, moved = Vector3.Distance(now, seen.position);
                float distance = ego != null ? Vector3.Distance(ego.Position, now) : -1f;
                bool inView = view != null && InView(view, now) || view != null && InView(view, seen.position);
                if (moved > 15f * dt + 0.5f)
                    Note("jump", actor, $"{moved:F1} m in {dt:F2} s", distance, inView);
                else if (actor.IsVehicle && Mathf.Abs(Mathf.DeltaAngle(yaw, seen.yaw)) > 150f * dt + 8f)
                    Note("sudden turn", actor, $"{Mathf.DeltaAngle(seen.yaw, yaw):F0} degrees in {dt:F2} s", distance, inView);
            }
            last[actor] = new Seen { position = now, yaw = yaw, time = Time.time };
        }
        // Two vehicles in one place: the middle of one well inside the outline of the other.
        List<TrafficActor> vehicles = TrafficWorld.Actors.Where(a => a.transform != null && a.IsVehicle).ToList();
        for (int i = 0; i < vehicles.Count; i++)
            for (int j = i + 1; j < vehicles.Count; j++)
                if (Overlap(vehicles[i], vehicles[j]) > 0.25f)
                {
                    string pair = $"{vehicles[i].transform.name} + {vehicles[j].transform.name}";
                    inside.TryGetValue(pair, out float s);
                    inside[pair] = s + Time.deltaTime;
                }
    }

    private static bool InView(Camera camera, Vector3 p)
    {
        Vector3 v = camera.WorldToViewportPoint(p);
        return v.z > 0f && v.z < 250f && v.x > 0f && v.x < 1f && v.y > 0f && v.y < 1f;
    }

    /// <summary>How deep two outlines are inside each other (m, 0 when apart), by the separating axes of both.</summary>
    private static float Overlap(TrafficActor a, TrafficActor b)
    {
        Vector3 between = b.Position - a.Position;
        between.y = 0f;
        if (between.magnitude > a.halfLength + b.halfLength + 1f)
            return 0f;
        float least = float.PositiveInfinity;
        foreach (Vector3 axis in new[] { a.Forward, Vector3.Cross(Vector3.up, a.Forward), b.Forward, Vector3.Cross(Vector3.up, b.Forward) })
            least = Mathf.Min(least, Reach(a, axis) + Reach(b, axis) - Mathf.Abs(Vector3.Dot(between, axis)));
        return Mathf.Max(0f, least);
    }

    private static float Reach(TrafficActor x, Vector3 axis) =>
        x.halfLength * Mathf.Abs(Vector3.Dot(x.Forward, axis)) + x.halfWidth * Mathf.Abs(Vector3.Dot(Vector3.Cross(Vector3.up, x.Forward), axis));

    private static void Note(string what, TrafficActor actor, string how, float distance, bool inView)
    {
        string key = (actor.IsVehicle ? "vehicle " : "walker or animal ") + what + (inView ? " in the player's view" : " out of view");
        counts.TryGetValue(key, out int n);
        counts[key] = n + 1;
        if (events.Count < 400)
            events.Add($"{Time.time - begunAt,6:F1} s  {what}: {actor.transform.name} ({actor.kind}), {how}, {distance:F0} m from our car{(inView ? ", IN VIEW" : "")}");
    }

    private static void Report()
    {
        Camera view = Camera.main;
        var text = new StringBuilder($"Camera: {(view != null ? view.name + " at " + view.transform.position : "NONE, nothing counts as in view")}\nTraffic smoothness, {Time.time - begunAt:F0} s of normal play, {last.Count} moving road users\n");
        foreach (KeyValuePair<string, int> c in counts.OrderByDescending(c => c.Value))
            text.AppendLine($"{c.Key}: {c.Value}");
        text.AppendLine($"pairs of vehicles more than 0.25 m inside each other: {inside.Count}, {inside.Values.Sum():F0} s in all");
        foreach (KeyValuePair<string, float> p in inside.OrderByDescending(p => p.Value).Take(25))
            text.AppendLine($"  {p.Value:F1} s  {p.Key}");
        foreach (string e in events)
            text.AppendLine(e);
        Directory.CreateDirectory("TestTownPreviews");
        File.WriteAllText("TestTownPreviews/traffic_smooth_check.txt", text.ToString());
    }
}
