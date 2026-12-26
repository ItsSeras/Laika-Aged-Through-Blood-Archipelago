using HarmonyLib;
using Laika.Inventory;
using System;
using System.Reflection;
using System.Collections.Generic;
using UnityEngine;

public partial class LaikaMod
{
    // Start can run during additive loading. Wait for the same source to
    // finish loading before recording an already-placed gift. Never send
    // packets, write saves or generate log lines from CanInteract polling.
    private static readonly Dictionary<string, PuppyGiftPickItem> placedGiftSources =
        new Dictionary<string, PuppyGiftPickItem>();

    private static void RecordPlacedGiftSources(APQuestCheckJournal journal)
    {
        if (placedGiftSources.Count == 0) return;
        foreach (var source in placedGiftSources)
        {
            if (source.Value == null || !source.Value.gameObject.scene.isLoaded ||
                !IsPuppyGiftPlacedInHouse(source.Key)) continue;
            APLocationDefinition gift;
            if (!TryGetLocationDefinition(source.Key, out gift) ||
                journal.EarnedLocations.Contains(gift.LocationId) || HasSentLocationCheck(gift)) continue;
            EarnQuestLocation(journal, source.Key);
            nextQuestRecoverySend = 0;
            LogInfo($"Found the pickup for an already placed gift: {gift.DisplayName} (#{gift.LocationId}). Queued for verification.");
        }
        placedGiftSources.Clear();
    }

    // Puppy gift Harmony patches.
    // These keep AP-owned but unchecked Puppy gifts visible/interactable until their AP checks are sent.
    [HarmonyPatch(typeof(PuppyGiftPickItem), "Start")]
    public class PuppyGiftPickItem_Start_APOwnedUncheckedGiftPatch
    {
        private static readonly FieldInfo GiftField =
            typeof(PuppyGiftPickItem).GetField(
                "gift",
                BindingFlags.Instance | BindingFlags.NonPublic
            );

        private static readonly FieldInfo GfxField =
            typeof(PuppyGiftPickItem).GetField(
                "gfx",
                BindingFlags.Instance | BindingFlags.NonPublic
            );

        static void Postfix(PuppyGiftPickItem __instance)
        {
            try
            {
                if (__instance == null)
                    return;

                if (LaikaMod.SessionState == null || !LaikaMod.SessionState.APEnabled)
                    return;

                if (GiftField == null)
                    return;

                ItemData gift = GiftField.GetValue(__instance) as ItemData;
                if (gift == null || string.IsNullOrEmpty(gift.id))
                    return;

                APLocationDefinition definition;
                if (!LaikaMod.TryGetLocationDefinition(gift.id, out definition))
                    return;

                if (definition.Category != "PuppyGift")
                    return;

                if (LaikaMod.HasSentLocationCheck(definition))
                    return;

                if (IsPuppyGiftPlacedInHouse(gift.id))
                {
                    placedGiftSources[gift.id] = __instance;
                    LogInfo($"Gift already placed: {definition.DisplayName}. Waiting for this save to finish loading.");
                    return;
                }

                if (!LaikaMod.HasReceivedAPItem(ItemKind.PuppyTreat, gift.id))
                    return;

                if (GfxField == null) return;
                SpriteRenderer gfx = GfxField.GetValue(__instance) as SpriteRenderer;
                if (gfx != null)
                {
                    gfx.enabled = true;
                }

                LaikaMod.LogInfo(
                    $"PUPPY GIFT PICKUP: kept AP-owned unchecked gift visible -> {gift.id}, location={definition.DisplayName}"
                );
            }
            catch (Exception ex)
            {
                LaikaMod.LogWarning($"PuppyGiftPickItem_Start_APOwnedUncheckedGiftPatch exception:\n{ex}");
            }
        }
    }

    [HarmonyPatch(typeof(PuppyGiftPickItem), "CanInteract")]
    public class PuppyGiftPickItem_CanInteract_APOwnedUncheckedGiftPatch
    {
        private static readonly FieldInfo GiftField =
            typeof(PuppyGiftPickItem).GetField(
                "gift",
                BindingFlags.Instance | BindingFlags.NonPublic
            );

        static void Postfix(PuppyGiftPickItem __instance, ref bool __result)
        {
            try
            {
                if (__result)
                    return;

                if (__instance == null)
                    return;

                if (LaikaMod.SessionState == null || !LaikaMod.SessionState.APEnabled)
                    return;

                if (GiftField == null)
                    return;

                ItemData gift = GiftField.GetValue(__instance) as ItemData;
                if (gift == null || string.IsNullOrEmpty(gift.id))
                    return;

                APLocationDefinition definition;
                if (!LaikaMod.TryGetLocationDefinition(gift.id, out definition))
                    return;

                if (definition.Category != "PuppyGift")
                    return;

                if (LaikaMod.HasSentLocationCheck(definition))
                    return;

                if (IsPuppyGiftPlacedInHouse(gift.id)) return;

                if (!LaikaMod.HasReceivedAPItem(ItemKind.PuppyTreat, gift.id))
                    return;

                __result = true;
            }
            catch (Exception ex)
            {
                LaikaMod.LogWarning($"PuppyGiftPickItem_CanInteract_APOwnedUncheckedGiftPatch exception:\n{ex}");
            }
        }
    }
}