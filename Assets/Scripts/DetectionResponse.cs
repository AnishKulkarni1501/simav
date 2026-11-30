using System;

[Serializable]
public class DetectionResponse
{
    public Detection[] detections;
    // Size of the frame the boxes refer to (0 from older servers; treat as 640x360).
    public int image_width;
    public int image_height;

    public int frame;
    public bool lane_found;
    public bool lane_valid;
    public bool on_road;
    public string surface_material;
    public float nearest_vehicle_distance_m;
    public float nearest_vehicle_bearing_degrees;
    public string nearest_vehicle_name;
    public float lane_offset;
    public float lane_heading_error;
    public float lane_confidence;
    public bool left_lane_detected;
    public bool right_lane_detected;

    public float inference_time_ms;
}
