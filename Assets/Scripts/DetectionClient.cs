using System;
using System.Collections;
using System.Globalization;
using UnityEngine;
using UnityEngine.Networking;

public class DetectionClient : MonoBehaviour
{
    public const float LatestResponseMaxAgeSeconds = 1f;
    private const string LLMDriveUrl = "http://localhost:8000/drive";
    // Minimum time between request starts; a slow reply sends the next one immediately.
    private const float LLMDecisionIntervalSeconds = 1f;
    private const int LLMRequestTimeoutSeconds = 10;

    private string serverUrl =
        "http://localhost:8000/detect";

    public static DetectionResponse LatestResponse { get; private set; }
    public static float LatestResponseTime { get; private set; }
    public static DetectionMetricsResponse LatestMetrics { get; private set; }
    public static float LatestMetricsTime { get; private set; }

    public bool LLMDriveEnabled { get; private set; }
    public string LLMDriveStatus { get; private set; } = "Off";
    public float LLMDriveLatencyMs { get; private set; }

    // Reference to the visualizer
    public DetectionVisualizer visualizer;

    // Reference to the ego vehicle
    private CarsController carsController;
    private CameraCapture cameraCapture;
    // Bumped on every enable/disable so in-flight replies from an older session are dropped.
    private int llmSessionId;
    private float serverMinIntervalSeconds;

    /// <summary>Seconds between LLM request starts: 1 s, or slower if the provider's free tier requires it.</summary>
    public float CurrentDecisionIntervalSeconds => Mathf.Max(LLMDecisionIntervalSeconds, serverMinIntervalSeconds);

    void Awake()
    {
        LatestResponse = null;
        LatestResponseTime = 0f;
        LatestMetrics = null;
        LatestMetricsTime = 0f;
    }

    void Start()
    {
        carsController = FindFirstObjectByType<CarsController>();
        cameraCapture = FindFirstObjectByType<CameraCapture>();
        StartCoroutine(PollMetrics());
        StartCoroutine(PollLLMDrive());

        if (carsController == null)
        {
            Debug.LogWarning(
                "CarsController not found. FPS and collision data will not be sent."
            );
        }
    }

    public void SetLLMDriveEnabled(bool enabled)
    {
        LLMDriveEnabled = enabled;
        llmSessionId++;
        if (carsController == null)
            carsController = FindFirstObjectByType<CarsController>();

        if (carsController != null)
            carsController.SetLLMDrivingEnabled(enabled);

        LLMDriveStatus = enabled ? "Waiting for LLM command" : "Off";
    }

    private IEnumerator PollLLMDrive()
    {
        float lastErrorLogTime = -1000f;
        while (true)
        {
            // Another mode (e.g. the heuristic autopilot) may have taken the car.
            if (LLMDriveEnabled && carsController != null && !carsController.LLMDrivingEnabled)
            {
                LLMDriveEnabled = false;
                llmSessionId++;
                LLMDriveStatus = "Off (another driving mode took control)";
            }

            if (!LLMDriveEnabled)
            {
                yield return new WaitForSecondsRealtime(0.25f);
                continue;
            }

            if (carsController == null)
                carsController = FindFirstObjectByType<CarsController>();
            if (carsController == null)
            {
                LLMDriveStatus = "No car controller found";
                yield return new WaitForSecondsRealtime(LLMDecisionIntervalSeconds);
                continue;
            }
            // Planner mode: LLMPlannerClient asks /plan instead; no key commands needed.
            if (carsController.llmPlannerMode)
            {
                LLMDriveStatus = "Planner mode (LLMPlannerClient)";
                yield return new WaitForSecondsRealtime(0.5f);
                continue;
            }

            int sessionId = llmSessionId;
            string body = JsonUtility.ToJson(BuildLLMDriveState());
            float requestStartedAt = Time.unscaledTime;
            using (UnityWebRequest request = UnityWebRequest.Post(LLMDriveUrl, body, "application/json"))
            {
                request.timeout = LLMRequestTimeoutSeconds;
                float realtimeStartedAt = Time.realtimeSinceStartup;
                yield return request.SendWebRequest();
                LLMDriveLatencyMs = (Time.realtimeSinceStartup - realtimeStartedAt) * 1000f;

                if (!LLMDriveEnabled || sessionId != llmSessionId)
                    continue;

                if (request.result == UnityWebRequest.Result.Success)
                {
                    LLMDriveCommand command = null;
                    try
                    {
                        command = JsonUtility.FromJson<LLMDriveCommand>(request.downloadHandler.text);
                    }
                    catch (Exception exception)
                    {
                        LLMDriveStatus = "Invalid LLM command: " + exception.Message;
                    }

                    if (command != null)
                    {
                        string[] keys = command.keys ?? Array.Empty<string>();
                        // Free-tier providers report how often they may be polled.
                        serverMinIntervalSeconds = Mathf.Clamp(command.min_interval_s, 0f, 30f);
                        carsController.LLMExpectedCommandPeriod = CurrentDecisionIntervalSeconds;
                        carsController.SetLLMCommand(
                            HasKey(keys, "W"), HasKey(keys, "A"), HasKey(keys, "S"),
                            HasKey(keys, "D"), HasKey(keys, "SPACE"), command.reason, requestStartedAt);
                        if (command.has_targets)
                            carsController.SetLLMTargets(command.target_speed_kph, command.lane);
                        string decision = command.has_targets
                            ? $"{string.Join("+", keys)} {command.target_speed_kph:F0}km/h{(command.lane == "keep" || string.IsNullOrEmpty(command.lane) ? "" : " lane:" + command.lane)}"
                            : string.Join("+", keys);
                        LLMDriveStatus = $"{(command.vision ? "[vision] " : "")}{decision} ({LLMDriveLatencyMs:F0} ms): {command.reason}";
                    }
                    else
                    {
                        carsController.ClearLLMCommand();
                    }
                }
                else
                {
                    LLMDriveStatus = FormatRequestError("LLM drive request", request);
                    carsController.ClearLLMCommand();
                    if (Time.unscaledTime - lastErrorLogTime > 5f)
                    {
                        Debug.LogError(LLMDriveStatus);
                        lastErrorLogTime = Time.unscaledTime;
                    }
                }
            }

            float remaining = CurrentDecisionIntervalSeconds - (Time.unscaledTime - requestStartedAt);
            if (remaining > 0f)
                yield return new WaitForSecondsRealtime(remaining);
        }
    }

    private LLMDriveState BuildLLMDriveState()
    {
        DetectionResponse detection = LatestResponse;
        bool detectionIsFresh = detection != null &&
            Time.unscaledTime - LatestResponseTime <= LatestResponseMaxAgeSeconds;
        Detection[] detectedObjects = detectionIsFresh ? detection.detections : null;
        int objectCount = detectedObjects != null ? Mathf.Min(detectedObjects.Length, 8) : 0;
        float frameWidth = cameraCapture != null && cameraCapture.width > 0 ? cameraCapture.width : 640f;
        float frameHeight = cameraCapture != null && cameraCapture.height > 0 ? cameraCapture.height : 360f;
        LLMObjectState[] objects = new LLMObjectState[objectCount];
        for (int i = 0; i < objectCount; i++)
        {
            Detection item = detectedObjects[i];
            objects[i] = new LLMObjectState
            {
                class_name = item != null ? item.@class : "unknown",
                confidence = item != null ? item.confidence : 0f,
                center_x = item != null ? (item.x1 + item.x2) * 0.5f / frameWidth : 0f,
                center_y = item != null ? (item.y1 + item.y2) * 0.5f / frameHeight : 0f,
                height_fraction = item != null ? Mathf.Abs(item.y2 - item.y1) / frameHeight : 0f,
                distance_m = item != null ? item.distance_m : -1f,
            };
        }

        Transform nearestVehicle = carsController.NearestVehicle;
        float aheadDistance = float.IsInfinity(carsController.NearestVehicleAheadDistance)
            ? -1f
            : carsController.NearestVehicleAheadDistance;
        float inPathDistance = float.IsInfinity(carsController.NearestVehicleInPathDistance)
            ? -1f
            : carsController.NearestVehicleInPathDistance;
        float waypointDistance = carsController.CurrentWaypointDistance;
        return new LLMDriveState
        {
            speed_kph = carsController.CurrentSpeed,
            signed_speed_kph = carsController.SignedSpeedKph,
            on_road = carsController.IsOnRoad,
            surface_material = carsController.CurrentMaterial,
            waypoint_distance_m = waypointDistance,
            waypoint_bearing_degrees = carsController.CurrentWaypointBearingDegrees,
            waypoint_index = carsController.CurrentWaypointIndex,
            waypoint_count = carsController.WaypointCount,
            route_complete = carsController.WaypointCount > 0 && waypointDistance < 0f,
            signal_ahead = carsController.SignalAhead,
            signal_distance_m = carsController.SignalDistance,
            junction_status = carsController.JunctionStatus,
            zone = carsController.ZoneName,
            hazard_ahead = carsController.HazardAhead,
            emergency_vehicle_behind = carsController.EmergencyBehind,
            steering_assist = carsController.llmWaypointSteeringAssist,
            nearest_vehicle_distance_m = nearestVehicle != null ? carsController.NearestVehicleDistance : -1f,
            nearest_vehicle_bearing_degrees = nearestVehicle != null ? carsController.NearestVehicleBearingDegrees : 0f,
            nearest_vehicle_ahead_m = aheadDistance,
            nearest_vehicle_in_path_m = inPathDistance,
            obstacle_ranges_m = carsController.GetObstacleRanges(),
            rear_obstacle_m = carsController.GetRearObstacleRange(),
            detection_fresh = detectionIsFresh,
            // lane_valid is also gated on the (unreliable) surface check, so send
            // the vision-only lane_found/confidence separately.
            lane_found = detectionIsFresh && detection.lane_found,
            lane_valid = detectionIsFresh && detection.lane_valid,
            lane_confidence = detectionIsFresh ? detection.lane_confidence : 0f,
            lane_offset = detectionIsFresh ? detection.lane_offset : 0f,
            lane_heading_error = detectionIsFresh ? detection.lane_heading_error : 0f,
            detections = objects,
        };
    }

    private static bool HasKey(string[] keys, string key)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            if (string.Equals(keys[i], key, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    [Serializable]
    private class LLMDriveState
    {
        public float speed_kph;
        public float signed_speed_kph;
        public bool on_road;
        public string surface_material;
        public float waypoint_distance_m;
        public float waypoint_bearing_degrees;
        public int waypoint_index;
        public int waypoint_count;
        public bool route_complete;
        public string signal_ahead;
        public float signal_distance_m;
        public string junction_status;
        public string zone;
        public string hazard_ahead;
        public bool emergency_vehicle_behind;
        public bool steering_assist;
        public float nearest_vehicle_distance_m;
        public float nearest_vehicle_bearing_degrees;
        public float nearest_vehicle_ahead_m;
        public float nearest_vehicle_in_path_m;
        public float[] obstacle_ranges_m;
        public float rear_obstacle_m;
        public bool detection_fresh;
        public bool lane_found;
        public bool lane_valid;
        public float lane_confidence;
        public float lane_offset;
        public float lane_heading_error;
        public LLMObjectState[] detections;
    }

    [Serializable]
    private class LLMObjectState
    {
        public string class_name;
        public float confidence;
        public float center_x;
        public float center_y;
        public float height_fraction;
        public float distance_m;
    }

    [Serializable]
    private class LLMDriveCommand
    {
        public string[] keys;
        public string reason;
        public string model;
        public float min_interval_s;
        // Higher-level decisions (newer servers): speed to drive at and lane changes.
        public bool has_targets;
        public float target_speed_kph;
        public string lane;
        public bool vision;
    }

    private IEnumerator PollMetrics()
    {
        WaitForSecondsRealtime interval = new WaitForSecondsRealtime(2f);
        while (true)
        {
            using (UnityWebRequest request = UnityWebRequest.Get("http://localhost:8000/metrics"))
            {
                yield return request.SendWebRequest();
                if (request.result == UnityWebRequest.Result.Success)
                {
                    try
                    {
                        DetectionMetricsResponse metrics =
                            JsonUtility.FromJson<DetectionMetricsResponse>(request.downloadHandler.text);
                        if (metrics != null)
                        {
                            LatestMetrics = metrics;
                            LatestMetricsTime = Time.unscaledTime;
                        }
                    }
                    catch (Exception exception)
                    {
                        Debug.LogWarning("Could not parse detection metrics response: " + exception.Message);
                    }
                }
                else
                {
                    Debug.LogWarning(FormatRequestError("Detection metrics request", request));
                }
            }

            yield return interval;
        }
    }

    public void SendImage(
        byte[] imageBytes,
        Action onComplete
    )
    {
        StartCoroutine(
            SendImageCoroutine(
                imageBytes,
                onComplete
            )
        );
    }

    private IEnumerator SendImageCoroutine(
        byte[] imageBytes,
        Action onComplete
    )
    {
        WWWForm form = new WWWForm();

        // ==========================================
        // IMAGE
        // ==========================================

        form.AddBinaryData(
            "file",
            imageBytes,
            "frame.jpg",
            "image/jpeg"
        );

        // ==========================================
        // SIMULATION DATA
        // ==========================================

        float fps = 0f;
        int collisionCount = 0;
        bool onRoad = false;
        string surfaceMaterial = "Unknown";
        float nearestVehicleDistance = -1f;
        float nearestVehicleBearing = 0f;
        string nearestVehicleName = "";

        if (carsController != null)
        {
            fps = carsController.CurrentFPS;
            collisionCount = carsController.CollisionCount;
            onRoad = carsController.IsOnRoad;
            surfaceMaterial = carsController.CurrentMaterial;
            if (carsController.NearestVehicle != null)
            {
                nearestVehicleDistance = carsController.NearestVehicleDistance;
                nearestVehicleBearing = carsController.NearestVehicleBearingDegrees;
                nearestVehicleName = carsController.NearestVehicle.name;
            }
        }

        form.AddField(
            "fps",
            fps.ToString(CultureInfo.InvariantCulture)
        );

        form.AddField(
            "collision_count",
            collisionCount.ToString()
        );

        form.AddField("on_road", onRoad ? "1" : "0");
        form.AddField("surface_material", surfaceMaterial);
        form.AddField("nearest_vehicle_distance_m", nearestVehicleDistance.ToString(CultureInfo.InvariantCulture));
        form.AddField("nearest_vehicle_bearing_degrees", nearestVehicleBearing.ToString(CultureInfo.InvariantCulture));
        form.AddField("nearest_vehicle_name", nearestVehicleName);

        // ==========================================
        // SEND REQUEST
        // ==========================================

        using (UnityWebRequest request =
               UnityWebRequest.Post(
                   serverUrl,
                   form
               ))
        {
            Debug.Log(
                "Sending image + simulation data to detection server..."
            );

            yield return request.SendWebRequest();

            if (
                request.result !=
                UnityWebRequest.Result.Success
            )
            {
                Debug.LogError(FormatRequestError("Detection request", request));

                onComplete?.Invoke();

                yield break;
            }

            string json =
                request.downloadHandler.text;

            // Convert JSON response into Unity objects
            DetectionResponse response = null;
            try
            {
                response = JsonUtility.FromJson<DetectionResponse>(json);
            }
            catch (Exception exception)
            {
                Debug.LogError("Detection server returned invalid JSON: " + exception.Message + " Response: " + json);
                onComplete?.Invoke();
                yield break;
            }

            if (response == null)
            {
                Debug.LogError("Detection server returned an empty or unreadable response. Response: " + json);
                onComplete?.Invoke();
                yield break;
            }

            if (response != null)
            {
                EstimateDetectionDistances(response);
                LatestResponse = response;
                LatestResponseTime = Time.unscaledTime;
                Debug.Log(response.lane_valid
                    ? $"Valid lane on {response.surface_material}: offset {response.lane_offset:F2}, heading {response.lane_heading_error:F2}, confidence {response.lane_confidence:F2}"
                    : response.lane_found
                        ? $"Lane markings seen, but surface is not confirmed road ({response.surface_material})."
                    : "Lane lines not detected in the latest frame.");
            }

            // ==========================================
            // SEND DETECTIONS TO VISUALIZER
            // ==========================================

            if (visualizer != null)
            {
                visualizer.UpdateDetections(response);
            }
            else
            {
                Debug.LogWarning(
                    "DetectionVisualizer is not assigned!"
                );
            }

            // ==========================================
            // DEBUG LOGGING
            // ==========================================

            foreach (
                Detection detection
                in response.detections ?? Array.Empty<Detection>()
            )
            {
                Debug.Log(
                    "Detected: " +
                    detection.@class +
                    " | Confidence: " +
                    (
                        detection.confidence * 100f
                    ).ToString("F1") +
                    "%"
                );
            }

            Debug.Log(
                "Inference time: " +
                response.inference_time_ms +
                " ms"
            );

            Debug.Log(
                "Unity FPS: " +
                fps.ToString("F1")
            );

            Debug.Log(
                "Collision Count: " +
                collisionCount
            );

            // Tell CameraCapture that this request
            // has finished.
            onComplete?.Invoke();
        }
    }

    /// <summary>
    /// Ranges each detection by casting a ray from the capture camera through the
    /// bottom-centre of its box (where the object meets the road). The car may have
    /// moved slightly since the frame was captured, so this is an estimate.
    /// </summary>
    private void EstimateDetectionDistances(DetectionResponse response)
    {
        if (response.detections == null)
            return;
        if (cameraCapture == null)
            cameraCapture = FindFirstObjectByType<CameraCapture>();
        Camera captureCamera = cameraCapture != null ? cameraCapture.targetCamera : null;
        if (captureCamera == null)
            return;

        float frameWidth = response.image_width > 0 ? response.image_width : cameraCapture.width;
        float frameHeight = response.image_height > 0 ? response.image_height : cameraCapture.height;
        Transform ego = carsController != null ? carsController.transform : null;
        const float maxRange = 120f;

        foreach (Detection detection in response.detections)
        {
            if (detection == null)
                continue;
            // Aim slightly above the box bottom so the ray hits the object, not the road.
            float boxHeight = detection.y2 - detection.y1;
            Vector3 viewport = new Vector3(
                (detection.x1 + detection.x2) * 0.5f / frameWidth,
                1f - (detection.y2 - boxHeight * 0.15f) / frameHeight,
                0f);
            Ray ray = captureCamera.ViewportPointToRay(viewport);
            float nearest = float.PositiveInfinity;
            foreach (RaycastHit hit in Physics.RaycastAll(ray, maxRange, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                if (ego != null && hit.collider.transform.IsChildOf(ego))
                    continue;
                nearest = Mathf.Min(nearest, hit.distance);
            }
            detection.distance_m = float.IsInfinity(nearest) ? -1f : nearest;
        }
    }

    private static string FormatRequestError(string operation, UnityWebRequest request)
    {
        string body = request.downloadHandler != null ? request.downloadHandler.text : "";
        if (string.IsNullOrWhiteSpace(body))
            body = "<empty response body>";

        return $"{operation} failed. HTTP {request.responseCode}; {request.error}; response: {body}";
    }
}
