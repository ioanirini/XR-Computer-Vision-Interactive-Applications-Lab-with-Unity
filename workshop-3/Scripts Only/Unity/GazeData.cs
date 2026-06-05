using System;

[Serializable]
public class GazeData
{
    public bool looking;
    public float gaze_x;
    public float gaze_y;
    public float confidence;
    public double timestamp;

    // Optional fields from the newer Python server. JsonUtility ignores them if absent.
    public string debug;
    public bool calibrated;
}
