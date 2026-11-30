using System;

[Serializable]
public class DetectionMetricsResponse
{
    public bool available;
    public int evaluated_frames;
    public int unmatched_frames;
    public int true_positive;
    public int false_positive;
    public int true_negative;
    public int false_negative;
    public float precision;
    public float recall;
    public float f1;
    public float accuracy;
    public float offset_mae;
    public int offset_samples;
}
