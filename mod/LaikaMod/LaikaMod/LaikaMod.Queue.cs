using BepInEx;
using HarmonyLib;
using Laika.Cassettes;
using Laika.Economy;
using Laika.Inventory;
using Laika.Persistence;
using Laika.Quests;
using Laika.Quests.Goals;
using Laika.UI.InGame;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

// Pending item queue, item granting, reconciliation, and DeathLink helpers.
// v0.1.7 maintenance note: Delivery waits for a loaded gameplay save; received popups are separate from location previews and honor AP Off.
public partial class LaikaMod
{
    // Inventory/Economy singletons and the AP overlay survive return-to-title.
    // Their existence is not evidence that a gameplay save has finished loading.
    private static SaveData APItemDeliverySaveData;
    private static int APItemDeliverySaveSlot = -1;

    internal static void SuspendAPItemDelivery(string reason)
    {
        retryAfterWeaponRefresh = false;
        bool wasInitialized = APItemDeliverySaveData != null;
        placedGiftSources.Clear();
        ResetRecipeProgress();
        APItemDeliverySaveData = null;
        APItemDeliverySaveSlot = -1;

        if (wasInitialized)
            LogInfo("AP ITEMS: delivery suspended -> " + reason);
    }

    internal static void MarkAPItemSaveInitialized(ProgressionManager progression)
    {
        if (progression == null || progression.LocalSaveData == null)
            return;

        APItemDeliverySaveData = progression.LocalSaveData;
        // A room mismatch must not replay receipts into a foreign native save
        // before the independent check poll has had a chance to run.
        if (SessionState != null && SessionState.APEnabled) ReadQuestBinding(APItemDeliverySaveData);
        APItemDeliverySaveSlot = ActiveSaveSlotIndex;
        ScheduleAPConsumableRecovery(APItemDeliverySaveData, APItemDeliverySaveSlot);
    }

    internal static bool CanProcessAPItems()
    {
        if (SessionState == null || !SessionState.APEnabled ||
            APItemDeliverySaveData == null ||
            APItemDeliverySaveSlot != ActiveSaveSlotIndex)
        {
            return false;
        }

        if (SessionState.SaveSlotIndex != ActiveSaveSlotIndex) return false;
        if (ReferenceEquals(questBindingSave, APItemDeliverySaveData) && cachedQuestBinding != null &&
            !BindingMatches(cachedQuestBinding, ActiveSaveSlotIndex, SessionState.SessionIdentityKey))
            return false;

        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded || IsActuallyOnTitleScreen() ||
            string.Equals(scene.name, "LoadingScreen", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(scene.name, "Autosave", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Laika loads its transition scene additively, so the active scene can
        // still look like gameplay while the destination save is being restored.
        var loadingScene = UnityEngine.SceneManagement.SceneManager.GetSceneByName("LoadingScreen");
        if (loadingScene.IsValid() && loadingScene.isLoaded)
            return false;

        var progression = MonoSingleton<ProgressionManager>.Instance;
        if (progression == null || progression.ProgressionData == null ||
            !ReferenceEquals(APItemDeliverySaveData, progression.LocalSaveData))
        {
            return false;
        }

        var ui = MonoSingleton<InGameUIManager>.Instance;
        var player = MonoSingleton<PlayerManager>.Instance;
        return ui != null && ui.Active &&
            player != null &&
            (player.CurrentRider != null || player.CurrentBike != null) &&
            Singleton<InventoryManager>.Instance != null &&
            Singleton<EconomyManager>.Instance != null;
    }

    internal static bool CanShowAPPresentationPopups()
    {
        if (!CanProcessAPItems())
            return false;

        var ui = MonoSingleton<InGameUIManager>.Instance;
        var transitions = MonoSingleton<UITransitionsManager>.Instance;
        var controllers = MonoSingleton<PlayerControllersManager>.Instance;
        if (ui.IsScreenOpen || transitions == null || transitions.Fading ||
            DialogueFSMLauncher.activeFSM != null || !string.IsNullOrEmpty(ActiveShopPurchaseItemId) ||
            controllers == null)
        {
            return false;
        }

        // UI.Active becomes true before the initial fade finishes. An item popup
        // pauses game time, including the scaled delay that starts that fade.
        // Wait for the fade and scripted interactions, without delaying receipts
        // or requiring a weapon/bike before presenting starting items.
        const PlayerControllerBlockingFlags blocked =
            PlayerControllerBlockingFlags.INTERACT |
            PlayerControllerBlockingFlags.DIALOGUE |
            PlayerControllerBlockingFlags.DEAD |
            PlayerControllerBlockingFlags.UI |
            PlayerControllerBlockingFlags.TUTORIAL |
            PlayerControllerBlockingFlags.TRANSITION;

        return (controllers.BlockingFlags & blocked) == 0;
    }

    // ===== AP presentation popup queue =====
    // Item grants and location checks never wait for these popups. Presentation is
    // cosmetic only and is shown later when Laika has no other in-game screen open.

    private sealed class APPresentationPopupRequest
    {
        internal Sprite Sprite;
        internal string Title;
        internal string Message;
        internal Action OnCloseCallback;
        internal string DebugTag;
        internal bool IsReceivedItem;
        internal string ReceivedItemName;
        internal string ReceivedSourcePlayer;
    }

    private static readonly Queue<APPresentationPopupRequest>
        PendingPresentationPopups = new Queue<APPresentationPopupRequest>();

    private static readonly Dictionary<PendingItem, APPresentationPopupRequest>
        CapturedGrantPresentations =
            new Dictionary<PendingItem, APPresentationPopupRequest>();

    internal static PendingItem ActiveAPGrantPresentationItem;

    // Received items can arrive in large release/collect bursts after goal.
    // Wait briefly so 3+ significant items can be represented by one summary
    // popup instead of flooding or overwriting Laika's item-received UI.
    private const float ReceivedPresentationBurstGraceSeconds = 0.40f;
    private static float ReceivedPresentationBurstReadyAt = 0f;
    private static bool APPresentationPopupActive = false;
    private static float popupClearSince = -1f;
    private static int popupScene;
    private static float popupOpenedAt;
    private static int popupSequence;
    private static int PresentationContextGeneration = 0;

    internal static void ClearAPPresentationState(string reason)
    {
        int queued = PendingPresentationPopups.Count;
        int captured = CapturedGrantPresentations.Count;

        PendingPresentationPopups.Clear();
        CapturedGrantPresentations.Clear();
        ActiveAPGrantPresentationItem = null;
        ActiveVanillaLocationPopupDefinition = null;
        ActiveVanillaLocationPopupItemId = null;
        ActiveForcedVanillaPopupTitle = null;
        ActiveForcedVanillaPopupMessage = null;
        ActiveForcedVanillaPopupItemId = null;
        ReceivedPresentationBurstReadyAt = 0f;
        APPresentationPopupActive = false;
        popupClearSince = -1f;
        PresentationContextGeneration++;

        if (queued > 0 || captured > 0)
        {
            LogInfo(
                $"AP PRESENTATION: cleared runtime presentation state. " +
                $"Reason={reason}, Queued={queued}, Captured={captured}"
            );
        }
    }

    // Vanilla key-item rewards sometimes must be allowed to run so their original
    // popup callback can advance quest/dialogue state. While such an AP location
    // reward is being added, keep a one-shot context so the vanilla popup can be
    // rebranded as an AP location check without suppressing its callback.
    private static APLocationDefinition ActiveVanillaLocationPopupDefinition;
    private static string ActiveVanillaLocationPopupItemId;
    private static string ActiveForcedVanillaPopupTitle;
    private static string ActiveForcedVanillaPopupMessage;
    private static string ActiveForcedVanillaPopupItemId;

    internal static void ArmVanillaLocationPopupPresentation(
        APLocationDefinition definition,
        string sourceItemId)
    {
        if (definition == null || string.IsNullOrEmpty(sourceItemId))
            return;

        if (SessionState == null || !SessionState.APEnabled)
            return;

        ActiveVanillaLocationPopupDefinition = definition;
        ActiveVanillaLocationPopupItemId = sourceItemId;

        LogInfo(
            $"AP PRESENTATION: armed vanilla location popup rewrite -> " +
            $"{definition.DisplayName} ({sourceItemId})"
        );
    }

    internal static void ArmVanillaLocationPopupPresentation(
        APLocationDefinition definition,
        ItemData item,
        bool silent)
    {
        if (definition == null || item == null || string.IsNullOrEmpty(item.id))
            return;

        if (SessionState == null || !SessionState.APEnabled)
            return;

        if (IsGrantingAPItem || silent || item.IsSilentItem || !item.IsKeyItem)
            return;

        ArmVanillaLocationPopupPresentation(definition, item.id);
    }

    internal static void ClearVanillaLocationPopupPresentation(string itemId)
    {
        if (string.IsNullOrEmpty(ActiveVanillaLocationPopupItemId))
            return;

        if (!string.IsNullOrEmpty(itemId) &&
            !string.Equals(
                ActiveVanillaLocationPopupItemId,
                itemId,
                StringComparison.Ordinal))
        {
            return;
        }

        ActiveVanillaLocationPopupDefinition = null;
        ActiveVanillaLocationPopupItemId = null;
    }


    internal static void ArmForcedVanillaPopupPresentation(
        string title,
        string message,
        string sourceItemId)
    {
        if (string.IsNullOrWhiteSpace(title) ||
            string.IsNullOrWhiteSpace(message) ||
            string.IsNullOrWhiteSpace(sourceItemId))
        {
            return;
        }

        if (SessionState == null || !SessionState.APEnabled)
            return;

        ActiveForcedVanillaPopupTitle = title;
        ActiveForcedVanillaPopupMessage = message;
        ActiveForcedVanillaPopupItemId = sourceItemId;

        LogInfo(
            $"AP PRESENTATION: armed forced vanilla popup rewrite -> " +
            $"{title} / {message} ({sourceItemId})"
        );
    }

    internal static void ClearForcedVanillaPopupPresentation(string itemId)
    {
        if (string.IsNullOrEmpty(ActiveForcedVanillaPopupItemId))
            return;

        if (!string.IsNullOrEmpty(itemId) &&
            !string.Equals(
                ActiveForcedVanillaPopupItemId,
                itemId,
                StringComparison.Ordinal))
        {
            return;
        }

        ActiveForcedVanillaPopupTitle = null;
        ActiveForcedVanillaPopupMessage = null;
        ActiveForcedVanillaPopupItemId = null;
    }

    private static string APPresentationPlainText(string value)
    {
        return (value ?? string.Empty)
            .Replace('<', '‹')
            .Replace('>', '›')
            .Replace('\r', ' ')
            .Replace('\n', ' ');
    }

    private static bool ShouldShowReceivedItemPopup(PendingItem item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.SourcePlayerName))
            return false;

        switch (item.Kind)
        {
            case ItemKind.Weapon:
            case ItemKind.WeaponUpgrade:
            case ItemKind.Capacity:
            case ItemKind.Collectible:
            case ItemKind.PuppyTreat:
            case ItemKind.KeyItem:
                return true;

            // Ingredients, materials, currency and map pieces are intentionally
            // quiet because their normal Laika acquisition is not a major popup.
            default:
                return false;
        }
    }

    private static Sprite ResolveReceivedItemPresentationSprite(PendingItem item)
    {
        try
        {
            if (item == null)
                return null;

            var loader = Singleton<ItemDataLoader>.Instance;
            if (loader == null)
                return null;

            ItemData data = null;

            if (item.Kind == ItemKind.Weapon ||
                item.Kind == ItemKind.WeaponUpgrade)
            {
                data = loader.FindWeapon(item.Id);
            }
            else
            {
                data = loader.Find(item.Id);
            }

            if (data == null)
                return null;

            return data.BigIcon != null ? data.BigIcon : data.Icon;
        }
        catch (Exception ex)
        {
            LogWarning(
                $"AP PRESENTATION: failed resolving received-item sprite for " +
                $"{item?.DisplayName}:\n{ex}"
            );
            return null;
        }
    }

    private static void EnqueuePresentationPopup(
        Sprite sprite,
        string title,
        string message,
        Action onCloseCallback,
        string debugTag,
        bool isReceivedItem = false,
        string receivedItemName = null,
        string receivedSourcePlayer = null)
    {
        PendingPresentationPopups.Enqueue(
            new APPresentationPopupRequest
            {
                Sprite = sprite,
                Title = title,
                Message = message,
                OnCloseCallback = onCloseCallback,
                DebugTag = debugTag,
                IsReceivedItem = isReceivedItem,
                ReceivedItemName = receivedItemName,
                ReceivedSourcePlayer = receivedSourcePlayer
            }
        );

        if (isReceivedItem)
        {
            ReceivedPresentationBurstReadyAt =
                Time.unscaledTime + ReceivedPresentationBurstGraceSeconds;
        }

        LogInfo(
            $"AP PRESENTATION: queued popup -> {debugTag}. " +
            $"Pending={PendingPresentationPopups.Count}"
        );
    }

    private static APPresentationPopupRequest BuildBulkReceivedPresentation()
    {
        if (PendingPresentationPopups.Count < 3)
            return null;

        int contiguousReceivedCount = 0;
        foreach (APPresentationPopupRequest candidate in PendingPresentationPopups)
        {
            if (candidate == null || !candidate.IsReceivedItem)
                break;

            contiguousReceivedCount++;
        }

        if (contiguousReceivedCount < 3)
            return null;

        var batch = new List<APPresentationPopupRequest>();
        for (int i = 0; i < contiguousReceivedCount; i++)
            batch.Add(PendingPresentationPopups.Dequeue());

        Action combinedClose = delegate
        {
            foreach (APPresentationPopupRequest entry in batch)
            {
                try
                {
                    entry.OnCloseCallback?.Invoke();
                }
                catch (Exception ex)
                {
                    LogWarning(
                        $"AP PRESENTATION: bulk popup close callback failed for " +
                        $"{entry.DebugTag}:\n{ex}"
                    );
                }
            }
        };

        LogInfo(
            $"AP PRESENTATION: collapsed {batch.Count} received-item popups " +
            "into one bulk presentation."
        );

        return new APPresentationPopupRequest
        {
            Sprite = GetRenatoPopupLogoSprite(),
            Title = "ITEMS RECEIVED!",
            // Keep bulk popups intentionally compact. The vanilla popup layout reserves
            // substantial space for the sprite, so detailed item lists can overlap the icon
            // and OK button on large release/collect bursts. Individual grants remain detailed.
            Message = $"\n\nYou received {batch.Count} items.",
            OnCloseCallback = combinedClose,
            DebugTag = $"bulk received x{batch.Count}",
            IsReceivedItem = false
        };
    }

    internal static void ProcessPendingPresentationPopups()
    {
        if (APPresentationPopupActive)
        {
            // A scene unload can destroy the popup without invoking its close callback.
            // A scene load or another native screen can dismiss a popup without its close callback.
            if (popupScene == UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle &&
                (Time.unscaledTime - popupOpenedAt < 1f || !CanShowAPPresentationPopups())) return;
            APPresentationPopupActive = false;
        }
        if (PendingPresentationPopups.Count == 0 || !CanShowAPPresentationPopups())
        {
            popupClearSince = -1f;
            return;
        }
        if (popupClearSince < 0f) popupClearSince = Time.unscaledTime;
        if (Time.unscaledTime - popupClearSince < 0.25f) return;

        InGameUIManager ui = MonoSingleton<InGameUIManager>.Instance;

        APPresentationPopupRequest head = PendingPresentationPopups.Peek();
        if (head != null &&
            head.IsReceivedItem &&
            Time.unscaledTime < ReceivedPresentationBurstReadyAt)
        {
            return;
        }

        APPresentationPopupRequest request =
            BuildBulkReceivedPresentation() ?? PendingPresentationPopups.Dequeue();

        try
        {
            Sprite sprite = request.Sprite ?? GetRenatoPopupLogoSprite();
            APPresentationPopupActive = true;
            popupClearSince = -1f;
            popupScene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle;
            popupOpenedAt = Time.unscaledTime;
            int sequence = ++popupSequence;
            int generation = PresentationContextGeneration;

            ui.ShowItemReceivedPopup(
                sprite,
                request.Title ?? string.Empty,
                request.Message ?? string.Empty,
                delegate
                {
                    if (generation != PresentationContextGeneration || sequence != popupSequence) return;
                    APPresentationPopupActive = false;

                    try
                    {
                        request.OnCloseCallback?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        LogWarning(
                            $"AP PRESENTATION: popup close callback failed for " +
                            $"{request.DebugTag}:\n{ex}"
                        );
                    }
                }
            );

            LogInfo(
                $"AP PRESENTATION: showing popup -> {request.DebugTag}. " +
                $"Remaining={PendingPresentationPopups.Count}"
            );
        }
        catch (Exception ex)
        {
            APPresentationPopupActive = false;

            LogWarning(
                $"AP PRESENTATION: failed showing popup {request.DebugTag}:\n{ex}"
            );

            try
            {
                request.OnCloseCallback?.Invoke();
            }
            catch
            {
            }
        }
    }

    internal static void QueueSentLocationPresentation(
        APLocationDefinition definition)
    {
        if (definition == null || CoroutineRunner == null ||
            definition.Category == "Vendor" || definition.Category == "Tutorial" ||
            (definition.Category == "Cassette" && IsActiveShopPurchase(definition.InternalId)))
            return;

        CoroutineRunner.StartCoroutine(
            WaitForSentLocationPresentation(definition)
        );
    }

    private static System.Collections.IEnumerator WaitForSentLocationPresentation(
        APLocationDefinition definition)
    {
        int presentationGeneration = PresentationContextGeneration;
        float deadline = Time.unscaledTime + 10f;

        while (Time.unscaledTime < deadline)
        {
            if (presentationGeneration != PresentationContextGeneration)
                yield break;

            ArchipelagoClientManager client =
                ArchipelagoClientManager.Instance;

            if (client == null || !client.IsConnected)
                yield break;

            APLocationPreview preview = client.GetLocationPreview(
                definition.LocationId,
                false,
                "AP SEND PREVIEW"
            );

            if (preview != null)
            {
                int localSlot =
                    SessionState != null && SessionState.Connection != null
                        ? SessionState.Connection.Slot
                        : 0;

                // Self-sends are represented by the received-item popup instead,
                // where we can use the actual Laika item artwork.
                if (preview.RecipientSlot != localSlot)
                {
                    EnqueuePresentationPopup(
                        GetRenatoPopupLogoSprite(),
                        "ITEM SENT!",
                        APPresentationPlainText(preview.ItemName) +
                            "\nTo " +
                            APPresentationPlainText(preview.RecipientName),
                        null,
                        "sent " + definition.DisplayName
                    );
                }

                yield break;
            }

            yield return null;
        }

        LogWarning(
            $"AP PRESENTATION: timed out waiting for sent-item preview -> " +
            $"{definition.DisplayName}"
        );
    }

    private static void CaptureReceivedPresentation(
        PendingItem item,
        Sprite vanillaSprite,
        Action onCloseCallback)
    {
        if (item == null || item.PresentationQueued)
            return;

        item.MarkPresentationQueued();

        if (!ShouldShowReceivedItemPopup(item))
            return;

        Sprite sprite =
            ResolveReceivedItemPresentationSprite(item) ?? vanillaSprite;

        CapturedGrantPresentations[item] =
            new APPresentationPopupRequest
            {
                Sprite = sprite,
                Title = "ITEM RECEIVED!",
                Message = APPresentationPlainText(item.DisplayName) +
                    "\nFrom " +
                    APPresentationPlainText(item.SourcePlayerName),
                OnCloseCallback = onCloseCallback,
                DebugTag = "received " + item.DisplayName,
                IsReceivedItem = true,
                ReceivedItemName = item.DisplayName,
                ReceivedSourcePlayer = item.SourcePlayerName
            };
    }

    private static void QueueReceivedItemPresentationIfNeeded(PendingItem item)
    {
        if (item == null)
            return;

        if (!ShouldShowReceivedItemPopup(item))
        {
            CapturedGrantPresentations.Remove(item);
            return;
        }

        APPresentationPopupRequest captured;
        if (CapturedGrantPresentations.TryGetValue(item, out captured))
        {
            CapturedGrantPresentations.Remove(item);
            PendingPresentationPopups.Enqueue(captured);
            ReceivedPresentationBurstReadyAt =
                Time.unscaledTime + ReceivedPresentationBurstGraceSeconds;
            LogInfo(
                $"AP PRESENTATION: committed captured received popup -> " +
                $"{item.DisplayName}. Pending={PendingPresentationPopups.Count}"
            );
            return;
        }

        // Some grant types (notably weapons) do not invoke Laika's vanilla
        // ItemReceivedPopup. Give those the same AP presentation as a fallback.
        item.MarkPresentationQueued();

        EnqueuePresentationPopup(
            ResolveReceivedItemPresentationSprite(item),
            "ITEM RECEIVED!",
            APPresentationPlainText(item.DisplayName) +
                "\nFrom " +
                APPresentationPlainText(item.SourcePlayerName),
            null,
            "received fallback " + item.DisplayName,
            true,
            item.DisplayName,
            item.SourcePlayerName
        );
    }

    private static void DiscardCapturedGrantPresentation(PendingItem item)
    {
        if (item == null)
            return;

        CapturedGrantPresentations.Remove(item);
        item.ResetPresentationQueued();
    }

    // Intercept popups created during a concrete AP item grant. The actual item
    // grant continues immediately, while its visual presentation is serialized
    // through our cosmetic queue so back-to-back received items do not overwrite
    // each other or fight shop/camera screens.
    [HarmonyPatch(typeof(InGameUIManager), "ShowItemReceivedPopup")]
    public class InGameUIManager_ShowItemReceivedPopup_APPresentationPatch
    {
        static bool Prefix(
            ref Sprite sprite,
            ref string localizedTitle,
            ref string localizedMessage,
            Action onCloseCallback)
        {
            if (SessionState == null || !SessionState.APEnabled)
                return true;

            try
            {
                // Vanilla quest/key-item rewards need their real popup to stay alive
                // because its close callback may advance dialogue or restore control.
                // Change only the presentation and let the original popup/callback run.
                if (!IsGrantingAPItem &&
                    SessionState != null &&
                    SessionState.APEnabled)
                {
                    // The shop opens a cassette popup inside AddCassetteToInventory,
                    // before its postfix records the location. Reuse that exact popup.
                    APLocationDefinition purchase = null;
                    if (!string.IsNullOrEmpty(ActiveShopPurchaseItemId))
                        TryGetLocationDefinition(ActiveShopPurchaseItemId, out purchase);
                    else if (vendorPopupFrame == Time.frameCount && vendorPopupLocation != null &&
                             sprite != null && sprite == GetRenatoPopupLogoSprite())
                    {
                        purchase = vendorPopupLocation;
                        vendorPopupLocation = null;
                    }
                    if (purchase != null)
                    {
                        sprite = GetRenatoPopupLogoSprite() ?? sprite;
                        var client = ArchipelagoClientManager.Instance;
                        localizedTitle = client?.QuestRecoveryConnectionMatches == true
                            ? "ARCHIPELAGO ITEM SENT!" : "ARCHIPELAGO CHECK SAVED!";
                        APLocationPreview cached;
                        localizedMessage = client != null && client.TryGetCachedLocationPreview(purchase.LocationId, out cached)
                            ? APPresentationPlainText(cached.DisplayText) : APPresentationPlainText(purchase.DisplayName);
                        return true;
                    }
                    if (!string.IsNullOrEmpty(ActiveForcedVanillaPopupItemId))
                    {
                        string forcedItemId = ActiveForcedVanillaPopupItemId;
                        string forcedTitle = ActiveForcedVanillaPopupTitle;
                        string forcedMessage = ActiveForcedVanillaPopupMessage;
                        ClearForcedVanillaPopupPresentation(forcedItemId);

                        Sprite apLogo = GetRenatoPopupLogoSprite();
                        if (apLogo != null)
                            sprite = apLogo;

                        localizedTitle = APPresentationPlainText(forcedTitle);
                        localizedMessage = APPresentationPlainText(forcedMessage);

                        LogInfo(
                            $"AP PRESENTATION: rewrote vanilla popup from forced context -> " +
                            $"{forcedTitle} / {forcedMessage} ({forcedItemId})"
                        );

                        return true;
                    }

                    if (ActiveVanillaLocationPopupDefinition != null)
                    {
                        APLocationDefinition location =
                            ActiveVanillaLocationPopupDefinition;

                        string itemId = ActiveVanillaLocationPopupItemId;
                        ClearVanillaLocationPopupPresentation(itemId);

                        if (HasLocationBeenSent(location.LocationId))
                        {
                            Sprite apLogo = GetRenatoPopupLogoSprite();
                            if (apLogo != null)
                                sprite = apLogo;

                            localizedTitle = "LOCATION SENT!";
                            localizedMessage =
                                APPresentationPlainText(location.DisplayName);

                            LogInfo(
                                $"AP PRESENTATION: rewrote vanilla location popup -> " +
                                $"{location.DisplayName} ({location.LocationId})"
                            );
                        }
                        else
                        {
                            LogWarning(
                                $"AP PRESENTATION: vanilla location popup fired before " +
                                $"location was marked sent -> {location.DisplayName}. " +
                                "Keeping vanilla text."
                            );
                        }

                        return true;
                    }
                }

                PendingItem item = ActiveAPGrantPresentationItem;

                if (!IsGrantingAPItem || item == null) return true;
                if (string.IsNullOrWhiteSpace(item.SourcePlayerName))
                {
                    onCloseCallback?.Invoke();
                    return false;
                }

                CaptureReceivedPresentation(
                    item,
                    sprite,
                    onCloseCallback
                );

                // If this AP item is intentionally silent, preserve a rare
                // callback rather than dropping it. Our AP grant calls normally
                // pass null here, but this keeps the interception defensive.
                if (!ShouldShowReceivedItemPopup(item) &&
                    onCloseCallback != null)
                {
                    onCloseCallback();
                }

                LogInfo(
                    $"AP PRESENTATION: intercepted vanilla received popup for " +
                    $"{item.DisplayName}. Eligible={ShouldShowReceivedItemPopup(item)}"
                );

                return false;
            }
            catch (Exception ex)
            {
                LogWarning(
                    "AP PRESENTATION: received-popup interception failed; " +
                    "allowing vanilla popup.\n" + ex
                );
                return true;
            }
        }
    }

    // ===== Queue processing =====
    // Development-only queue entries go here when I want to force-test item grants.
    // These are commented examples for every ItemKind currently supported by the grant handler.
    // I can uncomment one or more lines as needed instead of trying to remember the right format.
    internal static void EnqueueDevelopmentStressTestItems()
    {
        // ===== Currency =====
        // Raw money/viscera grant.
        // The Id is mostly just a label here since Currency routes through TryGrantCurrency(...).
        // Amount is what really matters.
        // EnqueueItem(new PendingItem(ItemKind.Currency, "VISCERA", 50000, "Viscera"));


        // ===== Weapon =====
        // Direct weapon ownership grant.
        // Use this when I want the player to immediately own a full weapon.
        // Example weapon ids I have confirmed:
        // I_W_PISTOL, I_W_UZI, I_W_SHOTGUN, I_W_SNIPER, I_W_CROSSBOW, I_W_ROCKETLAUNCHER
        // EnqueueItem(new PendingItem(ItemKind.Weapon, "I_W_UZI", 1, "Machine Gun"));

        // ===== WeaponUpgrade =====
        // Adds weapon upgrade steps from the weapon's current level.
        // Example: a fresh weapon at displayed level 1 plus amount 3 should end at displayed level 4.
        // Use the base weapon id here, not a separate "upgrade item" id.
        // EnqueueItem(new PendingItem(ItemKind.WeaponUpgrade, "I_W_PISTOL", 3, "Pistol Upgrade 3"));

        // ===== Ingredient =====
        // Adds normal recipe/cooking ingredients through InventoryManager.
        // Use this for consumable crafting/cooking inputs that stack by amount.
        // Example confirmed ids:
        // I_C_BEANS, I_C_CORN, I_C_WORMS, I_C_ONION, I_C_CHILLY, I_C_GHOSTPEPPER, I_C_LEMON, I_C_GARLIC
        // I_C_MEAT, I_C_JACKFRUIT, I_C_SARDINE, I_C_COCO, I_C_COFFEE, I_C_WHISKEY, I_C_TOMATO
        // EnqueueItem(new PendingItem(ItemKind.Ingredient, "I_C_COFFEE", 5, "Coffee Can"));

        // ===== Material =====
        // Adds crafting materials/resources through InventoryManager.
        // Use this for stackable build/upgrade materials instead of unique progression items.
        // Example confirmed ids:
        // Common: I_BASALT, I_BONE, I_CALCIUM, I_METAL_BAD, I_SHALE, I_LEATHER_BAD, I_WOOD
        // Rare: I_METAL_GOOD, I_SCRAPS_UPCYCLE, I_SCRAPS_RUSTY, I_CABLE, I_LEATHER_GOOD
        // Unique: I_MATERIAL_SHOTGUN, I_MATERIAL_ROCKETLAUNCHER, I_MATERIAL_UZI, I_MATERIAL_SNIPER
        // EnqueueItem(new PendingItem(ItemKind.Material, "I_METAL_GOOD", 10, "Refined Metal"));

        // ===== Collectible =====
        // Grants a cassette/collectible directly through the cassette manager.
        // Use the cassette's internal id here.
        // Example confirmed ids:
        // I_CASSETTE_1 through I_CASSETTE_16, plus things like I_CASSETTE_D01, I_CASSETTE_D02, etc.
        // EnqueueItem(new PendingItem(ItemKind.Collectible, "I_CASSETTE_7", 1, "Cassette Tape: The Hero"));

        // ===== PuppyTreat =====
        // Grants one of Puppy's gifts through the Puppy gift path.
        // This path also uses suppression so AP-received Puppy gifts do not falsely send local checks.
        // Example confirmed ids:
        // I_TOY_BIKE, I_GAMEBOY, I_PLANT_PUPPY, I_TOY_ANIMAL, I_BOOK_MOTHER, I_DREAMCATCHER, I_UKULELE
        // EnqueueItem(new PendingItem(ItemKind.PuppyTreat, "I_DREAMCATCHER", 1, "Dreamcatcher"));

        // ===== KeyItem =====
        // Grants a unique progression/key item through InventoryManager.
        // Some of these also need progression flags after grant, which ApplyKeyItemProgressionFlags(...) handles.
        // Example confirmed ids:
        // I_DASH, I_E_HOOK, I_MAYA_PENDANT
        // EnqueueItem(new PendingItem(ItemKind.KeyItem, "I_DASH", 1, "Dash"));

        // ===== MapUnlock =====
        // Unlocks a map piece/area directly through ProgressionData.
        // Use the internal map area id here.
        // Example confirmed ids:
        // M_A_W06, M_A_W07_TOP, M_A_W07_BOTTOM, etc.
        // EnqueueItem(new PendingItem(ItemKind.MapUnlock, "M_A_W06", 1, "Map Piece: Where Our Bikes Growl"));
    }

    internal static bool IsGrantingAPItem = false;

    private static readonly HashSet<string> DeferredUpgradeNoticesShown = new HashSet<string>();

    // Adds a pending item to the queue.
    internal static void EnqueueItem(PendingItem item)
    {
        if (item == null)
            return;

        if (item.Kind == ItemKind.WeaponUpgrade)
        {
            foreach (PendingItem queuedItem in PendingItemQueue)
            {
                if (queuedItem != null &&
                    queuedItem.Kind == ItemKind.WeaponUpgrade &&
                    queuedItem.Id == item.Id)
                {
                    if (VerboseDiagnostics) LogInfo($"QUEUE: weapon upgrade already pending, not stacking duplicate reconcile entry -> {queuedItem}");
                    return;
                }
            }
        }

        PendingItemQueue.Enqueue(item);
        if (VerboseDiagnostics) LogInfo($"QUEUE: added pending item -> {item}");
    }

    // Main queue processor.
    // This runs when the game is in a safe enough state to grant AP items and also acts as a fallback
    // recovery point for quest softlocks on older saves.
    internal static void ProcessPendingItemQueue(string sourceTag)
    {
        // Guard every caller, including persistent overlay polling and vanilla
        // inventory callbacks. Leave the queue untouched until the save is ready.
        if (!CanProcessAPItems())
            return;

        if (IsProcessingQueue)
        {
            LogInfo($"{sourceTag}: queue processing already in progress, skipping nested call.");
            return;
        }

        // A receipt can be in AP's persisted index but absent from this native
        // save's money/inventory snapshot. Recover it once using its marker.
        EnqueueMissingAPConsumableReceipts();

        // Some AP softlocks are not item grant failures.
        // They happen because the player already owns the required item before the vanilla quest reaches
        // the step that expects it. I only fix the blocked step here so the rest of the quest can continue normally.
        TryReconcileKnownQuestSoftlocks(sourceTag);
        EnqueueRequiredStartingItems();

        // v0.1.7: retry basic control setup after save readiness even if there
        // are no item receipts. Bike startup may precede manager initialization.
        TryEnsureParryUnlockedOnce(sourceTag);

        if (PendingItemQueue.Count == 0)
        {
            if (VerboseDiagnostics) LogInfo($"{sourceTag}: no pending items to process.");
            return;
        }

        IsProcessingQueue = true;

        try
        {
            if (VerboseDiagnostics) LogInfo($"{sourceTag}: starting queue processing. Count={PendingItemQueue.Count}");
            if (VerboseDiagnostics) LogWeaponInventorySnapshot($"{sourceTag} BEFORE");

            Queue<PendingItem> remainingQueue = new Queue<PendingItem>();
            // A large starting inventory can fill the entire activity log in
            // one frame. Group the ingredient lines and keep Jakob's notice
            // visible after the batch. Each grant still has its own receipt.
            Dictionary<long, (string name, int count)> ingredients = null;
            List<string> waitingForJakob = null;

            while (PendingItemQueue.Count > 0)
            {
                PendingItem item = PendingItemQueue.Dequeue();

                try
                {
                    item.ResetPresentationQueued();
                    ActiveAPGrantPresentationItem = item;

                    bool granted;
                    try
                    {
                        granted = TryGrantPendingItem(item, sourceTag);
                    }
                    finally
                    {
                        ActiveAPGrantPresentationItem = null;
                    }

                    if (granted)
                    {
                        QueueReceivedItemPresentationIfNeeded(item);

                        // Puppy Gifts are themselves a configurable victory
                        // category, so a successful AP gift grant can complete
                        // the seed even without another location check firing.
                        if (item.Kind == ItemKind.PuppyTreat)
                        {
                            EvaluateAPGoalCompletion(
                                sourceTag + "/PuppyGiftGrant/" + item.Id
                            );
                        }

                        // Repair older saves that already triggered the alarm without the pistol.
                        // Queue the missing Pistol now so this pass can deliver it too.
                        if (item.Kind == ItemKind.Weapon &&
                            item.Id != "I_W_PISTOL")
                        {
                            EnqueueRequiredStartingItems();
                        }

                        LaikaMod.LogInfo($"{sourceTag}: grant succeeded -> {item}");

                        if (item.Kind == ItemKind.KeyItem && item.Id == "I_DICTIONARY")
                        {
                            TryRecoverMagicalBookLocation(sourceTag);
                        }

                        if (item.Kind == ItemKind.RecipeBuff) continue; // GrantRecipeBuff already describes the effect.

                        bool isReconcileRestore =
                            sourceTag != null &&
                            (
                                sourceTag.Contains("APSceneReconcile") ||
                                sourceTag.Contains("AP Reconcile") ||
                                sourceTag.Contains("WeaponsOverlayInitializeQueueProcess")
                            );

                        if (isReconcileRestore)
                        {
                            LaikaMod.LogInfo($"{sourceTag}: restored AP item silently without duplicate overlay popup -> {item.DisplayName}");
                        }
                        else if (item.Kind == ItemKind.Ingredient)
                        {
                            if (ingredients == null)
                                ingredients = new Dictionary<long, (string name, int count)>();
                            ingredients.TryGetValue(item.ApItemId, out var previous);
                            ingredients[item.ApItemId] = (item.DisplayName, previous.count + item.Amount);
                        }
                        else
                        {
                            LaikaMod.AnnounceAPActivity(
                                LaikaMod.BuildGrantedOverlayLine(item.DisplayName, item.ApItemId)
                            );
                        }
                    }
                    else
                    {
                        DiscardCapturedGrantPresentation(item);

                        if (ShouldKeepPendingAfterFailedGrant(item, sourceTag))
                        {
                            remainingQueue.Enqueue(item);
                            if (VerboseDiagnostics) LaikaMod.LogInfo($"{sourceTag}: deferred grant kept pending -> {item}");
                            string noticeKey = item.Id + "|" + item.DisplayName;

                            if (DeferredUpgradeNoticesShown.Add(noticeKey))
                            {
                                LogInfo("Pending delivery: " + item.DisplayName +
                                    (item.Kind == ItemKind.WeaponUpgrade ? ". Waiting for its weapon." :
                                     item.Kind == ItemKind.Weapon && !CompletedFlag("G_GUN_RECEIVED") ?
                                         ". Waiting for Jakob's handoff so the tutorial alarm starts normally." :
                                         ". Will retry when ready."));
                                if (item.Kind == ItemKind.WeaponUpgrade)
                                    LaikaMod.AnnounceAPWarning($"[AP] Holding upgrade until weapon is owned: {item.DisplayName}");
                                else if (item.Kind == ItemKind.Weapon && !CompletedFlag("G_GUN_RECEIVED"))
                                {
                                    if (waitingForJakob == null) waitingForJakob = new List<string>();
                                    waitingForJakob.Add(item.DisplayName);
                                }
                                else
                                    LaikaMod.AnnounceAPWarning($"[AP] Item delivery is pending and will be retried: {item.DisplayName}");
                            }
                        }
                        else
                        {
                            LaikaMod.LogWarning($"{sourceTag}: grant failed -> {item}");
                            LaikaMod.AnnounceAPWarning($"[AP] Failed to grant: {item.DisplayName}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    ActiveAPGrantPresentationItem = null;
                    DiscardCapturedGrantPresentation(item);
                    LogError($"{sourceTag}: exception while processing {item}:\n{ex}");
                    remainingQueue.Enqueue(item);
                }
            }

            PendingItemQueue = remainingQueue;
            if (ingredients != null)
            {
                foreach (var pair in ingredients)
                {
                    var entry = pair.Value;
                    string label = entry.count > 1 ? $"{entry.name} x{entry.count}" : entry.name;
                    AnnounceAPActivity(BuildGrantedOverlayLine(label, pair.Key));
                }
            }
            if (waitingForJakob != null)
                AnnounceAPActivity($"[AP] {string.Join(", ", waitingForJakob)} will arrive when Jakob gives you your first weapon.");

            if (VerboseDiagnostics) LogWeaponInventorySnapshot($"{sourceTag} AFTER");
            if (VerboseDiagnostics) LogInfo($"{sourceTag}: queue processing finished. Remaining={PendingItemQueue.Count}");
        }
        finally
        {
            IsProcessingQueue = false;
        }
    }

    internal static bool ShouldKeepPendingAfterFailedGrant(PendingItem item, string sourceTag)
    {
        if (item == null)
            return false;

        if (item.Kind == ItemKind.RecipeBuff)
            return SessionState?.APEnabled == true && item.ReceivedSessionIdentity == SessionState.SessionIdentityKey;

        if (item.Kind == ItemKind.Currency)
        {
            return Singleton<EconomyManager>.Instance == null ||
                (item.ReceivedItemIndex >= 0 && SessionState != null &&
                 item.ReceivedSessionIdentity == SessionState.SessionIdentityKey);
        }

        if (item.Kind == ItemKind.Ingredient || item.Kind == ItemKind.Material)
        {
            return Singleton<InventoryManager>.Instance == null ||
                (item.ReceivedItemIndex >= 0 && SessionState != null &&
                 item.ReceivedSessionIdentity == SessionState.SessionIdentityKey);
        }

        if (item.Kind == ItemKind.MapUnlock)
        {
            var progressionManager = MonoSingleton<ProgressionManager>.Instance;
            return progressionManager == null || progressionManager.ProgressionData == null;
        }

        if (item.Kind == ItemKind.KeyItem || item.Kind == ItemKind.PuppyTreat)
        {
            return Singleton<InventoryManager>.Instance == null;
        }

        if (item.Kind == ItemKind.Collectible)
        {
            return Singleton<CassettesManager>.Instance == null;
        }

        if (item.Kind == ItemKind.Weapon)
            return SessionState != null && SessionState.APEnabled &&
                (!CompletedFlag("G_GUN_RECEIVED") || Singleton<WeaponsInventory>.Instance == null);

        if (item.Kind == ItemKind.Capacity)
            return SessionState != null && SessionState.APEnabled && !WorldOptions.ZootZoeyLegacy;

        if (item.Kind != ItemKind.WeaponUpgrade)
            return false;

        var weaponsInventory = Singleton<WeaponsInventory>.Instance;
        if (weaponsInventory == null)
            return true;

        var itemLoader = Singleton<ItemDataLoader>.Instance;
        if (itemLoader == null)
            return true;

        ItemDataWeapon weaponData = itemLoader.FindWeapon(item.Id);
        if (weaponData == null)
        {
            LogWarning($"{sourceTag}: not deferring weapon upgrade because FindWeapon({item.Id}) returned null.");
            return false;
        }

        return !weaponsInventory.HasWeapon(item.Id);
    }
}
