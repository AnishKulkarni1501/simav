using System.Collections;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using UnityEngine;

/// <summary>
/// Records one full drive (start A to destination B) as numbered JPG frames, for demo videos.
/// Only active with "-recordRun &lt;folder&gt;" on the player's command line; otherwise it does nothing.
///   -recordDriver heuristic|manual   who drives (default: the rule-based autopilot)
///   -recordFps 30                    video frame rate; game time is locked to it (Time.captureFramerate),
///                                    so the video plays at real speed however slowly frames are saved
///   -recordSpeed 4                   video plays 4x faster: each frame advances 4/fps s of game time
///                                    (physics still steps at its fixed rate, so driving is unchanged)
///   -recordHidePanel                hide the debug panel (H) for a clean view
///   -recordMaxMinutes 15             stop after this much game time even if B is not reached
/// When the car reaches B it records 4 s more, writes done.txt and quits. The frames are encoded
/// to MP4 in the Editor by RunVideoEncoder (no ffmpeg needed).
/// </summary>
public class RunRecorder : MonoBehaviour
{
    private string folder;
    private int fps = 30;
    private float maxMinutes = 15f;
    private DriveMode driver = DriveMode.Heuristic;
    private bool hidePanel, cabinView;
    private int speed = 1;
    private CarsController car;
    private int frame;
    private float reachedAt = -1f;
    private string outcome = "timeout";
    private Thread writer;
    private readonly BlockingCollection<(string path, byte[] data)> queue = new BlockingCollection<(string, byte[])>(48);

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Boot()
    {
        string[] args = System.Environment.GetCommandLineArgs();
        string dir = null;
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "-recordRun")
                dir = args[i + 1];
        if (string.IsNullOrEmpty(dir))
            return;
        var go = new GameObject("Run Recorder");
        DontDestroyOnLoad(go);
        var recorder = go.AddComponent<RunRecorder>();
        recorder.folder = dir;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "-recordFps") int.TryParse(args[i + 1], out recorder.fps);
            else if (args[i] == "-recordSpeed") int.TryParse(args[i + 1], out recorder.speed);
            else if (args[i] == "-recordMaxMinutes") float.TryParse(args[i + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out recorder.maxMinutes);
            else if (args[i] == "-recordDriver" && args[i + 1] == "manual") recorder.driver = DriveMode.Manual;
        }
        recorder.hidePanel = System.Array.IndexOf(args, "-recordHidePanel") >= 0;
        recorder.cabinView = System.Array.IndexOf(args, "-recordCabin") >= 0;
    }

    private void Start()
    {
        Directory.CreateDirectory(folder);
        foreach (string old in Directory.GetFiles(folder, "frame_*.jpg"))
            File.Delete(old);
        // Sped-up video: each saved frame advances `speed` video frames' worth of game time, so the
        // video plays `speed` times faster. Physics still steps at its fixed rate (several steps per
        // frame), so the simulation, traffic and detection timing are as at normal speed.
        speed = Mathf.Clamp(speed, 1, 16);
        Time.captureDeltaTime = speed / (float)Mathf.Max(1, fps);
        writer = new Thread(() =>
        {
            foreach (var item in queue.GetConsumingEnumerable())
                File.WriteAllBytes(item.path, item.data);
        }) { IsBackground = true };
        writer.Start();
        StartCoroutine(Record());
    }

    private IEnumerator Record()
    {
        // Let the scene settle (traffic placed, cameras set) before handing the car to the driver.
        for (int i = 0; i < 3; i++)
            yield return null;
        GameObject ego = GameObject.Find("EgoCar");
        car = ego != null ? ego.GetComponent<CarsController>() : FindFirstObjectByType<CarsController>();
        yield return new WaitForSeconds(1f);
        if (car != null)
            car.SetDriveMode(driver);
        if (hidePanel)
            foreach (VehicleUI ui in FindObjectsByType<VehicleUI>(FindObjectsSortMode.None))
                ui.panelVisible = false;
        if (cabinView && car != null && car.cams != null && car.cams.Length > 1)
        {
            // The detector's own view: the cabin camera moved to the detection camera's place, field of
            // view and tilt, and skipping the car's body like it does, so the boxes (drawn over the
            // whole screen) line up with what is seen.
            for (int i = 0; i < car.cams.Length; i++)
                car.cams[i].SetActive(i == 1);
            Camera cabin = car.cams[1].GetComponent<Camera>();
            Transform detection = car.transform.Find("Detection Camera");
            Camera detectionCamera = detection != null ? detection.GetComponent<Camera>() : null;
            if (cabin != null && detectionCamera != null)
            {
                cabin.fieldOfView = detectionCamera.fieldOfView;
                cabin.cullingMask = detectionCamera.cullingMask;   // like the detector: not the car's own body
                cabin.transform.SetPositionAndRotation(detection.position, detection.rotation);
            }
        }

        var endOfFrame = new WaitForEndOfFrame();
        while (true)
        {
            yield return endOfFrame;
            Texture2D shot = ScreenCapture.CaptureScreenshotAsTexture();
            byte[] jpg = shot.EncodeToJPG(92);
            Destroy(shot);
            queue.Add((Path.Combine(folder, $"frame_{frame:D6}.jpg"), jpg));
            frame++;

            if (car != null && reachedAt < 0f && car.RouteComplete)
            {
                reachedAt = Time.time;
                outcome = "reached";
            }
            if ((reachedAt >= 0f && Time.time - reachedAt > 4f) || Time.time > maxMinutes * 60f)
                break;
        }
        queue.CompleteAdding();
        writer.Join();
        File.WriteAllText(Path.Combine(folder, "done.txt"),
            $"outcome {outcome}\nframes {frame}\nfps {fps}\nspeed {speed}\nseconds {frame / (float)fps:F1}\ngame_seconds {Time.time:F1}\nsize {Screen.width}x{Screen.height}\n" +
            $"collisions {(car != null ? car.CollisionCount : -1)}\n");
        Application.Quit();
    }

    private GUIStyle badge;

    private void OnGUI()
    {
        if (speed <= 1)
            return;
        if (badge == null)
            badge = new GUIStyle(GUI.skin.box) { fontSize = 20, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
        GUI.Box(new Rect(Screen.width - 150f, Screen.height - 52f, 130f, 36f), $"{speed}x speed", badge);
    }
}
