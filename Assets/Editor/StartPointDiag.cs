using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Diagnostic for seeded A-to-B start points: dumps everything CarRLAgent.TryPickStart depends on
/// (waypoints, the planned A-to-B route, the curriculum list of parked obstacles along it, in order, and the
/// registry order of parked obstacles), then loads the given seeds. Compare two dumps to see which input changed.
///   Unity.exe -batchmode -projectPath . -executeMethod StartPointDiag.RunFromCommandLine -tag before [-scene path]
/// Writes TestTownPreviews/start_point_diag_&lt;tag&gt;.txt.
/// </summary>
[InitializeOnLoad]
public static class StartPointDiag
{
    private const string ActiveKey = "StartPointDiag.Active";
    private const string TagKey = "StartPointDiag.Tag";
    private static readonly int[] Seeds = { 7000001, 7000003, 7000005, 7100001, 7200001 };

    static StartPointDiag()
    {
        if (SessionState.GetBool(ActiveKey, false))
            EditorApplication.update += Tick;
    }

    public static void RunFromCommandLine()
    {
        string scene = "Assets/Scenes/TestTown.unity", tag = "dump";
        string[] args = System.Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "-scene") scene = args[i + 1];
            if (args[i] == "-tag") tag = args[i + 1];
        }
        EditorSceneManager.OpenScene(scene);
        SessionState.SetString(TagKey, tag);
        SessionState.SetBool(ActiveKey, true);
        EditorApplication.update -= Tick;
        EditorApplication.update += Tick;
        EditorApplication.EnterPlaymode();
    }

    private static void Tick()
    {
        if (!EditorApplication.isPlaying || Time.time < 2f)
            return;
        var agent = Object.FindFirstObjectByType<CarRLAgent>();
        if (agent == null)
            return;
        EditorApplication.update -= Tick;
        SessionState.SetBool(ActiveKey, false);
        var report = new StringBuilder();
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        System.Type t = typeof(CarRLAgent);
        t.GetMethod("CacheStartRoute", flags).Invoke(agent, null);
        var route = (List<Vector3>)t.GetField("startRoute", flags).GetValue(agent);
        var dist = (List<float>)t.GetField("startRouteDistance", flags).GetValue(agent);
        var obst = (List<float>)t.GetField("obstacleStartDistances", flags).GetValue(agent);

        report.AppendLine("Waypoints: " + string.Join(" ", agent.waypoints.Select(w => w == null ? "null" : $"({w.position.x:F2},{w.position.y:F3},{w.position.z:F2})")));
        report.AppendLine($"A-to-B route: {route?.Count ?? 0} points, {(dist != null ? dist[dist.Count - 1] : 0f):F3} m");
        if (route != null)
        {
            double hash = 0;
            for (int i = 0; i < route.Count; i++)
                hash += (i + 1) * (route[i].x * 0.37 + route[i].z * 0.61);
            report.AppendLine($"  route fingerprint {hash:F3}; first {route[0]:F2} last {route[route.Count - 1]:F2}");
        }
        report.AppendLine($"Curriculum list (registry order), {obst?.Count ?? 0} entries: " + string.Join(", ", obst?.Select(d => d.ToString("F1")) ?? new string[0]));
        report.AppendLine($"  sorted: " + string.Join(", ", obst?.OrderBy(d => d).Select(d => d.ToString("F1")) ?? new string[0]));
        var statics = TrafficWorld.Actors.Where(a => a.transform != null && a.owner is StaticObstacle).ToList();
        report.AppendLine($"Parked obstacles in registry order ({statics.Count}, active ones only listed with position):");
        foreach (TrafficActor a in statics)
            report.AppendLine($"  {(a.transform.gameObject.activeInHierarchy ? "on " : "off")} {a.transform.name} ({a.Position.x:F2}, {a.Position.z:F2}) sibling {a.transform.GetSiblingIndex()}");
        int first = 7000000, count = 0;
        string[] cl = System.Environment.GetCommandLineArgs();
        for (int i = 0; i < cl.Length - 1; i++)
        {
            if (cl[i] == "-first") int.TryParse(cl[i + 1], out first);
            if (cl[i] == "-count") int.TryParse(cl[i + 1], out count);
        }
        IEnumerable<int> seeds = count > 0 ? Enumerable.Range(first, count) : Seeds;
        foreach (int seed in seeds)
        {
            agent.LoadScenario(seed, false);
            Vector3 p = agent.transform.position;
            report.AppendLine($"seed {seed}: {agent.LastScenario}; car at ({p.x:F2}, {p.z:F2})");
        }
        string dir = Path.Combine(Directory.GetCurrentDirectory(), "TestTownPreviews");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, $"start_point_diag_{SessionState.GetString(TagKey, "dump")}.txt"), report.ToString());
        EditorApplication.ExitPlaymode();
        if (Application.isBatchMode)
            EditorApplication.Exit(0);
    }
}
