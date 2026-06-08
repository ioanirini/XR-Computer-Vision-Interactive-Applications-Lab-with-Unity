using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Networking;

public class GazeReceiver : MonoBehaviour
{
    public enum InputMode
    {
        ServerOnly,
        MouseOnlyForTesting,
        ServerWithMouseFallback
    }

    [Serializable]
    public class GazeData
    {
        public bool looking;
        public float gaze_x;
        public float gaze_y;
        public float confidence;
        public double timestamp;
        public string debug;
        public bool calibrated;
    }

    [Header("Server")]
    public string gazeUrl = "http://127.0.0.1:8000/gaze";
    public float requestInterval = 0.03f;
    public float backendWidth = 1920f;
    public float backendHeight = 1080f;

    [Header("Input")]
    public InputMode inputMode = InputMode.ServerOnly;
    public bool clampToScreen = true;

    [Header("Unity Calibration")]
    public bool useUnityCalibration = true;
    public bool autoStartCalibrationIfMissing = true;
    public int samplesPerPoint = 35;
    public float pointIntroSeconds = 1.5f;
    public float pointCaptureSeconds = 1.0f;
    public float calibrationMarginPercent = 0.12f;

    [Header("Smoothing / Correction")]
    [Range(0f, 1f)] public float smoothing = 0.22f;
    [Range(0.1f, 3f)] public float sensitivityX = 1f;
    [Range(0.1f, 3f)] public float sensitivityY = 1f;
    public float offsetX = 0f;
    public float offsetY = 0f;
    public bool invertX = false;
    public bool invertY = false;

    [Header("Debug")]
    public bool drawReticle = true;
    public bool drawDebugGui = true;
    public bool logJson = false;

    public bool IsLooking { get; private set; }
    public bool IsUnityCalibrated { get; private set; }
    public bool IsCalibrating { get; private set; }
    public Vector2 GazeScreenPosition { get; private set; }
    public Vector2 RawBackendPosition { get; private set; }
    public float Confidence { get; private set; }
    public string LastError { get; private set; }
    public string LastJson { get; private set; }

    private Vector2 targetScreenPosition;
    private Texture2D whiteTexture;

    // Affine mapping:
    // screenX = ax * rawX + bx * rawY + cx
    // screenY = ay * rawX + by * rawY + cy
    private float ax = 1f, bx = 0f, cx = 0f;
    private float ay = 0f, by = 1f, cy = 0f;

    private Vector2[] calibrationTargets;
    private Vector2[] capturedRaw;
    private int currentPointIndex;
    private string calibrationMessage = "";
    private bool hasFreshServerSample;

    private const string PrefPrefix = "UnityGazeCalibration_";

    private void Start()
    {
        GazeScreenPosition = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
        targetScreenPosition = GazeScreenPosition;
        RawBackendPosition = new Vector2(backendWidth * 0.5f, backendHeight * 0.5f);

        whiteTexture = new Texture2D(1, 1);
        whiteTexture.SetPixel(0, 0, Color.white);
        whiteTexture.Apply();

        LoadUnityCalibration();
        BuildCalibrationTargets();

        StartCoroutine(PollGaze());

        if (autoStartCalibrationIfMissing && useUnityCalibration && !IsUnityCalibrated)
        {
            StartCoroutine(StartUnityCalibrationAfterDelay());
        }
    }

    private IEnumerator StartUnityCalibrationAfterDelay()
    {
        yield return new WaitForSeconds(1f);
        BeginUnityCalibration();
    }

    private void Update()
    {
        if (Input.GetKeyDown(KeyCode.K))
        {
            BeginUnityCalibration();
        }

        if (Input.GetKeyDown(KeyCode.Delete))
        {
            ClearUnityCalibration();
        }

        GazeScreenPosition = Vector2.Lerp(GazeScreenPosition, targetScreenPosition, Mathf.Clamp01(smoothing));
    }

    private IEnumerator PollGaze()
    {
        while (true)
        {
            if (inputMode == InputMode.MouseOnlyForTesting)
            {
                IsLooking = true;
                Confidence = 1f;
                targetScreenPosition = Input.mousePosition;
                RawBackendPosition = new Vector2(
                    Input.mousePosition.x / Screen.width * backendWidth,
                    Input.mousePosition.y / Screen.height * backendHeight
                );
                yield return new WaitForSeconds(requestInterval);
                continue;
            }

            using (UnityWebRequest request = UnityWebRequest.Get(gazeUrl))
            {
                yield return request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    LastError = "";
                    LastJson = request.downloadHandler.text;

                    if (logJson)
                    {
                        Debug.Log(LastJson);
                    }

                    GazeData data = JsonUtility.FromJson<GazeData>(LastJson);

                    if (data != null && data.looking)
                    {
                        IsLooking = true;
                        Confidence = data.confidence;
                        RawBackendPosition = new Vector2(data.gaze_x, data.gaze_y);
                        hasFreshServerSample = true;

                        if (!IsCalibrating)
                        {
                            Vector2 mapped = MapRawToUnityScreen(RawBackendPosition);
                            targetScreenPosition = ApplyFinalCorrection(mapped);
                        }
                    }
                    else
                    {
                        IsLooking = false;
                        hasFreshServerSample = false;

                        if (inputMode == InputMode.ServerWithMouseFallback)
                        {
                            targetScreenPosition = Input.mousePosition;
                        }
                    }
                }
                else
                {
                    IsLooking = false;
                    hasFreshServerSample = false;
                    LastError = request.error;

                    if (inputMode == InputMode.ServerWithMouseFallback)
                    {
                        targetScreenPosition = Input.mousePosition;
                    }
                }
            }

            yield return new WaitForSeconds(requestInterval);
        }
    }

    private Vector2 ApplyFinalCorrection(Vector2 p)
    {
        float x = p.x;
        float y = p.y;

        if (invertX) x = Screen.width - x;
        if (invertY) y = Screen.height - y;

        x = ((x - Screen.width * 0.5f) * sensitivityX) + Screen.width * 0.5f + offsetX;
        y = ((y - Screen.height * 0.5f) * sensitivityY) + Screen.height * 0.5f + offsetY;

        if (clampToScreen)
        {
            x = Mathf.Clamp(x, 0f, Screen.width);
            y = Mathf.Clamp(y, 0f, Screen.height);
        }

        return new Vector2(x, y);
    }

    private Vector2 MapRawToUnityScreen(Vector2 raw)
    {
        if (useUnityCalibration && IsUnityCalibrated)
        {
            float x = ax * raw.x + bx * raw.y + cx;
            float y = ay * raw.x + by * raw.y + cy;
            return new Vector2(x, y);
        }

        return new Vector2(
            raw.x / backendWidth * Screen.width,
            raw.y / backendHeight * Screen.height
        );
    }

    private void BuildCalibrationTargets()
    {
        float mx = Screen.width * calibrationMarginPercent;
        float my = Screen.height * calibrationMarginPercent;
        float cxScreen = Screen.width * 0.5f;
        float cyScreen = Screen.height * 0.5f;

        calibrationTargets = new Vector2[]
        {
            new Vector2(mx, Screen.height - my),
            new Vector2(cxScreen, Screen.height - my),
            new Vector2(Screen.width - mx, Screen.height - my),
            new Vector2(mx, cyScreen),
            new Vector2(cxScreen, cyScreen),
            new Vector2(Screen.width - mx, cyScreen),
            new Vector2(mx, my),
            new Vector2(cxScreen, my),
            new Vector2(Screen.width - mx, my)
        };

        capturedRaw = new Vector2[calibrationTargets.Length];
    }

    public void BeginUnityCalibration()
    {
        if (IsCalibrating)
        {
            return;
        }

        BuildCalibrationTargets();
        StartCoroutine(UnityCalibrationRoutine());
    }

    private IEnumerator UnityCalibrationRoutine()
    {
        IsCalibrating = true;
        IsUnityCalibrated = false;
        currentPointIndex = 0;
        calibrationMessage = "Unity calibration started";

        for (int i = 0; i < calibrationTargets.Length; i++)
        {
            currentPointIndex = i;
            Vector2 target = calibrationTargets[i];

            calibrationMessage = "Point " + (i + 1) + " / " + calibrationTargets.Length + " - look at the blinking dot";
            yield return new WaitForSeconds(pointIntroSeconds);

            calibrationMessage = "Point " + (i + 1) + " - hold still";

            Vector2 sum = Vector2.zero;
            int count = 0;
            float start = Time.time;

            while (Time.time - start < pointCaptureSeconds || count < samplesPerPoint)
            {
                if (IsLooking && hasFreshServerSample)
                {
                    sum += RawBackendPosition;
                    count++;
                }

                yield return null;
            }

            if (count > 0)
            {
                capturedRaw[i] = sum / count;
                calibrationMessage = "Point " + (i + 1) + " saved";
            }
            else
            {
                capturedRaw[i] = RawBackendPosition;
                calibrationMessage = "No face sample. Saved fallback for point " + (i + 1);
            }

            yield return new WaitForSeconds(0.45f);
        }

        ComputeAffineCalibration(capturedRaw, calibrationTargets);
        IsUnityCalibrated = true;
        SaveUnityCalibration();
        calibrationMessage = "Unity calibration complete. Press Play/continue. Press K to recalibrate.";
        IsCalibrating = false;
    }

    private void ComputeAffineCalibration(Vector2[] raw, Vector2[] screen)
    {
        // Least squares for p = a*x + b*y + c.
        // Normal matrix is 3x3: [sum x2, sum xy, sum x; sum xy, sum y2, sum y; sum x, sum y, n]
        float sx = 0f, sy = 0f, sxx = 0f, syy = 0f, sxy = 0f;
        float stx = 0f, sty = 0f, sx_tx = 0f, sy_tx = 0f, sx_ty = 0f, sy_ty = 0f;
        int n = raw.Length;

        for (int i = 0; i < n; i++)
        {
            float x = raw[i].x;
            float y = raw[i].y;
            float tx = screen[i].x;
            float ty = screen[i].y;

            sx += x;
            sy += y;
            sxx += x * x;
            syy += y * y;
            sxy += x * y;
            stx += tx;
            sty += ty;
            sx_tx += x * tx;
            sy_tx += y * tx;
            sx_ty += x * ty;
            sy_ty += y * ty;
        }

        float[,] m = new float[3, 3]
        {
            { sxx, sxy, sx },
            { sxy, syy, sy },
            { sx,  sy,  n  }
        };

        Vector3 solX = Solve3x3(m, new Vector3(sx_tx, sy_tx, stx));
        Vector3 solY = Solve3x3(m, new Vector3(sx_ty, sy_ty, sty));

        ax = solX.x;
        bx = solX.y;
        cx = solX.z;

        ay = solY.x;
        by = solY.y;
        cy = solY.z;

        Debug.Log("Unity gaze calibration: X = " + ax + "*rawX + " + bx + "*rawY + " + cx);
        Debug.Log("Unity gaze calibration: Y = " + ay + "*rawX + " + by + "*rawY + " + cy);
    }

    private Vector3 Solve3x3(float[,] a, Vector3 b)
    {
        float det =
            a[0,0] * (a[1,1] * a[2,2] - a[1,2] * a[2,1]) -
            a[0,1] * (a[1,0] * a[2,2] - a[1,2] * a[2,0]) +
            a[0,2] * (a[1,0] * a[2,1] - a[1,1] * a[2,0]);

        if (Mathf.Abs(det) < 0.00001f)
        {
            Debug.LogWarning("Unity gaze calibration matrix failed. Falling back to direct scaling.");
            return new Vector3(1f, 0f, 0f);
        }

        float detX =
            b.x * (a[1,1] * a[2,2] - a[1,2] * a[2,1]) -
            a[0,1] * (b.y * a[2,2] - a[1,2] * b.z) +
            a[0,2] * (b.y * a[2,1] - a[1,1] * b.z);

        float detY =
            a[0,0] * (b.y * a[2,2] - a[1,2] * b.z) -
            b.x * (a[1,0] * a[2,2] - a[1,2] * a[2,0]) +
            a[0,2] * (a[1,0] * b.z - b.y * a[2,0]);

        float detZ =
            a[0,0] * (a[1,1] * b.z - b.y * a[2,1]) -
            a[0,1] * (a[1,0] * b.z - b.y * a[2,0]) +
            b.x * (a[1,0] * a[2,1] - a[1,1] * a[2,0]);

        return new Vector3(detX / det, detY / det, detZ / det);
    }

    private void SaveUnityCalibration()
    {
        PlayerPrefs.SetFloat(PrefPrefix + "ax", ax);
        PlayerPrefs.SetFloat(PrefPrefix + "bx", bx);
        PlayerPrefs.SetFloat(PrefPrefix + "cx", cx);
        PlayerPrefs.SetFloat(PrefPrefix + "ay", ay);
        PlayerPrefs.SetFloat(PrefPrefix + "by", by);
        PlayerPrefs.SetFloat(PrefPrefix + "cy", cy);
        PlayerPrefs.SetInt(PrefPrefix + "valid", 1);
        PlayerPrefs.Save();
    }

    private void LoadUnityCalibration()
    {
        if (PlayerPrefs.GetInt(PrefPrefix + "valid", 0) != 1)
        {
            IsUnityCalibrated = false;
            return;
        }

        ax = PlayerPrefs.GetFloat(PrefPrefix + "ax", 1f);
        bx = PlayerPrefs.GetFloat(PrefPrefix + "bx", 0f);
        cx = PlayerPrefs.GetFloat(PrefPrefix + "cx", 0f);
        ay = PlayerPrefs.GetFloat(PrefPrefix + "ay", 0f);
        by = PlayerPrefs.GetFloat(PrefPrefix + "by", 1f);
        cy = PlayerPrefs.GetFloat(PrefPrefix + "cy", 0f);
        IsUnityCalibrated = true;
    }

    public void ClearUnityCalibration()
    {
        PlayerPrefs.DeleteKey(PrefPrefix + "ax");
        PlayerPrefs.DeleteKey(PrefPrefix + "bx");
        PlayerPrefs.DeleteKey(PrefPrefix + "cx");
        PlayerPrefs.DeleteKey(PrefPrefix + "ay");
        PlayerPrefs.DeleteKey(PrefPrefix + "by");
        PlayerPrefs.DeleteKey(PrefPrefix + "cy");
        PlayerPrefs.DeleteKey(PrefPrefix + "valid");
        IsUnityCalibrated = false;
        Debug.Log("Unity gaze calibration cleared. Press K to recalibrate.");
    }

    private void OnGUI()
    {
        if (drawReticle)
        {
            DrawReticle();
        }

        if (IsCalibrating)
        {
            DrawCalibrationScreen();
        }

        if (drawDebugGui)
        {
            DrawDebugPanel();
        }
    }

    private void DrawReticle()
    {
        Color previous = GUI.color;
        GUI.color = IsLooking ? Color.green : Color.red;

        float size = 22f;
        float guiX = GazeScreenPosition.x - size * 0.5f;
        float guiY = Screen.height - GazeScreenPosition.y - size * 0.5f;
        GUI.DrawTexture(new Rect(guiX, guiY, size, size), whiteTexture);

        GUI.color = previous;
    }

    private void DrawCalibrationScreen()
    {
        Color previous = GUI.color;

        GUI.color = new Color(0f, 0f, 0f, 0.65f);
        GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), whiteTexture);

        Vector2 point = calibrationTargets[Mathf.Clamp(currentPointIndex, 0, calibrationTargets.Length - 1)];
        float pulse = 0.65f + Mathf.Sin(Time.time * 8f) * 0.35f;
        float size = Mathf.Lerp(32f, 58f, pulse);

        GUI.color = Color.yellow;
        float guiX = point.x - size * 0.5f;
        float guiY = Screen.height - point.y - size * 0.5f;
        GUI.DrawTexture(new Rect(guiX, guiY, size, size), whiteTexture);

        GUI.color = Color.white;
        GUIStyle style = new GUIStyle(GUI.skin.label);
        style.alignment = TextAnchor.MiddleCenter;
        style.fontSize = 28;
        style.normal.textColor = Color.white;

        GUI.Label(new Rect(0, 25, Screen.width, 80), calibrationMessage, style);
        GUI.Label(new Rect(0, Screen.height - 90, Screen.width, 60), "Keep the Python server running. Look at the dot inside this Unity Game window.", style);

        GUI.color = previous;
    }

    private void DrawDebugPanel()
    {
        Color previous = GUI.color;
        GUI.color = Color.white;

        GUI.Box(new Rect(10, 10, 460, 220), "Gaze Receiver - Unity Calibrated");
        GUILayout.BeginArea(new Rect(20, 35, 440, 190));
        GUILayout.Label("Mode: " + inputMode);
        GUILayout.Label("Looking: " + IsLooking + "   Confidence: " + Confidence.ToString("0.00"));
        GUILayout.Label("Unity Calibrated: " + IsUnityCalibrated + "   Is Calibrating: " + IsCalibrating);
        GUILayout.Label("Raw Backend: " + Mathf.RoundToInt(RawBackendPosition.x) + ", " + Mathf.RoundToInt(RawBackendPosition.y));
        GUILayout.Label("Screen Pos: " + Mathf.RoundToInt(GazeScreenPosition.x) + ", " + Mathf.RoundToInt(GazeScreenPosition.y));
        GUILayout.Label("Target Pos: " + Mathf.RoundToInt(targetScreenPosition.x) + ", " + Mathf.RoundToInt(targetScreenPosition.y));
        GUILayout.Label("Error: " + LastError);
        GUILayout.Label("K = Unity calibration   Delete = clear calibration");
        GUILayout.EndArea();

        GUI.color = previous;
    }
}
