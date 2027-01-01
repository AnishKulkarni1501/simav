using TMPro;
using UnityEngine;

public class VehicleUI : MonoBehaviour
{
    private const float PanelWidth = 470f;
    private GUIStyle panelStyle;
    private GUIStyle labelStyle;
    private GUIStyle bodyStyle;

    public CarsController car;
    public CameraCapture cameraCapture;
    private DetectionClient detectionClient;

    public TMP_Text speedText;
    public TMP_Text surfaceText;
  
    public TMP_Text collisionText;
    public TMP_Text fpsText;

    /// <summary>
    /// What a driver could see: only the speedometer. Hides the diagnostics panel and the other
    /// debug texts so an outside agent reading the screen gets no simulator state.
    /// </summary>
    public static bool AgentView;

    [Tooltip("Shows or hides the diagnostics panel and the debug texts (the speedometer stays).")]
    public KeyCode toggleKey = KeyCode.H;
    public bool panelVisible = true;

    private bool ShowDebug => panelVisible && !AgentView;

    void Update()
    {
        if (car == null)
            car = FindFirstObjectByType<CarsController>();
        if (detectionClient == null)
            detectionClient = FindFirstObjectByType<DetectionClient>();
        if (Input.GetKeyDown(toggleKey))
            panelVisible = !panelVisible;
        if (car == null)
            return;

        if (speedText != null)
            speedText.text = $"Speed: {car.CurrentSpeed:F1} km/h";

        if (surfaceText != null)
            surfaceText.text = ShowDebug ? $"Surface: {car.CurrentMaterial}" : "";

        if (collisionText != null)
            collisionText.text = ShowDebug ? $"Collisions: {car.CollisionCount}" : "";

        if (fpsText != null)
            fpsText.text = ShowDebug ? $"FPS: {car.CurrentFPS:F0}" : "";
    }

    private void OnGUI()
    {
        if (AgentView)
            return;
        if (car == null)
            car = FindFirstObjectByType<CarsController>();
        if (detectionClient == null)
            detectionClient = FindFirstObjectByType<DetectionClient>();
        if (car == null)
            return;

        EnsureStyles();
        if (!panelVisible)
        {
            if (GUI.Button(new Rect(12f, 82f, 150f, 26f), $"Show panel ({toggleKey})"))
                panelVisible = true;
            return;
        }
        const float panelHeight = 900f;
        Rect panel = new Rect(12f, 82f, PanelWidth, panelHeight);
        Color previousGuiColor = GUI.color;
        GUI.color = new Color(0.035f, 0.055f, 0.075f, 0.92f);
        GUI.Box(panel, GUIContent.none, panelStyle);
        GUI.color = previousGuiColor;

        // One drive mode at a time; the active one is highlighted.
        DriveMode[] modes = { DriveMode.Manual, DriveMode.Heuristic, DriveMode.LLM, DriveMode.RL };
        float buttonWidth = (PanelWidth - 28f - (modes.Length - 1) * 6f) / modes.Length;
        for (int i = 0; i < modes.Length; i++)
        {
            Color previousBackground = GUI.backgroundColor;
            if (car.Mode == modes[i])
                GUI.backgroundColor = new Color(0.2f, 0.85f, 1f);
            if (GUI.Button(new Rect(panel.x + 14f + i * (buttonWidth + 6f), panel.y + 8f, buttonWidth, 28f),
                    modes[i].ToString().ToUpperInvariant()))
                SelectMode(modes[i]);
            GUI.backgroundColor = previousBackground;
        }

        if (GUI.Button(new Rect(panel.xMax - 96f, panel.y - 28f, 96f, 24f), $"Hide ({toggleKey})"))
            panelVisible = false;

        float y = panel.y + 42f;
        DrawLine(ref y, $"MODE: {car.Mode.ToString().ToUpperInvariant()}{RLModelNote()}", true);
        DrawLine(ref y, $"Route: {car.RouteStatus}");
        DrawLine(ref y, $"Speed {car.CurrentSpeed:F1} km/h    FPS {car.CurrentFPS:F0}");
        DrawLine(ref y, car.HasRoadGeometry
            ? $"On road: {(car.IsOnRoad ? "YES" : "NO")}  ({(car.InsideIntersection ? "intersection" : $"{car.DistanceFromRoadCentre:F1} m from centre, edge {RoadNetwork.RoadHalfWidth:F1} m")})"
            : $"On road: {(car.IsOnRoad ? "YES" : "NO")} (wheel materials; no road system)");
        DrawLine(ref y, $"Surface: {car.CurrentMaterial}    Road wheels: {car.RoadWheelCount}/4");
        DrawLine(ref y, $"FL {car.FrontLeftSurface}    FR {car.FrontRightSurface}");
        DrawLine(ref y, $"RL {car.RearLeftSurface}    RR {car.RearRightSurface}");
        DrawLine(ref y, car.NearestVehicle != null
            ? $"Nearest vehicle center range: {car.NearestVehicleDistance:F1} m   bearing {car.NearestVehicleBearingDegrees:+0;-0}°"
            : "Nearest vehicle center range: none detected within 60 m");
        // The status is several parts joined by " | " (plan, what the car follows, route, pass
        // note): one line each, so the reason a car is stopped is never cut off.
        string[] parts = car.SelfDrivingStatus.Split(new[] { " | " }, System.StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length && i < 5; i++)
            DrawLine(ref y, (i == 0 ? "Controller: " : "   ") + Clip(parts[i], 72));
        if (car.Mode == DriveMode.LLM && car.llmPlannerMode)
        {
            if (plannerClient == null)
                plannerClient = FindFirstObjectByType<LLMPlannerClient>();
            DrawLine(ref y, plannerClient != null
                ? $"Planner: {plannerClient.Decisions} decisions, {plannerClient.Failures} failed"
                : "Planner: no LLMPlannerClient in the scene");
            if (plannerClient != null)
                DrawLine(ref y, "   " + Clip(plannerClient.Status, 72));
        }
        if (TrafficWorld.Junctions.Count > 0)
        {
            string signal = car.SignalAhead == "none" ? "no junction ahead" : $"{car.SignalAhead} in {car.SignalDistance:F0} m";
            DrawLine(ref y, $"Junction: {signal}   Zone: {(string.IsNullOrEmpty(car.ZoneName) ? "-" : car.ZoneName)}   Hazard: {car.HazardAhead}");
            string scenario = ScenarioDirector.Instance != null ? ScenarioDirector.Instance.LastEvent : "-";
            if (scenario.Length > 62)
                scenario = scenario.Substring(0, 59) + "...";
            DrawLine(ref y, $"Scenario: {scenario}{(car.EmergencyBehind ? "   [AMBULANCE BEHIND]" : "")}");
        }
        DrawLine(ref y, $"Command: steer {car.SelfDrivingSteering:+0.00;-0.00}  throttle {car.SelfDrivingThrottle:F2}  brake {car.SelfDrivingBrake:F2}");
        string llmStatus = detectionClient != null ? detectionClient.LLMDriveStatus : "DetectionClient not found";
        if (llmStatus.Length > 58)
            llmStatus = llmStatus.Substring(0, 55) + "...";
        string llmAge = car.LLMDrivingEnabled && car.LLMCommandAgeSeconds < 100f
            ? $"age {car.LLMCommandAgeSeconds:F1} s"
            : "no cmd";
        DrawLine(ref y, $"LLM: {llmStatus}   ({(detectionClient != null ? detectionClient.LLMDriveLatencyMs : 0f):F0} ms, {llmAge})");

        y += 4f;
        DrawLine(ref y, "LANE DETECTOR", true);
        DetectionResponse response = DetectionClient.LatestResponse;
        bool fresh = response != null &&
            Time.unscaledTime - DetectionClient.LatestResponseTime <= DetectionClient.LatestResponseMaxAgeSeconds;
        if (!fresh)
        {
            DrawLine(ref y, "Waiting for a fresh FastAPI frame");
        }
        else
        {
            DrawLine(ref y, $"Frame {response.frame}: markings {(response.lane_found ? "SEEN" : "NOT SEEN")}  |  lane valid {(response.lane_valid ? "YES" : "NO")}");
            DrawLine(ref y, $"Offset {response.lane_offset:+0.00;-0.00}   Heading {response.lane_heading_error:+0.00;-0.00}   Vision conf {response.lane_confidence:P0}");
            DrawLine(ref y, $"Server surface: {response.surface_material}   Inference {response.inference_time_ms:F0} ms");
        }

        y += 4f;
        DrawLine(ref y, "LABELED EVALUATION", true);
        DetectionMetricsResponse metrics = DetectionClient.LatestMetrics;
        bool metricsFresh = metrics != null && Time.unscaledTime - DetectionClient.LatestMetricsTime < 10f;
        if (!metricsFresh || !metrics.available)
        {
            DrawLine(ref y, "Lane precision / accuracy: N/A (label frames first)");
        }
        else
        {
            DrawLine(ref y, $"Lane precision {metrics.precision:P1}   accuracy {metrics.accuracy:P1}");
            DrawLine(ref y, $"Recall {metrics.recall:P1}   F1 {metrics.f1:P1}   labels {metrics.evaluated_frames}");
            DrawLine(ref y, metrics.offset_samples > 0
                ? $"Lane offset MAE {metrics.offset_mae:F3} over {metrics.offset_samples} labels"
                : "Lane offset MAE: no labeled offsets");
        }

        DrawLine(ref y, "Object precision / accuracy: requires labeled boxes");

        y += 4f;
        DrawScenarioSeed(ref y);
        DrawLine(ref y, "W accelerate  |  S brake/reverse  |  A/D steer  |  Space brake");
    }

    private string seedText;
    private CarRLAgent agent;

    /// <summary>Seed box, held-out toggle and Load button: same scenario as the validation episode with that seed.</summary>
    private void DrawScenarioSeed(ref float y)
    {
        if (agent == null)
            agent = car.GetComponent<CarRLAgent>();
        DrawLine(ref y, "SCENARIO SEED", true);
        if (agent == null)
        {
            DrawLine(ref y, "No CarRLAgent on the car");
            return;
        }
        if (seedText == null)
            seedText = agent.scenarioSeed.ToString();
        GUI.Label(new Rect(24f, y + 2f, 40f, 22f), "Seed", bodyStyle);
        seedText = GUI.TextField(new Rect(66f, y, 120f, 24f), seedText, 10);
        agent.scenarioHeldOut = GUI.Toggle(new Rect(196f, y + 2f, 90f, 22f), agent.scenarioHeldOut, " Held-out");
        agent.seedTraffic = GUI.Toggle(new Rect(290f, y + 2f, 100f, 22f), agent.seedTraffic, " Seed traffic");
        bool valid = int.TryParse(seedText, out int seed);
        GUI.enabled = valid;
        if (GUI.Button(new Rect(PanelWidth - 66f, y, 56f, 24f), "Load"))
            agent.LoadScenario(seed, agent.scenarioHeldOut);
        GUI.enabled = true;
        y += 28f;
        DrawLine(ref y, valid ? Clip(string.IsNullOrEmpty(agent.LastScenario) ? "Town scenario (no seed loaded)" : agent.LastScenario, 72)
            : "Seed must be a whole number");
    }

    private void SelectMode(DriveMode mode)
    {
        // The LLM mode is started/stopped through DetectionClient so its request loop follows.
        if (detectionClient != null && detectionClient.LLMDriveEnabled && mode != DriveMode.LLM)
            detectionClient.SetLLMDriveEnabled(false);
        if (mode == DriveMode.LLM && detectionClient != null)
            detectionClient.SetLLMDriveEnabled(true);
        else
            car.SetDriveMode(mode);
    }

    private string RLModelNote()
    {
        if (car.Mode != DriveMode.RL)
            return "";
        var behavior = car.GetComponent<Unity.MLAgents.Policies.BehaviorParameters>();
        if (car.RLTrainingActive)
            return "  (training)";
        return behavior != null && behavior.Model == null ? "  (NO TRAINED MODEL: keyboard only)" : "";
    }

    private LLMPlannerClient plannerClient;

    private static string Clip(string text, int max) =>
        string.IsNullOrEmpty(text) || text.Length <= max ? text : text.Substring(0, max - 3) + "...";

    private void DrawLine(ref float y, string text, bool heading = false)
    {
        GUI.Label(new Rect(24f, y, PanelWidth - 24f, heading ? 23f : 21f), text, heading ? labelStyle : bodyStyle);
        y += heading ? 23f : 21f;
    }

    private void EnsureStyles()
    {
        if (panelStyle == null)
        {
            panelStyle = new GUIStyle(GUI.skin.box);
            panelStyle.normal.background = Texture2D.whiteTexture;
            panelStyle.normal.textColor = Color.white;
        }
        if (labelStyle == null)
        {
            labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.35f, 0.9f, 1f) }
            };
        }
        if (bodyStyle == null)
        {
            bodyStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                normal = { textColor = Color.white }
            };
        }
    }
}
