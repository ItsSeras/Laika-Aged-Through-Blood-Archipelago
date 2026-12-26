using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Laika.Persistence;
using Laika.Quests;
using Laika.Quests.Goals;
using Laika.UI;
using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using System.Runtime.InteropServices;

// AP save-state, per-slot persistence, and connection-state helpers.
[BepInPlugin("com.seras.laikaap", "Laika AP Beta", "0.1.8")]
// v0.1.7 maintenance note: Title UI lock/refresh work is limited to the title screen; startup logs the compiled module identity and binds opt-in map diagnostics.
public partial class LaikaMod : BaseUnityPlugin
{
    // Shared logger for Harmony patches.
    internal static ManualLogSource Log;

    internal static LaikaMod Instance;

    // Queue of pending Archipelago-style received items.
    internal static Queue<PendingItem> PendingItemQueue = new Queue<PendingItem>();

    // Prevent nested queue processing when UI refreshes trigger more hooks.
    internal static bool IsProcessingQueue = false;

    // Tracks deaths during the current AP session only.
    internal static int LocalDeathsThisSession = 0;

    // Tracks deaths since the last DeathLink would send.
    internal static int DeathsSinceLastDeathLink = 0;

    // One-shot suppression counter for inbound DeathLink kills.
    // When set to 1, the next detected death will not count toward outbound DeathLink logic.
    internal static int SuppressedDeathLinksRemaining = 0;

    // Runtime AP world options loaded from slot_data cache.
    // Later this can be filled directly from a live AP Connected packet.
    internal static APWorldOptions WorldOptions = new APWorldOptions();

    internal static HashSet<string> TemporarilyRemovedForVanillaReAdd = new HashSet<string>();

    internal static HashSet<string> TemporarilyRemovedCassettesForVanillaCollectionReAdd = new HashSet<string>();

    // Development stress test toggle.
    // I turn this on when I want to force a batch of received items through the queue without needing a live AP send.
    internal static bool EnableDevelopmentStressTest = false;

    internal static bool SuppressVanillaConsumeTracking = false;

    // Canvas-based dev overlay objects.
    internal static GameObject DevOverlayCanvasObject;
    internal static RectTransform DevOverlaySafeRoot;
    internal static Text DevOverlayStatusText;
    internal static Text DevOverlayRecentLogText;

    internal static int LastDevOverlayScreenWidth = -1;
    internal static int LastDevOverlayScreenHeight = -1;

    internal static GameObject TitleAPPanelCanvasObject;
    internal static GameObject TitleAPPanelObject;
    internal static TMPro.TextMeshProUGUI TitleAPPanelText;

    internal static GameObject DevOverlayControllerObject;
    internal static DevOverlayController ActiveDevOverlayController;

    internal static bool HasAppliedLiveSlotData = false;

    internal static int ActiveSaveSlotIndex = 0;

    internal static APSaveState SessionState = new APSaveState
    {
        SaveSlotIndex = 0,
        APEnabled = false,
        Connection = new APConnectionState()
    };

    internal static BepInEx.Configuration.ConfigEntry<bool> MapVisibilityDiagnostics;

    private static BepInEx.Configuration.ConfigEntry<bool> verboseDiagnostics;
    internal static bool VerboseDiagnostics => verboseDiagnostics != null && verboseDiagnostics.Value;

    // ===== Startup =====
    private void Awake()
    {
        Instance = this;

        Log = Logger;
        MapVisibilityDiagnostics = Config.Bind("Diagnostics", "MapVisibilityLogging", false,
            "Log routine AP map visibility decisions. Enable only when investigating map issues; warnings remain enabled.");
        verboseDiagnostics = Config.Bind("Diagnostics", "VerboseLogging", false,
            "Include detailed inventory, queue, patch and network activity in LogOutput.log. Leave off for normal play.");
        LogInfo("AP BUILD: Version=" + GetLaikaAPVersionString() +
            "; ModuleId=" + typeof(LaikaMod).Module.ModuleVersionId.ToString("D") +
            "; Diagnostics=3; verbose=" + VerboseDiagnostics + "; clock=elapsed since mod startup.");
        LogInfo("Support: press Ctrl + Shift + F7 during a problem, then copy BepInEx/LogOutput.log before restarting. Include what happened and the time. Review player names and chat before sharing.");
        EnsureCoroutineRunner();

        ActiveSaveSlotIndex = 0;
        LoadSessionStateForSlot(ActiveSaveSlotIndex);

        new ArchipelagoClientManager();

        // Local cached slot_data fallback intentionally disabled.
        // Live AP slot_data should be the real source.

        enabled = true;

        LogInfo("AP TITLE PANEL: Main LaikaMod OnGUI support compiled in.");

        Log.LogInfo(
            $"Laika AP loaded. " +
            $"WeaponMode={WorldOptions.WeaponMode}, " +
            $"DevStress={EnableDevelopmentStressTest}, " +
            $"DeathLink={WorldOptions.DeathLinkEnabled}, " +
            $"DeathAmnesty={WorldOptions.DeathAmnestyEnabled}, " +
            $"DeathAmnestyCount={WorldOptions.DeathAmnestyCount}"
        );

        //EnqueueRequiredStartingItems();

        if (EnableDevelopmentStressTest)
        {
            EnqueueDevelopmentStressTestItems();
        }

        InstallHooks(new Harmony("com.seras.laikaap"), true);
    }

    // Keep save selection and F1 available. Gameplay patches have a separate
    // Harmony owner so unloading a slot cannot unpatch the menu or another mod.
    [AttributeUsage(AttributeTargets.Class)]
    private sealed class TitleHookAttribute : Attribute { }

    private static Harmony gameplayHooks;
    private static void InstallHooks(Harmony owner, bool title)
    {
        foreach (var type in typeof(LaikaMod).Assembly.GetTypes())
        {
            if (!type.IsDefined(typeof(HarmonyPatch), false) ||
                type.IsDefined(typeof(TitleHookAttribute), false) != title) continue;
            owner.CreateClassProcessor(type).Patch();
        }
        int count = 0;
        foreach (var method in owner.GetPatchedMethods()) count++;
        LogInfo($"Installed {count} {(title ? "menu" : "gameplay")} hooks.");
    }

    private static void StartGameplayHooks()
    {
        if (gameplayHooks != null || SessionState?.APEnabled != true) return;
        EnsureCoroutineRunner();
        gameplayHooks = new Harmony("com.seras.laikaap.gameplay");
        try { InstallHooks(gameplayHooks, false); }
        catch
        {
            StopGameplayHooks("gameplay patch failure");
            throw;
        }
    }

    private static void StopGameplayHooks(string reason)
    {
        SuspendAPItemDelivery(reason);
        navigationMap = null;
        if (gameplayHooks != null)
        {
            gameplayHooks.UnpatchSelf();
            gameplayHooks = null;
        }
        if (CoroutineRunner != null) CoroutineRunner.StopAllCoroutines();
        PendingItemQueue.Clear();
        IsProcessingQueue = false;
        ClearAPPresentationState(reason);
        OverlayLines.Clear();
        ShowRecentLogOverlay = false;
        ClearPendingIncomingDeathLinks(reason);
        ResetQuestRecoveryConnection();
        WaitingToRemoveHeartglazeFlowerAfterQuestUpdate = false;
        HeartglazeFlowerCleanupDone = false;
        HasAppliedLiveSlotData = false;
        WorldOptions = new APWorldOptions();
        RefreshDevOverlay();
    }

    internal static int NewSupportShortcuts(int down, ref int held)
    {
        int pressed = down & ~held;
        held = down;
        return pressed;
    }

    internal sealed class LaikaCoroutineRunner : MonoBehaviour
    {
        private bool recoveryRunnerLogged;
        private int heldShortcuts;

        // The weapon HUD can disappear during the interaction I'm trying to diagnose.
        // I read these here and use the same Windows fallback as the title screen.
        private string feedback;
        private float feedbackUntil;
        private void OnGUI()
        {
            if (gameplayHooks != null && Time.unscaledTime < feedbackUntil && !string.IsNullOrEmpty(feedback))
            {
                GUI.depth = -1000;
                float width = Mathf.Min(UnityEngine.Screen.width - 16, 460);
                GUI.Box(new Rect((UnityEngine.Screen.width - width) * 0.5f, 12, width, 32), feedback);
            }
        }

        private void Confirm(string message)
        {
            feedback = message;
            feedbackUntil = Time.unscaledTime + 4f;
            AnnounceAPInfo("[AP] " + message);
        }

        // Laika disables UnityEngine.Input. Poll the game's Input System independently
        // of the active control scheme, with a raw fallback on Windows.
        private void PollSupportShortcuts()
        {
            if (!Application.isFocused || IsAPSettingsInputFocused())
            {
                heldShortcuts = 0;
                return;
            }
            int down = 0;
            var keyboard = Keyboard.current;
            if ((keyboard?.ctrlKey.isPressed == true || WindowsKeyDown(0x11)) &&
                (keyboard?.shiftKey.isPressed == true || WindowsKeyDown(0x10)))
            {
                for (int i = 0; i < 4; ++i)
                {
                    var key = keyboard?[(Key)((int)Key.F7 + i)];
                    if (key?.isPressed == true || key?.wasPressedThisFrame == true || WindowsKeyDown(0x76 + i))
                        down |= 1 << i;
                }
            }

            int pressed = NewSupportShortcuts(down, ref heldShortcuts);
            if (pressed == 0) return;
            LogInfo($"Support shortcut detected in {UnityEngine.SceneManagement.SceneManager.GetActiveScene().name}, mask={pressed}.");
            if ((pressed & 1) != 0)
                Confirm(WriteSupportSnapshot() ? "F7 - Support snapshot saved to LogOutput.log." : "F7 - No snapshot saved. Check the log.");
            if ((pressed & 2) != 0)
                Confirm(RecoverCurrentSaveRageCheck() ? "F8 - Rage and Sorrow checked. See Recent AP Activity." :
                    "F8 - Load a matching AP save with Rage and Sorrow complete.");
            if ((pressed & 4) != 0) DumpNativeChapterAudit();
            if ((pressed & 8) != 0 && SessionState?.APEnabled == true) RecoverRenatoPurchases();
        }

        private void Update()
        {
            // The loader's plugin component may no longer tick after boot.
            // This runner is recreated for F1 and each enabled gameplay slot.
            var client = ArchipelagoClientManager.Instance;
            if (client != null && (client.IsConnecting || client.IsConnected))
                client.PollConnection();

            // Recovery must not depend on WeaponsOverlay initialization.
            if (TitleScreenSavePickerOpen || ShowAPSettingsPopup)
            {
                try { PollTitleScreenAPHotkey(); }
                catch (Exception ex) { LogWarningOccasionally("title-input", "Title shortcut unavailable. " + ex.Message); }
            }
            if (gameplayHooks == null || SessionState?.APEnabled != true)
            {
                heldShortcuts = 0;
                feedback = null;
                return;
            }
            if (!recoveryRunnerLogged)
            {
                recoveryRunnerLogged = true;
                LaikaMod.LogInfo("AP CHECK RECOVERY: persistent runner active.");
            }
            LaikaMod.PollQuestCheckRecovery();
            try { PollReceivedItems(); }
            catch (Exception ex) { LogWarningOccasionally("item-runner", "AP item delivery paused: " + ex); }
            try
            {
                PollSupportShortcuts();
            }
            catch (Exception ex) { LogWarningOccasionally("support-input", "AP shortcut unavailable: " + ex.Message); }

            // Incoming DeathLinks are queued by Archipelago's network callback.
            // Process them here so the actual vanilla death is always evaluated
            // on Unity's main thread, independently of title-screen/item-pump logic.
            LaikaMod.ProcessPendingIncomingDeathLink();

            // Cosmetic AP item/send popups are also serialized on Unity's main
            // thread and only appear when the normal in-game UI is free.
            LaikaMod.ProcessPendingPresentationPopups();
        }
    }

    internal static MonoBehaviour CoroutineRunner;

    internal static void EnsureCoroutineRunner()
    {
        if (CoroutineRunner != null)
            return;

        GameObject runnerObject = new GameObject("Laika AP Coroutine Runner");
        UnityEngine.Object.DontDestroyOnLoad(runnerObject);

        CoroutineRunner = runnerObject.AddComponent<LaikaCoroutineRunner>();

        LogInfo("AP coroutine runner created.");
    }

    // Prefer the real Unity scene name when detecting the title screen.
    // SceneLoader.CurrentSceneIsTitleScreen can briefly report false during
    // title initialization even though the active scene is already TitleScreen.
    internal static bool IsActuallyOnTitleScreen()
    {
        try
        {
            string sceneName =
                UnityEngine.SceneManagement.SceneManager
                    .GetActiveScene()
                    .name;

            // This is the strongest check because the actual Laika scene
            // is explicitly named "TitleScreen".
            if (string.Equals(
                sceneName,
                "TitleScreen",
                StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Keep Laika's own property as a secondary/fallback check.
            if (MonoSingleton<SceneLoader>.Instance != null &&
                MonoSingleton<SceneLoader>.Instance.CurrentSceneIsTitleScreen)
            {
                return true;
            }
        }
        catch (Exception ex)
        {
            LogWarning(
                "AP TITLE: failed checking title screen state:\n" + ex
            );
        }

        return false;
    }

    internal static void UpdateTitleScreenAPPanel()
    {
        //LogInfo("AP TITLE PANEL: UpdateTitleScreenAPPanel entered. SavePickerOpen=" + TitleScreenSavePickerOpen);

        if (!TitleScreenSavePickerOpen)
        {
            if (TitleAPPanelCanvasObject != null)
                TitleAPPanelCanvasObject.SetActive(false);

            return;
        }

        EnsureTitleScreenAPPanelExists();

        ApplyTitleAPSafeRootScale();

        if (TitleAPPanelCanvasObject != null && !TitleAPPanelCanvasObject.activeSelf)
            TitleAPPanelCanvasObject.SetActive(true);

        int slotIndex = Mathf.Clamp(TitleScreenHighlightedSlotIndex, 0, 2);
        APSaveState state = ShowAPSettingsPopup && SessionState?.SaveSlotIndex == slotIndex
            ? SessionState : PeekSessionStateForSlot(slotIndex);

        //LogInfo("AP TITLE PANEL: updating slot " + slotIndex);

        if (TitleAPPanelText == null)
            return;

        if (state == null)
        {
            TitleAPPanelText.text = "Archipelago\n\nNo AP state found.";
            return;
        }

        string apConnectionState = "Not Connected";

        bool highlightedSlotIsActiveConnection =
            ActiveSaveSlotIndex == slotIndex &&
            state.APEnabled &&
            ArchipelagoClientManager.Instance != null;

        if (highlightedSlotIsActiveConnection)
        {
            if (ArchipelagoClientManager.Instance.IsConnected)
                apConnectionState = "Connected";
            else if (ArchipelagoClientManager.Instance.IsConnecting)
                apConnectionState = "Attempting to connect...";
        }

        APConnectionState connection = state.Connection ?? new APConnectionState();

        bool ready =
            state.APEnabled &&
            !string.IsNullOrWhiteSpace(connection.Host) &&
            connection.Port > 0 && connection.Port <= 65535 &&
            !string.IsNullOrWhiteSpace(connection.SlotName);

        string statusText = BuildSaveSlotAPSummaryShort(slotIndex);

        string statusColor =
            !state.APEnabled ? "#9AA8B8" :
            ready ? "#59FF84" :
            "#DC143C";

        string connectionColor = "#DC143C";

        if (apConnectionState == "Connected")
            connectionColor = "#90FF90";
        else if (apConnectionState == "Attempting to connect...")
            connectionColor = "#FFD166";

        // "Archipelago Edition" is now a persistent title-screen label,
        // so only show the selected save slot here to avoid duplicating it.
        TitleAPPanelText.text =
            "<size=46><b>Save Slot " + (slotIndex + 1) + "</b></size>\n\n" +
                            "Status: <color=" + statusColor + ">" + statusText + "</color>\n" +
            "Connection: <color=" + connectionColor + ">" + apConnectionState + "</color>\n" +
        "Host: " + (string.IsNullOrWhiteSpace(connection.Host)
            ? "<empty>"
            : connection.Host) + "\n" +
        "Port: " + (connection.Port > 0
            ? connection.Port.ToString()
            : "<empty>") + "\n" +
        "Slot: " + (string.IsNullOrWhiteSpace(connection.SlotName)
            ? "<empty>"
            : connection.SlotName) + "\n" +
        "Password: " + (string.IsNullOrWhiteSpace(connection.Password)
            ? "<empty>"
            : "<configured>");
    }

    internal static void RefreshVisibleSaveSlotAPLabels()
    {
        foreach (var label in UnityEngine.Object.FindObjectsOfType<TMPro.TextMeshProUGUI>(true))
        {
            if (label == null)
                continue;

            if (label.gameObject.name != "APStatusLabel")
                continue;

            SaveSlotItem saveSlot = label.GetComponentInParent<SaveSlotItem>();
            if (saveSlot == null)
                continue;

            label.text = BuildSaveSlotAPSummaryShort(saveSlot.Idx);
            label.color = GetSaveSlotAPColor(saveSlot.Idx);
            label.gameObject.SetActive(true);
        }
    }

    internal static bool IsAPSettingsInputFocused()
    {
        if (!ShowAPSettingsPopup)
            return false;

        if (APSettingsTextInputActive)
            return true;

        if (EventSystem.current == null)
            return false;

        GameObject selected = EventSystem.current.currentSelectedGameObject;

        if (selected == null)
            return false;

        return selected.GetComponent<TMP_InputField>() != null;
    }

    internal static void EnsureTitleScreenAPPanelExists()
    {
        if (TitleAPPanelCanvasObject != null && TitleAPPanelText != null)
            return;

        LogInfo("AP TITLE PANEL: creating title canvas panel.");

        TitleAPPanelCanvasObject = new GameObject("LaikaAPTitlePanelCanvas");

        Canvas canvas = TitleAPPanelCanvasObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.overrideSorting = true;
        canvas.sortingOrder = 32767;

        CanvasScaler scaler = TitleAPPanelCanvasObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
        scaler.scaleFactor = 1f;

        TitleAPPanelCanvasObject.AddComponent<GraphicRaycaster>();

        GameObject safeRootObject = new GameObject("Laika AP Title Safe 16x9 Root");
        safeRootObject.transform.SetParent(TitleAPPanelCanvasObject.transform, false);

        TitleAPSafeRoot = safeRootObject.AddComponent<RectTransform>();
        TitleAPSafeRoot.anchorMin = new Vector2(0.5f, 0.5f);
        TitleAPSafeRoot.anchorMax = new Vector2(0.5f, 0.5f);
        TitleAPSafeRoot.pivot = new Vector2(0.5f, 0.5f);
        TitleAPSafeRoot.sizeDelta = new Vector2(2560f, 1440f);
        TitleAPSafeRoot.anchoredPosition = Vector2.zero;

        ApplyTitleAPSafeRootScale();

        TitleAPPanelObject = new GameObject("LaikaAPTitlePanel");
        TitleAPPanelObject.transform.SetParent(TitleAPSafeRoot, false);

        RectTransform panelRect = TitleAPPanelObject.AddComponent<RectTransform>();
        panelRect.anchorMin = new Vector2(1f, 0.5f);
        panelRect.anchorMax = new Vector2(1f, 0.5f);
        panelRect.pivot = new Vector2(1f, 0.5f);
        panelRect.anchoredPosition = new Vector2(-50f, 15f);
        panelRect.sizeDelta = new Vector2(470f, 290f);

        Image panelImage = TitleAPPanelObject.AddComponent<Image>();
        panelImage.color = new Color(0f, 0f, 0f, 0f);

        GameObject textObject = new GameObject("LaikaAPTitlePanelText");
        textObject.transform.SetParent(TitleAPPanelObject.transform, false);

        RectTransform textRect = textObject.AddComponent<RectTransform>();
        textRect.anchorMin = new Vector2(0f, 0f);
        textRect.anchorMax = new Vector2(1f, 1f);
        textRect.offsetMin = new Vector2(22f, 18f);
        textRect.offsetMax = new Vector2(-22f, -18f);

        TitleAPPanelText = textObject.AddComponent<TMPro.TextMeshProUGUI>();

        GameObject buttonObject = new GameObject("LaikaAPTitleSettingsButton");
        buttonObject.transform.SetParent(TitleAPSafeRoot, false);

        RectTransform buttonRect = buttonObject.AddComponent<RectTransform>();
        buttonRect.anchorMin = new Vector2(1f, 0f);
        buttonRect.anchorMax = new Vector2(1f, 0f);
        buttonRect.pivot = new Vector2(1f, 0f);
        buttonRect.anchoredPosition = new Vector2(-515f, 39f);
        buttonRect.sizeDelta = new Vector2(170f, 38f);

        Image buttonImage = buttonObject.AddComponent<Image>();
        buttonImage.color = new Color(0f, 0f, 0f, 0f);
        buttonImage.raycastTarget = true;

        TitleAPButton = buttonObject.AddComponent<Button>();
        TitleAPButton.onClick.AddListener(() =>
        {
            OpenTitleScreenAPSettingsForHighlightedSlot();
        });

        GameObject buttonTextObject = new GameObject("LaikaAPTitleSettingsButtonText");
        buttonTextObject.transform.SetParent(buttonObject.transform, false);

        RectTransform buttonTextRect = buttonTextObject.AddComponent<RectTransform>();
        buttonTextRect.anchorMin = Vector2.zero;
        buttonTextRect.anchorMax = Vector2.one;
        buttonTextRect.offsetMin = Vector2.zero;
        buttonTextRect.offsetMax = Vector2.zero;

        TitleAPButtonText = buttonTextObject.AddComponent<TMPro.TextMeshProUGUI>();
        TitleAPButtonText.text = "[F1] AP Config";
        TitleAPButtonText.fontSize = 42;
        TitleAPButtonText.enableWordWrapping = false;
        TitleAPButtonText.overflowMode = TMPro.TextOverflowModes.Overflow;
        TitleAPButtonText.alignment = TextAlignmentOptions.Center;
        TitleAPButtonText.alignment = TMPro.TextAlignmentOptions.Center;
        TitleAPButtonText.color = Color.white;

        TitleAPButtonObject = buttonObject;

        TMPro.TMP_Text[] tmpTexts = Resources.FindObjectsOfTypeAll<TMPro.TMP_Text>();

        foreach (TMPro.TMP_Text tmp in tmpTexts)
        {
            if (tmp != null &&
                tmp.text != null &&
                tmp.text.Contains("New Game") &&
                tmp.font != null)
            {
                Log.LogInfo("AP TITLE PANEL: using TMP font from New Game: " + tmp.font.name);
                TitleAPPanelText.font = tmp.font;
                if (TitleAPButtonText != null)
                    TitleAPButtonText.font = tmp.font;
                break;
            }
        }




        TitleAPPanelText.fontSize = 42;
        TitleAPPanelText.characterSpacing = 3.5f;
        TitleAPPanelText.lineSpacing = 1.0f;
        TitleAPPanelText.enableWordWrapping = false;
        TitleAPPanelText.richText = true;
        TitleAPPanelText.alignment = TextAlignmentOptions.MidlineRight;
        TitleAPPanelText.enableWordWrapping = false;
        TitleAPPanelText.overflowMode = TMPro.TextOverflowModes.Overflow;
        TitleAPPanelText.color = Color.white;
    }

    private static void ApplyTitleAPSafeRootScale()
    {
        if (TitleAPSafeRoot == null)
            return;

        float scaleX = UnityEngine.Screen.width / 2560f;
        float scaleY = UnityEngine.Screen.height / 1440f;

        float safeScale = Mathf.Min(scaleX, scaleY);

        TitleAPSafeRoot.localScale = new Vector3(safeScale, safeScale, 1f);
        TitleAPSafeRoot.anchoredPosition = Vector2.zero;
        TitleAPSafeRoot.sizeDelta = new Vector2(2560f, 1440f);

        LastTitleAPScreenWidth = UnityEngine.Screen.width;
        LastTitleAPScreenHeight = UnityEngine.Screen.height;
    }

    private static int LastTitleAPScreenWidth = -1;
    private static int LastTitleAPScreenHeight = -1;

    private static void UpdateTitleAPSafeRootForResolutionChange()
    {
        if (TitleAPSafeRoot == null)
            return;

        int width = UnityEngine.Screen.width;
        int height = UnityEngine.Screen.height;

        if (width == LastTitleAPScreenWidth &&
            height == LastTitleAPScreenHeight)
        {
            return;
        }

        LastTitleAPScreenWidth = width;
        LastTitleAPScreenHeight = height;

        ApplyTitleAPSafeRootScale();

        LogInfo($"TITLE AP SCALE: resolution changed to {width}x{height}; reapplied 16:9 safe-root scale.");
    }

    internal static void OpenTitleScreenAPSettingsForHighlightedSlot()
    {
        // The boot scene can destroy the original runner. The title view is
        // disabled while F1 is open, so keep Escape and deferred login alive.
        EnsureCoroutineRunner();
        int slotIndex = Mathf.Clamp(TitleScreenHighlightedSlotIndex, 0, 2);
        var client = ArchipelagoClientManager.Instance;
        if (slotIndex != ActiveSaveSlotIndex && client != null && (client.IsConnected || client.IsConnecting))
            client.Disconnect("Switching save slot settings");

        ActiveSaveSlotIndex = slotIndex;
        LoadSessionStateForSlot(slotIndex);

        ShowAPSettingsPopup = true;
        APSettingsTextInputActive = false;

        SetTitleScreenInputLocked(true);
        SetTitleScreenNavigationBlocked(true);
        SetTitleScreenSelectablesLocked(true);
        SetTitleScreenUINavigationLocked(true);

        if (APSettingsPanelObject != null)
        {
            UnityEngine.Object.Destroy(APSettingsPanelObject);
            APSettingsPanelObject = null;
        }

        EnsureAPSettingsPanelExists();
        APSettingsPanelObject.SetActive(true);
        UpdateTitleScreenAPPanel();
        RefreshVisibleSaveSlotAPLabels();

        LogInfo("AP TITLE: AP settings panel opened for slot " + slotIndex);
    }

    private static void CloseAPSettingsPanel()
    {
        ShowAPSettingsPopup = false;
        APSettingsTextInputActive = false;
        SetTitleScreenInputLocked(false);
        SetTitleScreenNavigationBlocked(false);
        SetTitleScreenSelectablesLocked(false);
        SetTitleScreenUINavigationLocked(false);

        if (APSettingsPanelObject != null)
            APSettingsPanelObject.SetActive(false);

        LogInfo("AP TITLE: AP settings window closed.");
    }

    internal static void EnsureAPSettingsPanelExists()
    {
        if (APSettingsPanelObject != null)
            return;

        if (TitleAPPanelCanvasObject == null)
            EnsureTitleScreenAPPanelExists();

        if (SessionState == null)
            LoadSessionStateForSlot(ActiveSaveSlotIndex);

        if (SessionState.Connection == null)
            SessionState.Connection = new APConnectionState();

        if (SessionState.Options == null)
            SessionState.Options = new APWorldOptions();

        APSettingsPanelObject = new GameObject("LaikaAPSettingsPanel");
        APSettingsPanelObject.transform.SetParent(TitleAPSafeRoot, false);

        RectTransform panelRect = APSettingsPanelObject.AddComponent<RectTransform>();
        panelRect.anchorMin = new Vector2(0f, 1f);
        panelRect.anchorMax = new Vector2(0f, 1f);
        panelRect.pivot = new Vector2(0f, 1f);
        panelRect.anchoredPosition = new Vector2(60f, -60f);
        panelRect.sizeDelta = new Vector2(640f, SessionState.Options.DeathAmnestyEnabled ? 990f : 896f);

        Image panelImage = APSettingsPanelObject.AddComponent<Image>();
        APSettingsPanelObject.AddComponent<CanvasGroup>();
        panelImage.color = new Color(0.12f, 0.085f, 0.08f, 1f);

        GameObject titleObject = new GameObject("LaikaAPSettingsPanelTitle");
        titleObject.transform.SetParent(APSettingsPanelObject.transform, false);

        RectTransform titleRect = titleObject.AddComponent<RectTransform>();
        titleRect.anchorMin = new Vector2(0f, 1f);
        titleRect.anchorMax = new Vector2(1f, 1f);
        titleRect.pivot = new Vector2(0.5f, 1f);
        titleRect.anchoredPosition = new Vector2(0f, -18f);
        titleRect.sizeDelta = new Vector2(-40f, 72f);

        TMP_Text titleText = titleObject.AddComponent<TextMeshProUGUI>();
        titleText.text = "Archipelago Settings\n<size=22>Editing Save Slot " + (ActiveSaveSlotIndex + 1) + "</size>";
        titleText.fontSize = 34f;
        titleText.alignment = TextAlignmentOptions.Center;
        titleText.color = Color.white;
        titleText.enableWordWrapping = false;
        titleText.overflowMode = TextOverflowModes.Overflow;
        titleText.font = TitleAPPanelText != null ? TitleAPPanelText.font : titleText.font;

        GameObject closeObject = new GameObject("LaikaAPSettingsCloseButton");
        closeObject.transform.SetParent(APSettingsPanelObject.transform, false);

        RectTransform closeRect = closeObject.AddComponent<RectTransform>();
        closeRect.anchorMin = new Vector2(1f, 1f);
        closeRect.anchorMax = new Vector2(1f, 1f);
        closeRect.pivot = new Vector2(1f, 1f);
        closeRect.anchoredPosition = new Vector2(-16f, -12f);
        closeRect.sizeDelta = new Vector2(60f, 44f);

        Image closeImage = closeObject.AddComponent<Image>();
        closeImage.color = new Color(0f, 0f, 0f, 0.01f);

        Button closeButton = closeObject.AddComponent<Button>();
        closeButton.onClick.AddListener(CloseAPSettingsPanel);

        GameObject closeTextObject = new GameObject("LaikaAPSettingsCloseText");
        closeTextObject.transform.SetParent(closeObject.transform, false);

        RectTransform closeTextRect = closeTextObject.AddComponent<RectTransform>();
        closeTextRect.anchorMin = Vector2.zero;
        closeTextRect.anchorMax = Vector2.one;
        closeTextRect.offsetMin = Vector2.zero;
        closeTextRect.offsetMax = Vector2.zero;

        TMP_Text closeText = closeTextObject.AddComponent<TextMeshProUGUI>();
        closeText.text = "X";
        closeText.fontSize = 30f;
        closeText.alignment = TextAlignmentOptions.Center;
        closeText.color = Color.white;
        //closeText.font = TitleAPPanelText != null ? TitleAPPanelText.font : closeText.font;

        APSettingsPanelObject.SetActive(false);

        GameObject contentObject = new GameObject("LaikaAPSettingsContent");
        contentObject.transform.SetParent(APSettingsPanelObject.transform, false);

        RectTransform contentRect = contentObject.AddComponent<RectTransform>();
        contentRect.anchorMin = new Vector2(0f, 1f);
        contentRect.anchorMax = new Vector2(1f, 1f);
        contentRect.pivot = new Vector2(0.5f, 1f);
        contentRect.anchoredPosition = new Vector2(0f, -95f);
        contentRect.sizeDelta = new Vector2(-50f, panelRect.sizeDelta.y - 110f);

        VerticalLayoutGroup layout = contentObject.AddComponent<VerticalLayoutGroup>();
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.spacing = 10f;
        layout.padding = new RectOffset(20, 20, 10, 10);
        layout.childControlWidth = true;
        layout.childControlHeight = false;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        AddAPToggleButton(contentObject.transform, "Enable Archipelago",
            () => SessionState.APEnabled,
            value =>
            {
                SetSlotEnabled(value);
                SetConnectionFeedback();
                UpdateTitleScreenAPPanel();
                RefreshVisibleSaveSlotAPLabels();
                RefreshDevOverlay();
            });

        AddAPInput(contentObject.transform, "Host", SessionState.Connection.Host, value =>
        {
            SessionState.Connection.Host = value.Trim();
            SaveSessionStateForSlot(ActiveSaveSlotIndex);
            UpdateTitleScreenAPPanel();
            RefreshVisibleSaveSlotAPLabels();
        });

        AddAPInput(contentObject.transform, "Port", SessionState.Connection.Port > 0 ? SessionState.Connection.Port.ToString() : "", value =>
        {
            SessionState.Connection.Port = int.TryParse(value.Trim(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int port) ? port : 0;
            SaveSessionStateForSlot(ActiveSaveSlotIndex);
            UpdateTitleScreenAPPanel();
            RefreshVisibleSaveSlotAPLabels();
        });

        AddAPInput(contentObject.transform, "Slot Name", SessionState.Connection.SlotName, value =>
        {
            SessionState.Connection.SlotName = value.Trim();
            SaveSessionStateForSlot(ActiveSaveSlotIndex);
            UpdateTitleScreenAPPanel();
            RefreshVisibleSaveSlotAPLabels();
        });

        AddAPInput(contentObject.transform, "Password", SessionState.Connection.Password, value =>
        {
            SessionState.Connection.Password = value;
            SaveSessionStateForSlot(ActiveSaveSlotIndex);
            UpdateTitleScreenAPPanel();
            RefreshVisibleSaveSlotAPLabels();
        });

        AddTravelSetting(contentObject.transform);
        AddAPToggleButton(contentObject.transform, "DeathLink",
            () => SessionState.Options.DeathLinkEnabled,
            value =>
            {
                SessionState.Options.DeathLinkEnabled = value;
                SessionState.Options.DeathLinkLocalOverrideEnabled = true;

                WorldOptions.DeathLinkEnabled = value;

                SaveSessionStateForSlot(ActiveSaveSlotIndex);

                if (ArchipelagoClientManager.Instance != null)
                    ArchipelagoClientManager.Instance.RefreshConnectionTags();

                AnnounceAPDeathLink(
                    value
                        ? "[AP] DeathLink enabled. Your deaths can affect other players."
                        : "[AP] DeathLink disabled."
                );

                UpdateTitleScreenAPPanel();
                RefreshVisibleSaveSlotAPLabels();
                RefreshDevOverlay();
            });

        AddAPToggleButton(contentObject.transform, "Death Amnesty", () => SessionState.Options.DeathAmnestyEnabled, value =>
        {
            SessionState.Options.DeathAmnestyEnabled = value;
            SessionState.Options.DeathAmnestyLocalOverrideEnabled = true;

            WorldOptions.DeathAmnestyEnabled = value;

            SaveSessionStateForSlot(ActiveSaveSlotIndex);

            AnnounceAPDeathLink(
                value
                    ? "[AP] Death Amnesty enabled."
                    : "[AP] Death Amnesty disabled. Every death will be sent immediately."
            );

            if (APSettingsPanelObject != null)
            {
                UnityEngine.Object.Destroy(APSettingsPanelObject);
                APSettingsPanelObject = null;
            }

            EnsureAPSettingsPanelExists();
            APSettingsPanelObject.SetActive(true);

            UpdateTitleScreenAPPanel();
            RefreshVisibleSaveSlotAPLabels();
            RefreshDevOverlay();
        });

        if (SessionState.Options.DeathAmnestyEnabled)
        {
            AddAPInput(contentObject.transform, "Death Amnesty Count", SessionState.Options.DeathAmnestyCount.ToString(), value =>
            {
                if (int.TryParse(value, out int parsedAmount))
                {
                    SessionState.Options.DeathAmnestyCount = Mathf.Clamp(parsedAmount, 1, 99);
                    SessionState.Options.DeathAmnestyCountLocalOverrideEnabled = true;

                    WorldOptions.DeathAmnestyCount = SessionState.Options.DeathAmnestyCount;

                    SaveSessionStateForSlot(ActiveSaveSlotIndex);

                    AnnounceAPActivity(
                        $"[AP] Death Amnesty threshold set to {SessionState.Options.DeathAmnestyCount}."
                    );

                    UpdateTitleScreenAPPanel();
                    RefreshVisibleSaveSlotAPLabels();
                }
            });
        }

        AddAPActionButton(contentObject.transform, "Connect", () =>
        {
            CommitAPSettingsOptionsToRuntime("AP settings Connect button");

            AnnounceAPActivity("[AP] Connection requested from title screen.");
            APSettingsTextInputActive = false;
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
            ConnectActiveSlotIfConfigured();
            RefreshTitleConnection();
        });

        AddAPActionButton(contentObject.transform, "Disconnect", () =>
        {
            if (ArchipelagoClientManager.Instance != null)
            {
                ArchipelagoClientManager.Instance.Disconnect("User requested disconnect from title screen");
                AnnounceAPActivity("[AP] Disconnected from title screen.");
            }

            UpdateTitleScreenAPPanel();
            RefreshVisibleSaveSlotAPLabels();
        });

        AddConnectionFeedback(contentObject.transform);
    }

    private static TextMeshProUGUI AddAPLabel(Transform parent, string text)
    {
        GameObject obj = new GameObject("APSettingsLabel");
        obj.transform.SetParent(parent, false);

        TextMeshProUGUI label = obj.AddComponent<TextMeshProUGUI>();
        label.text = text;
        label.fontSize = 26f;
        label.color = Color.white;
        label.alignment = TextAlignmentOptions.Left;
        label.enableWordWrapping = false;
        label.overflowMode = TextOverflowModes.Overflow;

        RectTransform rect = obj.GetComponent<RectTransform>();
        rect.sizeDelta = new Vector2(500f, 32f);

        return label;
    }

    private static TMP_InputField AddAPInput(Transform parent, string labelText, string value, Action<string> onChanged)
    {
        AddAPLabel(parent, labelText);

        bool connectionInput = labelText != "Death Amnesty Count";
        GameObject inputObj = new GameObject(connectionInput ? "APConnectionInput" : "APSettingsInput");
        inputObj.transform.SetParent(parent, false);

        Image image = inputObj.AddComponent<Image>();
        image.color = new Color(0f, 0f, 0f, 0.45f);

        TMP_InputField input = inputObj.AddComponent<TMP_InputField>();

        Navigation noNav = new Navigation();
        noNav.mode = Navigation.Mode.None;

        Selectable selectable = input.GetComponent<Selectable>();
        if (selectable != null)
        {
            selectable.navigation = noNav;
        }

        input.lineType = TMP_InputField.LineType.SingleLine;
        input.richText = false;
        if (labelText == "Password") input.contentType = TMP_InputField.ContentType.Password;
        if (labelText == "Death Amnesty Count")
        {
            input.characterValidation = TMP_InputField.CharacterValidation.Digit;
            input.characterLimit = 2;
        }

        RectTransform rect = inputObj.GetComponent<RectTransform>();
        rect.sizeDelta = new Vector2(500f, 42f);

        GameObject textObj = new GameObject("Text");
        textObj.transform.SetParent(inputObj.transform, false);

        TextMeshProUGUI text = textObj.AddComponent<TextMeshProUGUI>();
        text.fontSize = 24f;
        text.color = Color.white;
        text.enableWordWrapping = false;
        text.overflowMode = TextOverflowModes.Overflow;

        RectTransform textRect = textObj.GetComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(10f, 4f);
        textRect.offsetMax = new Vector2(-10f, -4f);

        input.textComponent = text;
        input.text = value ?? "";
        // Keep an invalid port visible so a paste cannot silently truncate to
        // another room's port. Validation happens when Connect is pressed.
        input.onValueChanged.AddListener(v =>
        {
            if (connectionInput && feedbackMessage != null) SetConnectionFeedback();
            onChanged(v);
        });

        input.onSelect.AddListener(_ =>
        {
            APSettingsTextInputActive = true;

            if (EventSystem.current != null)
            {
                EventSystem.current.sendNavigationEvents = false;
            }

            LogInfo("AP TITLE: input selected, title controls blocked.");
        });

        input.onDeselect.AddListener(_ =>
        {
            APSettingsTextInputActive = false;

            if (ShowAPSettingsPopup)
                SetTitleScreenNavigationBlocked(true);
            else
                SetTitleScreenNavigationBlocked(false);

            LogInfo("AP TITLE: input deselected.");
        });

        return input;
    }

    private static void AddTravelSetting(Transform parent)
    {
        var options = SessionState.Options;
        AddAPToggleButton(parent, "Teleport Anywhere", () => options.TeleportAnywhere, value =>
        {
            // Cycle YAML -> opposite -> explicit seed value -> YAML.
            if (!options.TeleportAnywhereLocalOverrideEnabled)
                options.TeleportAnywhereLocalOverrideEnabled = true;
            else if (options.TeleportAnywhere == options.TeleportAnywhereSeed)
            {
                options.TeleportAnywhereLocalOverrideEnabled = false;
                value = options.TeleportAnywhereSeed;
            }
            WorldOptions.TeleportAnywhere = options.TeleportAnywhere = value;
            SaveSessionStateForSlot(ActiveSaveSlotIndex);
        }, () => options.TeleportAnywhereLocalOverrideEnabled ? " (local)" : " (YAML)");
    }

    private static void AddAPToggleButton(Transform parent, string label, Func<bool> getValue, Action<bool> setValue, Func<string> suffix = null)
    {
        GameObject obj = new GameObject("APSettingsToggle_" + label);
        obj.transform.SetParent(parent, false);

        Image bg = obj.AddComponent<Image>();
        bg.color = new Color(0f, 0f, 0f, 0.45f);

        Button button = obj.AddComponent<Button>();

        RectTransform rect = obj.GetComponent<RectTransform>();
        rect.sizeDelta = new Vector2(500f, 42f);

        GameObject textObj = new GameObject("Text");
        textObj.transform.SetParent(obj.transform, false);

        TextMeshProUGUI text = textObj.AddComponent<TextMeshProUGUI>();
        text.fontSize = 24f;
        text.color = Color.white;
        text.alignment = TextAlignmentOptions.Center;
        text.enableWordWrapping = false;
        text.overflowMode = TextOverflowModes.Overflow;
        text.font = TitleAPPanelText != null ? TitleAPPanelText.font : text.font;

        RectTransform textRect = textObj.GetComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = Vector2.zero;
        textRect.offsetMax = Vector2.zero;

        Action refresh = () =>
        {
            text.text = label + ": " + (getValue() ? "ON" : "OFF") + suffix?.Invoke();
            text.color = getValue() ? new Color(0.55f, 0.95f, 0.81f) : new Color(0.96f, 0.86f, 0.73f);
        };

        button.onClick.AddListener(() =>
        {
            bool next = !getValue();
            setValue(next);

            if (text != null && text.gameObject != null)
                refresh();
        });

        refresh();
    }

    private static void AddAPActionButton(Transform parent, string label, Action onClick)
    {
        GameObject obj = new GameObject("APSettingsButton_" + label);
        obj.transform.SetParent(parent, false);

        Image bg = obj.AddComponent<Image>();
        bg.color = new Color(0f, 0f, 0f, 0.55f);

        Button button = obj.AddComponent<Button>();

        RectTransform rect = obj.GetComponent<RectTransform>();
        rect.sizeDelta = new Vector2(500f, 44f);

        GameObject textObj = new GameObject("Text");
        textObj.transform.SetParent(obj.transform, false);

        TextMeshProUGUI text = textObj.AddComponent<TextMeshProUGUI>();
        text.text = label;
        text.fontSize = 26f;
        text.color = Color.white;
        text.alignment = TextAlignmentOptions.Center;
        text.enableWordWrapping = false;
        text.overflowMode = TextOverflowModes.Overflow;
        text.font = TitleAPPanelText != null ? TitleAPPanelText.font : text.font;

        RectTransform textRect = textObj.GetComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = Vector2.zero;
        textRect.offsetMax = Vector2.zero;

        button.onClick.AddListener(() =>
        {
            onClick?.Invoke();
        });
    }

    internal static void SetTitleScreenNavigationBlocked(bool blocked)
    {
        // One owner for saving/restoring navigation. The previous second owner
        // could overwrite the original value and wrote to vanilla UI every frame.
        SetTitleScreenUINavigationLocked(blocked);
    }

    private static void SetSlotEnabled(bool value)
    {
        if (SessionState.APEnabled == value) return;
        SessionState.APEnabled = value;
        if (!value)
        {
            StopGameplayHooks("AP disabled for active save slot");
            var client = ArchipelagoClientManager.Instance;
            if (client != null && (client.IsConnected || client.IsConnecting))
                client.Disconnect("AP disabled for active save slot");
        }
        SaveSessionStateForSlot(ActiveSaveSlotIndex);
    }

    private static void DrawTitleScreenAPSettingsWindow(int windowId)
    {
        int slotIndex = Mathf.Clamp(ActiveSaveSlotIndex, 0, 2);

        if (SessionState == null || SessionState.SaveSlotIndex != slotIndex)
            LoadSessionStateForSlot(slotIndex);

        if (SessionState.Connection == null)
            SessionState.Connection = new APConnectionState();

        if (SessionState.Options == null)
            SessionState.Options = new APWorldOptions();

        GUILayout.Label("Save Slot " + (slotIndex + 1));
        GUILayout.Space(10);

        SetSlotEnabled(GUILayout.Toggle(SessionState.APEnabled, "Enable Archipelago"));

        GUILayout.Space(8);

        GUILayout.Label("Host");
        SessionState.Connection.Host = GUILayout.TextField(SessionState.Connection.Host ?? "");

        GUILayout.Label("Port");
        string portText = GUILayout.TextField(SessionState.Connection.Port > 0 ? SessionState.Connection.Port.ToString() : "");
        if (int.TryParse(portText, out int parsedPort))
            SessionState.Connection.Port = parsedPort;

        GUILayout.Label("Slot Name");
        SessionState.Connection.SlotName = GUILayout.TextField(SessionState.Connection.SlotName ?? "");

        GUILayout.Label("Password");
        SessionState.Connection.Password = GUILayout.PasswordField(SessionState.Connection.Password ?? "", '*');

        GUILayout.Space(12);

        bool nextDeathLink =
            GUILayout.Toggle(SessionState.Options.DeathLinkEnabled, "DeathLink");

        if (nextDeathLink != SessionState.Options.DeathLinkEnabled)
        {
            SessionState.Options.DeathLinkEnabled = nextDeathLink;
            SessionState.Options.DeathLinkLocalOverrideEnabled = true;
        }

        bool nextDeathAmnesty =
            GUILayout.Toggle(SessionState.Options.DeathAmnestyEnabled, "Death Amnesty");

        if (nextDeathAmnesty != SessionState.Options.DeathAmnestyEnabled)
        {
            SessionState.Options.DeathAmnestyEnabled = nextDeathAmnesty;
            SessionState.Options.DeathAmnestyLocalOverrideEnabled = true;
        }

        if (SessionState.Options.DeathAmnestyEnabled)
        {
            GUILayout.Label("Death Amnesty Count");
            string amnestyText = GUILayout.TextField(SessionState.Options.DeathAmnestyCount.ToString());

            if (int.TryParse(amnestyText, out int parsedAmnesty))
            {
                int nextAmnestyCount = Mathf.Clamp(parsedAmnesty, 1, 99);

                if (nextAmnestyCount != SessionState.Options.DeathAmnestyCount)
                {
                    SessionState.Options.DeathAmnestyCount = nextAmnestyCount;
                    SessionState.Options.DeathAmnestyCountLocalOverrideEnabled = true;
                }
            }
        }

        GUILayout.Space(16);

        GUILayout.BeginHorizontal();

        if (GUILayout.Button("Save AP Settings"))
        {
            SessionState.SaveSlotIndex = slotIndex;
            SaveSessionStateForSlot(slotIndex);
            ShowAPSettingsPopup = false;
            APSettingsTextInputActive = false;
            SetTitleScreenInputLocked(false);
            SetTitleScreenNavigationBlocked(false);
            SetTitleScreenSelectablesLocked(false);
            SetTitleScreenUINavigationLocked(false);

            LogInfo("AP TITLE: saved AP settings for slot " + slotIndex);
        }

        if (GUILayout.Button("Cancel"))
        {
            ShowAPSettingsPopup = false;
            APSettingsTextInputActive = false;
            SetTitleScreenInputLocked(false);
            SetTitleScreenNavigationBlocked(false);
            SetTitleScreenSelectablesLocked(false);
            SetTitleScreenUINavigationLocked(false);
        }

        GUILayout.EndHorizontal();

        GUI.DragWindow();
    }

    internal static void HideTitleScreenAPPanel()
    {
        HideMainMenuArchipelagoEditionText();

        if (TitleAPPanelCanvasObject != null)
        {
            TitleAPPanelCanvasObject.SetActive(false);
        }
    }

    internal static void SetTitleScreenInputLocked(bool locked)
    {
        if (locked == (LockedTitleScreenView != null))
            return;

        try
        {
            TitleScreenView view = UnityEngine.Object.FindObjectOfType<TitleScreenView>();

            if (view == null)
                return;

            if (locked)
            {
                if (LockedTitleScreenView != view)
                {
                    LockedTitleScreenView = view;
                    TitleScreenWasEnabled = view.enabled;
                }

                if (view.enabled)
                {
                    view.enabled = false;
                    LogInfo("AP TITLE: TitleScreenView disabled while AP settings input is active.");
                }
            }
            else
            {
                if (LockedTitleScreenView != null)
                {
                    LockedTitleScreenView.enabled = TitleScreenWasEnabled;
                    LogInfo("AP TITLE: TitleScreenView restored after AP settings input.");
                }

                LockedTitleScreenView = null;
            }
        }
        catch (Exception ex)
        {
            LogWarning("AP TITLE: failed to lock/unlock TitleScreenView:\n" + ex);
        }
    }

    internal static void SetTitleScreenSelectablesLocked(bool locked)
    {
        if (locked == (LockedTitleSelectables.Count != 0)) return;
        try
        {
            if (locked)
            {
                foreach (Selectable selectable in UnityEngine.Object.FindObjectsOfType<Selectable>(true))
                {
                    if (selectable == null)
                        continue;

                    if (APSettingsPanelObject != null && selectable.transform.IsChildOf(APSettingsPanelObject.transform))
                        continue;

                    if (TitleAPButtonObject != null && selectable.transform.IsChildOf(TitleAPButtonObject.transform))
                        continue;

                    if (!LockedTitleSelectables.ContainsKey(selectable))
                        LockedTitleSelectables.Add(selectable, selectable.interactable);

                    selectable.interactable = false;
                }
            }
            else
            {
                foreach (var pair in LockedTitleSelectables)
                {
                    if (pair.Key != null)
                        pair.Key.interactable = pair.Value;
                }

                LockedTitleSelectables.Clear();
            }
        }
        catch (Exception ex)
        {
            LogWarning("AP TITLE: failed to lock title selectables:\n" + ex);
        }
    }

    internal static void SetTitleScreenUINavigationLocked(bool locked)
    {
        // No state change means no UI writes or diagnostic log spam.
        if (locked == HasSavedSendNavigationEvents)
            return;

        EventSystem eventSystem = EventSystem.current;
        if (eventSystem == null)
            return;

        if (locked)
        {
            if (!HasSavedSendNavigationEvents)
            {
                SavedSendNavigationEvents = eventSystem.sendNavigationEvents;
                HasSavedSendNavigationEvents = true;
            }

            eventSystem.sendNavigationEvents = false;
            eventSystem.SetSelectedGameObject(null);

            LogInfo("AP TITLE: Unity UI navigation disabled.");
        }
        else
        {
            if (HasSavedSendNavigationEvents)
            {
                eventSystem.sendNavigationEvents = SavedSendNavigationEvents;
                HasSavedSendNavigationEvents = false;
            }

            LogInfo("AP TITLE: Unity UI navigation restored.");
        }
    }

    internal static void PollTitleScreenAPHotkey()
    {
        if ((!TitleScreenSavePickerOpen && !ShowAPSettingsPopup) ||
            !Application.isFocused || lastTitleInputFrame == Time.frameCount) return;
        lastTitleInputFrame = Time.frameCount;
        if (ShowAPSettingsPopup)
        {
            var escape = Keyboard.current?.escapeKey;
            if (escape?.isPressed == true || escape?.wasPressedThisFrame == true || GetF1PressedRaw())
                CloseAPSettingsPanel();
            return;
        }

        if (GetF1PressedRaw())
        {
            LogInfo("AP TITLE: F1 opened AP settings panel.");
            OpenTitleScreenAPSettingsForHighlightedSlot();
        }
    }

    internal static bool ShouldBlockVanillaTitleInput()
    {
        return (ShowAPSettingsPopup || APSettingsTextInputActive || IsAPSettingsInputFocused()) &&
            IsActuallyOnTitleScreen();
    }

    internal static bool ShouldShowAPActivityOverlay()
    {
        return SessionState != null && SessionState.APEnabled;
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private static bool WindowsKeyDown(int key)
    {
        return Application.platform == RuntimePlatform.WindowsPlayer && (GetAsyncKeyState(key) & 0x8000) != 0;
    }

    private const int VK_F1 = 0x70;
    private static int lastTitleInputFrame = -1;
    private static bool LastF1Down = false;

    private static RectTransform TitleAPSafeRoot;

    private static bool GetF1PressedRaw()
    {
        var key = Keyboard.current?.f1Key;
        bool isDown = key?.isPressed == true || key?.wasPressedThisFrame == true || WindowsKeyDown(VK_F1);
        bool pressed = isDown && !LastF1Down;

        LastF1Down = isDown;
        return pressed;
    }

    // Hide both persistent title indicators when entering gameplay.
    // The objects remain owned by the TitleScreen scene and are cleaned up
    // naturally when that scene unloads.
    internal static void HideMainMenuArchipelagoEditionText()
    {
        if (MainMenuArchipelagoEditionCanvasObject != null)
            MainMenuArchipelagoEditionCanvasObject.SetActive(false);

        if (MainMenuArchipelagoEditionLabelObject != null)
            MainMenuArchipelagoEditionLabelObject.SetActive(false);
    }

    // Read the displayed AP version directly from the BepInPlugin attribute
    // so the title screen always matches the actual installed plugin version.
    internal static string GetLaikaAPVersionString()
    {
        try
        {
            BepInPlugin pluginAttribute =
                Attribute.GetCustomAttribute(
                    typeof(LaikaMod),
                    typeof(BepInPlugin)
                ) as BepInPlugin;

            if (pluginAttribute != null &&
                pluginAttribute.Version != null)
            {
                return pluginAttribute.Version.ToString();
            }
        }
        catch (Exception ex)
        {
            LogWarning(
                "AP TITLE: failed reading BepInPlugin version:\n" + ex
            );
        }

        return "unknown";
    }

    // Reuse Laika's existing title-screen TMP font so our custom labels
    // visually match the vanilla menu instead of introducing another font.
    internal static TMP_FontAsset FindTitleMainMenuFont()
    {
        try
        {
            foreach (TitleScreenMenuOption option
                in Resources.FindObjectsOfTypeAll<TitleScreenMenuOption>())
            {
                if (option == null || option.gameObject == null)
                    continue;

                TextMeshProUGUI label =
                    option.GetComponentInChildren<TextMeshProUGUI>(true);

                if (label != null && label.font != null)
                    return label.font;
            }
        }
        catch (Exception ex)
        {
            LogWarning(
                "AP TITLE: failed finding title menu font:\n" + ex
            );
        }

        return null;
    }

    // Creates the persistent title-screen Archipelago labels once per
    // TitleScreen instance. Both objects are parented to Laika's own title
    // canvas so they follow the game's normal fades and scene lifecycle.
    
    internal static void EnsureMainMenuArchipelagoIndicatorExists()
    {
        if (MainMenuArchipelagoEditionCanvasObject != null &&
            MainMenuArchipelagoEditionText != null &&
            MainMenuArchipelagoEditionLabelObject != null &&
            MainMenuArchipelagoEditionLabelText != null)
        {
            return;
        }

        // Use Laika's existing title canvas rather than a separate overlay canvas.
        // A standalone ScreenSpaceOverlay caused flickering during title startup
        // and made the indicators harder to keep synchronized with the menu.

        try
        {
            TitleScreenView titleView =
                UnityEngine.Object.FindObjectOfType<TitleScreenView>();

            if (titleView == null)
            {
                LogWarning(
                    "AP TITLE: cannot create title indicators because " +
                    "TitleScreenView was not found."
                );
                return;
            }

            Canvas titleCanvas =
                titleView.GetComponentInParent<Canvas>();

            if (titleCanvas == null)
            {
                LogWarning(
                    "AP TITLE: cannot create title indicators because " +
                    "the TitleScreenView canvas was not found."
                );
                return;
            }

            TMP_FontAsset font = FindTitleMainMenuFont();

            // Small AP version beside Laika's vanilla version number.
            // Keep this subtle so it functions primarily as an install/version check.

            if (MainMenuArchipelagoEditionCanvasObject == null ||
                MainMenuArchipelagoEditionText == null)
            {
                MainMenuArchipelagoEditionCanvasObject =
                    new GameObject("LaikaAPVersionText");

                MainMenuArchipelagoEditionCanvasObject.transform.SetParent(
                    titleCanvas.transform,
                    false
                );

                MainMenuArchipelagoEditionCanvasObject.transform.SetAsLastSibling();

                RectTransform versionRect =
                    MainMenuArchipelagoEditionCanvasObject
                        .AddComponent<RectTransform>();

                versionRect.anchorMin = new Vector2(0f, 0f);
                versionRect.anchorMax = new Vector2(0f, 0f);
                versionRect.pivot = new Vector2(0f, 0f);

                // Positioned beside the vanilla version text in the bottom-left.
                // Values are intentionally tuned to visually match Laika's existing label.
                versionRect.anchoredPosition = new Vector2(50f, 11f);
                versionRect.sizeDelta = new Vector2(260f, 28f);

                MainMenuArchipelagoEditionText =
                    MainMenuArchipelagoEditionCanvasObject
                        .AddComponent<TextMeshProUGUI>();

                if (font != null)
                    MainMenuArchipelagoEditionText.font = font;

                // Slightly smaller than normal menu text to match the vanilla version label.
                MainMenuArchipelagoEditionText.fontSize = 17f;
                MainMenuArchipelagoEditionText.characterSpacing = 1f;
                MainMenuArchipelagoEditionText.fontStyle = FontStyles.Normal;
                MainMenuArchipelagoEditionText.alignment =
                    TextAlignmentOptions.BottomLeft;

                MainMenuArchipelagoEditionText.color = Color.white;
                MainMenuArchipelagoEditionText.enableWordWrapping = false;
                MainMenuArchipelagoEditionText.overflowMode =
                    TextOverflowModes.Overflow;
                MainMenuArchipelagoEditionText.richText = true;

                MainMenuArchipelagoEditionText.text =
                    "AP v" + GetLaikaAPVersionString();
            }

            // Persistent "Archipelago Edition" label below the LAIKA logo.
            // This replaces the old save-picker-only heading so players can
            // immediately tell that the Archipelago mod loaded successfully.

            if (MainMenuArchipelagoEditionLabelObject == null ||
                MainMenuArchipelagoEditionLabelText == null)
            {
                MainMenuArchipelagoEditionLabelObject =
                    new GameObject("LaikaAPEditionLabel");

                MainMenuArchipelagoEditionLabelObject.transform.SetParent(
                    titleCanvas.transform,
                    false
                );

                MainMenuArchipelagoEditionLabelObject.transform.SetAsLastSibling();

                RectTransform editionRect =
                    MainMenuArchipelagoEditionLabelObject
                        .AddComponent<RectTransform>();

                editionRect.anchorMin = new Vector2(1f, 1f);
                editionRect.anchorMax = new Vector2(1f, 1f);
                editionRect.pivot = new Vector2(1f, 1f);

                // Below the LAIKA / AGED THROUGH BLOOD logo.
                // Keep this in the same visual area as the original AP save-screen heading,
                // but high enough that it does not overlap the save-slot information.
                editionRect.anchoredPosition = new Vector2(-55f, -330f);
                editionRect.sizeDelta = new Vector2(650f, 70f);

                MainMenuArchipelagoEditionLabelText =
                    MainMenuArchipelagoEditionLabelObject
                        .AddComponent<TextMeshProUGUI>();

                if (font != null)
                    MainMenuArchipelagoEditionLabelText.font = font;

                MainMenuArchipelagoEditionLabelText.fontSize = 40f;
                MainMenuArchipelagoEditionLabelText.characterSpacing = 3f;
                MainMenuArchipelagoEditionLabelText.fontStyle = FontStyles.Bold;
                MainMenuArchipelagoEditionLabelText.alignment =
                    TextAlignmentOptions.TopRight;

                MainMenuArchipelagoEditionLabelText.color = Color.white;
                MainMenuArchipelagoEditionLabelText.enableWordWrapping = false;
                MainMenuArchipelagoEditionLabelText.overflowMode =
                    TextOverflowModes.Overflow;
                MainMenuArchipelagoEditionLabelText.richText = true;

                MainMenuArchipelagoEditionLabelText.text =
                    "Archipelago Edition";
            }

            LogInfo(
                "AP TITLE: created persistent title indicators. Version=" +
                GetLaikaAPVersionString()
            );
        }
        catch (Exception ex)
        {
            LogWarning(
                "AP TITLE: failed creating persistent title indicators:\n" +
                ex
            );
        }
    }

    // Re-enable and refresh the persistent title indicators without recreating
    // them. This is used when Laika changes between the main menu and save picker.
    internal static void ShowMainMenuArchipelagoEditionText()
    {
        EnsureMainMenuArchipelagoIndicatorExists();

        if (MainMenuArchipelagoEditionText != null)
        {
            if (MainMenuArchipelagoEditionText.font == null)
            {
                TMP_FontAsset font = FindTitleMainMenuFont();

                if (font != null)
                    MainMenuArchipelagoEditionText.font = font;
            }

            MainMenuArchipelagoEditionText.text =
                "AP v" + GetLaikaAPVersionString();
        }

        if (MainMenuArchipelagoEditionLabelText != null)
        {
            if (MainMenuArchipelagoEditionLabelText.font == null)
            {
                TMP_FontAsset font = FindTitleMainMenuFont();

                if (font != null)
                    MainMenuArchipelagoEditionLabelText.font = font;
            }

            MainMenuArchipelagoEditionLabelText.text =
                "Archipelago Edition";
        }

        if (MainMenuArchipelagoEditionCanvasObject != null)
            MainMenuArchipelagoEditionCanvasObject.SetActive(true);

        if (MainMenuArchipelagoEditionLabelObject != null)
            MainMenuArchipelagoEditionLabelObject.SetActive(true);
    }

    private float nextTitleStatusRefresh;

    private void Update()
    {
        if (gameplayHooks == null && !IsActuallyOnTitleScreen()) return;
        PollTitleScreenAPHotkey();
        UpdateTitleAPSafeRootForResolutionChange();
        UpdateDevOverlaySafeRootForResolutionChange();
        RefreshDevOverlay();

        bool shouldLockTitleScreen = ShowAPSettingsPopup && IsActuallyOnTitleScreen();

        SetTitleScreenInputLocked(shouldLockTitleScreen);
        SetTitleScreenNavigationBlocked(shouldLockTitleScreen);
        SetTitleScreenSelectablesLocked(shouldLockTitleScreen);
        SetTitleScreenUINavigationLocked(shouldLockTitleScreen);

        // Title indicator visibility is handled by the TitleScreenView lifecycle
        // patches rather than recreated/destroyed every frame. This avoids flicker
        // during Laika's intro, menu transitions, and return-to-title sequence.
        bool isTitleScreen = IsActuallyOnTitleScreen();

        bool isConnected =
            ArchipelagoClientManager.Instance != null &&
            ArchipelagoClientManager.Instance.IsConnected;

        if (!isTitleScreen && isConnected)
        {
            HasEnteredGameplayWhileConnected = true;
            DisconnectedBecauseReturnedToTitle = false;
        }

        if (!isTitleScreen)
        {
            if (TitleAPPanelCanvasObject != null)
            {
                Destroy(TitleAPPanelCanvasObject);
                TitleAPPanelCanvasObject = null;
                TitleAPPanelObject = null;
                TitleAPPanelText = null;
            }
        }

        if (isTitleScreen && isConnected && HasEnteredGameplayWhileConnected && !DisconnectedBecauseReturnedToTitle)
        {
            DisconnectedBecauseReturnedToTitle = true;
            HasEnteredGameplayWhileConnected = false;

            ArchipelagoClientManager.Instance.Disconnect("Returned to title screen");
            AnnounceAPActivity("[AP] Disconnected because player returned to title screen.");
        }

        if (isTitleScreen)
        {
            // Event handlers still refresh immediately. Periodic status refresh
            // does not need scene-wide label searches every rendered frame.
            if (Time.unscaledTime >= nextTitleStatusRefresh)
            {
                nextTitleStatusRefresh = Time.unscaledTime + 0.25f;
                UpdateTitleScreenAPPanel();
                RefreshVisibleSaveSlotAPLabels();
            }
        }
        else
        {
            HideTitleScreenAPPanel();
        }


    }

    internal static System.Collections.IEnumerator SkipRageCreditsToCampCoroutine(CreditsDirector creditsDirector)
    {
        yield return null;

        if (creditsDirector == null || !IsAPCutsceneSkipEnabled() || !WorldOptions.SkipJakobTransition)
            yield break;

        creditsDirector.LoadCampScene();
    }

    internal static bool IsAPCutsceneSkipEnabled()
    {
        return SessionState != null && SessionState.APEnabled;
    }

    internal static System.Collections.IEnumerator SkipSceneToTargetCoroutine(
        string sourceScene,
        string targetScene,
        string sourceTag)
    {
        yield return null;

        try
        {
            if (!IsAPCutsceneSkipEnabled())
                yield break;

            if (string.IsNullOrEmpty(targetScene))
                yield break;

            LogInfo($"{sourceTag}: skipping AP cutscene scene {sourceScene} -> {targetScene}");

            MonoSingleton<PersistenceManager>.Instance.CanSave = true;
            MonoSingleton<PersistenceManager>.Instance.SaveGame(false);

            MonoSingleton<SceneLoader>.Instance.LoadScene(targetScene, false, false);
        }
        catch (Exception ex)
        {
            LogWarning($"{sourceTag}: SkipSceneToTargetCoroutine failed for {sourceScene} -> {targetScene}:\n{ex}");
        }
    }

    internal static void ScheduleHeartglazeFlowerRemovalAfterDelay(string sourceTag)
    {
        HeartglazeFlowerCleanupDone = false;
        WaitingToRemoveHeartglazeFlowerAfterQuestUpdate = true;
        HeartglazeFlowerCleanupReadyAt = Time.realtimeSinceStartup + 2.0f;

        LogInfo($"{sourceTag}: Heartglaze cleanup armed. Waiting for quest to advance, then delayed removal.");
    }

    internal static bool IsHeartglazeQuestReadyForFlowerRemoval()
    {
        try
        {
            QuestLog questLog = Singleton<QuestLog>.Instance;

            if (questLog == null)
                return false;

            List<QuestInstance> activeQuests = questLog.GetActiveQuestsList();

            if (activeQuests == null)
                return false;

            QuestInstance quest = activeQuests.Find(x => x != null && x.QuestId == "Q_D_S_Flower");

            if (quest == null)
                return false;

            QuestGoal currentGoal = quest.GetCurrentGoal();

            if (currentGoal == null)
                return false;

            // The shipping quest calls this GiveToPuppy in every language.
            return currentGoal.GoalId == "GiveToPuppy" ||
                   currentGoal.GoalId == "GiveFlowerToPuppy" ||
                   CompletedFlag("Q_D_S_Flower_FindFlower");
        }
        catch (Exception ex)
        {
            LogWarning($"IsHeartglazeQuestReadyForFlowerRemoval failed:\n{ex}");
            return false;
        }
    }

    internal static void CommitAPSettingsOptionsToRuntime(string sourceTag)
    {
        try
        {
            if (SessionState == null)
                return;

            if (SessionState.Options == null)
                SessionState.Options = new APWorldOptions();

            WorldOptions.WeaponMode = SessionState.Options.WeaponMode;
            WorldOptions.SkipJakobTransition = SessionState.Options.SkipJakobTransition;
            WorldOptions.SkipOrellaTransition = SessionState.Options.SkipOrellaTransition;
            WorldOptions.ZootZoeyLegacy = SessionState.Options.ZootZoeyLegacy;
            WorldOptions.RecipeChecks = SessionState.Options.RecipeChecks;
            WorldOptions.RecipeBuffs = SessionState.Options.RecipeBuffs;
            WorldOptions.RandomizeCookingBuffs = SessionState.Options.RandomizeCookingBuffs;
            WorldOptions.RecipeGoalAmount = Mathf.Clamp(SessionState.Options.RecipeGoalAmount, 1, RecipeCount);
            WorldOptions.TeleportShrineChecks = SessionState.Options.TeleportShrineChecks;
            WorldOptions.WeaponOwnedUpgrades = SessionState.Options.WeaponOwnedUpgrades;
            WorldOptions.FirstWeapon = SessionState.Options.FirstWeapon;
            WorldOptions.MapChecks = SessionState.Options.MapChecks;
            WorldOptions.CassetteChecks = SessionState.Options.CassetteChecks;
            WorldOptions.MapItems = SessionState.Options.MapItems;
            WorldOptions.CassetteItems = SessionState.Options.CassetteItems;
            WorldOptions.TeleportAnywhereSeed = SessionState.Options.TeleportAnywhereSeed;
            WorldOptions.TeleportAnywhere = SessionState.Options.TeleportAnywhere;
            WorldOptions.SkipRoyBoat = SessionState.Options.SkipRoyBoat;
            WorldOptions.AutomaticPurchaseHints =
                SessionState.Options.AutomaticPurchaseHints;
            WorldOptions.GoalCategories = SessionState.Options.GoalCategories != null
                ? new List<string>(SessionState.Options.GoalCategories)
                : new List<string> { "bosses" };
            WorldOptions.GoalAmount = Mathf.Clamp(SessionState.Options.GoalAmount, 1, 4);
            WorldOptions.BossGoals = SessionState.Options.BossGoals != null
                ? new List<string>(SessionState.Options.BossGoals)
                : new List<string> { "Two-Beak God" };
            WorldOptions.BossGoalAmount = Mathf.Clamp(SessionState.Options.BossGoalAmount, 1, 6);
            WorldOptions.PuppyGiftGoalAmount = Mathf.Clamp(SessionState.Options.PuppyGiftGoalAmount, 1, 7);
            WorldOptions.WastelanderGoalAmount = Mathf.Clamp(SessionState.Options.WastelanderGoalAmount, 1, 6);
            WorldOptions.VisceraProtection = SessionState.Options.VisceraProtection;
            WorldOptions.DeathLinkEnabled = SessionState.Options.DeathLinkEnabled;
            WorldOptions.DeathAmnestyEnabled = SessionState.Options.DeathAmnestyEnabled;
            WorldOptions.DeathAmnestyCount = Mathf.Max(1, SessionState.Options.DeathAmnestyCount);

            SessionState.Options.DeathAmnestyCount = WorldOptions.DeathAmnestyCount;

            SaveSessionStateForSlot(ActiveSaveSlotIndex);

            LogInfo(
                $"AP SETTINGS: committed options to runtime. Source={sourceTag}, " +
                $"DeathLink={WorldOptions.DeathLinkEnabled}, " +
                $"DeathLinkOverride={SessionState.Options.DeathLinkLocalOverrideEnabled}, " +
                $"DeathAmnesty={WorldOptions.DeathAmnestyEnabled}, " +
                $"DeathAmnestyOverride={SessionState.Options.DeathAmnestyLocalOverrideEnabled}, " +
                $"DeathAmnestyCount={WorldOptions.DeathAmnestyCount}, " +
                $"DeathAmnestyCountOverride={SessionState.Options.DeathAmnestyCountLocalOverrideEnabled}, " +
                $"WeaponMode={WorldOptions.WeaponMode}, " +
                $"AutoPurchaseHints={WorldOptions.AutomaticPurchaseHints}, " +
                $"Goals=[{string.Join(",", WorldOptions.GoalCategories)}], " +
                $"GoalAmount={WorldOptions.GoalAmount}, " +
                $"Bosses=[{string.Join(",", WorldOptions.BossGoals)}], " +
                $"BossGoalAmount={WorldOptions.BossGoalAmount}, " +
                $"PuppyGiftGoalAmount={WorldOptions.PuppyGiftGoalAmount}, " +
                $"WastelanderGoalAmount={WorldOptions.WastelanderGoalAmount}"
            );
        }
        catch (Exception ex)
        {
            LogWarning($"AP SETTINGS: failed to commit options to runtime. Source={sourceTag}\n{ex}");
        }
    }

    private static System.Collections.IEnumerator HeartglazeFlowerRemovalAfterDelayCoroutine(string sourceTag)
    {
        LogInfo($"{sourceTag}: Heartglaze cleanup coroutine started.");

        yield return new WaitForSecondsRealtime(2.0f);

        bool removed = TryRemoveInventoryReward(
            "I_PUPPY_FLOWER",
            1,
            sourceTag + "/HeartglazeDelayedCleanup"
        );

        if (removed)
        {
            HeartglazeFlowerCleanupDone = true;
            LogInfo($"{sourceTag}: Heartglaze Flower removed after delayed cleanup.");
        }
        else
        {
            LogWarning($"{sourceTag}: Heartglaze Flower delayed cleanup tried to remove flower, but removal returned false.");
        }
    }

    // ===== Dev overlay state =====
    // Stores recent player-facing AP activity lines for the recent overlay.
    internal static Queue<string> OverlayLines = new Queue<string>();

    // Maximum number of lines to keep in the overlay at once.
    internal static int MaxOverlayLines = 10;

    // Recent-log box visibility is separate from the always-visible status HUD.
    internal static bool ShowRecentLogOverlay = false;
    internal static float RecentLogAutoHideDelaySeconds = 15f;

    // Tracks whether we already forced the parry unlock this session.
    // This prevents repeatedly writing the same progression flag.
    internal static bool ParryUnlockEnsuredThisSession = false;

    // One-shot suppression for cassette checks triggered by AP-granted cassette items.
    // If a cassette is granted through the AP receive-item path, the next matching cassette event
    // should be ignored instead of counted as a real location check.
    internal static HashSet<string> SuppressedCassetteChecks = new HashSet<string>();

    //Suppression for Puppy's Gifts/treats.
    // If a Puppy Gift is granted through the AP receive-item path, the next matching Puppy Gift event
    // should be ignored instead of counted as a real location check.
    internal static HashSet<string> SuppressedPuppyGiftChecks = new HashSet<string>();


    internal static bool ShowAPSettingsPopup = false;
    internal static bool TitleScreenSavePickerOpen = false;
    internal static int TitleScreenHighlightedSlotIndex = 0;
    internal Rect titleScreenAPPanelRect = new Rect(1120f, 220f, 460f, 340f);
    internal static Rect APSettingsWindowRect = new Rect(1120f, 120f, 520f, 560f);
    internal static GameObject APSettingsPanelObject;
    internal static Dictionary<Selectable, bool> LockedTitleSelectables = new Dictionary<Selectable, bool>();

    internal static GameObject TitleAPButtonObject;
    internal static TMPro.TextMeshProUGUI TitleAPButtonText;
    internal static Button TitleAPButton;


    internal static bool APSettingsTextInputActive = false;
    internal static bool SavedSendNavigationEvents = true;
    internal static bool HasSavedSendNavigationEvents = false;


    internal static TitleScreenView LockedTitleScreenView = null;
    internal static bool TitleScreenWasEnabled = true;

    internal static bool TitleScreenNavigationWasEnabled = true;
    internal static bool DisconnectedBecauseReturnedToTitle = false;
    internal static bool HasEnteredGameplayWhileConnected = false;

    internal static TMPro.TextMeshProUGUI MainMenuArchipelagoEditionText;
    internal static GameObject MainMenuArchipelagoEditionCanvasObject;

    internal static GameObject MainMenuArchipelagoEditionLabelObject;
    internal static TextMeshProUGUI MainMenuArchipelagoEditionLabelText;
}