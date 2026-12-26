using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

public partial class ArchipelagoClientManager
{
    private bool waitingForGameplayItemDelivery;

    // v0.1.7: Wait for a loaded gameplay save before advancing receipt indexes.
    // Authoritative received upgrade totals avoid reconciliation double upgrades.
    // Received item handling and reconciliation.
    // Processes AP ReceivedItems packets and restores important AP state after reconnects or scene loads.
    public void PumpReceivedItems()
    {

        if (session == null)
        {
            LaikaMod.LogInfo("AP ITEMS: skipped because session is null.");
            return;
        }

        if (LaikaMod.SessionState == null || LaikaMod.SessionState.Connection == null)
        {
            LaikaMod.LogWarning("AP ITEMS: skipped because SessionState.Connection is null.");
            return;
        }

        if (!LaikaMod.SessionState.Connection.IsAuthenticated)
        {
            LaikaMod.LogInfo("AP ITEMS: skipped because client is not authenticated.");
            return;
        }

        // Do not even advance LastProcessedReceivedItemIndex at the title screen
        // or during save loading. Queue-only gating would still lose consumables
        // when BindToGameSaveSlot clears runtime grants for the selected save.
        if (!LaikaMod.CanProcessAPItems())
        {
            if (!waitingForGameplayItemDelivery)
            {
                waitingForGameplayItemDelivery = true;
                LaikaMod.LogInfo("AP ITEMS: waiting for a fully loaded gameplay save; received index unchanged.");
            }
            return;
        }

        if (waitingForGameplayItemDelivery)
        {
            waitingForGameplayItemDelivery = false;
            LaikaMod.LogInfo("AP ITEMS: gameplay save ready; resuming received-item delivery.");
        }

        try
        {
            // Capture the old index once when upgrading an existing AP save.
            // It must not drift forward each time an older checkpoint is loaded.
            if (LaikaMod.EnsureAPConsumableJournal() == null)
                return;

            var allItems = session.Items.AllItemsReceived;
            if (allItems == null)
            {
                LaikaMod.LogWarning("AP ITEMS: AllItemsReceived is null.");
                return;
            }

            int nextIndex = Math.Max(0, LaikaMod.SessionState.LastProcessedReceivedItemIndex);

            if (nextIndex > allItems.Count)
            {
                // The server's initial item list can still be arriving. A true
                // room change resets the cursor at login, never in the pump.
                LaikaMod.LogWarningOccasionally("items-short",
                    $"Items paused. Server list has {allItems.Count} entries, save has processed {nextIndex}. Waiting for sync to prevent duplicates.");
                return;
            }

            if (nextIndex >= allItems.Count)
            {
                if (!LaikaMod.HasReconciledReceivedItemsThisConnection)
                {
                    LaikaMod.HasReconciledReceivedItemsThisConnection = true;
                    ReconcileImportantReceivedItems(allItems);
                    LaikaMod.ProcessPendingItemQueue("AP Reconcile");
                }
                return;
            }

            for (int i = nextIndex; i < allItems.Count; i++)
            {
                object receivedItem = allItems[i];
                if (receivedItem == null)
                {
                    LaikaMod.LogWarning($"AP ITEMS: received null item at index {i}");
                    LaikaMod.UpdateLastProcessedReceivedItemIndex(i + 1);
                    continue;
                }

                long apItemId = ReadLongProperty(receivedItem, "ItemId", "Item");
                string itemName = ReadStringProperty(receivedItem, "ItemName", "Name");
                string playerName = ReadStringProperty(receivedItem, "PlayerName", "Player");

                LaikaMod.LogInfo(
                    $"AP ITEMS: raw received item -> index={i}, apItemId={apItemId}, itemName={itemName}, player={playerName}"
                );

                PendingItem pendingItem;
                if (LaikaMod.TryCreatePendingItemFromApItemId(apItemId, out pendingItem))
                {
                    pendingItem.SetApItemId(apItemId);
                    if (pendingItem.Kind == ItemKind.Capacity)
                    {
                        // Store an absolute tier. Replaying a packet or restoring an
                        // earlier native checkpoint must never stack another slot.
                        for (int previous = 0; previous < i; previous++)
                            if (ReadLongProperty(allItems[previous], "ItemId", "Item") == apItemId)
                                pendingItem.AddAmount(1);
                    }

                    if (LaikaMod.IsSaveTrackedConsumable(pendingItem.Kind) &&
                        !LaikaMod.TryRememberAPConsumableReceipt(pendingItem, i))
                    {
                        // Do not acknowledge a consumable receipt before its
                        // recoverable history has been written successfully.
                        return;
                    }

                    string receivedLocationName = ReadStringProperty(receivedItem, "LocationName", "locationName");
                    if (string.IsNullOrWhiteSpace(receivedLocationName))
                    {
                        long receivedLocationId = ReadLongProperty(receivedItem, "Location", "location", "LocationId", "locationId");
                        if (receivedLocationId > 0)
                        {
                            APLocationDefinition locationDefinition;
                            if (LaikaMod.TryGetLocationDefinition(receivedLocationId, out locationDefinition))
                            {
                                receivedLocationName = locationDefinition.DisplayName;
                            }
                        }
                    }

                    // Keep the AP sender/location attached to this concrete received item.
                    // Reconcile-created PendingItems intentionally do not have this metadata,
                    // which prevents old/restored items from showing fresh presentation popups.
                    pendingItem.SetReceiveMetadata(playerName, receivedLocationName);

                    if (LaikaMod.VerboseDiagnostics) LaikaMod.LogInfo($"AP ITEMS: mapped AP item id {apItemId} -> {pendingItem}");

                    LaikaMod.EnqueueItem(pendingItem);

                    string receiveLine = LaikaMod.BuildReceivedFromOtherPlayerOverlayLine(
                        pendingItem.DisplayName,
                        apItemId,
                        playerName,
                        receivedLocationName
                    );

                    LaikaMod.AnnounceAPActivity(receiveLine);
                }
                else
                {
                    LaikaMod.LogWarning(
                        $"AP ITEMS: no mapping found for AP item id {apItemId}, itemName={itemName}, player={playerName}"
                    );
                    LaikaMod.AnnounceAPWarning($"[AP] Unmapped item: {itemName} ({apItemId})");
                }

                LaikaMod.UpdateLastProcessedReceivedItemIndex(i + 1);
            }

            if (!LaikaMod.HasReconciledReceivedItemsThisConnection)
            {
                LaikaMod.HasReconciledReceivedItemsThisConnection = true;
                ReconcileImportantReceivedItems(allItems);
            }

            if (LaikaMod.VerboseDiagnostics) LaikaMod.LogInfo("AP ITEMS: handing queued items to ProcessPendingItemQueue.");
            LaikaMod.ProcessPendingItemQueue("AP ReceivedItems");
            if (LaikaMod.VerboseDiagnostics) LaikaMod.LogInfo("AP ITEMS: ProcessPendingItemQueue completed.");
        }
        catch (Exception ex)
        {
            LaikaMod.LogError($"AP ITEMS: PumpReceivedItems failed:\n{ex}");
            LaikaMod.AnnounceAPError("[AP] Error while processing received items.");
        }
    }

    // Reconciliation may have applied an upgrade before its raw receipt was
    // processed. Use the authoritative received total to avoid applying it twice.
    internal bool TryGetReceivedWeaponUpgradeTarget(string weaponId, out int target)
    {
        target = 0;
        if (!IsConnected || session == null || session.Items == null ||
            session.Items.AllItemsReceived == null)
            return false;
        try
        {
            foreach (object received in session.Items.AllItemsReceived)
            {
                if (received == null)
                    continue;
                PendingItem mapped;
                long id = ReadLongProperty(received, "ItemId", "Item");
                if (LaikaMod.TryCreatePendingItemFromApItemId(id, out mapped) &&
                    mapped.Kind == ItemKind.WeaponUpgrade && mapped.Id == weaponId)
                {
                    target = Math.Min(3, target + Math.Max(0, mapped.Amount));
                    if (target == 3)
                        break;
                }
            }
            return target > 0;
        }
        catch (Exception ex)
        {
            LaikaMod.LogWarning("AP upgrade target lookup failed:\n" + ex);
            target = 0;
            return false;
        }
    }

    public void ForceReconcileReceivedItems(string sourceTag)
    {
        if (!LaikaMod.CanProcessAPItems())
            return;

        try
        {
            if (session == null || session.Items == null)
            {
                LaikaMod.LogInfo($"{sourceTag}: AP reconcile skipped because session/items are not ready.");
                return;
            }

            var allItems = session.Items.AllItemsReceived;

            if (allItems == null)
            {
                LaikaMod.LogInfo($"{sourceTag}: AP reconcile skipped because AllItemsReceived is null.");
                return;
            }

            if (LaikaMod.VerboseDiagnostics) LaikaMod.LogInfo($"{sourceTag}: forcing AP received-item reconciliation after scene/inventory reload.");

            // Preserve the source player and one presentation for live mail during a transition.
            if (LaikaMod.SessionState.LastProcessedReceivedItemIndex < allItems.Count)
                PumpReceivedItems();
            ReconcileImportantReceivedItems(allItems);
            LaikaMod.ProcessPendingItemQueue(sourceTag + "/APSceneReconcile");
        }
        catch (Exception ex)
        {
            LaikaMod.LogWarning($"{sourceTag}: ForceReconcileReceivedItems failed:\n{ex}");
        }
    }

    private void ReconcileImportantReceivedItems(System.Collections.IEnumerable allItems)
    {
        try
        {
            if (allItems == null)
                return;

            Dictionary<string, PendingItem> totalsByKindAndId = new Dictionary<string, PendingItem>();

            foreach (object receivedItem in allItems)
            {
                if (receivedItem == null)
                    continue;

                long apItemId = ReadLongProperty(receivedItem, "ItemId", "Item");

                PendingItem pendingItem;
                if (!LaikaMod.TryCreatePendingItemFromApItemId(apItemId, out pendingItem))
                    continue;

                if (!LaikaMod.IsImportantReconcileKind(pendingItem.Kind))
                    continue;

                string key = pendingItem.Kind + "|" + pendingItem.Id;

                PendingItem existing;
                if (totalsByKindAndId.TryGetValue(key, out existing))
                {
                    existing.AddAmount(pendingItem.Amount);
                }
                else
                {
                    totalsByKindAndId[key] = new PendingItem(
                        pendingItem.Kind,
                        pendingItem.Id,
                        pendingItem.Amount,
                        pendingItem.DisplayName
                    );
                }
            }

            HashSet<string> maps = null;
            foreach (PendingItem expectedItem in totalsByKindAndId.Values)
            {
                if (expectedItem.Kind == ItemKind.MapUnlock && LaikaMod.HasAPMapUnlock(expectedItem.Id))
                {
                    if (maps == null) maps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    maps.Add(expectedItem.Id);
                    continue;
                }
                // A raw delivery (including a deferred upgrade) already in
                // flight takes priority over its reconstructed counterpart.
                if (LaikaMod.PendingItemQueue.Any(item => item != null &&
                    item.Kind == expectedItem.Kind && item.Id == expectedItem.Id)) continue;
                PendingItem missingItem;
                if (!LaikaMod.TryBuildMissingImportantReconcileItem(expectedItem, out missingItem))
                    continue;

                LaikaMod.EnqueueItem(missingItem);
                LaikaMod.LogInfo($"Restoring {missingItem.DisplayName} from AP history ({missingItem.Id}).");
            }
            if (maps != null) LaikaMod.RefreshMapAreaVisuals(null, maps);
        }
        catch (Exception ex)
        {
            LaikaMod.LogWarning($"AP RECONCILE: failed:\n{ex}");
        }
    }

    private void ImportServerCheckedLocations()
    {
        try
        {
            if (session == null || LaikaMod.SessionState == null)
                return;

            if (LaikaMod.SessionState.SentLocationIds == null)
                LaikaMod.SessionState.SentLocationIds = new List<long>();

            object locationsHelper = TryReadObjectProperty(session, "Locations");

            if (locationsHelper == null)
            {
                LaikaMod.LogWarning("AP CHECKS: session.Locations was null, could not import server checked locations.");
                return;
            }

            object checkedLocationsObject = TryReadObjectPropertyOrField(
                locationsHelper,
                "CheckedLocations",
                "AllLocationsChecked",
                "CheckedLocationIds",
                "Checked"
            );

            IEnumerable checkedLocations = checkedLocationsObject as IEnumerable;

            if (checkedLocations == null)
            {
                LaikaMod.LogWarning(
                    $"AP CHECKS: could not import server checked locations. Locations helper type={locationsHelper.GetType().FullName}"
                );
                return;
            }

            int imported = 0;

            foreach (object rawLocationId in checkedLocations)
            {
                if (rawLocationId == null)
                    continue;

                long locationId = Convert.ToInt64(rawLocationId);

                if (!LaikaMod.SessionState.SentLocationIds.Contains(locationId))
                {
                    LaikaMod.SessionState.SentLocationIds.Add(locationId);
                    imported++;
                }
            }

            if (imported > 0)
                LaikaMod.SaveSessionState();

            LaikaMod.LogInfo(
                $"AP CHECKS: imported {imported} already-checked server locations. " +
                $"Local sent cache now has {LaikaMod.SessionState.SentLocationIds.Count} checks."
            );
        }
        catch (Exception ex)
        {
            LaikaMod.LogWarning($"AP CHECKS: failed to import server checked locations:\n{ex}");
        }
    }
}
