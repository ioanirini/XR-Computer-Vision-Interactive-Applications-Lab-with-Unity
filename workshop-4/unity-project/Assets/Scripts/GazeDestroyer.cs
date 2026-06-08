using UnityEngine;

public class GazeDestroyer : MonoBehaviour
{
    [Header("References")]
    public Camera mainCamera;
    public GazeReceiver gazeReceiver;

    [Header("Gaze Settings")]
    public float dwellTimeRequired = 1.5f;
    public float rayDistance = 100f;
    public LayerMask gazeTargetLayer = ~0;

    [Header("Selection Assist")]
    public bool useSphereCast = true;
    public float sphereCastRadius = 0.25f;

    [Header("Testing")]
    public bool destroyOnMouseClickForTesting = true;

    [Header("Debug")]
    public bool showDebugRay = true;
    public bool logHits = false;
    public bool drawDebugGui = true;

    private GameObject currentTarget;
    private float dwellTimer;
    private Vector3 originalScale;
    private bool hasOriginalScale;
    private string lastHitName = "None";

    private void Start()
    {
        if (mainCamera == null)
        {
            mainCamera = Camera.main;
        }

        if (gazeReceiver == null)
        {
            gazeReceiver = FindObjectOfType<GazeReceiver>();
        }
    }

    private void Update()
    {
        if (gazeReceiver == null || mainCamera == null)
        {
            return;
        }

        CheckGaze(gazeReceiver.GazeScreenPosition);
    }

    private void CheckGaze(Vector2 screenPosition)
    {
        Ray ray = mainCamera.ScreenPointToRay(screenPosition);

        if (showDebugRay)
        {
            Debug.DrawRay(ray.origin, ray.direction * rayDistance, Color.green);
        }

        bool hitSomething;
        RaycastHit hit;

        if (useSphereCast)
        {
            hitSomething = Physics.SphereCast(ray, sphereCastRadius, out hit, rayDistance, gazeTargetLayer, QueryTriggerInteraction.Collide);
        }
        else
        {
            hitSomething = Physics.Raycast(ray, out hit, rayDistance, gazeTargetLayer, QueryTriggerInteraction.Collide);
        }

        if (hitSomething)
        {
            GameObject hitObject = hit.collider.gameObject;
            lastHitName = hitObject.name;

            if (logHits)
            {
                Debug.Log("Gaze hit: " + hitObject.name);
            }

            if (destroyOnMouseClickForTesting && Input.GetMouseButtonDown(0))
            {
                DestroyHitObject(hitObject);
                return;
            }

            if (hitObject == currentTarget)
            {
                dwellTimer += Time.deltaTime;

                float progress = Mathf.Clamp01(dwellTimer / dwellTimeRequired);

                if (currentTarget != null && hasOriginalScale)
                {
                    currentTarget.transform.localScale = originalScale * (1f + progress * 0.2f);
                }

                if (dwellTimer >= dwellTimeRequired)
                {
                    DestroyHitObject(currentTarget);
                }
            }
            else
            {
                ResetCurrentTargetVisual();
                currentTarget = hitObject;
                dwellTimer = 0f;
                originalScale = currentTarget.transform.localScale;
                hasOriginalScale = true;
            }
        }
        else
        {
            lastHitName = "None";
            ResetCurrentTargetVisual();
            currentTarget = null;
            dwellTimer = 0f;
            hasOriginalScale = false;
        }
    }

    private void DestroyHitObject(GameObject objectToDestroy)
    {
        if (objectToDestroy == null)
        {
            return;
        }

        if (objectToDestroy == currentTarget)
        {
            currentTarget = null;
            dwellTimer = 0f;
            hasOriginalScale = false;
        }

        Destroy(objectToDestroy);
    }

    private void ResetCurrentTargetVisual()
    {
        if (currentTarget != null && hasOriginalScale)
        {
            currentTarget.transform.localScale = originalScale;
        }
    }

    private void OnGUI()
    {
        if (!drawDebugGui)
        {
            return;
        }

        GUI.Box(new Rect(15, 210, 360, 110), "Gaze Destroyer");
        GUILayout.BeginArea(new Rect(25, 235, 340, 80));
        GUILayout.Label("Last Hit: " + lastHitName);
        GUILayout.Label("Current Target: " + (currentTarget != null ? currentTarget.name : "None"));
        GUILayout.Label("Dwell: " + dwellTimer.ToString("0.00") + " / " + dwellTimeRequired.ToString("0.00"));
        GUILayout.EndArea();
    }
}
