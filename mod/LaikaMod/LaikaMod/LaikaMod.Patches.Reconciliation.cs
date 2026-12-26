using HarmonyLib;
using Laika.Persistence;
using Laika.Quests;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.SceneManagement;
using System.Collections;
using Newtonsoft.Json;
using Archipelago.MultiClient.Net;
using Archipelago.MultiClient.Net.Packets;



public partial class LaikaMod
{
    // v0.1.7: Save readiness hooks prevent title/loading grants and lost receipts.
    // InitializeLocalSaveData sets LocalSaveData first, then restores inventory,
    // weapons, currency, and the player. Nested UI callbacks must wait until the
    // whole method completes successfully, not just until LocalSaveData exists.
    [HarmonyPatch(typeof(ProgressionManager), "InitializeLocalSaveData")]
    public class ProgressionManager_InitializeLocalSaveData_APItemDeliveryPatch
    {
        static void Prefix(SaveData storedSaveData)
        {
            LaikaMod.CaptureQuestLoadBaseline(storedSaveData);
            LaikaMod.SuspendAPItemDelivery("save initialization");
        }

        static void Postfix(ProgressionManager __instance)
        {
            LaikaMod.MarkAPItemSaveInitialized(__instance);
        }
    }

    [HarmonyPatch(typeof(ProgressionManager), "ResetLocalSaveData")]
    public class ProgressionManager_ResetLocalSaveData_APItemDeliveryPatch
    {
        static void Prefix()
        {
            LaikaMod.SuspendAPItemDelivery("local save reset");
        }
    }

    // Scene-load reconciliation Harmony patches.
    // These retry AP item/state reconciliation after Laika managers become available.
    [HarmonyPatch(typeof(PersistenceManager), "OnSceneLoaded")]
    public class PersistenceManager_OnSceneLoaded_APReconcilePatch
    {
        static void Postfix(Scene scene, LoadSceneMode mode)
        {
            try
            {
                if (scene.name == "LoadingScreen")
                    return;

                if (MonoSingleton<SceneLoader>.Instance != null &&
                    MonoSingleton<SceneLoader>.Instance.CurrentSceneIsTitleScreen)
                {
                    return;
                }

                if (VerboseDiagnostics) LaikaMod.LogInfo($"AP SCENE RECONCILE: scene loaded -> {scene.name}");
                LaikaMod.ScheduleSceneLoadedAPReconcile($"PersistenceManager.OnSceneLoaded/{scene.name}");
            }
            catch (Exception ex)
            {
                LaikaMod.LogWarning($"PersistenceManager_OnSceneLoaded_APReconcilePatch exception:\n{ex}");
            }
        }
    }
}

// The native marker proves which run the sidecar belongs to. BaselineCompleted
// deliberately excludes quests finished before installation/association or in
// AP Off. Native completedQuests (not IsQuestComplete, which also accepts active
// quests with finished goals) is the evidence used for crash recovery.
[Serializable]
public class APQuestSaveBinding
{
    public int Version = 1;
    public string RunId;
    public string SessionIdentity;
    public int SaveSlot;
    public List<string> BaselineCompleted = new List<string>();
}

[Serializable]
public class APQuestCheckJournal
{
    public string RunId;
    public string SessionIdentity;
    public int SaveSlot;
    public List<string> RecordedQuests = new List<string>();
    public List<long> EarnedLocations = new List<long>();
    [JsonIgnore] public bool Dirty;
}

public partial class LaikaMod
{
    internal const string QuestBindingMarker = "LaikaAP.QuestChecks.v1";
    internal const string DiplomacyQuestId = "Q_D_1_Mines";
    private static float nextQuestRecoveryPoll;
    private static float nextQuestRecoverySend;
    private static string lastQuestRecoveryWarning;
    private static APQuestCheckJournal reportedJournal;
    private static bool reviewedMapPurchases;
    private static string checkPauseReason;
    private static SaveData questBindingSave;
    private static string questBindingJson;
    private static APQuestSaveBinding cachedQuestBinding;
    private static SaveData questLoadBaselineSave;
    private static List<string> questLoadBaseline;
    private static readonly HashSet<string> questFollowupsThisLoad = new HashSet<string>();

    internal static void ResetQuestRecoveryConnection()
    {
        questFollowupsThisLoad.Clear();
        mapRepairPreview = null;
        reportedJournal = null;
        reviewedMapPurchases = false;
        lastQuestRecoveryWarning = null;
        nextQuestRecoverySend = 0;
        nextQuestRecoveryPoll = 0;
        ResetRecipeProgress();
    }

    internal static void CaptureQuestLoadBaseline(SaveData save)
    {
        // ValidateProgressionData can close Rage and Sorrow inside save
        // initialization, while the delivery gate is deliberately suspended.
        // Snapshot BEFORE that happens so a new binding won't exclude it.
        questLoadBaselineSave = save;
        questLoadBaseline = save == null || save.quests == null || save.quests.completedQuests == null
            ? null : new List<string>(save.quests.completedQuests);
    }

    private static void ArchiveQuestJournal(APQuestCheckJournal journal)
    {
        if (journal == null) return;
        if (SessionState.ArchivedQuestCheckJournals == null)
            SessionState.ArchivedQuestCheckJournals = new List<APQuestCheckJournal>();
        if (!SessionState.ArchivedQuestCheckJournals.Contains(journal))
            SessionState.ArchivedQuestCheckJournals.Add(journal);
        LogWarning("AP QUEST RECOVERY: quarantined an unbound/stale outbox; its checks will not be sent for this save.");
    }

    private static APQuestSaveBinding ReadQuestBinding(SaveData save)
    {
        var marker = save.values == null ? null : save.values.Find(v => v != null && v.id == QuestBindingMarker);
        if (!ReferenceEquals(questBindingSave, save))
        {
            ResetQuestRecoveryConnection();
        }
        if (!ReferenceEquals(questBindingSave, save) || (marker == null) != (cachedQuestBinding == null) ||
            questBindingJson != (marker == null ? null : marker.value))
        {
            questFollowupsThisLoad.Clear();
            questBindingSave = save;
            questBindingJson = marker == null ? null : marker.value;
            // Never retain a previous valid binding after a parse failure, and
            // never treat a corrupt existing marker as an unmarked new save.
            cachedQuestBinding = marker == null ? null : new APQuestSaveBinding { Version = 0 };
            if (marker != null && !string.IsNullOrWhiteSpace(marker.value))
            {
                try
                {
                    cachedQuestBinding = JsonConvert.DeserializeObject<APQuestSaveBinding>(marker.value)
                        ?? new APQuestSaveBinding { Version = 0 };
                }
                catch (JsonException) { /* Version 0 fails the identity gate below. */ }
            }
        }
        return cachedQuestBinding;
    }

    private static void WriteQuestBinding(SaveData save, APQuestSaveBinding binding)
    {
        if (save.values == null) save.values = new List<PersistentValue>();
        var marker = save.values.Find(v => v != null && v.id == QuestBindingMarker);
        if (marker == null)
        {
            marker = new PersistentValue { id = QuestBindingMarker };
            save.values.Add(marker);
        }
        marker.value = JsonConvert.SerializeObject(binding);
        questBindingSave = save;
        questBindingJson = marker.value;
        cachedQuestBinding = binding;
    }

    private static bool QuestRecoveryBlocked(string reason)
    {
        checkPauseReason = reason;
        if (lastQuestRecoveryWarning != reason)
        {
            lastQuestRecoveryWarning = reason;
            LogWarning("Checks paused for save " + (ActiveSaveSlotIndex + 1) + ". " + reason +
                ". Verify the seed, team and slot before playing. Keep the original save and slot JSON.");
            AnnounceAPWarning("[AP] Checks paused. Verify the save, seed and slot. See LogOutput.log.");
        }
        return false;
    }

    // Runs only after the existing v0.1.7 save-readiness gate. An unmarked save
    // may be enrolled online. A stale journal is archived, never rebound. The
    // current save gets a fresh baseline so future completions still work.
    // Recording an earned check does not grant items. Dialogue/weapon UI and
    // InventoryManager availability must not suppress durable source evidence.
    // Still require the exact initialized native save, correct slot and gameplay.
    private static bool IsCheckRecoverySaveReady()
    {
        if (SessionState == null || !SessionState.APEnabled ||
            APItemDeliverySaveData == null || APItemDeliverySaveSlot != ActiveSaveSlotIndex)
            return false;
        var scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded || IsActuallyOnTitleScreen() ||
            scene.name == "LoadingScreen" || scene.name == "Autosave") return false;
        var loading = SceneManager.GetSceneByName("LoadingScreen");
        if (loading.IsValid() && loading.isLoaded) return false;
        var progression = MonoSingleton<ProgressionManager>.Instance;
        return progression != null &&
            ReferenceEquals(APItemDeliverySaveData, progression.LocalSaveData);
    }

    internal static bool BindingMatches(APQuestSaveBinding binding, int slot, string identity)
    {
        return binding != null && binding.Version == 1 && !string.IsNullOrWhiteSpace(binding.RunId) &&
            binding.BaselineCompleted != null && binding.SaveSlot == slot &&
            ArchipelagoClientManager.SameSession(binding.SessionIdentity, identity);
    }

    internal static bool JournalMatches(APQuestCheckJournal journal, APQuestSaveBinding binding)
    {
        return journal != null && binding != null && !string.IsNullOrWhiteSpace(binding.RunId) &&
            journal.RunId == binding.RunId && journal.SaveSlot == binding.SaveSlot &&
            journal.RecordedQuests != null && journal.EarnedLocations != null &&
            ArchipelagoClientManager.SameSession(journal.SessionIdentity, binding.SessionIdentity);
    }

    private static bool TryGetQuestRecoveryContext(out APQuestSaveBinding binding, out APQuestCheckJournal journal)
    {
        binding = null;
        journal = null;
        checkPauseReason = "waiting for gameplay to finish loading";
        if (!IsCheckRecoverySaveReady()) return false;
        if (SessionState.SaveSlotIndex != ActiveSaveSlotIndex)
            return QuestRecoveryBlocked("the loaded save slot differs from the AP slot file");
        checkPauseReason = "connect to the correct AP room first";
        if (string.IsNullOrEmpty(SessionState.SessionIdentityKey) ||
            string.IsNullOrEmpty(SessionState.SessionSeedName)) return false;
        var activeClient = ArchipelagoClientManager.Instance;
        if (activeClient != null && activeClient.IsConnected && !activeClient.QuestRecoveryConnectionMatches)
            return QuestRecoveryBlocked("the live connection differs from the saved AP session");
        var save = MonoSingleton<ProgressionManager>.Instance.LocalSaveData;
        var quests = Singleton<QuestLog>.Instance;
        if (quests == null || quests.completedQuests == null)
        {
            checkPauseReason = "waiting for quest data";
            return false;
        }
        binding = ReadQuestBinding(save);
        journal = SessionState.QuestCheckJournal;
        if (binding == null)
        {
            if (ArchipelagoClientManager.Instance == null || !ArchipelagoClientManager.Instance.QuestRecoveryConnectionMatches) return false;
            ArchiveQuestJournal(journal);
            journal = null;
            SessionState.QuestCheckJournal = null;
            // A new binding takes a baseline, never an automatic historical sweep.
            binding = new APQuestSaveBinding
            {
                RunId = Guid.NewGuid().ToString("N"),
                SessionIdentity = SessionState.SessionIdentityKey,
                SaveSlot = ActiveSaveSlotIndex,
                BaselineCompleted = ReferenceEquals(questLoadBaselineSave, save) && questLoadBaseline != null
                    ? new List<string>(questLoadBaseline) : new List<string>(quests.completedQuests)
            };
            WriteQuestBinding(save, binding);
            LogInfo("AP QUEST RECOVERY: enrolled save; prior completed quests excluded. Save at a checkpoint to persist binding.");
        }
        if (!BindingMatches(binding, ActiveSaveSlotIndex, SessionState.SessionIdentityKey))
            return QuestRecoveryBlocked("native save/AP session identity mismatch");
        if (journal != null && !JournalMatches(journal, binding))
        {
            // The validated native marker is authoritative. Another run's
            // sidecar cannot freeze this run, and cannot contribute checks.
            if (ArchipelagoClientManager.Instance == null || !ArchipelagoClientManager.Instance.QuestRecoveryConnectionMatches) return false;
            ArchiveQuestJournal(journal);
            journal = null;
        }
        if (journal == null)
        {
            journal = new APQuestCheckJournal
            {
                RunId = binding.RunId, SessionIdentity = binding.SessionIdentity,
                SaveSlot = binding.SaveSlot, Dirty = true
            };
            SessionState.QuestCheckJournal = journal;
        }
        if (!JournalMatches(journal, binding))
            return QuestRecoveryBlocked("quest outbox/native save identity mismatch");
        if (!ReferenceEquals(reportedJournal, journal) || lastQuestRecoveryWarning != null)
        {
            reportedJournal = journal;
            reviewedMapPurchases = false;
            LogInfo("Checks ready for save " + (ActiveSaveSlotIndex + 1) +
                (binding.SessionIdentity == SessionState.SessionIdentityKey ? "." : " after a verified port change.") +
                " Recorded locations=" + journal.EarnedLocations.Count + ", quests=" + journal.RecordedQuests.Count + ".");
        }
        lastQuestRecoveryWarning = null;
        checkPauseReason = null;
        return true;
    }

    private static bool CommitQuestJournal(APQuestCheckJournal journal)
    {
        if (!journal.Dirty) return true;
        if (!TrySaveSessionStateForSlot(ActiveSaveSlotIndex))
        {
            checkPauseReason = "could not write the AP slot file. Check folder permissions and free disk space";
            return false;
        }
        journal.Dirty = false;
        return true;
    }

    internal static void BeforeQuestCloseForRecovery(string questId)
    {
        try
        {
            if (SessionState == null || !SessionState.APEnabled)
            {
                ExcludeAPOffQuest(questId);
                return;
            }
            APQuestSaveBinding binding;
            APQuestCheckJournal journal;
            if (TryGetQuestRecoveryContext(out binding, out journal)) CommitQuestJournal(journal);
        }
        catch (Exception ex) { LogWarning("AP QUEST RECOVERY: pre-close failed: " + ex); }
    }

    // AP Off can still write native saves. Exclude those completions in the
    // native marker before vanilla's save, so toggling AP back on cannot sweep them.
    private static void ExcludeAPOffQuest(string questId)
    {
        var progression = MonoSingleton<ProgressionManager>.Instance;
        if (progression == null || progression.LocalSaveData == null) return;
        var binding = ReadQuestBinding(progression.LocalSaveData);
        if (binding == null || binding.Version != 1 || binding.BaselineCompleted == null) return;
        if (!binding.BaselineCompleted.Contains(questId))
        {
            binding.BaselineCompleted.Add(questId);
            WriteQuestBinding(progression.LocalSaveData, binding);
        }
    }

    private static void EarnQuestLocation(APQuestCheckJournal journal, string internalId)
    {
        APLocationDefinition definition;
        if (TryGetLocationDefinition(internalId, out definition) && !journal.EarnedLocations.Contains(definition.LocationId))
        {
            journal.EarnedLocations.Add(definition.LocationId);
            journal.Dirty = true;
        }
    }

    private static void EarnPitKeyLocations(APQuestCheckJournal journal)
    {
        // Diplomacy completion removes the need for the now-invalid earlier
        // Caterpillar encounters. Claim checks only; never grant vanilla keys.
        for (int i = 1; i <= 3; i++) EarnQuestLocation(journal, "I_D_Dungeon_01_door_piece_" + i);
    }

    private static bool RecordQuestCompletion(APQuestSaveBinding binding, APQuestCheckJournal journal, string questId)
    {
        APLocationDefinition definition;
        if (binding.BaselineCompleted.Contains(questId) ||
            !Singleton<QuestLog>.Instance.completedQuests.Contains(questId) ||
            !TryGetLocationDefinition(questId, out definition) || definition.Category != "Quest") return false;
        if (!journal.RecordedQuests.Contains(questId))
        {
            journal.RecordedQuests.Add(questId);
            journal.Dirty = true;
        }
        EarnQuestLocation(journal, questId);
        if (questId == DiplomacyQuestId) EarnPitKeyLocations(journal);
        return true;
    }

    internal static bool RecordClosedQuestForRecovery(string questId)
    {
        try
        {
            APQuestSaveBinding binding;
            APQuestCheckJournal journal;
            if (!TryGetQuestRecoveryContext(out binding, out journal) ||
                !RecordQuestCompletion(binding, journal, questId) || !CommitQuestJournal(journal)) return false;
            nextQuestRecoverySend = 0;
            PollQuestCheckRecovery(true);
            return true;
        }
        catch (Exception ex) { LogWarning("AP QUEST RECOVERY: close recording failed: " + ex); return false; }
    }

    internal static bool RecoverCurrentSaveRageCheck()
    {
        // Explicit player-requested repair for the reported already-completed
        // save. Never auto-import historical completions on enrollment.
        const string rage = "Q_D_0_Tutorial";
        try
        {
            var client = ArchipelagoClientManager.Instance;
            APQuestSaveBinding binding;
            APQuestCheckJournal journal;
            APLocationDefinition definition;
            if (!CanProcessAPItems() || client == null || !client.QuestRecoveryConnectionMatches ||
                !Singleton<QuestLog>.Instance.completedQuests.Contains(rage) ||
                !TryGetQuestRecoveryContext(out binding, out journal) ||
                !TryGetLocationDefinition(rage, out definition))
            {
                AnnounceAPWarning("[AP] Rage recovery requires a loaded AP save, matching connection, and a fully completed Rage and Sorrow quest.");
                return false;
            }
            if (client.IsQuestCheckServerConfirmed(definition.LocationId))
            {
                AnnounceAPInfo("[AP] Rage and Sorrow is already confirmed by the server.");
                LogInfo("AP QUEST RECOVERY: Rage and Sorrow is already server-confirmed.");
                return true;
            }
            // Import only this one native completion. No quest replay/rewards,
            // no archived outbox import, and no other baseline changes.
            if (!journal.RecordedQuests.Contains(rage)) journal.RecordedQuests.Add(rage);
            EarnQuestLocation(journal, rage);
            journal.Dirty = true;
            if (!CommitQuestJournal(journal)) return false;
            nextQuestRecoverySend = 0;
            PollQuestCheckRecovery(true);
            AnnounceAPInfo("[AP] Requested Rage and Sorrow recovery for this save.");
            LogInfo("AP QUEST RECOVERY: player requested recovery of completed Rage and Sorrow for the current save/session.");
            return true;
        }
        catch (Exception ex) { LogWarning("AP QUEST RECOVERY: requested Rage repair failed: " + ex); return false; }
    }

    // All witnessed source checks use the same save-bound durable outbox.
    // Call BEFORE the optimistic sent-cache guard or consuming vanilla rewards.
    internal static bool RecordEarnedLocationForRecovery(APLocationDefinition definition)
    {
        if (definition == null || SessionState == null || !SessionState.APEnabled) return false;
        try
        {
            APQuestSaveBinding binding;
            APQuestCheckJournal journal;
            if (!TryGetQuestRecoveryContext(out binding, out journal)) return false;
            if (!journal.EarnedLocations.Contains(definition.LocationId))
            {
                journal.EarnedLocations.Add(definition.LocationId);
                journal.Dirty = true;
            }
            return CommitQuestJournal(journal);
        }
        catch (Exception ex)
        {
            checkPauseReason = "recording the check failed";
            LogWarning("AP CHECK RECOVERY: could not persist earned check: " + ex);
            return false;
        }
    }

    // Optional recovery manifest carries ONLY check evidence. Never load a
    // historical APSaveState over current receipts, options, currency or inventory.
    private static void ImportLocationRecoveryFile(APQuestSaveBinding binding, APQuestCheckJournal journal)
    {
        string path = Path.Combine(Path.GetDirectoryName(GetAPStatePathForSlot(ActiveSaveSlotIndex)),
            "recovery-slot" + ActiveSaveSlotIndex + ".json");
        if (!File.Exists(path)) return;
        string key = "import|" + binding.RunId + "|" + binding.SessionIdentity + "|" +
            File.GetLastWriteTimeUtc(path).Ticks;
        if (questFollowupsThisLoad.Contains(key)) return;
        APQuestCheckJournal imported;
        try { imported = JsonConvert.DeserializeObject<APQuestCheckJournal>(File.ReadAllText(path)); }
        catch (Exception ex)
        {
            questFollowupsThisLoad.Add(key);
            LogWarning("AP CHECK RECOVERY: invalid recovery file: " + ex.Message);
            return;
        }
        if (imported == null || imported.RunId != binding.RunId ||
            !ArchipelagoClientManager.SameSession(imported.SessionIdentity, binding.SessionIdentity) || imported.SaveSlot != binding.SaveSlot ||
            imported.EarnedLocations == null)
        {
            questFollowupsThisLoad.Add(key);
            LogWarning("AP CHECK RECOVERY: ignored recovery file; run/session/save-slot mismatch.");
            return;
        }
        foreach (long id in imported.EarnedLocations)
        {
            if (!journal.EarnedLocations.Contains(id))
            {
                journal.EarnedLocations.Add(id);
                journal.Dirty = true;
            }
        }
        if (!CommitQuestJournal(journal)) return;
        questFollowupsThisLoad.Add(key);
        LogInfo("AP CHECK RECOVERY: imported matching recovery file; recorded checks will retry until server-confirmed.");
    }

    internal static void PollQuestCheckRecovery(bool immediate = false)
    {
        if (!immediate && Time.unscaledTime < nextQuestRecoveryPoll) return;
        nextQuestRecoveryPoll = Time.unscaledTime + 2f;
        try
        {
            if (SessionState == null || !SessionState.APEnabled) return;
            APQuestSaveBinding binding;
            APQuestCheckJournal journal;
            if (!TryGetQuestRecoveryContext(out binding, out journal)) return;
            ImportLocationRecoveryFile(binding, journal);
            RecordPlacedGiftSources(journal);
            SyncLearnedRecipes(journal);
            if (ShuffleStarter && CompletedFlag("B_BOSS_00_DEFEATED"))
                EarnQuestLocation(journal, "AP_FIRST_WEAPON");
            var quests = Singleton<QuestLog>.Instance;
            foreach (string questId in quests.completedQuests)
                RecordQuestCompletion(binding, journal, questId);

            var client = ArchipelagoClientManager.Instance;
            // Narrow legacy repair: both native Diplomacy completion AND a
            // server-confirmed Diplomacy check are required. A local sent flag,
            // boss flag, early keys, or an unrelated completed save is insufficient.
            APLocationDefinition diplomacy;
            if (quests.completedQuests.Contains(DiplomacyQuestId) && client != null &&
                TryGetLocationDefinition(DiplomacyQuestId, out diplomacy) &&
                client.IsQuestCheckServerConfirmed(diplomacy.LocationId)) EarnPitKeyLocations(journal);

            if (!CommitQuestJournal(journal) || client == null || !client.QuestRecoveryConnectionMatches) return;
            if (!reviewedMapPurchases)
            {
                reviewedMapPurchases = true;
                ReviewRenatoPurchases(journal, client, false);
            }
            if (Time.unscaledTime >= nextQuestRecoverySend)
            {
                nextQuestRecoverySend = Time.unscaledTime + 5f;
                client.SendQuestRecoveryChecks(journal.EarnedLocations);
            }

            // Preserve existing quest-specific cassette/fetch-item fallbacks.
            // Retry once per loaded save after reconnect, without replaying quests,
            // dialogue, item consumption, or vanilla quest rewards.
            foreach (string questId in journal.RecordedQuests)
            {
                if (!quests.completedQuests.Contains(questId)) continue;
                // The set is already scoped to the loaded binding and connection.
                string key = questId;
                if (!questFollowupsThisLoad.Add(key)) continue;
                TrySendQuestRewardCassetteLocationForCompletedQuest(questId, "QuestRecovery");
                TrySendFetchItemLocationsForCompletedQuest(questId, "QuestRecovery");
            }
        }
        catch (Exception ex) { LogWarningOccasionally("poll", "AP check retry failed: " + ex); }
    }

    // Gate only the three preliminary encounter checkpoints. Final boss access,
    // normal checkpoints, and AP Off retain their existing behavior. A local
    // boss/quest flag is used here; remote /collect must not alter world geometry.
    internal static bool ShouldBlockCompletedPitEncounter()
    {
        if (SessionState == null || !SessionState.APEnabled) return false;
        var progression = MonoSingleton<ProgressionManager>.Instance;
        if (progression == null || progression.ProgressionData == null) return false;
        var quests = Singleton<QuestLog>.Instance;
        return progression.ProgressionData.GetAchievementCompleted("B_BOSS_01_DEFEATED") ||
            (quests != null && quests.completedQuests.Contains(DiplomacyQuestId));
    }

    [HarmonyPatch(typeof(Dungeon_01_BossDoorInteraction), "CanInteract")]
    public class PitEncounterAvailabilityPatch
    {
        static void Postfix(ref bool __result)
        {
            if (__result && ShouldBlockCompletedPitEncounter()) __result = false;
        }
    }

    // Checkpoint.Interact is inherited by these doors and does not call
    // CanInteract. Guard it too, before it changes the checkpoint or locks input.
    [HarmonyPatch(typeof(Checkpoint), "Interact", new Type[] { })]
    public class PitEncounterInteractionPatch
    {
        static bool Prefix(Checkpoint __instance)
        {
            return !(__instance is Dungeon_01_BossDoorInteraction) || !ShouldBlockCompletedPitEncounter();
        }
    }
}

public partial class ArchipelagoClientManager
{
    private readonly object questConfirmationLock = new object();
    private ArchipelagoSession questConfirmationSession;
    private string questAuthenticatedIdentity;
    private readonly HashSet<long> confirmedQuestLocations = new HashSet<long>();
    private readonly HashSet<long> awaitingConfirmation = new HashSet<long>();
    private readonly HashSet<long> roomLocations = new HashSet<long>();
    private readonly List<long> retryChecks = new List<long>();
    private int retryRound;

    internal bool QuestRecoveryConnectionMatches => IsConnected &&
        !string.IsNullOrEmpty(questAuthenticatedIdentity) &&
        questAuthenticatedIdentity == LaikaMod.SessionState.SessionIdentityKey;

    private void ConfirmQuestRecoveryIdentity()
    {
        foreach (long id in session.Locations.AllLocations) roomLocations.Add(id);
        questAuthenticatedIdentity = LaikaMod.SessionState.SessionIdentityKey;
        lock (questConfirmationLock)
            LaikaMod.LogInfo($"Connected. Server lists {confirmedQuestLocations.Count} checked locations out of {roomLocations.Count}.");
    }

    // Socket callbacks only update a locked, session-scoped set. All save/game
    // access and recovery sending stays on the main-thread polling path.
    private void BeginQuestRecoveryConnection(ArchipelagoSession connection)
    {
        LaikaMod.ResetQuestRecoveryConnection();
        questAuthenticatedIdentity = null;
        roomLocations.Clear();
        retryChecks.Clear();
        retryRound = 0;
        lock (questConfirmationLock)
        {
            questConfirmationSession = connection;
            confirmedQuestLocations.Clear();
            awaitingConfirmation.Clear();
        }
        connection.Socket.PacketReceived += packet =>
        {
            if (packet == null) return;
            string name = packet.GetType().Name;
            if (name != "ConnectedPacket" && name != "RoomUpdatePacket") return;
            try
            {
                // MultiClient 6.7.1 names these differently on login vs updates.
                var connected = packet as ConnectedPacket;
                var update = packet as RoomUpdatePacket;
                var ids = connected != null ? connected.LocationsChecked : update.CheckedLocations;
                if (ids == null) return;
                List<long> acknowledgments = null;
                lock (questConfirmationLock)
                {
                    if (!ReferenceEquals(questConfirmationSession, connection)) return;
                    foreach (long id in ids)
                    {
                        if (confirmedQuestLocations.Add(id) && awaitingConfirmation.Remove(id))
                        {
                            if (acknowledgments == null) acknowledgments = new List<long>();
                            acknowledgments.Add(id);
                        }
                    }
                }
                if (acknowledgments != null)
                    LaikaMod.LogInfo("Server confirmed check(s): " + string.Join(", ", acknowledgments) + ".");
            }
            catch (Exception ex) { LaikaMod.LogWarning("AP QUEST RECOVERY: confirmation parse failed: " + ex.Message); }
        };
    }

    internal bool IsQuestCheckServerConfirmed(long id)
    {
        if (!QuestRecoveryConnectionMatches) return false;
        lock (questConfirmationLock)
            return ReferenceEquals(session, questConfirmationSession) && confirmedQuestLocations.Contains(id);
    }

    internal bool HasRoomLocation(long id) => QuestRecoveryConnectionMatches && roomLocations.Contains(id);

    internal void TrackSubmission(long id)
    {
        lock (questConfirmationLock)
            if (!confirmedQuestLocations.Contains(id)) awaitingConfirmation.Add(id);
    }

    internal void SendQuestRecoveryChecks(List<long> earned)
    {
        if (!QuestRecoveryConnectionMatches || earned == null) return;
        retryChecks.Clear();
        foreach (long id in earned)
        {
            if (!roomLocations.Contains(id))
            {
                LaikaMod.LogWarningOccasionally("absent-" + id,
                    $"Recorded check #{id} is absent from this room. Skipping it. Verify the world version and options.");
                continue;
            }
            if (IsQuestCheckServerConfirmed(id))
            {
                if (!LaikaMod.HasLocationBeenSent(id)) LaikaMod.MarkLocationCheckedAndSent(id);
            }
            else retryChecks.Add(id);
        }
        if (retryChecks.Count == 0)
        {
            retryRound = 0;
            return;
        }
        foreach (long id in retryChecks) TrackSubmission(id);
        // Raw LocationChecks avoids MultiClient's optimistic local deduplication.
        session.Socket.SendPacket(new LocationChecksPacket { Locations = retryChecks.ToArray() });
        if (++retryRound == 1 || LaikaMod.VerboseDiagnostics)
            LaikaMod.LogInfo("Checks submitted for recovery, waiting for server confirmation. IDs: " + string.Join(", ", retryChecks));
        else if (retryRound == 3 || retryRound % 10 == 0)
            LaikaMod.LogWarning("Still waiting for " + retryChecks.Count + " check(s) after " + retryRound +
                " attempts. Reconnect to the same room if this persists. IDs: " + string.Join(", ", retryChecks));
    }
}
