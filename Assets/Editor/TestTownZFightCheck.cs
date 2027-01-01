using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// <summary>
/// Finds flickering ground (z-fighting): places where two different surfaces lie on top of each other
/// at almost the same height, such as a junction's sidewalk slab and the end of a road's sidewalk.
/// Casts rays straight down over the whole town on a grid and reports every point where the two
/// highest surfaces belong to different objects and are less than <see cref="Tolerance"/> apart.
///   Unity.exe -batchmode -projectPath . -executeMethod TestTownZFightCheck.RunFromCommandLine -logFile zfight.log
/// Writes TestTownPreviews/zfight_check.txt.
/// </summary>
public static class TestTownZFightCheck
{
    private const string ScenePath = "Assets/Scenes/TestTown.unity";
    private const float Tolerance = 0.002f;   // 2 mm: closer than this flickers at normal viewing distances
    private const float Step = 0.5f;
    private const float HalfExtent = 320f;

    [MenuItem("Tools/Test Town/Check Flickering Ground")]
    public static void RunFromMenu()
    {
        string report = Run();
        Debug.Log(report);
    }

    public static void RunFromCommandLine()
    {
        int code = 0;
        try
        {
            EditorSceneManager.OpenScene(ScenePath);
            string report = Run();
            Debug.Log(report);
        }
        catch (System.Exception e)
        {
            Debug.LogException(e);
            code = 1;
        }
        EditorApplication.Exit(code);
    }

    /// <summary>
    /// Fixes an existing TestTown scene in place, without rebuilding it (a rebuild can move the A-to-B start
    /// points of seeded scenarios, so the scene the benchmark ran on is kept): lowers the junction slabs to
    /// JunctionDrop below the road and north-south road meshes by CrossingRoadDrop, as the builder now does.
    /// Does nothing when the scene has no flickering ground, so it is never applied twice.
    ///   Unity.exe -batchmode -projectPath . -executeMethod TestTownZFightCheck.FixFromCommandLine -logFile zfix.log
    /// </summary>
    public static void FixFromCommandLine()
    {
        int code = 0;
        try
        {
            var scene = EditorSceneManager.OpenScene(ScenePath);
            string before = Run();
            if (before.Contains("No coplanar ground surfaces found."))
                Debug.Log("TestTownZFightCheck: nothing to fix.\n" + before);
            else
            {
                int slabs = 0;
                foreach (Barmetler.RoadSystem.Intersection intersection in Object.FindObjectsByType<Barmetler.RoadSystem.Intersection>(FindObjectsSortMode.None))
                {
                    Transform junction = intersection.transform.Find("Junction");
                    if (junction == null)
                        continue;
                    foreach (Transform slab in junction)
                    {
                        // The builder used to put the asphalt 3 mm below the road and the sidewalk slabs level with it.
                        float drop = slab.name == "Asphalt" ? TestTownBuilder.JunctionDrop - 0.003f
                            : slab.name.StartsWith("Sidewalk") ? TestTownBuilder.JunctionDrop : 0f;
                        if (drop <= 0f)
                            continue;
                        slab.position += Vector3.down * drop;
                        slabs++;
                    }
                }
                GameObject roads = GameObject.Find("RoadSystem");
                if (roads == null)
                    throw new System.InvalidOperationException("RoadSystem not found in " + ScenePath);
                TestTownBuilder.StaggerCrossingRoads(roads);
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                Debug.Log($"TestTownZFightCheck: lowered {slabs} junction slab(s); saved {ScenePath}.\nBefore:\n{before}\nAfter:\n{Run()}");
            }
        }
        catch (System.Exception e)
        {
            Debug.LogException(e);
            code = 1;
        }
        EditorApplication.Exit(code);
    }

    private static string Run()
    {
        Physics.SyncTransforms();
        var pairs = new Dictionary<string, List<Vector3>>();
        int points = 0, flagged = 0;
        var hits = new RaycastHit[16];
        for (float x = -HalfExtent; x <= HalfExtent; x += Step)
            for (float z = -HalfExtent; z <= HalfExtent; z += Step)
            {
                int n = Physics.RaycastNonAlloc(new Vector3(x, 30f, z), Vector3.down, hits, 60f, ~0, QueryTriggerInteraction.Ignore);
                if (n < 2)
                    continue;
                points++;
                // Highest surface first; only static ground counts (skip vehicles, people, props).
                var ground = hits.Take(n).Where(h => IsGround(h.collider)).OrderByDescending(h => h.point.y).ToList();
                if (ground.Count < 2)
                    continue;
                RaycastHit top = ground[0], next = ground[1];
                if (top.collider == next.collider || top.point.y - next.point.y > Tolerance)
                    continue;
                flagged++;
                string key = string.Join("  +  ", new[] { Describe(top.collider), Describe(next.collider) }.OrderBy(s => s));
                if (!pairs.TryGetValue(key, out List<Vector3> list))
                    pairs[key] = list = new List<Vector3>();
                list.Add(top.point);
            }

        var report = new StringBuilder();
        report.AppendLine($"Flickering ground check of {ScenePath}: {points} grid points ({Step} m grid) with two or more surfaces,");
        report.AppendLine($"{flagged} where the two highest ground surfaces belong to different objects and are within {Tolerance * 1000f:F0} mm.");
        foreach (var pair in pairs.OrderByDescending(p => p.Value.Count))
        {
            // Group nearby points into separate places so each overlap is listed once.
            var places = new List<Vector3>();
            foreach (Vector3 p in pair.Value)
                if (!places.Any(q => (q - p).sqrMagnitude < 36f))
                    places.Add(p);
            report.AppendLine($"  {pair.Value.Count,6} points at {places.Count,3} place(s): {pair.Key}");
            report.AppendLine("         e.g. " + string.Join(", ", places.Take(6).Select(p => $"({p.x:F0}, {p.y:F3}, {p.z:F0})")));
        }
        if (flagged == 0)
            report.AppendLine("No coplanar ground surfaces found.");
        string dir = Path.Combine(Directory.GetCurrentDirectory(), "TestTownPreviews");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "zfight_check.txt"), report.ToString());
        return report.ToString();
    }

    private static bool IsGround(Collider c)
    {
        if (c.attachedRigidbody != null && !c.attachedRigidbody.isKinematic)
            return false;
        Bounds b = c.bounds;
        // Ground pieces are wide and flat; skip posts, walls, buildings and props.
        return b.size.y < 1.2f && Mathf.Max(b.size.x, b.size.z) > 2f;
    }

    private static string Describe(Collider c)
    {
        Transform t = c.transform;
        string parent = t.parent != null ? t.parent.name + "/" : "";
        string name = t.name;
        // Road segments are named per instance; group them by type.
        if (t.GetComponentInParent<Barmetler.RoadSystem.Road>() != null)
            name = "road mesh (" + (c is MeshCollider mc && mc.sharedMesh != null ? mc.sharedMesh.name.Split(' ')[0] : name) + ")";
        else
            name = parent + name;
        return name;
    }
}
