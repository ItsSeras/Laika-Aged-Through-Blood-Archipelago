using Laika.Cassettes;
using Laika.Inventory;
using Laika.UI.InGame.Inventory;
using System;
using System.Collections.Generic;
using System.Data;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

public partial class LaikaMod
{
    // Separate from the connection-status Text so goal rows can stay white/green
    // without inheriting the connection state's red/yellow/green tint.
    internal static Text DevOverlayGoalText;

    // v0.1.7: Monotonic timestamps are created per message. Overlay work is
    // capped at 10 Hz; the persistent 0.25-second item pump remains independent.
    // ===== Logging helpers =====
    // Monotonic elapsed time since this mod initializes, including pauses/title.
    // No Unity API: helpers can also be called by network callbacks.
    private static readonly System.Diagnostics.Stopwatch APLogClock =
        System.Diagnostics.Stopwatch.StartNew();

    internal static string FormatAPElapsedTime(TimeSpan elapsed)
    {
        long seconds = Math.Max(0L, (long)elapsed.TotalSeconds);
        if (seconds >= 3600L)
            return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "[{0:00}:{1:00}:{2:00}]", seconds / 3600L, (seconds / 60L) % 60L, seconds % 60L);
        return string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "[{0:00}:{1:00}]", seconds / 60L, seconds % 60L);
    }

    private static string TimestampAPMessage(string message)
    {
        return FormatAPElapsedTime(APLogClock.Elapsed) + " " + message;
    }

    // Internal diagnostics go to BepInEx; activity has its own overlay path.
    internal static void LogInfo(string message)
    {
        Log.LogInfo(TimestampAPMessage(message));
    }

    internal static void LogWarning(string message)
    {
        Log.LogWarning(TimestampAPMessage(message));
    }

    internal static void LogError(string message)
    {
        Log.LogError(TimestampAPMessage(message));
    }

    internal static bool WriteSupportSnapshot()
    {
        try
        {
            var state = SessionState;
            var client = ArchipelagoClientManager.Instance;
            if (state == null) return false;
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var controllers = MonoSingleton<PlayerControllersManager>.Instance;
            var dialogue = DialogueFSMLauncher.activeFSM;
            var journal = state.QuestCheckJournal;
            var pending = new List<string>();
            foreach (var item in PendingItemQueue)
                if (item != null) pending.Add(item.Id + " x" + item.Amount);
            LogInfo($"Support snapshot | Scene={scene.name}, save={ActiveSaveSlotIndex + 1}, AP={state.APEnabled}, " +
                $"connected={client != null && client.IsConnected}, matching login={client != null && client.QuestRecoveryConnectionMatches}, " +
                $"save ready={IsCheckRecoverySaveReady()}, items ready={CanProcessAPItems()}, " +
                $"checks={lastQuestRecoveryWarning ?? checkPauseReason ?? "no pause reported"}.");
            LogInfo("Controls=" + (controllers == null ? "unavailable" : controllers.BlockingFlags.ToString()) +
                ", dialogue=" + (dialogue == null ? "none" : dialogue.gameObject.name) +
                ", items processed=" + state.LastProcessedReceivedItemIndex +
                ", pending=" + (pending.Count == 0 ? "none" : string.Join(", ", pending)) +
                ", weapon mode=" + WorldOptions.WeaponMode + ", DeathLink=" + WorldOptions.DeathLinkEnabled + ".");
            if (state.APEnabled)
            {
                int bags, slots;
                LogInfo($"Puppy flower received={state.HeartglazeFlowerReceivedFromAP}, " +
                    $"pickup goal={CompletedFlag("Q_D_S_Flower_FindFlower")}, " +
                    $"quest closed={CompletedFlag("Q_D_S_Flower_COMPLETED")}, " +
                    $"harpoon receipts={state.HarpoonPiece1ReceivedFromAP}/{state.HarpoonPiece2ReceivedFromAP}, " +
                    $"tutorial gun={CompletedFlag("G_GUN_RECEIVED")}.");
                LogInfo($"Campfire recipes learned={CurrentRecipeCount}/{RecipeCount}, goal={WorldOptions.RecipeGoalAmount}, " +
                    $"checks={WorldOptions.RecipeChecks}, buffs={WorldOptions.RecipeBuffs}, random cooking={WorldOptions.RandomizeCookingBuffs}.");
                LogInfo($"Legacy shops={WorldOptions.ZootZoeyLegacy}, shrine checks={WorldOptions.TeleportShrineChecks}, " +
                    $"travel from map={WorldOptions.TeleportAnywhere}, free travel={CompletedFlag("G_FREE_TELEPORTS_UNLOCKED")}.");
                if (ReadCapacity("MONEYSACKS", out bags) && ReadCapacity("BIKEWEAPONS", out slots))
                    LogInfo($"Viscera bags={bags}/6, weapon slots={slots}/4.");
            }
            if (state.APEnabled && journal != null && journal.EarnedLocations != null &&
                client != null && client.QuestRecoveryConnectionMatches && journal.SaveSlot == ActiveSaveSlotIndex &&
                ArchipelagoClientManager.SameSession(journal.SessionIdentity, state.SessionIdentityKey))
            {
                var waiting = new List<string>();
                foreach (long id in journal.EarnedLocations)
                    if (!client.IsQuestCheckServerConfirmed(id))
                        waiting.Add(id + (client.HasRoomLocation(id) ? "" : " (absent from room)"));
                LogInfo("Recorded checks=" + journal.EarnedLocations.Count + ", saved=" + !journal.Dirty +
                    ", awaiting server=" + (waiting.Count == 0 ? "none" : string.Join(", ", waiting)) + ".");
            }
            LogEnemyGroups();
            return true;
        }
        catch (Exception ex) { LogWarning("Could not finish support snapshot: " + ex); return false; }
    }

    // This scene scan only runs on F7. Two enemies near one another can be
    // intentional. A shared live spawner is more useful evidence for a report.
    private static void LogEnemyGroups()
    {
        var seen = new HashSet<int>();
        var enemies = UnityEngine.Object.FindObjectsOfType<BasicEnemy>();
        int repeats = 0;
        foreach (var enemy in enemies)
        {
            if (enemy == null || enemy.Spawner == null) continue;
            var spawner = enemy.Spawner;
            if (seen.Add(spawner.GetInstanceID())) continue;
            ++repeats;
            if (repeats <= 5)
                LogInfo($"Shared enemy source {spawner.name} ({spawner.ID}) at {spawner.transform.position}.");
        }
        LogInfo($"Enemies in scene={enemies.Length}, distinct linked spawners={seen.Count}, extra links={repeats}.");
    }

    // Fixed-size, monotonic throttling for recurring failures only.
    private static readonly Dictionary<string, long> lastWarningAt = new Dictionary<string, long>();
    internal static void LogWarningOccasionally(string key, string message)
    {
        long now = APLogClock.ElapsedMilliseconds;
        lock (lastWarningAt)
        {
            long previous;
            if (lastWarningAt.TryGetValue(key, out previous) && now - previous < 30000) return;
            if (lastWarningAt.Count >= 256) lastWarningAt.Clear();
            lastWarningAt[key] = now;
        }
        LogWarning(message);
    }

    // Adds a player-facing AP activity line to the recent overlay.
    // This is intentionally separate from the normal debug logger so the recent overlay
    // only shows useful AP gameplay events instead of internal spam.
    internal static void AnnounceAPActivity(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        if (!ShouldShowAPActivityOverlay())
            return;

        EnsureDevOverlayCanvas();

        // v0.1.7: Keep elapsed time visually secondary; color only the timestamp
        // so event colors remain intact and file logs contain no UI color tags.
        OverlayLines.Enqueue("<color=#9AA3AD>" + FormatAPElapsedTime(APLogClock.Elapsed) + "</color> " + message);

        while (OverlayLines.Count > MaxOverlayLines)
            OverlayLines.Dequeue();

        ShowRecentLogOverlay = true;

        if (ActiveDevOverlayController != null)
            ActiveDevOverlayController.ResetRecentLogAutoHideTimer();

        RefreshDevOverlay();
    }

    internal static string ColorizeOverlayMessage(string hexColor, string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return string.Empty;

        if (string.IsNullOrWhiteSpace(hexColor))
            return message;

        return $"<color={hexColor}>{message}</color>";
    }

    internal static string OverlayColor(string hexColor, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        if (string.IsNullOrWhiteSpace(hexColor))
            return text;

        return $"<color={hexColor}>{text}</color>";
    }

    internal static bool IsLaikaApItemId(long itemId)
    {
        return ItemFactoriesByApId != null &&
               ItemFactoriesByApId.ContainsKey(itemId);
    }

    internal static string GetOverlayItemColorHex(long itemId, string apProvidedColorHex)
    {
        if (IsLaikaApItemId(itemId))
            return GetItemRarityColorHex(itemId);

        if (!string.IsNullOrWhiteSpace(apProvidedColorHex))
            return apProvidedColorHex;

        return "#FFFFFF";
    }

    internal static string GetItemRarityColorHex(long itemId)
    {
        // Progression, required for main route / major access.
        if (
            itemId == 1000L || // Dash
            itemId == 1001L || // Hook
            itemId == 1002L || // Maya's Pendant

            itemId == 1100L || // Shotgun weapon-mode unlock

            itemId == 1150L || // Rusty Spring, shotgun material
            itemId == 1160L    // Shotgun recipe / blueprint
        )
        {
            return "#C792EA"; // progression lavender
        }

        // Useful weapons, weapon upgrades, non-shotgun recipes/materials,
        // and useful quest/key items.
        if (
            (itemId >= 1101L && itemId <= 1140L) || // non-shotgun weapon unlocks
            (itemId >= 1110L && itemId <= 1114L) || // weapon upgrades
            (itemId >= 1151L && itemId <= 1153L) || // non-shotgun crafting materials
            (itemId >= 1161L && itemId <= 1163L) || // non-shotgun recipes
            (itemId >= 1165L && itemId <= 1201L)    // quest/key items not already caught above
        )
        {
            return "#FFD166"; // useful gold/yellow
        }

        // Puppy gifts.
        if (itemId >= 1900L && itemId <= 1906L)
            return "#FFB86C"; // puppy gift orange

        // Currency / filler / general resource.
        if (itemId == 2120L) return "#F6F77D"; // lemon yellow for cooking buffs
        if (itemId == 2100L || itemId == 2101L)
            return "#FFD166";

        if (itemId == 1907L || (itemId >= 2110L && itemId <= 2113L))
            return "#82AAFF"; // periwinkle blue

        // Ingredients.
        if (itemId >= 1950L && itemId <= 1964L)
            return "#2EC4B6"; // teal

        // Cassettes.
        if (itemId >= 1970L && itemId <= 1989L)
            return "#FF80AB"; // cassette pink

        // Map unlocks.
        if (itemId >= 2000L && itemId <= 2030L)
            return "#A3E635"; // lime/chartreuse

        return "#FFFFFF";
    }

    internal static string BuildCheckSentOverlayLine(
        string playerName,
        string itemName,
        long itemId,
        string locationName,
        string apProvidedItemColorHex = null)
    {
        string playerPart = OverlayColor("#C792EA", playerName);
        string verbPart = OverlayColor("#FFFFFF", " found their ");
        string itemPart = OverlayColor(GetOverlayItemColorHex(itemId, apProvidedItemColorHex), itemName);
        string locationPart = OverlayColor("#00E676", $" ({locationName})");

        return $"{playerPart}{verbPart}{itemPart}{locationPart}";
    }

    internal static string BuildFoundYourOwnItemOverlayLine(
        string itemName,
        long itemId,
        string locationName,
        string apProvidedItemColorHex = null)
    {
        string prefixPart = OverlayColor("#FFFFFF", "You found your ");
        string itemPart = OverlayColor(GetOverlayItemColorHex(itemId, apProvidedItemColorHex), itemName);
        string fromPart = OverlayColor("#FFFFFF", " from ");
        string locationPart = OverlayColor("#00E676", locationName + "!");

        return $"{prefixPart}{itemPart}{fromPart}{locationPart}";
    }

    internal static string BuildSentToOtherPlayerFromLocationOverlayLine(
        string senderName,
        string itemName,
        long itemId,
        string receiverName,
        string locationName,
        string apProvidedItemColorHex = null)
    {
        string senderPart = OverlayColor("#C792EA", senderName);
        string sentPart = OverlayColor("#FFFFFF", " sent ");
        string itemPart = OverlayColor(GetOverlayItemColorHex(itemId, apProvidedItemColorHex), itemName);
        string toPart = OverlayColor("#FFFFFF", " to ");
        string receiverPart = OverlayColor("#C792EA", receiverName);
        string fromPart = OverlayColor("#FFFFFF", " from ");
        string locationPart = OverlayColor("#00E676", locationName + "!");

        return $"{senderPart}{sentPart}{itemPart}{toPart}{receiverPart}{fromPart}{locationPart}";
    }

    internal static string BuildReceivedFromOtherPlayerOverlayLine(
        string itemName,
        long itemId,
        string senderName,
        string locationName,
        string apProvidedItemColorHex = null)
    {
        string localPlayerName =
            SessionState != null &&
            SessionState.Connection != null &&
            !string.IsNullOrWhiteSpace(SessionState.Connection.SlotName)
                ? SessionState.Connection.SlotName
                : null;

        bool isSelfSend =
            !string.IsNullOrWhiteSpace(localPlayerName) &&
            !string.IsNullOrWhiteSpace(senderName) &&
            string.Equals(localPlayerName, senderName, StringComparison.OrdinalIgnoreCase);

        string itemPart = OverlayColor(GetOverlayItemColorHex(itemId, apProvidedItemColorHex), itemName);

        if (isSelfSend)
        {
            string prefixPart = OverlayColor("#FFFFFF", "You found your ");
            string fromPart = OverlayColor("#FFFFFF", " from ");
            string locationPart = OverlayColor("#00E676", locationName + "!");

            return $"{prefixPart}{itemPart}{fromPart}{locationPart}";
        }

        string senderPart = OverlayColor("#C792EA", senderName);

        if (!string.IsNullOrWhiteSpace(locationName))
        {
            string prefixPart = OverlayColor("#FFFFFF", "You received ");
            string fromPart = OverlayColor("#FFFFFF", " from ");
            string atPart = OverlayColor("#FFFFFF", " at ");
            string locationPart = OverlayColor("#00E676", locationName + "!");

            return $"{prefixPart}{itemPart}{fromPart}{senderPart}{atPart}{locationPart}";
        }

        return
            OverlayColor("#FFFFFF", "You received ") +
            itemPart +
            OverlayColor("#FFFFFF", " from ") +
            senderPart +
            OverlayColor("#FFFFFF", "!");
    }

    internal static string BuildGrantedOverlayLine(string itemName, long itemId)
    {
        string prefixPart = OverlayColor("#00E676", "[AP] Granted: ");
        string itemPart = OverlayColor(GetItemRarityColorHex(itemId), itemName + ".");

        return $"{prefixPart}{itemPart}";
    }
    internal static string BuildItemReceivedOverlayLine(string itemName, long itemId, string senderName)
    {
        string prefixPart = OverlayColor("#FFFFFF", "[AP] Received ");
        string itemPart = OverlayColor(GetItemRarityColorHex(itemId), itemName);

        if (string.IsNullOrWhiteSpace(senderName))
        {
            string itemPeriodPart = OverlayColor(GetItemRarityColorHex(itemId), ".");
            return $"{prefixPart}{itemPart}{itemPeriodPart}";
        }

        string fromPart = OverlayColor("#FFFFFF", " from ");
        string senderPart = OverlayColor("#C792EA", senderName);
        string whitePeriodPart = OverlayColor("#FFFFFF", ".");

        return $"{prefixPart}{itemPart}{fromPart}{senderPart}{whitePeriodPart}";
    }

    internal static string BuildIncomingDeathLinkOverlayLine(
        string sourceName,
        string cause)
    {
        if (string.IsNullOrWhiteSpace(sourceName))
            sourceName = "Another player";

        // The original cause remains available in the DeathLink logs.
        // Use consistent player-facing wording regardless of sender format.
        return
            OverlayColor("#FF7B7B", "[AP] ") +
            OverlayColor("#C792EA", sourceName) +
            OverlayColor(
                "#FF7B7B",
                " died! Unfortunately, they are taking you with them."
            );
    }

    internal static void AnnounceIncomingAPDeathLink(
        string sourceName,
        string cause)
    {
        if (!ShouldShowAPActivityOverlay())
            return;

        AnnounceAPActivity(
            BuildIncomingDeathLinkOverlayLine(
                sourceName,
                cause
            )
        );
    }

    internal static void AnnounceAPInfo(string message)
    {
        if (!ShouldShowAPActivityOverlay())
            return;

        AnnounceAPActivity(ColorizeOverlayMessage("#FFFFFF", message));
    }

    internal static void AnnounceAPSuccess(string message)
    {
        if (!ShouldShowAPActivityOverlay())
            return;

        AnnounceAPActivity(ColorizeOverlayMessage("#7CFF7C", message));
    }

    internal static void AnnounceAPWarning(string message)
    {
        if (!ShouldShowAPActivityOverlay())
            return;

        AnnounceAPActivity(ColorizeOverlayMessage("#FFD166", message));
    }

    internal static void AnnounceAPError(string message)
    {
        if (!ShouldShowAPActivityOverlay())
            return;

        AnnounceAPActivity(ColorizeOverlayMessage("#FF7B7B", message));
    }

    internal static void AnnounceAPCheckSent(string message)
    {
        if (!ShouldShowAPActivityOverlay())
            return;

        AnnounceAPActivity(ColorizeOverlayMessage("#7FDBFF", message));
    }

    internal static void AnnounceAPItemReceived(string message)
    {
        if (!ShouldShowAPActivityOverlay())
            return;

        AnnounceAPActivity(ColorizeOverlayMessage("#C792EA", message));
    }

    internal static void AnnounceAPDeathLink(string message)
    {
        if (!ShouldShowAPActivityOverlay())
            return;

        AnnounceAPActivity(ColorizeOverlayMessage("#7FDBFF", message));
    }

    // Logs every ingredient ID the game has loaded.
    // This helps us discover real ingredient IDs for testing.
    internal static void LogAllIngredientIds()
    {
        // Grab the game's master item loader singleton.
        var loader = Singleton<ItemDataLoader>.Instance;

        // Safety check in case loader somehow isn't ready yet.
        if (loader == null)
        {
            LogWarning("ItemDataLoader is null.");
            return;
        }

        // Ask the game for every ingredient definition.
        var ingredients = loader.GetAllIngredientDatas();

        // Another safety check.
        if (ingredients == null)
        {
            LogWarning("GetAllIngredientDatas returned null.");
            return;
        }

        // Print how many ingredients exist total.
        LogInfo($"INGREDIENT LIST START: count={ingredients.Count}");

        // Loop through every ingredient.
        foreach (var ingredient in ingredients)
        {
            // Skip broken/null entries just in case.
            if (ingredient == null)
                continue;

            // Print the ingredient's internal ID.
            LogInfo($"INGREDIENT ID: {ingredient.id}");
        }

        LogInfo("INGREDIENT LIST END");
    }

    // Logs every cassette ID the game has loaded.
    // This helps us discover real cassette IDs for testing.
    internal static void LogAllCassetteIds()
    {
        // Grab the game's cassette data loader singleton.
        var loader = Singleton<CassettesDataLoader>.Instance;

        // Safety check in case loader is not ready yet.
        if (loader == null)
        {
            LogWarning("CassettesDataLoader is null.");
            return;
        }

        // Ask the game for all cassette IDs.
        var cassetteIds = loader.GetCassettesIds();

        // Another safety check.
        if (cassetteIds == null)
        {
            LogWarning("GetCassettesIds returned null.");
            return;
        }

        // Print how many cassettes exist total.
        LogInfo($"CASSETTE LIST START: count={cassetteIds.Count}");

        // Loop through every cassette ID.
        foreach (var cassetteId in cassetteIds)
        {
            if (string.IsNullOrEmpty(cassetteId))
                continue;

            LogInfo($"CASSETTE ID: {cassetteId}");
        }

        LogInfo("CASSETTE LIST END");
    }

    // Logs the current visible weapon inventory for debugging before/after queue processing.
    internal static void LogWeaponInventorySnapshot(string label)
    {
        var inventory = Singleton<WeaponsInventory>.Instance;

        if (inventory == null)
        {
            LogWarning($"{label}: WeaponsInventory is null.");
            return;
        }

        if (inventory.Weapons == null)
        {
            LogWarning($"{label}: Weapons list is null.");
            return;
        }

        StringBuilder sb = new StringBuilder();
        sb.Append($"WEAPON INVENTORY SNAPSHOT {label}: count={inventory.Weapons.Count}");

        foreach (var weapon in inventory.Weapons)
        {
            if (weapon == null)
                continue;

            sb.Append($" | {weapon.Id}");
        }

        LogInfo(sb.ToString());
    }

    internal static void ApplyDevOverlaySafeRootScale()
    {
        if (DevOverlaySafeRoot == null)
            return;

        float scaleX = UnityEngine.Screen.width / 2560f;
        float scaleY = UnityEngine.Screen.height / 1440f;

        float safeScale = Mathf.Min(scaleX, scaleY);

        DevOverlaySafeRoot.localScale = new Vector3(safeScale, safeScale, 1f);
        DevOverlaySafeRoot.anchoredPosition = Vector2.zero;
        DevOverlaySafeRoot.sizeDelta = new Vector2(2560f, 1440f);

        LastDevOverlayScreenWidth = UnityEngine.Screen.width;
        LastDevOverlayScreenHeight = UnityEngine.Screen.height;
    }

    internal static void UpdateDevOverlaySafeRootForResolutionChange()
    {
        if (DevOverlaySafeRoot == null)
            return;

        int width = UnityEngine.Screen.width;
        int height = UnityEngine.Screen.height;

        if (width == LastDevOverlayScreenWidth &&
            height == LastDevOverlayScreenHeight)
        {
            return;
        }

        LastDevOverlayScreenWidth = width;
        LastDevOverlayScreenHeight = height;

        ApplyDevOverlaySafeRootScale();

        Canvas.ForceUpdateCanvases();

        LogInfo($"DEV OVERLAY SCALE: resolution changed to {width}x{height}; reapplied 16:9 safe-root scale.");
    }

    private static string GetGoalProgressStateColor(bool isComplete, int completedCount)
    {
        if (isComplete)
            return "#00E676";

        if (completedCount > 0)
            return "#FFD54F";

        return "#FF6E6E";
    }

    private static string BuildColoredGoalCategory(string label, bool isComplete, int completedCount)
    {
        return OverlayColor(
            GetGoalProgressStateColor(isComplete, completedCount),
            label
        );
    }

    private static string BuildGoalChecklistOverlayText()
    {
        try
        {
            if (WorldOptions == null || !WorldOptions.ShowGoalChecklist)
                return string.Empty;

            if (SessionState == null || !SessionState.APEnabled)
                return string.Empty;

            if (!HasAppliedLiveSlotData ||
                ArchipelagoClientManager.Instance == null ||
                !ArchipelagoClientManager.Instance.IsConnected)
            {
                return string.Empty;
            }

            APGoalProgressSnapshot snapshot = BuildAPGoalProgressSnapshot();

            if (snapshot.EnabledCategoryCount <= 0)
                return string.Empty;

            List<string> categoryParts = new List<string>();

            if (snapshot.BossesEnabled)
            {
                categoryParts.Add(
                    BuildColoredGoalCategory(
                        "Bosses",
                        snapshot.BossesComplete,
                        snapshot.BossCompletedCount
                    )
                );
            }

            if (snapshot.PuppyGiftsEnabled)
            {
                categoryParts.Add(
                    BuildColoredGoalCategory(
                        "Puppy Gifts",
                        snapshot.PuppyGiftsComplete,
                        snapshot.PuppyGiftCompletedCount
                    )
                );
            }

            if (snapshot.RecipesEnabled)
                categoryParts.Add(BuildColoredGoalCategory("Recipes", snapshot.RecipesComplete, snapshot.RecipesLearned));

            if (snapshot.WastelandersEnabled)
            {
                categoryParts.Add(
                    BuildColoredGoalCategory(
                        "Wastelanders",
                        snapshot.WastelandersComplete,
                        snapshot.WastelanderCompletedCount
                    )
                );
            }

            List<string> lines = new List<string>();

            lines.Add(
                OverlayColor("#7FDBFF", "<b>Goals:</b> ") +
                string.Join(", ", categoryParts.ToArray())
            );

            if (snapshot.GoalsRemaining <= 0)
            {
                string completionText =
                    snapshot.GoalAmount > 1
                        ? "All Goals Complete!"
                        : "Goal Complete!";

                lines.Add(
                    OverlayColor(
                        "#00E676",
                        $"<b>{completionText}</b>"
                    )
                );
            }
            else
            {
                lines.Add(
                    OverlayColor("#82AAFF", "<b>Goals Remaining:</b> ") +
                    snapshot.GoalsRemaining
                );
            }

            if (snapshot.BossesEnabled && !snapshot.BossesComplete)
            {
                string remainingBosses = snapshot.RemainingBossNames.Count > 0
                    ? string.Join(", ", snapshot.RemainingBossNames.ToArray())
                    : "None listed";

                if (snapshot.SelectedBossCount == 1)
                {
                    lines.Add(
                        OverlayColor("#C792EA", "<b>Boss Required:</b> ") +
                        remainingBosses
                    );
                }
                else
                {
                    lines.Add(
                        OverlayColor(
                            "#C792EA",
                            $"<b>Bosses Remaining ({snapshot.BossesNeededRemaining} needed):</b> "
                        ) +
                        remainingBosses
                    );
                }
            }

            if (snapshot.PuppyGiftsEnabled && !snapshot.PuppyGiftsComplete)
            {
                string remainingGifts = snapshot.RemainingPuppyGiftNames.Count > 0
                    ? string.Join(", ", snapshot.RemainingPuppyGiftNames.ToArray())
                    : "None listed";

                lines.Add(
                    OverlayColor(
                        "#FFB86C",
                        $"<b>Puppy Gifts Remaining ({snapshot.PuppyGiftsNeededRemaining} needed):</b> "
                    ) +
                    remainingGifts
                );
            }

            if (snapshot.RecipesEnabled)
                lines.Add(OverlayColor("#79E5BF", "<b>Campfire recipes learned:</b> ") +
                    snapshot.RecipesLearned + "/" + RecipeCount + " (goal " + WorldOptions.RecipeGoalAmount +
                    (snapshot.RecipesComplete ? ", complete)" : ")"));

            if (snapshot.WastelandersEnabled && !snapshot.WastelandersComplete)
            {
                string remainingWastelanders = snapshot.RemainingWastelanderNames.Count > 0
                    ? string.Join(", ", snapshot.RemainingWastelanderNames.ToArray())
                    : "None listed";

                lines.Add(
                    OverlayColor(
                        "#F78CBA",
                        $"<b>Wastelanders Remaining ({snapshot.WastelandersNeededRemaining} needed):</b> "
                    ) +
                    remainingWastelanders
                );
            }

            return string.Join("\n", lines.ToArray());
        }
        catch (Exception ex)
        {
            LogWarning($"BuildGoalChecklistOverlayText failed:\n{ex}");
            return string.Empty;
        }
    }

    // Creates the developer overlay canvas if it does not already exist.
    internal static void EnsureDevOverlayCanvas()
    {
        if (DevOverlayCanvasObject != null)
            return;

        Font builtInFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
        Log.LogInfo($"Dev overlay font loaded: {(builtInFont != null)}");

        DevOverlayCanvasObject = new GameObject("LaikaAPDevOverlayCanvas");
        DontDestroyOnLoad(DevOverlayCanvasObject);

        Canvas canvas = DevOverlayCanvasObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.overrideSorting = true;
        canvas.sortingOrder = 32767;
        canvas.pixelPerfect = false;
        canvas.targetDisplay = 0;

        CanvasScaler scaler = DevOverlayCanvasObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
        scaler.scaleFactor = 1f;

        // Presentation-only overlay: intentionally no GraphicRaycaster.
        // This canvas must never consume pointer input intended for gameplay or title-screen AP controls.
        GameObject safeRootObject = new GameObject("LaikaAPDevOverlaySafeRoot");
        safeRootObject.transform.SetParent(DevOverlayCanvasObject.transform, false);

        DevOverlaySafeRoot = safeRootObject.AddComponent<RectTransform>();
        DevOverlaySafeRoot.anchorMin = new Vector2(0.5f, 0.5f);
        DevOverlaySafeRoot.anchorMax = new Vector2(0.5f, 0.5f);
        DevOverlaySafeRoot.pivot = new Vector2(0.5f, 0.5f);
        DevOverlaySafeRoot.sizeDelta = new Vector2(2560f, 1440f);
        DevOverlaySafeRoot.anchoredPosition = Vector2.zero;

        ApplyDevOverlaySafeRootScale();

        // ===== Permanent status panel =====
        GameObject statusPanel = new GameObject("OverlayStatusPanel");
        statusPanel.transform.SetParent(DevOverlaySafeRoot, false);

        Image statusBg = statusPanel.AddComponent<Image>();
        statusBg.color = new Color(0f, 0f, 0f, 0f);
        statusBg.raycastTarget = false;

        RectTransform statusPanelRect = statusPanel.GetComponent<RectTransform>();
        statusPanelRect.anchorMin = new Vector2(0f, 1f);
        statusPanelRect.anchorMax = new Vector2(0f, 1f);
        statusPanelRect.pivot = new Vector2(0f, 1f);
        statusPanelRect.anchoredPosition = new Vector2(24f, -24f);
        statusPanelRect.sizeDelta = new Vector2(1140f, 276f);

        GameObject statusTextObj = new GameObject("OverlayStatusText");
        statusTextObj.transform.SetParent(statusPanel.transform, false);

        DevOverlayStatusText = statusTextObj.AddComponent<Text>();
        DevOverlayStatusText.font = builtInFont;
        DevOverlayStatusText.supportRichText = true;
        DevOverlayStatusText.fontSize = 16;
        DevOverlayStatusText.color = Color.white;
        DevOverlayStatusText.alignment = TextAnchor.UpperLeft;
        DevOverlayStatusText.fontStyle = FontStyle.Bold;
        DevOverlayStatusText.raycastTarget = false;
        DevOverlayStatusText.horizontalOverflow = HorizontalWrapMode.Wrap;
        DevOverlayStatusText.verticalOverflow = VerticalWrapMode.Overflow;

        RectTransform statusTextRect = statusTextObj.GetComponent<RectTransform>();
        statusTextRect.anchorMin = new Vector2(0f, 1f);
        statusTextRect.anchorMax = new Vector2(0f, 1f);
        statusTextRect.pivot = new Vector2(0f, 1f);
        statusTextRect.anchoredPosition = new Vector2(26f, -12f);
        statusTextRect.sizeDelta = new Vector2(1080f, 30f);

        GameObject goalTextObj = new GameObject("OverlayGoalText");
        goalTextObj.transform.SetParent(statusPanel.transform, false);

        DevOverlayGoalText = goalTextObj.AddComponent<Text>();
        DevOverlayGoalText.font = builtInFont;
        DevOverlayGoalText.supportRichText = true;
        DevOverlayGoalText.fontSize = 14;
        DevOverlayGoalText.color = Color.white;
        DevOverlayGoalText.alignment = TextAnchor.UpperLeft;
        DevOverlayGoalText.fontStyle = FontStyle.Normal;
        DevOverlayGoalText.raycastTarget = false;
        DevOverlayGoalText.horizontalOverflow = HorizontalWrapMode.Wrap;
        DevOverlayGoalText.verticalOverflow = VerticalWrapMode.Overflow;

        RectTransform goalTextRect = goalTextObj.GetComponent<RectTransform>();
        goalTextRect.anchorMin = new Vector2(0f, 1f);
        goalTextRect.anchorMax = new Vector2(0f, 1f);
        goalTextRect.pivot = new Vector2(0f, 1f);
        goalTextRect.anchoredPosition = new Vector2(26f, -38f);
        goalTextRect.sizeDelta = new Vector2(1090f, 224f);

        // ===== Recent log panel =====
        GameObject logPanel = new GameObject("OverlayRecentLogPanel");
        logPanel.transform.SetParent(DevOverlaySafeRoot, false);

        Image logBg = logPanel.AddComponent<Image>();
        logBg.color = new Color(0f, 0f, 0f, 0.65f);
        logBg.raycastTarget = false;

        RectTransform logPanelRect = logPanel.GetComponent<RectTransform>();
        logPanelRect.anchorMin = new Vector2(0f, 0f);
        logPanelRect.anchorMax = new Vector2(0f, 0f);
        logPanelRect.pivot = new Vector2(0f, 0f);
        logPanelRect.anchoredPosition = new Vector2(24f, 24f);
        logPanelRect.sizeDelta = new Vector2(700f, 240f);

        GameObject logTextObj = new GameObject("OverlayRecentLogText");
        logTextObj.transform.SetParent(logPanel.transform, false);

        DevOverlayRecentLogText = logTextObj.AddComponent<Text>();
        DevOverlayRecentLogText.font = builtInFont;
        DevOverlayRecentLogText.supportRichText = true;
        DevOverlayRecentLogText.fontSize = 15;
        DevOverlayRecentLogText.color = Color.white;
        DevOverlayRecentLogText.alignment = TextAnchor.UpperLeft;
        DevOverlayRecentLogText.horizontalOverflow = HorizontalWrapMode.Wrap;
        DevOverlayRecentLogText.verticalOverflow = VerticalWrapMode.Overflow;
        DevOverlayRecentLogText.raycastTarget = false;

        RectTransform logTextRect = logTextObj.GetComponent<RectTransform>();
        logTextRect.anchorMin = new Vector2(0f, 0f);
        logTextRect.anchorMax = new Vector2(1f, 1f);
        logTextRect.offsetMin = new Vector2(12f, 12f);
        logTextRect.offsetMax = new Vector2(-12f, -12f);

        Canvas.ForceUpdateCanvases();
        Log.LogInfo("Dev overlay canvas created.");
    }

    // Redraws both overlay panels based on the current shared overlay state.
    // AP-off hiding is immediate; AP-on text rebuilding is capped at 10 Hz.
    // Refreshes the overlay text and visibility.
    private static float NextAPOverlayRefreshAt;

    internal static void RefreshDevOverlay()
    {
        if (DevOverlayCanvasObject == null || DevOverlayStatusText == null || DevOverlayRecentLogText == null)
            return;

        // Hide before throttling; AP-off must not scan UI or rebuild goal/log text.
        if (gameplayHooks == null || SessionState == null || !SessionState.APEnabled)
        {
            DevOverlayStatusText.transform.parent.gameObject.SetActive(false);
            DevOverlayRecentLogText.transform.parent.gameObject.SetActive(false);
            if (DevOverlayGoalText != null)
                DevOverlayGoalText.gameObject.SetActive(false);
            NextAPOverlayRefreshAt = 0f;
            return;
        }

        if (Time.unscaledTime < NextAPOverlayRefreshAt)
            return;
        NextAPOverlayRefreshAt = Time.unscaledTime + 0.1f;

        ApplyDevOverlaySafeRootScale();

        var ui = MonoSingleton<Laika.UI.InGame.InGameUIManager>.Instance;
        bool hide = ShowAPSettingsPopup || IsActuallyOnTitleScreen() ||
            (ui != null && ui.IsScreenOpen) || DialogueFSMLauncher.activeFSM != null;
        if (hide)
        {
            DevOverlayStatusText.transform.parent.gameObject.SetActive(false);
            DevOverlayRecentLogText.transform.parent.gameObject.SetActive(false);
            if (DevOverlayGoalText != null) DevOverlayGoalText.gameObject.SetActive(false);
            return;
        }

        string connectionState = "Not Connected";

        if (ArchipelagoClientManager.Instance != null)
        {
            if (ArchipelagoClientManager.Instance.IsConnected)
                connectionState = "Connected";
            else if (ArchipelagoClientManager.Instance.IsConnecting)
                connectionState = "Attempting to connect...";
        }

        Color statusColor = Color.red;

        if (connectionState == "Connected")
            statusColor = Color.green;
        else if (connectionState == "Attempting to connect...")
            statusColor = Color.yellow;

        DevOverlayStatusText.color = statusColor;

        int displaySlot = Mathf.Clamp(ActiveSaveSlotIndex, 0, 2) + 1;

        string displayConnectionState = connectionState;

        if (connectionState == "Connected")
            displayConnectionState = "Connected!";

        DevOverlayStatusText.text =
            $"Archipelago: {displayConnectionState} (Slot {displaySlot})";

        bool shouldShowStatus =
            SessionState != null &&
            SessionState.APEnabled;

        string goalChecklistText = BuildGoalChecklistOverlayText();

        if (DevOverlayGoalText != null)
        {
            DevOverlayGoalText.text = goalChecklistText;
            DevOverlayGoalText.gameObject.SetActive(
                shouldShowStatus &&
                !string.IsNullOrEmpty(goalChecklistText)
            );
        }

        DevOverlayStatusText.transform.parent.gameObject.SetActive(shouldShowStatus);
        bool shouldShowRecentLog =
            ShowRecentLogOverlay &&
            ShouldShowAPActivityOverlay();

        DevOverlayRecentLogText.transform.parent.gameObject.SetActive(shouldShowRecentLog);

        if (shouldShowRecentLog)
        {
            DevOverlayRecentLogText.text =
                "Recent AP Activity:\n\n" +
                string.Join("\n", OverlayLines.ToArray());
        }
        else
        {
            DevOverlayRecentLogText.text = string.Empty;
        }
    }

    internal static void EnsureRuntimeDevOverlay()
    {
        if (ActiveDevOverlayController != null)
            return;

        DevOverlayControllerObject = new GameObject("LaikaAPDevOverlayController");
        DontDestroyOnLoad(DevOverlayControllerObject);

        ActiveDevOverlayController = DevOverlayControllerObject.AddComponent<DevOverlayController>();

        Log.LogInfo("Created persistent DevOverlayController object.");
    }

    internal static string BuildReceivedItemAnnouncement(PendingItem item)
    {
        if (item == null)
            return "[AP] Received: <null item>";

        if (item.Amount > 1)
            return $"[AP] Received: {item.DisplayName} x{item.Amount}";

        return $"[AP] Received: {item.DisplayName}";
    }

    // Update only exists to ensure one-time initialization confirmation.
    // Recent log visibility is driven by AnnounceAPActivity(...) + Invoke-based auto-hide.
    public class DevOverlayController : MonoBehaviour
    {
        private bool initialized = false;
        private bool updateLoggedOnce = false;
        private Rect apDebugPanelRect = new Rect(10f, 10f, 340f, 420f);
        private bool showAPDebugPanel = false;
        private string hostInput = "";
        private string portInput = "";
        private string slotNameInput = "";
        private string passwordInput = "";
        private bool textFieldsInitialized = false;

        void Start()
        {
            LaikaMod.Log.LogInfo("DevOverlayController Start() fired.");
            InitializeOverlay();
        }

        void OnEnable()
        {
            LaikaMod.Log.LogInfo("DevOverlayController OnEnable() fired.");
            InitializeOverlay();

        }

        void Update()
        {
            if (gameplayHooks == null || LaikaMod.SessionState == null || !LaikaMod.SessionState.APEnabled)
            {
                LaikaMod.RefreshDevOverlay();
                return;
            }

            if (!initialized)
                InitializeOverlay();
            // This persistent controller is known to tick in gameplay. Do not
            // rely on the plugin component's Update to show activity/goals.
            if (ShowRecentLogOverlay && Time.unscaledTime >= hideRecentLogsAt)
                ShowRecentLogOverlay = false;
            LaikaMod.RefreshDevOverlay();

            try
            {
                if (LaikaMod.WaitingToRemoveHeartglazeFlowerAfterQuestUpdate &&
                    !LaikaMod.HeartglazeFlowerCleanupDone &&
                    Time.realtimeSinceStartup >= LaikaMod.HeartglazeFlowerCleanupReadyAt)
                {
                    LaikaMod.HeartglazeFlowerCleanupReadyAt = Time.realtimeSinceStartup + 1f;
                    if (LaikaMod.IsHeartglazeQuestReadyForFlowerRemoval())
                    {
                        LaikaMod.TryCleanupHeartglazeAfterQuestUpdate(
                            "DevOverlayController.Update/HeartglazeQuestStepConfirmed"
                        );
                    }
                }
            }
            catch (Exception ex)
            {
                LaikaMod.LogError($"DevOverlayController.Update Heartglaze cleanup exception:\n{ex}");
            }

            if (!initialized)
                InitializeOverlay();

            LaikaMod.UpdateDevOverlaySafeRootForResolutionChange();

            if (!updateLoggedOnce)
            {
                updateLoggedOnce = true;
                LaikaMod.Log.LogInfo("DevOverlayController Update() is running.");
            }

            // Title controls handle pointer input themselves. Dragging here used to
            // snap the window to the cursor whenever any field was clicked.
        }

        void OnGUI()
        {
            if (LaikaMod.SessionState == null || !LaikaMod.SessionState.APEnabled)
                return;

            if (!initialized)
                return;

            if (showAPDebugPanel)
            {
                apDebugPanelRect = GUI.Window(
                    928374,
                    apDebugPanelRect,
                    DrawAPDebugWindow,
                    "Laika AP Debug"
                );
            }
        }

        private void EnsureConnectionInputFieldsInitialized()
        {
            if (textFieldsInitialized)
                return;

            if (LaikaMod.SessionState == null || LaikaMod.SessionState.Connection == null)
                return;

            hostInput = LaikaMod.SessionState.Connection.Host ?? "";
            portInput = LaikaMod.SessionState.Connection.Port > 0
                ? LaikaMod.SessionState.Connection.Port.ToString()
                : "";
            slotNameInput = LaikaMod.SessionState.Connection.SlotName ?? "";
            passwordInput = LaikaMod.SessionState.Connection.Password ?? "";

            textFieldsInitialized = true;
        }

        public void ReloadConnectionInputFieldsFromSession()
        {
            hostInput = LaikaMod.SessionState != null && LaikaMod.SessionState.Connection != null
                ? LaikaMod.SessionState.Connection.Host ?? ""
                : "";

            portInput = LaikaMod.SessionState != null && LaikaMod.SessionState.Connection != null &&
                        LaikaMod.SessionState.Connection.Port > 0
                ? LaikaMod.SessionState.Connection.Port.ToString()
                : "";

            slotNameInput = LaikaMod.SessionState != null && LaikaMod.SessionState.Connection != null
                ? LaikaMod.SessionState.Connection.SlotName ?? ""
                : "";

            passwordInput = LaikaMod.SessionState != null && LaikaMod.SessionState.Connection != null
                ? LaikaMod.SessionState.Connection.Password ?? ""
                : "";

            textFieldsInitialized = true;
        }

        // Cancels any pending hide callback and schedules a new one.
        // This makes each new recent-log event extend the panel's visibility window.
        public void ResetRecentLogAutoHideTimer()
        {
            hideRecentLogsAt = Time.unscaledTime + RecentLogAutoHideDelaySeconds;
        }

        private float hideRecentLogsAt;

        private void InitializeOverlay()
        {
            if (LaikaMod.SessionState == null || !LaikaMod.SessionState.APEnabled)
                return;

            if (initialized)
                return;

            LaikaMod.EnsureDevOverlayCanvas();

            initialized = true;

            ResetRecentLogAutoHideTimer();

            LaikaMod.RefreshDevOverlay();
            LaikaMod.Log.LogInfo("DevOverlayController initialized runtime overlay.");
        }

        private void DrawAPDebugWindow(int windowId)
        {
            GUILayout.BeginVertical();
            EnsureConnectionInputFieldsInitialized();

            GUILayout.Label($"AP Slot Index: {LaikaMod.ActiveSaveSlotIndex + 1}");

            GUILayout.Label($"AP Save File: slot{LaikaMod.ActiveSaveSlotIndex}.json");

            bool isConnected = ArchipelagoClientManager.Instance != null &&
                   ArchipelagoClientManager.Instance.IsConnected;

            bool isConnecting = ArchipelagoClientManager.Instance != null &&
                                ArchipelagoClientManager.Instance.IsConnecting;

            if (isConnecting)
            {
                GUILayout.Label("Connection: Attempting to connect...");
            }
            else
            {
                GUILayout.Label($"Connection: {(isConnected ? "Connected" : "Not Connected")}");
            }

            GUILayout.Space(8f);
            GUILayout.Label("Archipelago Settings");

            bool slotApEnabled = LaikaMod.SessionState != null && LaikaMod.SessionState.APEnabled;
            bool newSlotApEnabled = GUILayout.Toggle(slotApEnabled, "Enable AP for this save slot");
            if (newSlotApEnabled != slotApEnabled)
            {
                LaikaMod.SessionState.APEnabled = newSlotApEnabled;
                LaikaMod.SaveSessionState();
                LaikaMod.RefreshDevOverlay();
            }

            string oldHost = hostInput;
            string oldPort = portInput;
            string oldSlotName = slotNameInput;
            string oldPassword = passwordInput;

            GUILayout.Label("Host");
            hostInput = GUILayout.TextField(hostInput ?? "", 256);

            GUILayout.Label("Port");
            portInput = GUILayout.TextField(portInput ?? "", 16);

            GUILayout.Label("Slot Name");
            slotNameInput = GUILayout.TextField(slotNameInput ?? "", 128);

            GUILayout.Label("Password");
            passwordInput = GUILayout.PasswordField(passwordInput ?? "", '*', 128);

            bool inputsChanged =
                oldHost != hostInput ||
                oldPort != portInput ||
                oldSlotName != slotNameInput ||
                oldPassword != passwordInput;

            if (inputsChanged)
            {
                if (LaikaMod.SessionState.Connection == null)
                    LaikaMod.SessionState.Connection = new APConnectionState();

                LaikaMod.SessionState.Connection.Host = (hostInput ?? "").Trim();

                int previewPort;
                if (string.IsNullOrWhiteSpace(portInput))
                {
                    LaikaMod.SessionState.Connection.Port = 0;
                }
                else if (int.TryParse(portInput, out previewPort) && previewPort > 0)
                {
                    LaikaMod.SessionState.Connection.Port = previewPort;
                }
                else
                {
                    LaikaMod.SessionState.Connection.Port = 0;
                }

                LaikaMod.SessionState.Connection.SlotName = (slotNameInput ?? "").Trim();
                LaikaMod.SessionState.Connection.Password = passwordInput ?? "";

                LaikaMod.RefreshDevOverlay();
            }

            if (GUILayout.Button("Save AP Settings"))
            {
                int parsedPort;
                if (!int.TryParse(portInput, out parsedPort) || parsedPort <= 0)
                {
                    LaikaMod.AnnounceAPWarning("[AP] Invalid port.");
                }
                else
                {
                    if (LaikaMod.SessionState.Connection == null)
                        LaikaMod.SessionState.Connection = new APConnectionState();

                    LaikaMod.SessionState.Connection.Host = (hostInput ?? "").Trim();
                    LaikaMod.SessionState.Connection.Port = parsedPort;
                    LaikaMod.SessionState.Connection.SlotName = (slotNameInput ?? "").Trim();
                    LaikaMod.SessionState.Connection.Password = passwordInput ?? "";
                    LaikaMod.SaveSessionState();
                    LaikaMod.RefreshDevOverlay();
                    LaikaMod.AnnounceAPSuccess("[AP] Saved settings for this slot.");
                }
            }

            GUI.enabled = !isConnected && !isConnecting;

            if (GUILayout.Button(isConnecting ? "Attempting to connect..." : "Connect Active Slot"))
            {
                int parsedPort;
                if (!int.TryParse(portInput, out parsedPort) || parsedPort <= 0)
                {
                    LaikaMod.AnnounceAPWarning("[AP] Invalid port.");
                }
                else
                {
                    if (LaikaMod.SessionState.Connection == null)
                        LaikaMod.SessionState.Connection = new APConnectionState();

                    LaikaMod.SessionState.APEnabled = true;
                    LaikaMod.SessionState.Connection.Host = (hostInput ?? "").Trim();
                    LaikaMod.SessionState.Connection.Port = parsedPort;
                    LaikaMod.SessionState.Connection.SlotName = (slotNameInput ?? "").Trim();
                    LaikaMod.SessionState.Connection.Password = passwordInput ?? "";
                    LaikaMod.SaveSessionState();

                    LaikaMod.ConnectActiveSlotIfConfigured();
                }
            }

            GUI.enabled = isConnected && !isConnecting;

            if (GUILayout.Button("Disconnect"))
            {
                if (ArchipelagoClientManager.Instance != null)
                {
                    ArchipelagoClientManager.Instance.Disconnect("User requested disconnect");
                }
            }

            GUI.enabled = true;

            if (GUILayout.Button("Kill Player"))
            {
                var rider = GameObject.FindObjectOfType<RiderHead>();
                if (rider != null)
                {
                    rider.Kill();
                    LaikaMod.Log.LogInfo("AP DEBUG UI: forced player death.");
                }
            }

            if (GUILayout.Button("Trigger DeathLink Send"))
            {
                LaikaMod.OnPlayerDeathDetected("DEBUG BUTTON");
            }

            if (GUILayout.Button("Give Shotgun"))
            {
                LaikaMod.EnqueueItem(new PendingItem(
                    ItemKind.Weapon,
                    "I_W_SHOTGUN",
                    1,
                    "Shotgun"
                ));

                LaikaMod.ProcessPendingItemQueue("AP DEBUG UI");
            }

            GUILayout.Space(8f);

            if (LaikaMod.SessionState != null)
            {
                string host = LaikaMod.SessionState.Connection != null ? LaikaMod.SessionState.Connection.Host : "<null>";
                int port = LaikaMod.SessionState.Connection != null ? LaikaMod.SessionState.Connection.Port : 0;
                string slotName = LaikaMod.SessionState.Connection != null ? LaikaMod.SessionState.Connection.SlotName : "<null>";
                bool currentApEnabled = LaikaMod.SessionState.APEnabled;

                GUILayout.Label($"AP Enabled: {currentApEnabled}");
                GUILayout.Label($"Host: {host}:{port}");
                GUILayout.Label($"Slot: {slotName}");
            }

            if (LaikaMod.TitleScreenSavePickerOpen)
            {
                GUI.Box(new Rect(20f, 20f, 260f, 90f),
                    "AP Title Debug\n" +
                    "SavePickerOpen: true\n" +
                    "Highlighted Slot: " + LaikaMod.TitleScreenHighlightedSlotIndex);
            }

            GUILayout.FlexibleSpace();
            GUILayout.EndVertical();

            GUI.DragWindow();
        }
    }
}
