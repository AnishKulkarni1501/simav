using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// Writes labelled frames for validating the YOLO detector against the simulation's own
/// ground truth: the detection camera's view (same size as CameraCapture sends) plus the
/// screen-space box of every vehicle, person and animal registered in TrafficWorld.
///
/// Output: TestTownPreviews/detection_set/frame_NNNN.jpg and labels.jsonl (one JSON object
/// per frame). Each box carries the actor kind, distance, and the fraction of sample points
/// that a raycast from the camera actually reaches (visibility), so the evaluator can
/// ignore objects that are hidden or too small to be detectable.
/// Evaluate with DetectionServer/evaluate_detection.py.
/// </summary>
public static class DetectionGroundTruth
{
    public static string OutputDirectory => Path.Combine(Directory.GetCurrentDirectory(), "TestTownPreviews", "detection_set");

    public static void Reset()
    {
        string dir = OutputDirectory;
        if (Directory.Exists(dir))
            Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
    }

    public static void Capture(Camera camera, int index, int width = 640, int height = 360)
    {
        if (camera == null)
            return;
        string dir = OutputDirectory;
        Directory.CreateDirectory(dir);
        string file = $"frame_{index:0000}.jpg";

        // Render exactly as CameraCapture does.
        var target = new RenderTexture(width, height, 24);
        RenderTexture previousTarget = camera.targetTexture, previousActive = RenderTexture.active;
        bool wasEnabled = camera.enabled;
        camera.targetTexture = target;
        camera.Render();
        RenderTexture.active = target;
        var image = new Texture2D(width, height, TextureFormat.RGB24, false);
        image.ReadPixels(new Rect(0, 0, width, height), 0, 0);
        image.Apply();
        File.WriteAllBytes(Path.Combine(dir, file), image.EncodeToJPG(90));
        RenderTexture.active = previousActive;
        camera.targetTexture = previousTarget;
        camera.enabled = wasEnabled;
        Object.DestroyImmediate(image);
        Object.DestroyImmediate(target);

        // Projection uses the same aspect as the rendered frame.
        float aspect = camera.aspect;
        camera.aspect = (float)width / height;
        var json = new StringBuilder();
        json.Append("{\"file\":\"").Append(file).Append("\",\"width\":").Append(width).Append(",\"height\":").Append(height).Append(",\"boxes\":[");
        bool first = true;
        foreach (TrafficActor actor in TrafficWorld.Actors)
        {
            if (actor.transform == null || actor.kind == ActorKind.Ego)
                continue;
            string label = LabelFor(actor);
            if (label == null)
                continue;
            if (!TryScreenBox(camera, actor.transform, width, height, out Rect box, out float distance))
                continue;
            float visibility = Visibility(camera, actor.transform);
            if (!first) json.Append(',');
            first = false;
            json.Append("{\"label\":\"").Append(label)
                .Append("\",\"kind\":\"").Append(actor.kind)
                .Append("\",\"name\":\"").Append(actor.transform.name.Replace("\"", "'"))
                .Append("\",\"box\":[").Append(F(box.xMin)).Append(',').Append(F(box.yMin)).Append(',').Append(F(box.xMax)).Append(',').Append(F(box.yMax))
                .Append("],\"distance\":").Append(F(distance))
                .Append(",\"visibility\":").Append(F(visibility)).Append('}');
        }
        json.Append("]}");
        camera.aspect = aspect;
        camera.ResetAspect();
        File.AppendAllText(Path.Combine(dir, "labels.jsonl"), json + "\n");
    }

    /// <summary>Ground-truth class: the COCO name the detector should report, or null to skip.</summary>
    private static string LabelFor(TrafficActor actor)
    {
        string name = actor.transform.name.ToLowerInvariant();
        switch (actor.kind)
        {
            case ActorKind.Car:
            case ActorKind.Emergency:
                return "car";
            case ActorKind.Bus: return "bus";
            case ActorKind.Truck: return "truck";
            case ActorKind.AutoRickshaw: return "autorickshaw";
            case ActorKind.TwoWheeler: return "motorcycle";
            case ActorKind.Pedestrian: return "person";
            case ActorKind.Animal: return name.Contains("dog") ? "dog" : "cow";
            default: return null;   // stalls, carts, barriers: not COCO classes
        }
    }

    private static Mesh bakedMesh;

    /// <summary>Tight screen box of the object's silhouette: every (sampled) mesh vertex, posed for skinned meshes.</summary>
    private static bool TryScreenBox(Camera camera, Transform root, int width, int height, out Rect box, out float distance)
    {
        box = default;
        distance = Vector3.Distance(camera.transform.position, root.position);
        float xMin = float.MaxValue, yMin = float.MaxValue, xMax = float.MinValue, yMax = float.MinValue;
        int points = 0;
        foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>())
        {
            if (!renderer.enabled)
                continue;
            Vector3[] vertices;
            Matrix4x4 toWorld;
            if (renderer is SkinnedMeshRenderer skinned)
            {
                if (bakedMesh == null)
                    bakedMesh = new Mesh();
                skinned.BakeMesh(bakedMesh, true);
                vertices = bakedMesh.vertices;
                toWorld = Matrix4x4.TRS(skinned.transform.position, skinned.transform.rotation, Vector3.one);
            }
            else if (renderer is MeshRenderer && renderer.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null)
            {
                vertices = filter.sharedMesh.vertices;
                toWorld = renderer.transform.localToWorldMatrix;
            }
            else
            {
                continue;
            }
            int stride = Mathf.Max(1, vertices.Length / 3000);
            for (int i = 0; i < vertices.Length; i += stride)
            {
                Vector3 screen = camera.WorldToScreenPoint(toWorld.MultiplyPoint3x4(vertices[i]));
                if (screen.z < camera.nearClipPlane)
                    continue;
                // Screen space is bottom-up; images are top-down.
                float x = screen.x * width / camera.pixelWidth, y = height - screen.y * height / camera.pixelHeight;
                xMin = Mathf.Min(xMin, x); xMax = Mathf.Max(xMax, x);
                yMin = Mathf.Min(yMin, y); yMax = Mathf.Max(yMax, y);
                points++;
            }
        }
        if (points == 0 || xMax < 0f || yMax < 0f || xMin > width || yMin > height)
            return false;
        box = Rect.MinMaxRect(Mathf.Clamp(xMin, 0f, width), Mathf.Clamp(yMin, 0f, height), Mathf.Clamp(xMax, 0f, width), Mathf.Clamp(yMax, 0f, height));
        return box.width >= 2f && box.height >= 2f;
    }

    /// <summary>Fraction of points spread over the object that a ray from the camera reaches first.</summary>
    private static float Visibility(Camera camera, Transform root)
    {
        var points = new List<Vector3>();
        foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>())
        {
            if (!renderer.enabled || !(renderer is MeshRenderer || renderer is SkinnedMeshRenderer))
                continue;
            Bounds b = renderer.bounds;
            points.Add(b.center);
            for (int i = 0; i < 8; i++)
                points.Add(b.center + Vector3.Scale(b.extents * 0.6f, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
            if (points.Count > 45)
                break;
        }
        if (points.Count == 0)
            return 0f;
        Vector3 eye = camera.transform.position;
        int visible = 0;
        foreach (Vector3 point in points)
        {
            Vector3 to = point - eye;
            float length = to.magnitude;
            bool blocked = false;
            foreach (RaycastHit hit in Physics.RaycastAll(eye, to / length, length - 0.05f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                Transform t = hit.collider.transform;
                if (t.IsChildOf(root) || t.IsChildOf(camera.transform.root))
                    continue;   // the object itself, or our own car
                blocked = true;
                break;
            }
            if (!blocked)
                visible++;
        }
        return (float)visible / points.Count;
    }

    private static string F(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
