using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Drives the Test Town ego car from A to B in Play mode with the HEURISTIC autopilot and
/// records what happened: a log line every 2 s (position, speed, on-road, route left,
/// collisions, controller status) plus chase-camera snapshots, written to
/// TestTownPreviews/play_check.txt and play_*.png.
///
/// Menu: Capstone > Run Test Town Drive Check.
/// Command line (Unity closed):
///   Unity.exe -batchmode -projectPath . -executeMethod TestTownPlayCheck.RunFromCommandLine -logFile check.log
/// </summary>
[InitializeOnLoad]
public static class TestTownPlayCheck
{
    private const string ActiveKey = "TestTownPlayCheck.Active";
    private const string ExitKey = "TestTownPlayCheck.ExitWhenDone";
    private static float TimeLimitSeconds =>
        SessionState.GetBool(NarrowKey, false) ? 300f : SessionState.GetBool(SingleRoadKey, false) ? 600f : 720f;
    private static readonly float[] SnapshotTimes = BuildSnapshotTimes();
    private static float[] BuildSnapshotTimes() { var t = new float[24]; for (int i = 0; i < t.Length; i++) t[i] = 5f + i * 30f; return t; }

    private static float nextLogTime;
    private static float nextDatasetTime;
    private static int datasetFrames;
    private static Vector3 lastDatasetPosition = Vector3.positiveInfinity;
    private static int nextSnapshot;
    private static int startCollisions = -1;
    private static int lastCollisions;
    private static readonly System.Collections.Generic.Dictionary<TrafficAgent, float> stoppedSince = new System.Collections.Generic.Dictionary<TrafficAgent, float>();
    private static readonly System.Collections.Generic.HashSet<string> longStops = new System.Collections.Generic.HashSet<string>();
    private static int overlapSamples;
    private static readonly System.Collections.Generic.HashSet<string> overlapPairs = new System.Collections.Generic.HashSet<string>();
    private static readonly StringBuilder report = new StringBuilder();

    static TestTownPlayCheck()
    {
        // Entering Play mode reloads scripts; resume the check afterwards.
        if (SessionState.GetBool(ActiveKey, false))
            EditorApplication.update += Tick;
    }

    [MenuItem("Capstone/Run Test Town Drive Check")]
    public static void RunFromMenu() => Begin(exitWhenDone: false);

    public static void RunFromCommandLine() => Begin(exitWhenDone: true);

    private const string SoakKey = "TestTownPlayCheck.Soak";
    private const string RLKey = "TestTownPlayCheck.RL";

    /// <summary>The same drive check with the trained PPO policy (Behavior Parameters > Model) driving.</summary>
    public static void RunRLFromCommandLine()
    {
        SessionState.SetBool(RLKey, true);
        Begin(exitWhenDone: true);
    }

    /// <summary>Diagnostic: the raw PPO policy with the RL safety shield switched off.</summary>
    public static void RunRLNoShieldFromCommandLine()
    {
        SessionState.SetBool(NoShieldKey, true);
        RunRLFromCommandLine();
    }
    private const string NoShieldKey = "TestTownPlayCheck.NoShield";

    private const string ExternalKey = "TestTownPlayCheck.External";

    /// <summary>
    /// The drive check with the car in MANUAL mode, for an outside program driving it through the
    /// keyboard (DetectionServer/screen_agent.py). Click into the Game view after Play starts.
    /// Besides the usual report (play_check_external.txt) it writes external_telemetry.jsonl: every
    /// 0.2 s the wall-clock time (Unix seconds, to join with the agent's log), position, speed,
    /// on-road, route left, collisions, and the gap, closing speed and time to collision to the
    /// nearest road user ahead in the car's corridor.
    /// </summary>
    [MenuItem("Capstone/Run Drive Check (External Keyboard Agent)")]
    public static void RunExternalFromMenu()
    {
        SessionState.SetBool(ExternalKey, true);
        Begin(exitWhenDone: false);
    }

    private const string SingleRoadKey = "TestTownPlayCheck.SingleRoad";

    /// <summary>
    /// External-agent check on one stretch of road: from A east along South Rd, past the
    /// broken-down car parked in the ego lane (55 m ahead; it never moves, so the driver must
    /// overtake it), through the centre-south junction with a left turn, to a goal 80 m up the
    /// centre road (about 190 m, 600 s limit from Play). Tests overtaking a stationary vehicle and turning
    /// without cutting the corner. From the command line (Editor with graphics, not -batchmode):
    ///   Unity.exe -projectPath . -executeMethod TestTownPlayCheck.RunExternalSingleRoadFromCommandLine
    /// The Editor quits when the run ends.
    /// </summary>
    [MenuItem("Capstone/Run Drive Check (External Keyboard Agent, Single Road)")]
    public static void RunExternalSingleRoadFromMenu()
    {
        SessionState.SetBool(SingleRoadKey, true);
        RunExternalFromMenu();
    }

    public static void RunExternalSingleRoadFromCommandLine()
    {
        SessionState.SetBool(ExternalKey, true);
        SessionState.SetBool(SingleRoadKey, true);
        Begin(exitWhenDone: true);
    }

    private const string PlannerKey = "TestTownPlayCheck.Planner";
    private const string NarrowKey = "TestTownPlayCheck.Narrow";
    /// <summary>-rule off: the RL policy drives alone, without the overtaking rule taking over (the safety shield stays).</summary>
    private const string NoRuleKey = "TestTownPlayCheck.NoRule";

    /// <summary>
    /// Any driver on any test route, for scripts:
    ///   Unity.exe -batchmode -projectPath . -executeMethod TestTownPlayCheck.RunFromArgs -driver rl -route narrow
    /// -driver heuristic | planner | rl;  -route full | single | narrow.
    /// The narrow route is the whole Residential St (about 210 m, 300 s limit): the car starts at its
    /// north end in the southbound lane and must weave through the staggered parked cars, the
    /// car reversing out of a driveway, speed breakers, crossing dogs and oncoming traffic.
    /// Reports go to TestTownPreviews/play_check_<driver>[_single|_narrow].txt (the heuristic full
    /// route keeps play_check.txt), telemetry to <driver>_telemetry.jsonl.
    /// </summary>
    public static void RunFromArgs()
    {
        string driver = "heuristic", routeName = "full";
        string[] args = System.Environment.GetCommandLineArgs();
        for (int i = 0; i + 1 < args.Length; i++)
        {
            if (args[i] == "-driver") driver = args[i + 1].ToLowerInvariant();
            if (args[i] == "-route") routeName = args[i + 1].ToLowerInvariant();
            if (args[i] == "-rule") SessionState.SetBool(NoRuleKey, args[i + 1].ToLowerInvariant() == "off");
            if (args[i] == "-shield") SessionState.SetBool(NoShieldKey, args[i + 1].ToLowerInvariant() == "off");
        }
        SessionState.SetBool(PlannerKey, driver == "planner");
        SessionState.SetBool(RLKey, driver == "rl");
        SessionState.SetBool(SingleRoadKey, routeName == "single");
        SessionState.SetBool(NarrowKey, routeName == "narrow");
        Begin(exitWhenDone: true);
    }

    // Residential St runs north-south at x = -240; keep-left southbound traffic uses x = -238.
    private static readonly Vector3 NarrowStart = new Vector3(-238f, 0f, 104f);
    private static readonly Vector3 NarrowGoal = new Vector3(-238f, 0f, -100f);

    /// <summary>
    /// The drive check with the LLM as tactical planner (LLMPlannerClient asks the detection
    /// server's /plan endpoint; the autopilot executes). Start the server first
    /// (DetectionServer/run_server.bat). Works in -batchmode: no window or keyboard involved.
    /// Writes play_check_planner.txt and planner_telemetry.jsonl; decisions go to
    /// DetectionServer/plan_log.jsonl.
    /// </summary>
    [MenuItem("Capstone/Run Drive Check (LLM Planner)")]
    public static void RunPlannerFromMenu()
    {
        SessionState.SetBool(PlannerKey, true);
        Begin(exitWhenDone: false);
    }

    public static void RunPlannerFromCommandLine()
    {
        SessionState.SetBool(PlannerKey, true);
        Begin(exitWhenDone: true);
    }

    /// <summary>LLM planner on the single-road test (see RunExternalSingleRoadFromMenu).</summary>
    public static void RunPlannerSingleRoadFromCommandLine()
    {
        SessionState.SetBool(SingleRoadKey, true);
        RunPlannerFromCommandLine();
    }

    /// <summary>Rule-based autopilot on the single-road test (baseline E1 for the planner runs).</summary>
    public static void RunHeuristicSingleRoadFromCommandLine()
    {
        SessionState.SetBool(SingleRoadKey, true);
        Begin(exitWhenDone: true);
    }

    private static void EnsurePlanner()
    {
        if (Object.FindFirstObjectByType<LLMPlannerClient>() == null)
            new GameObject("LLM Planner").AddComponent<LLMPlannerClient>();
    }

    private static string ModeName =>
        SessionState.GetBool(ExternalKey, false) ? "external" :
        SessionState.GetBool(PlannerKey, false) ? "planner" :
        SessionState.GetBool(RLKey, false) ? "rl" : "heuristic";

    private static readonly Vector3 SingleRoadGoal = new Vector3(-2f, 0f, -40f);   // northbound (keep-left) lane of the centre road

    private const float TelemetryInterval = 0.2f;
    private static float nextTelemetryTime;
    private static StreamWriter telemetry;

    /// <summary>Traffic only: the ego car stays parked; after 240 s every agent's state is dumped.</summary>
    public static void RunTrafficSoakFromCommandLine()
    {
        SessionState.SetBool(SoakKey, true);
        Begin(exitWhenDone: true);
    }

    private static void Begin(bool exitWhenDone)
    {
        EditorSceneManager.OpenScene("Assets/Scenes/TestTown.unity");
        SessionState.SetBool(ActiveKey, true);
        SessionState.SetBool(ExitKey, exitWhenDone);
        EditorApplication.update -= Tick;
        EditorApplication.update += Tick;
        EditorApplication.EnterPlaymode();
    }

    private static void Tick()
    {
        if (!EditorApplication.isPlaying)
            return;
        var car = Object.FindFirstObjectByType<CarsController>();
        if (car == null || Time.time < 0.5f)
            return;

        bool soak = SessionState.GetBool(SoakKey, false);
        if (soak && report.Length == 0)
        {
            report.AppendLine("Traffic soak test (ego parked)");
            nextLogTime = Time.time;
            stoppedSince.Clear(); longStops.Clear(); overlapPairs.Clear(); overlapSamples = 0;
        }
        if (soak)
        {
            if (Time.time >= nextLogTime)
            {
                nextLogTime += 2f;
                SampleTraffic();
                int moving = 0;
                foreach (TrafficAgent a in Object.FindObjectsByType<TrafficAgent>(FindObjectsSortMode.None)) if (a.SpeedKph > 1f) moving++;
                report.AppendLine($"{Time.time,6:F0}s moving {moving}");
            }
            if (Time.time > 240f)
            {
                foreach (TrafficAgent a in Object.FindObjectsByType<TrafficAgent>(FindObjectsSortMode.None))
                    report.AppendLine($"  {a.name}: {a.DebugState}");
                SessionState.SetBool(SoakKey, false);
                Finish(car, false);
            }
            return;
        }

        bool external = SessionState.GetBool(ExternalKey, false);
        bool planner = SessionState.GetBool(PlannerKey, false);
        bool singleRoad = SessionState.GetBool(SingleRoadKey, false);
        bool narrow = SessionState.GetBool(NarrowKey, false);
        DriveMode wanted = external ? DriveMode.Manual : planner ? DriveMode.LLM :
            SessionState.GetBool(RLKey, false) ? DriveMode.RL : DriveMode.Heuristic;
        // The car starts in Manual, so the external check starts on its first tick instead of on a mode change.
        if (car.Mode != wanted || (external && report.Length == 0))
        {
            if (planner)
            {
                car.llmPlannerMode = true;
                EnsurePlanner();
            }
            car.SetDriveMode(wanted);
            if (singleRoad && car.TryGetComponent(out CarRLAgent routeAgent) &&
                routeAgent.waypoints != null && routeAgent.waypoints.Length > 0)
            {
                var goal = new GameObject("Single-road goal").transform;
                goal.position = SingleRoadGoal;
                routeAgent.waypoints = new[] { routeAgent.waypoints[0], goal };
                if (!external)
                    car.PlanRoute();
            }
            if (narrow && car.TryGetComponent(out CarRLAgent narrowAgent) &&
                narrowAgent.waypoints != null && narrowAgent.waypoints.Length > 0)
            {
                // Place the car at the north end of the street, facing south, at rest.
                Vector3 start = new Vector3(NarrowStart.x, car.transform.position.y + 0.3f, NarrowStart.z);
                Quaternion facing = Quaternion.Euler(0f, 180f, 0f);
                car.transform.SetPositionAndRotation(start, facing);
                if (car.TryGetComponent(out Rigidbody body))
                {
                    body.position = start;
                    body.rotation = facing;
                    body.linearVelocity = Vector3.zero;
                    body.angularVelocity = Vector3.zero;
                }
                Physics.SyncTransforms();
                var from = new GameObject("Narrow-street start").transform;
                from.position = start;
                var goal = new GameObject("Narrow-street goal").transform;
                goal.position = NarrowGoal;
                narrowAgent.waypoints = new[] { from, goal };
                car.SetAgentControls(0f, 0f, 1f);
                car.RestartRouteFrom(1);   // as the RL respawn does: route from here to the goal
                car.RefreshRoadGeometry();
            }
            if (SessionState.GetBool(NoShieldKey, false))
                car.rlSafetyShield = false;
            if (SessionState.GetBool(NoRuleKey, false))
                car.rlOvertakeRule = false;
            startCollisions = car.CollisionCount;
            report.Clear();
            string label = (external ? "External keyboard agent (Manual)" : planner ? "LLM planner" :
                $"{wanted}{(car.rlSafetyShield ? "" : " (no safety shield)")}{(SessionState.GetBool(NoRuleKey, false) ? " (no overtaking rule)" : "")}") + (singleRoad ? ", single road" : narrow ? ", narrow street" : "");
            report.AppendLine($"{label} drive check in {EditorSceneManager.GetActiveScene().path}; route: {car.RouteStatus}");
            if (external)
            {
                car.TrackRouteInManual = true;
                VehicleUI.AgentView = true;
                MaximizeGameView();
            }
            // Telemetry for every driver, so full-route runs can be scored like single-road ones.
            {
                report.Clear();
                report.AppendLine($"{label} drive check in {EditorSceneManager.GetActiveScene().path}; route: {car.RouteStatus}");
                string dir = Path.Combine(Directory.GetCurrentDirectory(), "TestTownPreviews");
                Directory.CreateDirectory(dir);
                telemetry?.Dispose();
                telemetry = new StreamWriter(Path.Combine(dir, $"{ModeName}_telemetry.jsonl"), false) { AutoFlush = true };
                nextTelemetryTime = Time.time;
            }
            report.AppendLine("t(s)  x       z       speed  onRoad  centre(m)  routeLeft  collisions  status");
            nextLogTime = Time.time;
            nextSnapshot = 0;
            lastCollisions = car.CollisionCount;
            stoppedSince.Clear(); longStops.Clear(); overlapPairs.Clear(); overlapSamples = 0;
            DetectionGroundTruth.Reset();
            nextDatasetTime = Time.time + 3f;
            datasetFrames = 0;
            lastDatasetPosition = Vector3.positiveInfinity;
        }

        // Labelled frames from the detection camera for DetectionServer/evaluate_detection.py.
        // Only after moving 5 m, so a long stop does not fill the set with one view.
        if (telemetry != null && Time.time >= nextTelemetryTime)
        {
            nextTelemetryTime += TelemetryInterval;
            WriteTelemetry(car);
        }

        if (!external && Time.time >= nextDatasetTime)
        {
            nextDatasetTime += 3f;
            CameraCapture capture = Object.FindFirstObjectByType<CameraCapture>();
            if (capture != null && capture.targetCamera != null && Vector3.Distance(car.transform.position, lastDatasetPosition) > 5f)
            {
                DetectionGroundTruth.Capture(capture.targetCamera, datasetFrames++);
                lastDatasetPosition = car.transform.position;
            }
        }

        if (car.CollisionCount > lastCollisions)
        {
            report.AppendLine($"  !! {Time.time:F1}s collision with '{car.LastCollision}'");
            foreach (TrafficAgent a in Object.FindObjectsByType<TrafficAgent>(FindObjectsSortMode.None))
                if (a.name == car.LastCollision)
                    report.AppendLine($"     other: {a.DebugState}; ego at ({car.transform.position.x:F1},{car.transform.position.z:F1}) heading {car.transform.eulerAngles.y:F0}, other heading {a.transform.eulerAngles.y:F0}");
            lastCollisions = car.CollisionCount;
        }

        if (Time.time >= nextLogTime)
        {
            nextLogTime += 2f;
            SampleTraffic();
            Vector3 p = car.transform.position;
            report.AppendLine(string.Format("{0,5:F1} {1,7:F1} {2,7:F1} {3,6:F1}  {4,-6}  {5,9:F1}  {6,9:F0}  {7,10}  {8}",
                Time.time, p.x, p.z, car.CurrentSpeed, car.IsOnRoad ? "yes" : "NO",
                car.DistanceFromRoadCentre, car.CurrentWaypointDistance, car.CollisionCount - startCollisions, car.SelfDrivingStatus)
                + (car.Mode == DriveMode.RL && car.TryGetComponent(out CarRLAgent rlAgent) ? " || " + rlAgent.DebugLine : ""));
        }

        if (nextSnapshot < SnapshotTimes.Length && Time.time >= SnapshotTimes[nextSnapshot])
        {
            Snapshot(car.transform, $"play_{nextSnapshot:00}_{SnapshotTimes[nextSnapshot]:000}s.png");
            nextSnapshot++;
            int moving = 0;
            foreach (TrafficAgent a in Object.FindObjectsByType<TrafficAgent>(FindObjectsSortMode.None)) if (a.SpeedKph > 1f) moving++;
            report.AppendLine($"  -- traffic moving {moving}");
            if (nextSnapshot % 4 == 0)
                foreach (TrafficAgent a in Object.FindObjectsByType<TrafficAgent>(FindObjectsSortMode.None))
                    if (stoppedSince.TryGetValue(a, out float since) && Time.time - since > 20f)
                        report.AppendLine($"     stuck {Time.time - since:F0}s {a.name}: {a.DebugState}");
        }

        bool arrived = car.RouteComplete && car.CurrentSpeed < 1f;
        if (arrived || Time.time > TimeLimitSeconds)
            Finish(car, arrived);
    }

    /// <summary>Tracks traffic agents stuck for a long time and agents overlapping each other.</summary>
    private static void SampleTraffic()
    {
        TrafficAgent[] agents = Object.FindObjectsByType<TrafficAgent>(FindObjectsSortMode.None);
        foreach (TrafficAgent agent in agents)
        {
            if (agent.SpeedKph < 1f)
            {
                if (!stoppedSince.ContainsKey(agent)) stoppedSince[agent] = Time.time;
                else if (Time.time - stoppedSince[agent] > 60f) longStops.Add(agent.name);
            }
            else stoppedSince.Remove(agent);
        }
        for (int i = 0; i < agents.Length; i++)
            for (int j = i + 1; j < agents.Length; j++)
            {
                TrafficActor a = agents[i].Actor, b = agents[j].Actor;
                if (a == null || b == null) continue;
                Vector3 d = a.Position - b.Position; d.y = 0f;
                if (d.magnitude < 0.5f * (Mathf.Min(a.halfLength, a.halfWidth * 2f) + Mathf.Min(b.halfLength, b.halfWidth * 2f)))
                {
                    overlapSamples++;
                    overlapPairs.Add(agents[i].name + " <> " + agents[j].name);
                }
            }
    }

    private static void Snapshot(Transform car, string file)
    {
        string dir = Path.Combine(Directory.GetCurrentDirectory(), "TestTownPreviews");
        Directory.CreateDirectory(dir);
        var go = new GameObject("Drive Check Camera");
        var camera = go.AddComponent<Camera>();
        go.transform.position = car.position - car.forward * 9f + Vector3.up * 4.5f;
        go.transform.LookAt(car.position + car.forward * 6f + Vector3.up);
        camera.fieldOfView = 60f;
        var target = new RenderTexture(960, 540, 24);
        camera.targetTexture = target;
        camera.Render();
        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = target;
        var image = new Texture2D(960, 540, TextureFormat.RGB24, false);
        image.ReadPixels(new Rect(0, 0, 960, 540), 0, 0);
        image.Apply();
        File.WriteAllBytes(Path.Combine(dir, file), image.EncodeToPNG());
        RenderTexture.active = previous;
        camera.targetTexture = null;
        Object.DestroyImmediate(image);
        Object.DestroyImmediate(target);
        Object.DestroyImmediate(go);
    }

    /// <summary>Game view maximised and focused, so a screen capture of the Editor is mostly the game and keys reach it.</summary>
    private static void MaximizeGameView()
    {
        System.Type gameViewType = typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView");
        if (gameViewType == null)
            return;
        EditorWindow gameView = EditorWindow.GetWindow(gameViewType);
        gameView.maximized = true;
        gameView.Focus();
    }

    private static void WriteTelemetry(CarsController car)
    {
        Vector3 p = car.transform.position;
        Vector3 forward = Vector3.ProjectOnPlane(car.transform.forward, Vector3.up).normalized;
        TrafficWorld.FindLeader(p, forward, 0f, 1.25f, 45f, 2.4f, car, out float gap, out TrafficActor leader);
        float speed = car.SignedSpeedKph / 3.6f;
        float closing = leader != null ? speed - Vector3.Dot(leader.velocity, forward) : 0f;
        bool hasGap = leader != null && !float.IsInfinity(gap);
        float ttc = hasGap && closing > 0.1f ? gap / closing : -1f;
        bool leaderStatic = leader != null && (leader.owner is StaticObstacle || leader.kind == ActorKind.Static);
        float lateral = car.Route != null ? car.Route.LateralError(p) : 0f;
        string plan = car.Mode == DriveMode.LLM ? car.CurrentPlannerManeuver.ToString() : "";
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        telemetry.WriteLine(string.Format(inv,
            "{{\"wall_t\":{0:F3},\"sim_t\":{1:F2},\"x\":{2:F2},\"z\":{3:F2},\"speed_kph\":{4:F2},\"on_road\":{5},\"route_left_m\":{6:F1},\"route_complete\":{7},\"collisions\":{8},\"last_collision\":\"{9}\",\"leader\":\"{10}\",\"gap_m\":{11:F2},\"closing_mps\":{12:F2},\"ttc_s\":{13:F2},\"leader_static\":{14},\"lateral_m\":{15:F2},\"in_junction\":{16},\"plan\":\"{17}\"",
            System.DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0, Time.time, p.x, p.z, car.SignedSpeedKph,
            car.IsOnRoad ? "true" : "false", car.CurrentWaypointDistance, car.RouteComplete ? "true" : "false",
            car.CollisionCount - startCollisions, (car.LastCollision ?? "").Replace("\"", "'"),
            leader != null ? leader.kind.ToString() : "", hasGap ? gap : -1f, closing, ttc,
            leaderStatic ? "true" : "false", lateral, car.InsideIntersection ? "true" : "false", plan) + "}");
    }

    private static void Finish(CarsController car, bool arrived)
    {
        Snapshot(car.transform, "play_final.png");
        report.AppendLine(arrived
            ? $"RESULT: reached B in {Time.time:F0} s with {car.CollisionCount - startCollisions} collision(s)."
            : $"RESULT: did NOT reach B within {TimeLimitSeconds:F0} s ({car.CurrentWaypointDistance:F0} m left).");
        if (ScenarioDirector.Instance != null)
        {
            report.AppendLine($"Scenario director staged {ScenarioDirector.Instance.EventCount} event(s):");
            foreach (string e in ScenarioDirector.Instance.EventLog) report.AppendLine("  " + e);
        }
        report.AppendLine($"Traffic agents: {Object.FindObjectsByType<TrafficAgent>(FindObjectsSortMode.None).Length}; stopped > 60 s: {longStops.Count} {string.Join(", ", longStops)}");
        report.AppendLine($"Agent overlap samples: {overlapSamples} ({overlapPairs.Count} pairs) {string.Join("; ", overlapPairs)}");
        string dir = Path.Combine(Directory.GetCurrentDirectory(), "TestTownPreviews");
        Directory.CreateDirectory(dir);
        bool singleRoadRun = SessionState.GetBool(SingleRoadKey, false);
        bool narrowRun = SessionState.GetBool(NarrowKey, false);
        LLMPlannerClient plannerClient = Object.FindFirstObjectByType<LLMPlannerClient>();
        if (SessionState.GetBool(PlannerKey, false) && plannerClient != null)
            report.AppendLine($"Planner: {plannerClient.Decisions} decision(s), {plannerClient.Failures} failed request(s), {car.PlannerOverrides} deadlock-guard override(s); last: {plannerClient.Status}");
        if (ModeName == "rl")
            report.AppendLine($"RL overtaking rule: took over from the policy {car.RLOvertakeHandovers} time(s)");
        string reportName = ModeName == "heuristic" && !singleRoadRun && !narrowRun ? "play_check.txt"
            : $"play_check_{ModeName}{(singleRoadRun ? "_single" : narrowRun ? "_narrow" : "")}.txt";
        File.WriteAllText(Path.Combine(dir, reportName), report.ToString());
        telemetry?.Dispose();
        telemetry = null;
        SessionState.SetBool(ExternalKey, false);
        SessionState.SetBool(SingleRoadKey, false);
        SessionState.SetBool(NarrowKey, false);
        SessionState.SetBool(NoRuleKey, false);
        SessionState.SetBool(PlannerKey, false);
        Debug.Log("TestTownPlayCheck:\n" + report);

        EditorApplication.update -= Tick;
        // Free ML-Agents' inference workers here on the main thread: left to the garbage
        // collector's finalizer thread, the inference engine crashes Unity on exit.
        if (Unity.MLAgents.Academy.IsInitialized)
            Unity.MLAgents.Academy.Instance.Dispose();
        SessionState.SetBool(RLKey, false);
        SessionState.SetBool(NoShieldKey, false);
        bool exit = SessionState.GetBool(ExitKey, false);
        SessionState.SetBool(ActiveKey, false);
        EditorApplication.ExitPlaymode();
        if (exit)
            EditorApplication.Exit(0);
    }
}
