using BepInEx;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public enum GoalTeam { Red, Blue }

[BepInPlugin("com.chimp.brcfootball", "BRC Football", "2.2.0")]
public class BRC_Football : BaseUnityPlugin
{
    const string LOG = "[BRC-Football]";
    const string TARGET_MAP = "monkeyhangout";

    public static BRC_Football Instance;
    public static GameObject ball;
    public static Rigidbody ballRb;
    public Transform respawn;

    int redScore = 0, blueScore = 0;
    public bool resetting;

    // ========== UI CONFIG (fácil de cambiar) ==========
    [Header("UI Configuration")]
    public TMP_FontAsset uiFont;                 // asignar fuente TMP en inspector si se desea
    public float uiLocalScale = 0.02f;           // escala del canvas world-space
    public Vector2 uiSize = new Vector2(100f, 25f); // tamaño en unidades world-space
    public float uiHeightOffset = 2f;            // 2 unidades sobre el trigger (ajustable)
    [Range(0f, 1f)]
    public float backgroundAlpha = 0.6f;
    public float flashDuration = 0.6f;
    public Color redColor = Color.red;
    public Color blueColor = Color.blue;

    // Reset UI config
    public string resetUILabel = "Press B - Reset Ball";
    public float resetUIFontSize = 12f;
    public Color resetUIBgColor = Color.black;

    // Internal UI structures
    class GoalUI
    {
        public GameObject root;
        public Canvas canvas;
        public Image background;
        public TextMeshProUGUI scoreText;
        public GoalTriggerWatcher watcher; // associated watcher
    }

    // One UI per goal trigger (watcher)
    readonly Dictionary<GoalTriggerWatcher, GoalUI> goalUIs = new Dictionary<GoalTriggerWatcher, GoalUI>();
    readonly List<GoalTriggerWatcher> subscribedWatchers = new List<GoalTriggerWatcher>();

    // Reset UI references
    GameObject resetUIRoot;
    Canvas resetUICanvas;
    Image resetUIBackground;
    TextMeshProUGUI resetUIText;
    Transform resetUIAnchor;

    void Awake()
    {
        Instance = this;
        SceneManager.sceneLoaded += OnSceneLoaded;

        Debug.Log($"{LOG} Loaded");
    }

    void OnDestroy()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        // unsubscribe watcher events
        foreach (var w in subscribedWatchers)
        {
            if (w != null) w.OnGoal -= OnGoalFromWatcher;
        }
        subscribedWatchers.Clear();

        if (resetUIRoot != null) Destroy(resetUIRoot);
        foreach (var kv in goalUIs)
        {
            if (kv.Value != null && kv.Value.root != null) Destroy(kv.Value.root);
        }
        goalUIs.Clear();
    }

    void OnSceneLoaded(Scene s, LoadSceneMode m)
    {
        if (!s.name.Contains(TARGET_MAP)) return;
        StartCoroutine(Init());
    }

    IEnumerator Init()
    {
        yield return new WaitForSeconds(1f);

        ball = GameObject.Find("Football");
        respawn = GameObject.Find("BallRespawn")?.transform;

        if (!ball || !respawn)
        {
            Debug.LogError($"{LOG} Ball or Respawn missing!");
            yield break;
        }

        ballRb = ball.GetComponent<Rigidbody>();

        if (!ball.GetComponent<Collider>())
        {
            SphereCollider sc = ball.AddComponent<SphereCollider>();
            sc.radius = 0.3f;
        }

        ball.layer = 0;
        foreach (Transform t in ball.GetComponentsInChildren<Transform>())
            t.gameObject.layer = 0;

        for (int i = 0; i < 32; i++)
            Physics.IgnoreLayerCollision(0, i, false);

        ballRb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        ballRb.interpolation = RigidbodyInterpolation.Interpolate;

        ball.transform.position = respawn.position + Vector3.up * 2f;
        Physics.SyncTransforms();

        // Crear UIs world-space sobre cada GameObject de la escena que tenga "Goal" en el nombre
        CreateGoalUIsFromScene();
        UpdateAllScoreTexts();

        // Crear Reset UI (busca objeto llamado "ResetUI" y parenta la UI ahí)
        CreateResetUI();
    }

    void Update()
    {
        // tecla B para resetear el balón
        if (Input.GetKeyDown(KeyCode.B) && !resetting && ball)
        {
            StartCoroutine(ResetBall());
            // feedback visual breve en ResetUI
            if (resetUIRoot != null)
                StartCoroutine(FlashResetUI());
        }
    }

    void FixedUpdate()
    {
        if (!ball) return;
    }

    // ================= BALL RESET =================
    IEnumerator ResetBall()
    {
        resetting = true;

        // freeze and move ball
        ballRb.isKinematic = true;
        ballRb.useGravity = false;

        ball.transform.position = respawn.position + Vector3.up * 2.5f;
        ballRb.velocity = Vector3.zero;
        ballRb.angularVelocity = Vector3.zero;

        yield return null;
        Physics.SyncTransforms();

        // small delay to avoid immediate re-trigger
        yield return new WaitForSeconds(0.5f);

        // unlock all watchers so each trigger can fire again
        var watchers = FindObjectsOfType<GoalTriggerWatcher>();
        foreach (var w in watchers)
            w.Unlock();

        // restore physics
        ballRb.isKinematic = false;
        ballRb.useGravity = true;

        resetting = false;
    }

    // ================= GOAL HANDLING (one UI per scene "Goal" object) =================
    void CreateGoalUIsFromScene()
    {
        // destroy existing UIs
        foreach (var kv in goalUIs)
        {
            if (kv.Value != null && kv.Value.root != null) Destroy(kv.Value.root);
        }
        goalUIs.Clear();

        Camera cam = Camera.main ?? (Camera)FindObjectOfType<Camera>();
        var goalTransforms = FindGoalTransformsInScene();

        foreach (var t in goalTransforms)
        {
            if (t == null) continue;

            // ensure a GoalTriggerWatcher exists on the GameObject
            var w = t.GetComponent<GoalTriggerWatcher>();
            if (w == null)
            {
                w = t.gameObject.AddComponent<GoalTriggerWatcher>();
            }

            // set team based on name if not already set
            var name = t.gameObject.name ?? string.Empty;
            if (name.IndexOf("Red", StringComparison.OrdinalIgnoreCase) >= 0)
                w.team = GoalTeam.Red;
            else if (name.IndexOf("Blue", StringComparison.OrdinalIgnoreCase) >= 0)
                w.team = GoalTeam.Blue;

            // Subscribe once
            if (!subscribedWatchers.Contains(w))
            {
                w.OnGoal += OnGoalFromWatcher;
                subscribedWatchers.Add(w);
            }

            // create UI for this watcher if not exists
            if (!goalUIs.ContainsKey(w))
            {
                GoalUI gu = CreateGoalUIForWatcher(w, cam);
                goalUIs[w] = gu;
            }
        }
    }

    IEnumerable<Transform> FindGoalTransformsInScene()
    {
        var list = new List<Transform>();
        var roots = SceneManager.GetActiveScene().GetRootGameObjects();
        foreach (var root in roots)
        {
            CollectGoalTransformsRecursive(root.transform, list);
        }
        return list;
    }

    void CollectGoalTransformsRecursive(Transform current, List<Transform> list)
    {
        if (current == null) return;

        var name = current.gameObject.name ?? string.Empty;
        if (name.IndexOf("Goal", StringComparison.OrdinalIgnoreCase) >= 0)
            list.Add(current);

        for (int i = 0; i < current.childCount; i++)
            CollectGoalTransformsRecursive(current.GetChild(i), list);
    }

    GoalUI CreateGoalUIForWatcher(GoalTriggerWatcher watcher, Camera cam)
    {
        string name = $"GoalUI_{watcher.gameObject.name}";
        GameObject root = new GameObject(name);
        // place initially above the target watcher
        root.transform.position = (watcher != null ? watcher.transform.position : Vector3.zero) + Vector3.up * uiHeightOffset;
        root.transform.localScale = Vector3.one * uiLocalScale;

        Canvas canvas = root.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        RectTransform canvasRect = canvas.GetComponent<RectTransform>();
        canvasRect.sizeDelta = uiSize;

        root.AddComponent<CanvasScaler>();
        root.AddComponent<GraphicRaycaster>();

        // Background image (opaque black by default)
        GameObject bg = new GameObject("BG");
        bg.transform.SetParent(root.transform, false);
        RectTransform bgRect = bg.AddComponent<RectTransform>();
        bgRect.anchorMin = Vector2.zero;
        bgRect.anchorMax = Vector2.one;
        bgRect.offsetMin = Vector2.zero;
        bgRect.offsetMax = Vector2.zero;
        Image bgImage = bg.AddComponent<Image>();
        Color cfg = Color.black;
        cfg.a = backgroundAlpha;
        bgImage.color = cfg;

        // Score text (now includes label "Red: X" or "Blue: X")
        GameObject textObj = new GameObject("ScoreText");
        textObj.transform.SetParent(root.transform, false);
        RectTransform tRect = textObj.AddComponent<RectTransform>();
        tRect.anchorMin = new Vector2(0f, 0f);
        tRect.anchorMax = new Vector2(1f, 1f);
        tRect.offsetMin = new Vector2(10f, 10f);
        tRect.offsetMax = new Vector2(-10f, -10f);
        TextMeshProUGUI tmp = textObj.AddComponent<TextMeshProUGUI>();
        tmp.alignment = TextAlignmentOptions.Center;
        tmp.fontSize = 16;
        tmp.color = Color.white;
        if (uiFont != null) tmp.font = uiFont;
        // label + score
        tmp.text = (watcher.team == GoalTeam.Red)
            ? $"Red: {redScore}"
            : $"Blue: {blueScore}";

        GoalUI gu = new GoalUI
        {
            root = root,
            canvas = canvas,
            background = bgImage,
            scoreText = tmp,
            watcher = watcher
        };

        // initial orientation to face camera (with 180° yaw flip)
        if (cam != null) FaceTowardsCamera(gu, cam);

        return gu;
    }

    // Create or attach a Reset UI to a scene object named "ResetUI"
    void CreateResetUI()
    {
        // search for ResetUI by exact name first, then by name contains
        var found = GameObject.Find("ResetUI");
        if (found == null)
            found = FindObjectsOfType<Transform>().FirstOrDefault(t => t.name.IndexOf("ResetUI", StringComparison.OrdinalIgnoreCase) >= 0)?.gameObject;

        Camera cam = Camera.main ?? (Camera)FindObjectOfType<Camera>();

        if (found == null)
        {
            Debug.LogWarning($"{LOG} No GameObject named 'ResetUI' found in scene. Creating temporary anchor in front of camera.");
            if (cam != null)
            {
                var tmpAnchor = new GameObject("ResetUI");
                tmpAnchor.transform.position = cam.transform.position + cam.transform.forward * 2f + Vector3.down * 0.5f;
                tmpAnchor.transform.rotation = Quaternion.identity;
                found = tmpAnchor;
            }
            else
            {
                var tmpAnchor = new GameObject("ResetUI");
                tmpAnchor.transform.position = Vector3.up * 1.5f;
                found = tmpAnchor;
            }
        }

        resetUIAnchor = found.transform;

        // create world-space UI and parent to anchor
        resetUIRoot = new GameObject("ResetUI_Label");
        resetUIRoot.transform.SetParent(resetUIAnchor, false);
        resetUIRoot.transform.localPosition = Vector3.up * uiHeightOffset;
        resetUIRoot.transform.localScale = Vector3.one * uiLocalScale;

        resetUICanvas = resetUIRoot.AddComponent<Canvas>();
        resetUICanvas.renderMode = RenderMode.WorldSpace;
        RectTransform canvasRect = resetUICanvas.GetComponent<RectTransform>();
        canvasRect.sizeDelta = uiSize;

        resetUIRoot.AddComponent<CanvasScaler>();
        resetUIRoot.AddComponent<GraphicRaycaster>();

        // background
        GameObject bg = new GameObject("BG");
        bg.transform.SetParent(resetUIRoot.transform, false);
        RectTransform bgRect = bg.AddComponent<RectTransform>();
        bgRect.anchorMin = Vector2.zero;
        bgRect.anchorMax = Vector2.one;
        bgRect.offsetMin = Vector2.zero;
        bgRect.offsetMax = Vector2.zero;
        resetUIBackground = bg.AddComponent<Image>();
        var c = resetUIBgColor;
        c.a = backgroundAlpha;
        resetUIBackground.color = c;

        // text
        GameObject textObj = new GameObject("ResetText");
        textObj.transform.SetParent(resetUIRoot.transform, false);
        RectTransform tRect = textObj.AddComponent<RectTransform>();
        tRect.anchorMin = new Vector2(0f, 0f);
        tRect.anchorMax = new Vector2(1f, 1f);
        tRect.offsetMin = new Vector2(10f, 10f);
        tRect.offsetMax = new Vector2(-10f, -10f);
        resetUIText = textObj.AddComponent<TextMeshProUGUI>();
        resetUIText.alignment = TextAlignmentOptions.Center;
        resetUIText.fontSize = resetUIFontSize;
        resetUIText.color = Color.white;
        if (uiFont != null) resetUIText.font = uiFont;
        resetUIText.text = resetUILabel;

        // orient initially to face camera (with 180° yaw flip)
        if (cam != null)
        {
            Vector3 dir = resetUIRoot.transform.position - cam.transform.position;
            if (dir.sqrMagnitude > 0.001f)
                resetUIRoot.transform.rotation = Quaternion.LookRotation(dir.normalized, Vector3.up) * Quaternion.Euler(0f, 180f, 0f);
        }
    }

    IEnumerator FlashResetUI()
    {
        if (resetUIBackground == null) yield break;

        Color original = resetUIBackground.color;
        Color flash = Color.white;
        flash.a = backgroundAlpha;

        float half = 0.25f;
        float t = 0f;
        while (t < half)
        {
            t += Time.unscaledDeltaTime;
            float p = Mathf.Clamp01(t / half);
            resetUIBackground.color = Color.Lerp(original, flash, p);
            yield return null;
        }

        t = 0f;
        while (t < half)
        {
            t += Time.unscaledDeltaTime;
            float p = Mathf.Clamp01(t / half);
            resetUIBackground.color = Color.Lerp(flash, original, p);
            yield return null;
        }

        resetUIBackground.color = original;
    }

    // make the Goal UI face the camera and rotate 180° on yaw to avoid mirrored text
    void FaceTowardsCamera(GoalUI gu, Camera cam)
    {
        if (gu == null || gu.root == null || cam == null) return;
        Vector3 pos = gu.root.transform.position;
        Vector3 dirToCam = cam.transform.position - pos;
        if (dirToCam.sqrMagnitude <= 0.001f) return;
        // face camera then flip 180° on Y
        gu.root.transform.rotation = Quaternion.LookRotation(dirToCam.normalized, Vector3.up) * Quaternion.Euler(0f, 180f, 0f);
    }

    void LateUpdate()
    {
        // keep each UI above its watcher and facing camera
        Camera cam = Camera.main ?? (Camera)FindObjectOfType<Camera>();
        foreach (var kv in goalUIs)
        {
            GoalUI gu = kv.Value;
            if (gu == null || gu.root == null || gu.watcher == null) continue;

            gu.root.transform.position = gu.watcher.transform.position + Vector3.up * uiHeightOffset;

            if (cam != null)
            {
                FaceTowardsCamera(gu, cam);
            }
        }

        // also keep reset UI oriented to camera if present (with 180° yaw flip)
        if (resetUIRoot != null)
        {
            if (cam != null)
            {
                Vector3 dir = resetUIRoot.transform.position - cam.transform.position;
                if (dir.sqrMagnitude > 0.001f)
                    resetUIRoot.transform.rotation = Quaternion.LookRotation(dir.normalized, Vector3.up) * Quaternion.Euler(0f, 180f, 0f);
            }
        }
    }

    void UpdateAllScoreTexts()
    {
        foreach (var kv in goalUIs)
        {
            var gu = kv.Value;
            if (gu == null || gu.scoreText == null || gu.watcher == null) continue;
            gu.scoreText.text = (gu.watcher.team == GoalTeam.Red)
                ? $"Red: {redScore}"
                : $"Blue: {blueScore}";
        }
    }

    // Called by GoalTriggerWatcher when its trigger fires
    void OnGoalFromWatcher(GoalTeam team, GoalTriggerWatcher watcher)
    {
        // increment team score once per trigger (watcher locks itself)
        if (team == GoalTeam.Red) redScore++;
        else blueScore++;

        Debug.Log($"[BRC-Football] Goal scored! Team={team} Trigger={watcher.gameObject.name} Red={redScore} Blue={blueScore}");

        // update all UIs for the team
        foreach (var kv in goalUIs)
        {
            var gu = kv.Value;
            if (gu == null || gu.scoreText == null || gu.watcher == null) continue;
            if (gu.watcher.team == team)
                gu.scoreText.text = (team == GoalTeam.Red)
                    ? $"Red: {redScore}"
                    : $"Blue: {blueScore}";
        }

        // flash the UI associated with the watcher that detected the goal
        GoalUI triggeredUI;
        if (goalUIs.TryGetValue(watcher, out triggeredUI))
            StartCoroutine(GoalFlash(triggeredUI, team));

        // reset ball and allow subsequent goals after unlock in ResetBall
        StartCoroutine(ResetBall());
    }

    IEnumerator GoalFlash(GoalUI gu, GoalTeam team)
    {
        if (gu == null || gu.background == null || gu.scoreText == null) yield break;

        Color teamColor = (team == GoalTeam.Red) ? redColor : blueColor;
        Color originalBg = gu.background.color;
        Color targetBg = teamColor;
        targetBg.a = backgroundAlpha;

        Vector3 originalScale = gu.scoreText.rectTransform.localScale;

        float half = flashDuration / 2f;
        float t = 0f;

        // animate up (scale and bg color)
        while (t < half)
        {
            t += Time.unscaledDeltaTime;
            float p = Mathf.Clamp01(t / half);
            float s = Mathf.Lerp(1f, 1.8f, Mathf.SmoothStep(0f, 1f, p));
            gu.scoreText.rectTransform.localScale = originalScale * s;
            gu.background.color = Color.Lerp(originalBg, targetBg, p);
            yield return null;
        }

        // animate down
        t = 0f;
        while (t < half)
        {
            t += Time.unscaledDeltaTime;
            float p = Mathf.Clamp01(t / half);
            float s = Mathf.Lerp(1.8f, 1f, Mathf.SmoothStep(0f, 1f, p));
            gu.scoreText.rectTransform.localScale = originalScale * s;
            gu.background.color = Color.Lerp(targetBg, originalBg, p);
            yield return null;
        }

        // restore final values
        gu.scoreText.rectTransform.localScale = originalScale;
        gu.background.color = originalBg;
    }
}