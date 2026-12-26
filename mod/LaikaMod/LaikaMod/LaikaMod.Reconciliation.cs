using Laika.Cassettes;
using Laika.Inventory;
using Laika.Persistence;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

public partial class LaikaMod
{
    // v0.1.7: Restore missing permanent AP state, preserve consumed quest items
    // and learned recipes, and defer upgrades until their weapon exists.
    // AP reconciliation helpers.
    // These restore important AP-owned state after scene loads, reconnects, save reloads,
    // or manager initialization timing issues.
    internal static bool IsImportantReconcileKind(ItemKind kind)
    {
        switch (kind)
        {
            case ItemKind.Weapon:
            case ItemKind.WeaponUpgrade:
            case ItemKind.Capacity:
            case ItemKind.KeyItem:
            case ItemKind.PuppyTreat:
            case ItemKind.Collectible:
            case ItemKind.MapUnlock:
                return true;

            default:
                return false;
        }
    }

    internal static bool TryBuildMissingImportantReconcileItem(PendingItem expectedItem, out PendingItem missingItem)
    {
        missingItem = null;

        if (expectedItem == null)
            return false;

        try
        {
            switch (expectedItem.Kind)
            {
                case ItemKind.Weapon:
                    return TryBuildMissingWeaponReconcileItem(expectedItem, out missingItem);

                case ItemKind.Capacity:
                    int current;
                    if (WorldOptions.ZootZoeyLegacy || !ReadCapacity(expectedItem.Id, out current) ||
                        current >= CapacityTarget(expectedItem.Id, expectedItem.Amount)) return false;
                    missingItem = expectedItem;
                    return true;

                case ItemKind.WeaponUpgrade:
                    return TryBuildMissingWeaponUpgradeReconcileItem(expectedItem, out missingItem);

                case ItemKind.KeyItem:
                case ItemKind.PuppyTreat:
                    return TryBuildMissingInventoryReconcileItem(expectedItem, out missingItem);

                case ItemKind.Collectible:
                    return TryBuildMissingCassetteReconcileItem(expectedItem, out missingItem);

                case ItemKind.MapUnlock:
                    return TryBuildMissingMapUnlockReconcileItem(expectedItem, out missingItem);

                default:
                    return false;
            }
        }
        catch (Exception ex)
        {
            LogWarning($"TryBuildMissingImportantReconcileItem failed for {expectedItem}:\n{ex}");
            return false;
        }
    }

    private static bool TryBuildMissingWeaponReconcileItem(PendingItem expectedItem, out PendingItem missingItem)
    {
        missingItem = null;

        var weaponsInventory = Singleton<WeaponsInventory>.Instance;
        if (weaponsInventory == null)
            return false;

        if (weaponsInventory.HasWeapon(expectedItem.Id))
            return false;

        missingItem = new PendingItem(
            expectedItem.Kind,
            expectedItem.Id,
            1,
            expectedItem.DisplayName
        );

        return true;
    }

    private static bool TryBuildMissingWeaponUpgradeReconcileItem(PendingItem expectedItem, out PendingItem missingItem)
    {
        missingItem = null;

        var weaponsInventory = Singleton<WeaponsInventory>.Instance;
        if (weaponsInventory == null)
            return false;

        var itemLoader = Singleton<ItemDataLoader>.Instance;
        if (itemLoader == null)
            return false;

        ItemDataWeapon weaponData = itemLoader.FindWeapon(expectedItem.Id);
        if (weaponData == null)
            return false;

        bool hasWeapon = weaponsInventory.HasWeapon(expectedItem.Id);

        // If AP sent the upgrade before the player owns/crafts the weapon,
        // keep it pending so it can apply later.
        if (!hasWeapon)
        {
            missingItem = new PendingItem(
                ItemKind.WeaponUpgrade,
                expectedItem.Id,
                expectedItem.Amount,
                expectedItem.DisplayName
            );

            if (VerboseDiagnostics) LogInfo($"AP RECONCILE: weapon upgrade still waiting for weapon -> {missingItem}");
            return true;
        }

        WeaponInstance weaponInstance = weaponsInventory.GetWeaponInstance(weaponData);
        if (weaponInstance == null)
            return false;

        int currentInternalLevel = weaponInstance.Level;
        int expectedUpgradeSteps = Math.Max(0, expectedItem.Amount);
        int targetInternalLevel = Math.Min(3, expectedUpgradeSteps);
        int missingUpgradeSteps = targetInternalLevel - currentInternalLevel;

        if (missingUpgradeSteps <= 0)
            return false;

        missingItem = new PendingItem(
            ItemKind.WeaponUpgrade,
            expectedItem.Id,
            missingUpgradeSteps,
            expectedItem.DisplayName
        );

        LogInfo($"AP RECONCILE: weapon upgrade missing levels -> {missingItem}");
        return true;
    }

    private static bool TryBuildMissingInventoryReconcileItem(PendingItem expectedItem, out PendingItem missingItem)
    {
        missingItem = null;

        // Only server-received items reach this recovery path. A learned
        // recipe is satisfied even after the blacksmith removes its paper item.
        if (expectedItem != null && HasLearnedWeaponBlueprint(expectedItem.Id))
            return false;

        if (expectedItem != null && expectedItem.Id == "I_MAYA_PENDANT")
        {
            if (HasProgressionFlag("G_FREE_TELEPORTS_UNLOCKED"))
                return false;
        }

        if (WasVanillaConsumedAPItem(expectedItem.Kind, expectedItem.Id))
        {
            if (VerboseDiagnostics) LogInfo(
                $"AP RECONCILE: not restoring {expectedItem.Id} because vanilla consumed this AP item."
            );

            return false;
        }

        // Rebuild the receipt flag for an older slot even when the temporary
        // physical flower is already in inventory. Never infer a delivery from it.
        if (expectedItem.Kind == ItemKind.KeyItem && expectedItem.Id == "I_PUPPY_FLOWER" &&
            SessionState != null && !SessionState.HeartglazeFlowerReceivedFromAP)
        {
            missingItem = expectedItem;
            return true;
        }

        if (expectedItem.Kind == ItemKind.KeyItem && IsHarpoonPieceId(expectedItem.Id))
        {
            if (WasHarpoonPieceReceivedFromAP(expectedItem.Id))
            {
                if (VerboseDiagnostics) LogInfo(
                    $"AP RECONCILE: deferred harpoon piece already recorded from AP, not restoring to vanilla inventory yet -> {expectedItem.Id}"
                );

                return false;
            }
        }

        var inventory = Singleton<InventoryManager>.Instance;
        if (inventory == null)
            return false;

        bool alreadyOwned = false;

        try
        {
            alreadyOwned = inventory.HasItem(expectedItem.Id);
        }
        catch
        {
            alreadyOwned = inventory.GetItemAmount(expectedItem.Id) > 0;
        }

        if (alreadyOwned)
            return false;

        missingItem = new PendingItem(
            expectedItem.Kind,
            expectedItem.Id,
            1,
            expectedItem.DisplayName
        );

        return true;
    }

    private static bool TryBuildMissingCassetteReconcileItem(PendingItem expectedItem, out PendingItem missingItem)
    {
        missingItem = null;

        var cassettesManager = Singleton<CassettesManager>.Instance;
        if (cassettesManager == null)
            return false;

        if (cassettesManager.HasCassette(expectedItem.Id))
            return false;

        missingItem = new PendingItem(
            ItemKind.Collectible,
            expectedItem.Id,
            1,
            expectedItem.DisplayName
        );

        return true;
    }

    private static bool TryBuildMissingMapUnlockReconcileItem(PendingItem expectedItem, out PendingItem missingItem)
    {
        missingItem = null;

        if (expectedItem == null || string.IsNullOrEmpty(expectedItem.Id))
            return false;

        // Existing visuals are refreshed in one pass per reconciliation.
        if (HasAPMapUnlock(expectedItem.Id)) return false;

        missingItem = new PendingItem(
            ItemKind.MapUnlock,
            expectedItem.Id,
            1,
            expectedItem.DisplayName
        );

        return true;
    }

    // Recover the book location only after its vanilla purchase dialogue.
    // The saved dialogue flag also supports reconnects and older saves.
    internal static void TryRecoverMagicalBookLocation(string sourceTag)
    {
        try
        {
            if (SessionState == null || !SessionState.APEnabled)
                return;

            if (ArchipelagoClientManager.Instance == null ||
                !ArchipelagoClientManager.Instance.IsConnected)
            {
                return;
            }

            var progression = MonoSingleton<ProgressionManager>.Instance;

            if (progression == null ||
                progression.ProgressionData == null ||
                !progression.ProgressionData.GetAchievementCompleted(
                    "D_A_Dictionary_Bought"))
            {
                return;
            }

            const string itemId = "I_DICTIONARY";

            if (!HasReceivedAPItem(ItemKind.KeyItem, itemId))
                return;

            if (!InventoryHasItemSafe(itemId) &&
                !WasVanillaConsumedAPItem(ItemKind.KeyItem, itemId))
            {
                return;
            }

            APLocationDefinition definition;

            if (!TryGetLocationDefinition(itemId, out definition) ||
                definition.Category != "KeyItem" ||
                HasLocationBeenSent(definition.LocationId))
            {
                return;
            }

            TrySendLocationCheck(
                definition,
                sourceTag + "/MagicalBookDialogueRecovery",
                false
            );
        }
        catch (Exception ex)
        {
            LogWarning(
                sourceTag + ": Magical Book location recovery failed:\n" + ex
            );
        }
    }

    internal static void ScheduleShotgunQuestReconcile(string sourceTag)
    {
        EnsureCoroutineRunner();

        if (CoroutineRunner == null)
        {
            LogWarning($"{sourceTag}: could not schedule shotgun quest reconcile because CoroutineRunner is null.");
            return;
        }

        CoroutineRunner.StartCoroutine(ShotgunQuestReconcileCoroutine(sourceTag));
    }

    private static System.Collections.IEnumerator ShotgunQuestReconcileCoroutine(string sourceTag)
    {
        yield return null;
        TryReconcileKnownQuestSoftlocks(sourceTag + "/Frame1");

        yield return new WaitForSecondsRealtime(0.15f);
        TryReconcileKnownQuestSoftlocks(sourceTag + "/Delay015");

        yield return new WaitForSecondsRealtime(0.5f);
        TryReconcileKnownQuestSoftlocks(sourceTag + "/Delay050");
    }

    internal static void ScheduleSceneLoadedAPReconcile(string sourceTag)
    {
        EnsureCoroutineRunner();

        if (CoroutineRunner == null)
        {
            LogWarning($"{sourceTag}: could not schedule scene-load AP reconcile because CoroutineRunner is null.");
            return;
        }

        CoroutineRunner.StartCoroutine(SceneLoadedAPReconcileCoroutine(sourceTag));
    }

    private static System.Collections.IEnumerator SceneLoadedAPReconcileCoroutine(string sourceTag)
    {
        yield return null;
        yield return null;

        if (ArchipelagoClientManager.Instance != null && ArchipelagoClientManager.Instance.IsConnected)
        {
            ArchipelagoClientManager.Instance.ForceReconcileReceivedItems(sourceTag + "/Frame2");
        }

        yield return new WaitForSecondsRealtime(0.25f);

        if (ArchipelagoClientManager.Instance != null && ArchipelagoClientManager.Instance.IsConnected)
        {
            ArchipelagoClientManager.Instance.ForceReconcileReceivedItems(sourceTag + "/Delay025");
        }

        yield return new WaitForSecondsRealtime(1.0f);

        if (ArchipelagoClientManager.Instance != null && ArchipelagoClientManager.Instance.IsConnected)
        {
            ArchipelagoClientManager.Instance.ForceReconcileReceivedItems(sourceTag + "/Delay100");
        }
    }

    internal static void RememberAPMapUnlock(string mapAreaId)
    {
        if (SessionState == null || string.IsNullOrEmpty(mapAreaId))
            return;

        if (SessionState.APUnlockedMapAreaIds == null)
            SessionState.APUnlockedMapAreaIds = new List<string>();

        if (!SessionState.APUnlockedMapAreaIds.Contains(mapAreaId))
        {
            SessionState.APUnlockedMapAreaIds.Add(mapAreaId);
            SaveSessionState();

            LogInfo($"AP MAP STATE: remembered AP map unlock {mapAreaId}.");
        }
    }

    internal static bool HasAPMapUnlock(string mapAreaId)
    {
        if (SessionState == null || string.IsNullOrEmpty(mapAreaId))
            return false;

        if (SessionState.APUnlockedMapAreaIds == null)
            return false;

        return SessionState.APUnlockedMapAreaIds.Contains(mapAreaId);
    }

    private static readonly FieldInfo MapVisualId = typeof(MapArea).GetField(
        "mapAreaID", BindingFlags.Instance | BindingFlags.NonPublic);

    internal static void RefreshMapAreaVisuals(string mapAreaId, HashSet<string> refreshBatch = null)
    {
        try
        {
            if (refreshBatch == null && string.IsNullOrWhiteSpace(mapAreaId)) return;
            if (MapVisualId == null)
            {
                LogWarningOccasionally("map-id", "Map refresh unavailable. Game field MapArea.mapAreaID was not found.");
                return;
            }
            int found = 0;
            foreach (var area in UnityEngine.Object.FindObjectsOfType<MapArea>(true))
            {
                if (area == null) continue;
                string id = MapVisualId.GetValue(area) as string;
                if (refreshBatch != null ? !refreshBatch.Contains(id) :
                    !string.Equals(id, mapAreaId, StringComparison.OrdinalIgnoreCase)) continue;
                found++;
                if (!area.gameObject.activeSelf) area.gameObject.SetActive(true);
                area.Enable(true);
            }
            if (VerboseDiagnostics || (MapVisibilityDiagnostics != null && MapVisibilityDiagnostics.Value))
                LogInfo("Map refresh: " + found + " visuals for " + (mapAreaId ?? "received maps") + ".");
        }
        catch (Exception ex) { LogWarning("Map refresh failed for " + (mapAreaId ?? "received maps") + ": " + ex); }
    }
}
