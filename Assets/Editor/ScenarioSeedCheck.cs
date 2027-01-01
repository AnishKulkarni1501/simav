using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Checks the Play-mode scenario seed (CarRLAgent.LoadScenario, the panel's Load button): loading the same
/// seed twice gives the same start and obstacles, and a held-out seed starts its route in Residential St. With
/// "Seed traffic" on, the traffic must start the same way too, whatever it was doing before: the digits printed are
/// those of the validation drive with that seed (last column of its episodes file).
///   Unity.exe -batchmode -projectPath . -executeMethod ScenarioSeedCheck.RunFromCommandLine -logFile seed_check.log
/// Writes TestTownPreviews/scenario_seed_check.txt.
/// </summary>
[InitializeOnLoad]
public static class ScenarioSeedCheck
{
    private const string ActiveKey = "ScenarioSeedCheck.Active";
    private static readonly int[] Seeds = { 7000000, 7000001, 7100000 };
    private static readonly int[] TrafficSeeds = { 9000000, 9000001 };
    private static float nextLoadAt;
    private static int step;
    private static readonly StringBuilder report = new StringBuilder();
    private static readonly Dictionary<string, string> firstLoad = new Dictionary<string, string>();
    private static int problems;

    static ScenarioSeedCheck()
    {
        if (SessionState.GetBool(ActiveKey, false))
            EditorApplication.update += Tick;
    }

    public static void RunFromCommandLine()
    {
        string scene = "Assets/Scenes/TestTown.unity";
        string[] args = System.Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "-scene") scene = args[i + 1];
        EditorSceneManager.OpenScene(scene);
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
        // Each seed: seen twice (must match), then held-out once.
        int total = Seeds.Length * 3;
        if (step < total)
        {
            int seed = Seeds[step / 3];
            int kind = step % 3;
            bool heldOut = kind == 2;
            agent.LoadScenario(seed, heldOut);
            string state = Describe(agent);
            string key = seed + (heldOut ? " held-out" : " seen");
            report.AppendLine($"{key,-18} load {(kind == 1 ? 2 : 1)}: {agent.LastScenario}");
            report.AppendLine($"{"",18}  {state}");
            if (kind == 0)
                firstLoad[key] = state;
            else if (kind == 1 && firstLoad[key] != state)
            {
                problems++;
                report.AppendLine($"{"",18}  PROBLEM: second load differs from the first");
            }
            if (heldOut)
            {
                var randomizer = agent.GetComponent<RLScenarioRandomizer>();
                var car = agent.GetComponent<CarsController>();
                bool throughStreet = car.Route != null && car.Route.Points.Any(p => randomizer.InHeldOutArea(p));
                if (!throughStreet)
                {
                    problems++;
                    report.AppendLine($"{"",18}  PROBLEM: held-out route does not pass through Residential St");
                }
            }
            step++;
            return;
        }
        // "Seed traffic" on: first one seed, then the other, then both again, with 3 s of driving in between.
        if (step < total + 2 * TrafficSeeds.Length)
        {
            if (Time.time < nextLoadAt)
                return;
            int seed = TrafficSeeds[(step - total) % TrafficSeeds.Length];
            agent.seedTraffic = true;
            agent.LoadScenario(seed, false);
            string start = SeededDrive.Fingerprint();
            string key = seed + " + traffic";
            bool again = firstLoad.TryGetValue(key, out string first);
            report.AppendLine($"{key,-18} load {(again ? 2 : 1)}: {start}, {agent.LastScenario}");
            if (again && first != start)
            {
                problems++;
                report.AppendLine($"{"",18}  PROBLEM: the traffic starts differently the second time");
            }
            firstLoad[key] = start;
            nextLoadAt = Time.time + 3f;
            step++;
            return;
        }
        report.Insert(0, $"Scenario seed check: {Seeds.Length + TrafficSeeds.Length} seeds, {problems} problem(s).\n");
        string dir = Path.Combine(Directory.GetCurrentDirectory(), "TestTownPreviews");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "scenario_seed_check.txt"), report.ToString());
        Debug.Log(report.ToString());
        SessionState.SetBool(ActiveKey, false);
        EditorApplication.update -= Tick;
        EditorApplication.ExitPlaymode();
        if (Application.isBatchMode)
            EditorApplication.Exit(problems == 0 ? 0 : 1);
    }

    private static string Describe(CarRLAgent agent)
    {
        Vector3 p = agent.transform.position;
        var randomizer = agent.GetComponent<RLScenarioRandomizer>();
        var car = agent.GetComponent<CarsController>();
        var placed = randomizer.Obstacles.Where(o => o.gameObject.activeSelf)
            .Select(o => $"{o.name.Split('(')[0].Trim()} ({o.transform.position.x:F1}, {o.transform.position.z:F1})");
        return $"car at ({p.x:F1}, {p.z:F1}) heading {agent.transform.eulerAngles.y:F0}, route {(car.Route != null ? car.Route.Length : 0f):F0} m; obstacles: {string.Join("; ", placed.DefaultIfEmpty("none"))}";
    }
}
