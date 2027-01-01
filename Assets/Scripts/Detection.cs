using System;

[Serializable]
public class Detection
{
    public string @class;
    public float confidence;

    public float x1;
    public float y1;
    public float x2;
    public float y2;

    // Set by the server's tracker: a stable id per object and how many frames it has been seen.
    public int track_id;
    public int hits;

    // Filled in by Unity (not the server): raycast range to the object, -1 if unknown.
    [NonSerialized] public float distance_m = -1f;
}