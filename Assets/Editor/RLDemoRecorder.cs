using System.IO;
using Unity.MLAgents;
using Unity.MLAgents.Demonstrations;
using Unity.MLAgents.Policies;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Records expert demonstrations for behaviour-cloning warm starts of the PPO policy: plays
/// Test Town with the ego's Behavior Type set to Heuristic Only (CarRLAgent.Heuristic returns the
/// heuristic autopilot's controls) and an ML-Agents DemonstrationRecorder attached. The car is
/// put into the same scenarios as training (CarRLAgent.SetUpScenarioEpisode: random routes with random
/// obstacles, or a random point on the A-to-B route); each segment ends at the goal, after 150 s, or on
/// a collision.
///
/// Menu: Capstone > Record RL Expert Demonstrations. Command line (Unity closed):
///   Unity.exe -batchmode -projectPath . -executeMethod RLDemoRecorder.RecordFromCommandLine -logFile demo.log
/// Output: Demos/ExpertRandom_*.demo (ExpertDrive_*.demo are the older A-to-B-only recordings) (used by RL/ppo_train.py --bc-demos).
/// </summary>
[InitializeOnLoad]
public static class RLDemoRecorder
{
    private const string ActiveKey = "RLDemoRecorder.Active";
    private const string ExitKey = "RLDemoRecorder.Exit";
    private const string RecoveryKey = "RLDemoRecorder.Recovery";
    // Recovery demonstrations: every segment starts with an obstacle at the car's nose (CarRLAgent.SetUpWedge)
    // and lasts 45 s, so the recording is mostly backing off and going round. Output: Demos/ExpertRecover_*.demo.
    private static bool Recovery => SessionState.GetBool(RecoveryKey, false);
    private static float RecordSeconds => Recovery ? 2700f : 900f;        // simulated time per recording session
    private static float SegmentSeconds => Recovery ? 45f : 150f;
    private static int wedged, collided, movedOn;
    private static float segmentStartMetres;
    private const float TimeScale = 4f;

    private static bool started;
    private static float segmentStart;
    private static int segments, startCollisions;
    private static DemonstrationRecorder recorder;

    static RLDemoRecorder()
    {
        if (SessionState.GetBool(ActiveKey, false))
            EditorApplication.update += Tick;
    }

    [MenuItem("Capstone/Record RL Expert Demonstrations")]
    public static void RecordFromMenu() => Begin(false, false);

    public static void RecordFromCommandLine() => Begin(true, false);

    /// <summary>Unity.exe -batchmode -projectPath . -executeMethod RLDemoRecorder.RecordRecoveryFromCommandLine -logFile demo.log</summary>
    public static void RecordRecoveryFromCommandLine() => Begin(true, true);

    private static void Begin(bool exit, bool recovery)
    {
        EditorSceneManager.OpenScene(RLTrainingBuild.ScenePath);
        SessionState.SetBool(RecoveryKey, recovery);
        SessionState.SetBool(ActiveKey, true);
        SessionState.SetBool(ExitKey, exit);
        started = false;
        EditorApplication.update -= Tick;
        EditorApplication.update += Tick;
        EditorApplication.EnterPlaymode();
    }

    private static void Tick()
    {
        if (!EditorApplication.isPlaying)
            return;
        var agent = Object.FindFirstObjectByType<CarRLAgent>();
        var car = agent != null ? agent.GetComponent<CarsController>() : null;
        if (car == null || Time.time < 1f)
            return;

        if (!started)
        {
            started = true;
            var behavior = agent.GetComponent<BehaviorParameters>();
            behavior.BehaviorType = BehaviorType.HeuristicOnly;
            car.SetDriveMode(DriveMode.RL);
            recorder = agent.gameObject.AddComponent<DemonstrationRecorder>();
            recorder.DemonstrationName = Recovery ? "ExpertRecover" : "ExpertRandom";
            recorder.DemonstrationDirectory = Path.Combine(Directory.GetCurrentDirectory(), "Demos");
            recorder.Record = true;
            Time.timeScale = TimeScale;
            NewSegment(agent, car);
            Debug.Log("RLDemoRecorder: recording expert demonstrations");
        }

        bool ended = car.RouteComplete || car.CollisionCount > startCollisions || Time.time - segmentStart > SegmentSeconds;
        if (ended)
        {
            if (car.CollisionCount > startCollisions)
            {
                collided++;
                Debug.Log($"RLDemoRecorder: segment {segments} ended by a collision with {car.LastCollision}");
            }
            if (car.Route != null && car.Route.DistanceTravelled > segmentStartMetres + 8f)
                movedOn++;
            agent.EndEpisode();
            NewSegment(agent, car);
        }

        if (Time.time > RecordSeconds)
        {
            Debug.Log($"RLDemoRecorder: done, {segments} segments ({wedged} wedged starts, {collided} ended by a collision, {movedOn} got 8 m or more along), {agent.StepCount} steps in the last one");
            recorder.Close();
            EditorApplication.update -= Tick;
            if (Academy.IsInitialized)
                Academy.Instance.Dispose();   // free inference workers on the main thread
            SessionState.SetBool(ActiveKey, false);
            bool exit = SessionState.GetBool(ExitKey, false);
            Time.timeScale = 1f;
            EditorApplication.ExitPlaymode();
            if (exit)
                EditorApplication.Exit(0);
        }
    }

    private static void NewSegment(CarRLAgent agent, CarsController car)
    {
        agent.SetUpScenarioEpisode();   // random routes and obstacles, as in training
        if (Recovery)
        {
            // Up to 5 scenarios to find one where an obstacle fits at the nose.
            bool placed = agent.SetUpWedge();
            for (int attempt = 0; attempt < 5 && !placed; attempt++)
            {
                agent.SetUpScenarioEpisode();
                placed = agent.SetUpWedge();
            }
            if (placed)
                wedged++;
        }
        segmentStartMetres = car.Route != null ? car.Route.DistanceTravelled : 0f;
        segmentStart = Time.time;
        startCollisions = car.CollisionCount;
        segments++;
    }
}
