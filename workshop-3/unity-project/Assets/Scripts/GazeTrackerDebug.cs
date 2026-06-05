using System.Collections;
using UnityEngine;
using UnityEngine.Networking;

public class GazeTrackerDebug : MonoBehaviour
{
    [System.Serializable]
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

    [Header("Backend Resolution")]
    public float backendWidth = 1920f;
    public float backendHeight = 1080f;

    [Header("Display")]
    public bool showGazeDot = true;
    public bool showDebugPanel = true;
    public bool clampToScreen = true;

    [Header("Correction")]
    public bool invertX = false;
    public bool invertY = false;

    [Range(0.1f, 3f)]
    public float sensitivityX = 1f;

    [Range(0.1f, 3f)]
    public float sensitivityY = 1f;

    public float offsetX = 0f;
    public float offsetY = 0f;

    [Header("Smoothing")]
    [Range(0f, 1f)]
    public float smoothing = 0.25f;

    [Header("Dot Style")]
    public float dotSize = 28f;
    public Color dotColor = Color.green;
    public Color lostColor = Color.red;

    private Vector2 gazeScreenPosition;
    private Vector2 targetScreenPosition;
    private bool isLooking;
    private float confidence;
    private string lastJson = "";
    private string lastError = "";
    private bool calibrated;

    private Texture2D dotTexture;

    private void Start()
    {
        gazeScreenPosition = new Vector2(Screen.width / 2f, Screen.height / 2f);
        targetScreenPosition = gazeScreenPosition;

        dotTexture = new Texture2D(1, 1);
        dotTexture.SetPixel(0, 0, Color.white);
        dotTexture.Apply();

        StartCoroutine(PollGaze());
    }

    private void Update()
    {
        gazeScreenPosition = Vector2.Lerp(
            gazeScreenPosition,
            targetScreenPosition,
            Mathf.Clamp01(smoothing)
        );
    }

    private IEnumerator PollGaze()
    {
        while (true)
        {
            using (UnityWebRequest request = UnityWebRequest.Get(gazeUrl))
            {
                yield return request.SendWebRequest();

                if (request.result == UnityWebRequest.Result.Success)
                {
                    lastError = "";
                    lastJson = request.downloadHandler.text;

                    GazeData data = JsonUtility.FromJson<GazeData>(lastJson);

                    if (data != null)
                    {
                        isLooking = data.looking;
                        confidence = data.confidence;
                        calibrated = data.calibrated;

                        if (data.looking)
                        {
                            float x = data.gaze_x / backendWidth * Screen.width;
                            float y = data.gaze_y / backendHeight * Screen.height;

                            if (invertX)
                            {
                                x = Screen.width - x;
                            }

                            if (invertY)
                            {
                                y = Screen.height - y;
                            }

                            x = ((x - Screen.width / 2f) * sensitivityX) + Screen.width / 2f;
                            y = ((y - Screen.height / 2f) * sensitivityY) + Screen.height / 2f;

                            x += offsetX;
                            y += offsetY;

                            if (clampToScreen)
                            {
                                x = Mathf.Clamp(x, 0f, Screen.width);
                                y = Mathf.Clamp(y, 0f, Screen.height);
                            }

                            targetScreenPosition = new Vector2(x, y);
                        }
                    }
                }
                else
                {
                    isLooking = false;
                    lastError = request.error;
                }
            }

            yield return new WaitForSeconds(requestInterval);
        }
    }

    private void OnGUI()
    {
        if (showGazeDot)
        {
            DrawGazeDot();
        }

        if (showDebugPanel)
        {
            DrawDebugPanel();
        }
    }

    private void DrawGazeDot()
    {
        Color previousColor = GUI.color;
        GUI.color = isLooking ? dotColor : lostColor;

        // Unity screen coordinates use bottom-left.
        // GUI coordinates use top-left, so we flip Y here.
        float guiX = gazeScreenPosition.x - dotSize / 2f;
        float guiY = Screen.height - gazeScreenPosition.y - dotSize / 2f;

        GUI.DrawTexture(
            new Rect(guiX, guiY, dotSize, dotSize),
            dotTexture
        );

        GUI.color = previousColor;
    }

    private void DrawDebugPanel()
    {
        GUI.color = Color.white;

        Rect boxRect = new Rect(15, 15, 430, 190);
        GUI.Box(boxRect, "Gaze Tracker Debug");

        GUILayout.BeginArea(new Rect(25, 40, 410, 160));

        GUILayout.Label("Looking: " + isLooking);
        GUILayout.Label("Confidence: " + confidence.ToString("0.00"));
        GUILayout.Label("Calibrated: " + calibrated);
        GUILayout.Label("Screen Pos: " + Mathf.RoundToInt(gazeScreenPosition.x) + ", " + Mathf.RoundToInt(gazeScreenPosition.y));
        GUILayout.Label("Target Pos: " + Mathf.RoundToInt(targetScreenPosition.x) + ", " + Mathf.RoundToInt(targetScreenPosition.y));

        if (!string.IsNullOrEmpty(lastError))
        {
            GUILayout.Label("Error: " + lastError);
        }

        GUILayout.Label("JSON: " + Shorten(lastJson, 90));

        GUILayout.EndArea();
    }

    private string Shorten(string text, int maxLength)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        if (text.Length <= maxLength)
        {
            return text;
        }

        return text.Substring(0, maxLength) + "...";
    }
}