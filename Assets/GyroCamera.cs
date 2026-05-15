using UnityEngine;
using UnityEngine.UI;
using System.Collections;

public class GyroCamera : MonoBehaviour
{
    private bool gyroSupported;
    private Gyroscope gyro;

    // Instead of a Quaternion offset, we store a corrective rotation
    // so the camera looks at the plank on startup regardless of phone orientation.
    private Quaternion gyroToCameraSpace;

    [Header("Walk Path")]
    public Transform walkStart;
    public Transform walkEnd;
    public float walkSpeed = 1.5f;
    [HideInInspector] public float walkProgress = 0f;

    [Header("Water")]
    public Transform waterPlane;
    public float waterHighY = 2f;     // Water starts HIGH (near eye level – scary)
    public float waterLowY  = -40f;   // Water ends LOW (far below – safe)
    public Color waterColorHigh = new Color(0.05f, 0.4f, 0.9f, 0.85f);
    public Color waterColorLow  = new Color(0.05f, 0.4f, 0.9f, 0.3f);
    private Renderer waterRenderer;
    private MaterialPropertyBlock waterMPB;

    [Header("Lean Settings")]
    public float leanThreshold = 0.55f;
    public float leanTimeLimit = 3f;
    private float leanTime = 0f;
    private bool gameOver = false;

    // UI
    private Text warningText;
    private Text progressText;
    private Text fellText;
    private Text winText;
    private Image leanBar;
    private Image leanBarBG;

    private Vector3 smoothGravity = Vector3.down;

    // ─── The direction the camera should face at startup ───────────────────
    // We compute this once in SetInitialFacing() from walkStart → walkEnd.
    private Quaternion desiredStartRotation;

    void Start()
    {
        gyroSupported = SystemInfo.supportsGyroscope;
        if (gyroSupported)
        {
            gyro = Input.gyro;
            gyro.enabled = true;
        }

        Screen.orientation = ScreenOrientation.Portrait;

        // Position camera at walk start
        if (walkStart != null)
            transform.position = walkStart.position;

        // Compute the world rotation we WANT the camera to have at startup:
        // look from walkStart toward walkEnd, keep world up.
        if (walkStart != null && walkEnd != null)
        {
            Vector3 dir = (walkEnd.position - walkStart.position).normalized;
            desiredStartRotation = Quaternion.LookRotation(dir, Vector3.up);
        }
        else
        {
            desiredStartRotation = Quaternion.identity;
        }

        // Water setup
        if (waterPlane != null)
        {
            waterRenderer = waterPlane.GetComponent<Renderer>();
            waterMPB = new MaterialPropertyBlock();

            // Place water at high position immediately
            Vector3 wp = waterPlane.position;
            wp.y = waterHighY;
            waterPlane.position = wp;

            ApplyWaterColor(waterColorHigh);
        }

        BuildUI();

        // Wait a moment for the gyro to stabilize, then lock orientation
        Invoke(nameof(CaptureGyroOffset), 0.5f);
    }

    void CaptureGyroOffset()
    {
        if (gyroSupported)
        {
            // Raw gyro attitude converted to Unity space
            Quaternion rawUnityAttitude = GyroToUnity(gyro.attitude);

            // gyroToCameraSpace is the rotation that maps current raw attitude
            // → desiredStartRotation.
            // So: gyroToCameraSpace * rawUnityAttitude = desiredStartRotation
            // → gyroToCameraSpace = desiredStartRotation * Inverse(rawUnityAttitude)
            gyroToCameraSpace = desiredStartRotation * Quaternion.Inverse(rawUnityAttitude);
        }
        else
        {
            gyroToCameraSpace = desiredStartRotation;
        }

        // Apply immediately so there's no pop
        transform.rotation = desiredStartRotation;
    }

    void Update()
    {
        if (gameOver) return;

        // ── ROTATION ──────────────────────────────────────────────────────
        if (gyroSupported)
        {
            Quaternion rawAttitude = GyroToUnity(gyro.attitude);
            transform.rotation = gyroToCameraSpace * rawAttitude;
        }

        // ── WALK FORWARD (tilt phone forward) ─────────────────────────────
        Vector3 accel = Input.acceleration;
        smoothGravity = Vector3.Lerp(smoothGravity, accel, 0.1f);

        // In portrait, phone face-up = smoothGravity.z ≈ -1
        // Tilting the top of the phone away from you makes z less negative → forwardTilt > 0
        float forwardTilt = -smoothGravity.z;

        if (forwardTilt > 0.2f)
        {
            walkProgress += walkSpeed * Time.deltaTime * forwardTilt;
            walkProgress  = Mathf.Clamp01(walkProgress);
        }

        // ── POSITION along plank ──────────────────────────────────────────
        if (walkStart != null && walkEnd != null)
            transform.position = Vector3.Lerp(
                walkStart.position, walkEnd.position, walkProgress);

        // ── WATER: lower and fade as progress increases ───────────────────
        if (waterPlane != null)
        {
            float targetY = Mathf.Lerp(waterHighY, waterLowY, walkProgress);
            Vector3 wp    = waterPlane.position;
            wp.y          = Mathf.Lerp(wp.y, targetY, Time.deltaTime * 2f);
            waterPlane.position = wp;

            Color targetColor = Color.Lerp(waterColorHigh, waterColorLow, walkProgress);
            ApplyWaterColor(targetColor);
        }

        // ── PROGRESS UI ───────────────────────────────────────────────────
        int percent = Mathf.RoundToInt(walkProgress * 100f);
        progressText.text = percent < 100
            ? $"{percent}%  —  Tilt forward to walk"
            : "Almost there!";

        // ── LEAN DETECTION (sideways) ──────────────────────────────────────
        float sideTilt = Mathf.Abs(smoothGravity.x);
        bool  isLeaning = sideTilt > leanThreshold;

        if (isLeaning)
        {
            leanTime += Time.deltaTime;
            warningText.gameObject.SetActive(true);
            float danger = Mathf.Clamp01(leanTime / leanTimeLimit);
            leanBar.color = Color.Lerp(Color.green, Color.red, danger);
            SetBarWidth(danger);
            if (leanTime >= leanTimeLimit && !gameOver)
                StartCoroutine(FallSequence());
        }
        else
        {
            leanTime = Mathf.Max(0f, leanTime - Time.deltaTime * 2f);
            bool stillWarning = leanTime > 0.1f;
            warningText.gameObject.SetActive(stillWarning);
            float d = Mathf.Clamp01(leanTime / leanTimeLimit);
            leanBar.color = Color.Lerp(Color.green, Color.red, d);
            SetBarWidth(d);
        }

        // ── WIN ───────────────────────────────────────────────────────────
        if (walkProgress >= 1f && !gameOver)
            StartCoroutine(WinSequence());
    }

    // Unity's coordinate system vs gyroscope coordinate system differ.
    // This conversion is the standard correct one for portrait mode.
    private Quaternion GyroToUnity(Quaternion q)
    {
        return new Quaternion(q.x, q.y, -q.z, -q.w);
    }

    // Use MaterialPropertyBlock so we don't dirty the shared material asset
    void ApplyWaterColor(Color c)
    {
        if (waterRenderer == null) return;
        waterMPB.SetColor("_Color", c);
        waterRenderer.SetPropertyBlock(waterMPB);
    }

    void SetBarWidth(float t)
    {
        float maxW = leanBarBG.rectTransform.sizeDelta.x - 2f;
        leanBar.rectTransform.sizeDelta = new Vector2(Mathf.Lerp(0f, maxW, t), 18f);
    }

    void ResetLevel()
    {
        walkProgress = 0f;
        leanTime     = 0f;
        gameOver     = false;
        SetBarWidth(0f);

        if (walkStart != null)
            transform.position = walkStart.position;

        if (waterPlane != null)
        {
            Vector3 wp = waterPlane.position;
            wp.y = waterHighY;
            waterPlane.position = wp;
            ApplyWaterColor(waterColorHigh);
        }
    }

    IEnumerator FallSequence()
    {
        gameOver = true;
        warningText.gameObject.SetActive(false);
        fellText.gameObject.SetActive(true);
        yield return new WaitForSeconds(2.5f);
        fellText.gameObject.SetActive(false);
        ResetLevel();
    }

    IEnumerator WinSequence()
    {
        gameOver = true;
        winText.gameObject.SetActive(true);
        yield return new WaitForSeconds(4f);
        winText.gameObject.SetActive(false);
        ResetLevel();
    }

    // ── UI BUILDER ────────────────────────────────────────────────────────

    void BuildUI()
    {
        GameObject canvasGO = new GameObject("GameCanvas");
        Canvas c = canvasGO.AddComponent<Canvas>();
        c.renderMode = RenderMode.ScreenSpaceOverlay;
        canvasGO.AddComponent<CanvasScaler>();
        canvasGO.AddComponent<GraphicRaycaster>();

        progressText = CreateText(canvasGO, "ProgressText", "Tilt forward to walk",
            new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
            new Vector2(0f, -50f), 22, Color.white);
        progressText.alignment = TextAnchor.MiddleCenter;

        warningText = CreateText(canvasGO, "WarnText", "⚠  LEAN WARNING  ⚠",
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            new Vector2(0f, 100f), 32, Color.yellow);
        warningText.alignment = TextAnchor.MiddleCenter;
        warningText.gameObject.SetActive(false);

        leanBarBG = CreateImage(canvasGO, "LeanBarBG",
            new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
            new Vector2(0f, 50f), new Vector2(300f, 22f),
            new Color(0.15f, 0.15f, 0.15f, 0.8f));

        leanBar = CreateImage(leanBarBG.gameObject, "LeanBarFill",
            new Vector2(0f, 0f), new Vector2(0f, 1f),
            Vector2.zero, new Vector2(0f, 20f), Color.green);

        fellText = CreateText(canvasGO, "FellText", "YOU FELL!\nResetting...",
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            Vector2.zero, 52, Color.red);
        fellText.alignment = TextAnchor.MiddleCenter;
        fellText.gameObject.SetActive(false);

        winText = CreateText(canvasGO, "WinText", "🎉 YOU MADE IT!\nFear conquered!",
            new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
            Vector2.zero, 48, Color.green);
        winText.alignment = TextAnchor.MiddleCenter;
        winText.gameObject.SetActive(false);
    }

    Text CreateText(GameObject parent, string name, string content,
        Vector2 anchorMin, Vector2 anchorMax, Vector2 anchoredPos, int size, Color color)
    {
        GameObject go = new GameObject(name);
        go.transform.SetParent(parent.transform, false);
        Text t = go.AddComponent<Text>();
        t.text = content; t.fontSize = size; t.color = color;
        t.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        RectTransform rt = go.GetComponent<RectTransform>();
        rt.anchorMin = anchorMin; rt.anchorMax = anchorMax;
        rt.anchoredPosition = anchoredPos;
        rt.sizeDelta = new Vector2(500f, 70f);
        return t;
    }

    Image CreateImage(GameObject parent, string name,
        Vector2 anchorMin, Vector2 anchorMax,
        Vector2 anchoredPos, Vector2 size, Color color)
    {
        GameObject go = new GameObject(name);
        go.transform.SetParent(parent.transform, false);
        Image img = go.AddComponent<Image>();
        img.color = color;
        RectTransform rt = go.GetComponent<RectTransform>();
        rt.anchorMin = anchorMin; rt.anchorMax = anchorMax;
        rt.anchoredPosition = anchoredPos; rt.sizeDelta = size;
        return img;
    }
}