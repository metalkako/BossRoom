using TMPro;
using Unity.BossRoom.Utils.Editor;
using UnityEngine;
using UnityEngine.InputSystem.OnScreen;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Unity.BossRoom.Gameplay.UI
{
    /// <summary>
    /// Builds the mobile HUD at runtime: safe area, virtual joystick, larger action buttons,
    /// and phone-oriented help text.
    /// </summary>
    public class MobileHudBootstrap : MonoBehaviour
    {
        const string k_SafeAreaName = "SafeAreaRoot";
        const string k_JoystickName = "MobileJoystick";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Initialize()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            ApplyToLoadedScenes();
        }

        static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            ApplyToLoadedScenes();
        }

        static void ApplyToLoadedScenes()
        {
            HideDebugOverlays();

            var canvases = FindObjectsByType<Canvas>(FindObjectsInactive.Include);
            foreach (var canvas in canvases)
            {
                if (canvas == null || !canvas.isRootCanvas || canvas.renderMode == RenderMode.WorldSpace)
                {
                    continue;
                }

                EnsureSafeArea(canvas);
                EnlargeMenuButtons(canvas);
            }

            var hud = GameObject.FindGameObjectWithTag("GameCanvas");
            if (hud != null)
            {
                EnsureJoystick(hud.transform);
                EnlargeActionBar();
                UpdateHowToPlay(hud.transform);
                HideKeyboardHints();
            }
        }

        static void EnsureSafeArea(Canvas canvas)
        {
            var canvasTransform = canvas.transform;
            if (canvasTransform.Find(k_SafeAreaName) != null)
            {
                return;
            }

            var safeAreaObject = new GameObject(k_SafeAreaName, typeof(RectTransform), typeof(SafeArea));
            var safeAreaTransform = safeAreaObject.GetComponent<RectTransform>();
            safeAreaTransform.SetParent(canvasTransform, false);
            safeAreaTransform.anchorMin = Vector2.zero;
            safeAreaTransform.anchorMax = Vector2.one;
            safeAreaTransform.offsetMin = Vector2.zero;
            safeAreaTransform.offsetMax = Vector2.zero;
            safeAreaTransform.SetAsFirstSibling();

            var safeArea = safeAreaObject.GetComponent<SafeArea>();
            safeArea.ReferenceOrientation = ScreenOrientation.LandscapeLeft;
            safeArea.Edges = SafeArea.SafeAreaMode.Top | SafeArea.SafeAreaMode.Bottom |
                             SafeArea.SafeAreaMode.Left | SafeArea.SafeAreaMode.Right;
            safeArea.Alignment = SafeArea.AlignmentMode.CenterHorizontally;

            for (int i = canvasTransform.childCount - 1; i >= 0; i--)
            {
                var child = canvasTransform.GetChild(i);
                if (child == safeAreaTransform)
                {
                    continue;
                }

                child.SetParent(safeAreaTransform, true);
            }
        }

        static void EnsureJoystick(Transform hudRoot)
        {
            var parent = hudRoot.Find(k_SafeAreaName) ?? hudRoot;
            if (parent.Find(k_JoystickName) != null)
            {
                return;
            }

            var joystickRoot = CreateUiObject(k_JoystickName, parent);
            var rootRect = joystickRoot.GetComponent<RectTransform>();
            rootRect.anchorMin = new Vector2(0f, 0f);
            rootRect.anchorMax = new Vector2(0f, 0f);
            rootRect.pivot = new Vector2(0.5f, 0.5f);
            rootRect.anchoredPosition = new Vector2(220f, 220f);
            rootRect.sizeDelta = new Vector2(280f, 280f);

            var background = CreateUiObject("Background", joystickRoot.transform);
            var backgroundRect = background.GetComponent<RectTransform>();
            Stretch(backgroundRect);
            var backgroundImage = background.AddComponent<Image>();
            backgroundImage.sprite = GetUiSprite();
            backgroundImage.color = new Color(1f, 1f, 1f, 0.18f);
            backgroundImage.raycastTarget = false;

            var handle = CreateUiObject("Handle", joystickRoot.transform);
            var handleRect = handle.GetComponent<RectTransform>();
            handleRect.anchorMin = new Vector2(0.5f, 0.5f);
            handleRect.anchorMax = new Vector2(0.5f, 0.5f);
            handleRect.pivot = new Vector2(0.5f, 0.5f);
            handleRect.sizeDelta = new Vector2(120f, 120f);
            handleRect.anchoredPosition = Vector2.zero;
            var handleImage = handle.AddComponent<Image>();
            handleImage.sprite = GetUiSprite();
            handleImage.color = new Color(1f, 1f, 1f, 0.45f);
            handleImage.raycastTarget = true;

            var stick = handle.AddComponent<OnScreenStick>();
            stick.controlPath = "<Gamepad>/leftStick";
            stick.movementRange = 90f;
            stick.useIsolatedInputActions = true;
        }

        static void EnlargeActionBar()
        {
            var actionBar = GameObject.FindGameObjectWithTag("HeroActionBar");
            if (actionBar == null)
            {
                return;
            }

            var rect = actionBar.GetComponent<RectTransform>();
            if (rect == null)
            {
                return;
            }

            rect.sizeDelta = new Vector2(760f, 190f);
            rect.anchoredPosition = new Vector2(-400f, 36f);
        }

        static void EnlargeMenuButtons(Canvas canvas)
        {
            var buttons = canvas.GetComponentsInChildren<Button>(true);
            foreach (var button in buttons)
            {
                var rect = button.GetComponent<RectTransform>();
                if (rect == null)
                {
                    continue;
                }

                if (rect.rect.height > 0f && rect.rect.height < 72f)
                {
                    rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, 84f);
                }
            }
        }

        static void UpdateHowToPlay(Transform hudRoot)
        {
            SetTmpText(hudRoot, "Instr Text 1 (TMP)", "Joystick / Tap");
            SetTmpText(hudRoot, "Instr Text 2 (TMP)", "Attack button");
            SetTmpText(hudRoot, "Instr Text 3 (TMP)", "Skill buttons");
            SetTmpText(hudRoot, "Instr Text 4 (TMP)", "Drag camera");
        }

        static void HideKeyboardHints()
        {
            var labels = GameObject.Find("Action Button Labels");
            if (labels != null)
            {
                labels.SetActive(false);
            }

            var actionBar = GameObject.FindGameObjectWithTag("HeroActionBar");
            if (actionBar == null)
            {
                return;
            }

            var tmpTexts = actionBar.GetComponentsInChildren<TextMeshProUGUI>(true);
            foreach (var tmp in tmpTexts)
            {
                if (!string.IsNullOrEmpty(tmp.text) && tmp.text.Length <= 2)
                {
                    tmp.gameObject.SetActive(false);
                }
            }

            var uiTexts = actionBar.GetComponentsInChildren<UnityEngine.UI.Text>(true);
            foreach (var uiText in uiTexts)
            {
                if (!string.IsNullOrEmpty(uiText.text) && uiText.text.Length <= 2)
                {
                    uiText.gameObject.SetActive(false);
                }
            }
        }

        static void HideDebugOverlays()
        {
            if (!Application.isMobilePlatform && Application.platform != RuntimePlatform.Android)
            {
                return;
            }

            if (NetworkOverlay.Instance != null)
            {
                NetworkOverlay.Instance.gameObject.SetActive(false);
            }

            var canvases = FindObjectsByType<Canvas>(FindObjectsInactive.Include);
            foreach (var canvas in canvases)
            {
                if (canvas == null)
                {
                    continue;
                }

                var canvasName = canvas.gameObject.name;
                if (canvasName.Contains("NetworkSimulator") ||
                    canvasName.Contains("Debug Overlay") ||
                    canvasName.Contains("Cheats"))
                {
                    canvas.gameObject.SetActive(false);
                }
            }

            var debugPanels = new[]
            {
                "CheatsPopupPanel",
                "NetworkSimulatorPopupPanel",
                "Debug Overlay Canvas",
                "Debug Overlay Canvas(Clone)"
            };
            foreach (var panelName in debugPanels)
            {
                var panel = GameObject.Find(panelName);
                if (panel != null)
                {
                    panel.SetActive(false);
                }
            }
        }

        static Sprite GetUiSprite()
        {
            const int size = 64;
            var texture = new Texture2D(size, size, TextureFormat.ARGB32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            var center = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    var dx = x - center;
                    var dy = y - center;
                    var alpha = Mathf.Clamp01(center - Mathf.Sqrt((dx * dx) + (dy * dy)));
                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
                }
            }

            texture.Apply();
            return Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f);
        }

        static void SetTmpText(Transform root, string objectName, string text)
        {
            var texts = root.GetComponentsInChildren<TextMeshProUGUI>(true);
            foreach (var tmp in texts)
            {
                if (tmp.gameObject.name == objectName)
                {
                    tmp.text = text;
                }
            }
        }

        static GameObject CreateUiObject(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = 5;
            go.transform.SetParent(parent, false);
            return go;
        }

        static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
        }
    }
}
