using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Checks RLScenarioRandomizer without training: plays TestTown, sets up 40 episodes one after another and
/// checks each one: the route was planned, the car starts on asphalt and outside the held-out street, and
/// every obstacle sits on asphalt, outside the held-out street, near the route ahead. No policy runs and
/// nothing drives. Writes TestTownPreviews/rl_scenario_check.txt.
///   Unity.exe -batchmode -projectPath . -executeMethod RLScenarioCheck.RunFromCommandLine -logFile rl_scenario_check.log
/// </summary>
[InitializeOnLoad]
public static class RLScenarioCheck
{
    private const string ActiveKey = "RLScenarioCheck.Active";
    private const int Episodes = 40;
    private static int done;
    private static int problems;
    private static RLScenarioRandomizer randomizer;
    private static readonly StringBuilder report = new StringBuilder();

    static RLScenarioCheck()
    {
        if (SessionState.GetBool(ActiveKey, false))
            EditorApplication.update += Tick;
    }

    public static void RunFromCommandLine()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/TestTown.unity");
        SessionState.SetBool(ActiveKey, true);
        EditorApplication.update -= Tick;
        EditorApplication.update += Tick;
        EditorApplication.EnterPlaymode();
    }

    private static void Tick()
    {
        if (!EditorApplication.isPlaying || Time.time < 2f)
            return;
        var car = Object.FindFirstObjectByType<CarsController>();
        if (car == null)
            return;
        if (randomizer == null && !car.TryGetComponent(out randomizer))
            randomizer = car.gameObject.AddComponent<RLScenarioRandomizer>();

        bool random = randomizer.PrepareEpisode(car, car.GetComponent<Rigidbody>());
        if (!random)
        {
            car.SetRouteGoalsOverride(null);
            car.RestartRouteFrom(0);   // A-to-B from wherever the car is (the agent's own start is not used here)
        }
        randomizer.PlaceObstacles(car);
        Check(car);

        if (++done >= Episodes)
            Finish();
    }

    private static void Check(CarsController car)
    {
        var line = new StringBuilder($"{done + 1,2}: {randomizer.LastEpisode}; start ({car.transform.position.x:F0}, {car.transform.position.z:F0})");
        var issues = new StringBuilder();
        RoadRoute route = car.Route;
        if (route == null)
            issues.Append(" NO ROUTE;");
        if (!RoadNetwork.TryGetRoadInfo(car.transform.position, out float d, out float hw, out _) || d > hw)
            issues.Append($" start off asphalt ({d:F1} of {hw:F1} m);");
        if (randomizer.LastRouteRandom && randomizer.InHeldOutArea(car.transform.position))
            issues.Append(" start in held-out area;");
        foreach (StaticObstacle obstacle in randomizer.Obstacles)
        {
            if (!obstacle.gameObject.activeSelf)
                continue;
            Vector3 p = obstacle.transform.position;
            RoadNetwork.TryGetRoadInfo(p, out float od, out float ohw, out bool inJunction);
            float fromRoute = float.PositiveInfinity;
            if (route != null)
                foreach (Vector3 q in route.Points)
                    fromRoute = Mathf.Min(fromRoute, Vector2.Distance(new Vector2(p.x, p.z), new Vector2(q.x, q.z)));
            line.Append($" | {obstacle.name.Replace("RL random ", "")} at ({p.x:F0}, {p.z:F0}) {od:F1}/{ohw:F1} m from centre, {fromRoute:F1} m from route");
            if (od + obstacle.halfWidth > ohw + 0.3f)
                issues.Append($" obstacle off asphalt at ({p.x:F0}, {p.z:F0});");
            if (randomizer.InHeldOutArea(p))
                issues.Append(" obstacle in held-out area;");
            if (inJunction)
                issues.Append(" obstacle in a junction;");
            if (fromRoute > ohw * 2f + 1f)
                issues.Append(" obstacle far from route;");
        }
        if (issues.Length > 0)
        {
            problems++;
            line.Append("  !!" + issues);
        }
        report.AppendLine(line.ToString());
    }

    private static void Finish()
    {
        EditorApplication.update -= Tick;
        SessionState.SetBool(ActiveKey, false);
        report.Insert(0, $"RL scenario check: {Episodes} episodes, {problems} with problems\n");
        Directory.CreateDirectory("TestTownPreviews");
        File.WriteAllText("TestTownPreviews/rl_scenario_check.txt", report.ToString());
        Debug.Log(report.ToString());
        EditorApplication.Exit(problems == 0 ? 0 : 1);
    }
}
