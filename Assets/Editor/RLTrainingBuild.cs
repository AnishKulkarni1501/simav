using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// Builds a standalone Test Town player for PPO training (RL/ppo_train.py or mlagents-learn),
/// so training runs headless and faster than in the Editor.
/// Menu: Capstone > Build RL Training Player. Command line (Unity closed):
///   Unity.exe -batchmode -quit -projectPath . -executeMethod RLTrainingBuild.BuildFromCommandLine
/// Output: Builds/TestTownTrain/TestTown.exe
/// </summary>
public static class RLTrainingBuild
{
    public const string ScenePath = "Assets/Scenes/TestTown.unity";
    /// <summary>Builds/TestTownTrain, or Builds/&lt;name&gt; with "-buildFolder &lt;name&gt;" on the command line
    /// (a second player for trying changes while the benchmark player stays as it is).</summary>
    public static string OutputPath => Path.Combine(Directory.GetCurrentDirectory(), "Builds", BuildFolder(), "TestTown.exe");

    private static string BuildFolder()
    {
        string[] args = System.Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "-buildFolder" && !string.IsNullOrWhiteSpace(args[i + 1]))
                return args[i + 1];
        return "TestTownTrain";
    }

    [MenuItem("Capstone/Build RL Training Player")]
    public static void Build()
    {
        // The trainer drives the time scale; the player must keep simulating when unfocused.
        bool runInBackground = PlayerSettings.runInBackground;
        FullScreenMode fullScreen = PlayerSettings.fullScreenMode;
        int width = PlayerSettings.defaultScreenWidth, height = PlayerSettings.defaultScreenHeight;
        try
        {
            PlayerSettings.runInBackground = true;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultScreenWidth = 640;
            PlayerSettings.defaultScreenHeight = 360;
            BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = OutputPath,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None,
            });
            Debug.Log($"RLTrainingBuild: {report.summary.result}, {report.summary.totalSize / (1024 * 1024)} MB -> {OutputPath}");
            if (report.summary.result != BuildResult.Succeeded)
                throw new System.Exception("Build failed: " + report.summary.result);
        }
        finally
        {
            PlayerSettings.runInBackground = runInBackground;
            PlayerSettings.fullScreenMode = fullScreen;
            PlayerSettings.defaultScreenWidth = width;
            PlayerSettings.defaultScreenHeight = height;
        }
    }

    public static void BuildFromCommandLine()
    {
        try
        {
            Build();
            EditorApplication.Exit(0);
        }
        catch (System.Exception e)
        {
            Debug.LogException(e);
            EditorApplication.Exit(1);
        }
    }
}
