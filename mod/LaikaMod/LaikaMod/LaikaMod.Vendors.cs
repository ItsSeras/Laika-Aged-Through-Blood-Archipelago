using HarmonyLib;
using Laika.Crafting;
using Laika.Inventory;
using Laika.Persistence;
using Laika.UI.InGame.Crafting;
using System.Collections;
using TMPro;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

public partial class LaikaMod
{
    private static bool CompletedFlag(string name)
    {
        var manager = MonoSingleton<ProgressionManager>.Instance;
        return manager != null && manager.ProgressionData != null &&
            manager.ProgressionData.GetAchievementCompleted(name);
    }

    internal static int CapacityTarget(string id, int tier)
    {
        return 2 + Math.Max(0, Math.Min(id == "MONEYSACKS" ? 4 : 2, tier));
    }

    private static readonly FieldInfo bikeCapacity = AccessTools.Field(typeof(WeaponsInventory), "maxBikeWeapons");

    private static bool ReadCapacity(string id, out int count)
    {
        count = 0;
        var manager = MonoSingleton<ProgressionManager>.Instance;
        if (manager == null || manager.LocalSaveData == null) return false;
        if (id == "MONEYSACKS")
            count = manager.LocalSaveData.maxMoneySacks;
        else
        {
            var weapons = Singleton<WeaponsInventory>.Instance;
            if (id != "BIKEWEAPONS" || weapons == null || weapons.Weapons == null || bikeCapacity == null)
                return false;
            count = (int)bikeCapacity.GetValue(weapons);
        }
        return count >= 2;
    }

    private static bool GrantCapacity(PendingItem item)
    {
        int count;
        if (WorldOptions.ZootZoeyLegacy || !ReadCapacity(item.Id, out count)) return false;
        int target = CapacityTarget(item.Id, item.Amount);
        if (count >= target) return true;
        if (item.Id == "MONEYSACKS")
            MonoSingleton<ProgressionManager>.Instance.LocalSaveData.IncreaseMoneySacks(target - count);
        else
        {
            var weapons = Singleton<WeaponsInventory>.Instance;
            if (weapons.GetBikeWeapons(true).Count != count) return false;
            for (int i = count; i < target; ++i) weapons.UpgradeMaxBikeWeapons();
        }
        LogInfo($"{item.DisplayName} applied. Capacity changed from {count} to {target}.");
        return true;
    }

    private static int vendorPopupFrame = -1;
    private static APLocationDefinition vendorPopupLocation;

    private static bool RandomShops => SessionState != null && SessionState.APEnabled &&
        WorldOptions != null && !WorldOptions.ZootZoeyLegacy;

    private static bool AlreadyEarned(APLocationDefinition location)
    {
        return SessionState.QuestCheckJournal?.EarnedLocations?.Contains(location.LocationId) == true ||
            SessionState.SentLocationIds?.Contains(location.LocationId) == true;
    }

    private static bool VendorRecipe(CraftingRecipeDataBase recipe, out APLocationDefinition location)
    {
        location = null;
        return RandomShops && recipe != null && !string.IsNullOrEmpty(recipe.Id) &&
            TryGetLocationDefinition(recipe.Id, out location) && location.Category == "Vendor";
    }

    private static readonly Dictionary<string, string> priorPurchase = new Dictionary<string, string>
    {
        { "R_B_MONEYSACKS_2", "R_B_MONEYSACKS_1" },
        { "R_B_MONEYSACKS_3", "R_B_MONEYSACKS_2" },
        { "R_B_MONEYSACKS_4", "R_B_MONEYSACKS_3" },
        { "R_B_BIKEWEAPONS_2", "R_B_BIKEWEAPONS_1" },
        { "R_WU_PISTOL_LVL3", "R_WU_PISTOL_LVL2" },
        { "R_WU_PISTOL_LVL4", "R_WU_PISTOL_LVL3" },
        { "R_WU_SHOTGUN_LVL3", "R_WU_SHOTGUN_LVL2" },
        { "R_WU_SHOTGUN_LVL4", "R_WU_SHOTGUN_LVL3" },
        { "R_WU_SNIPER_LVL3", "R_WU_SNIPER_LVL2" },
        { "R_WU_SNIPER_LVL4", "R_WU_SNIPER_LVL3" },
        { "R_WU_UZI_LVL3", "R_WU_UZI_LVL2" },
        { "R_WU_UZI_LVL4", "R_WU_UZI_LVL3" },
        { "R_WU_ROCKETLAUNCHER_LVL3", "R_WU_ROCKETLAUNCHER_LVL2" },
        { "R_WU_ROCKETLAUNCHER_LVL4", "R_WU_ROCKETLAUNCHER_LVL3" },
        { "R_WU_CROSSBOW_LVL3", "R_WU_CROSSBOW_LVL2" },
        { "R_WU_CROSSBOW_LVL4", "R_WU_CROSSBOW_LVL3" },
    };

    private static bool AvailableForPurchase(APLocationDefinition location)
    {
        if (AlreadyEarned(location)) return false;
        string id = location.InternalId;
        if (id.StartsWith("R_WU_", StringComparison.Ordinal))
        {
            string weapon = id.Substring(5, id.LastIndexOf("_LVL", StringComparison.Ordinal) - 5);
            var inventory = Singleton<WeaponsInventory>.Instance;
            bool owned = inventory != null && inventory.Weapons != null && inventory.HasWeapon("I_W_" + weapon);
            // Older rooms could put the weapon behind its own upgrade check.
            if (!owned && (WorldOptions.WeaponOwnedUpgrades ||
                (weapon != "PISTOL" && !AlreadyEarned(LocationDefinitionsByInternalId["R_W_" + weapon]))))
                return false;
        }
        string previous;
        return !priorPurchase.TryGetValue(location.InternalId, out previous) ||
            AlreadyEarned(LocationDefinitionsByInternalId[previous]);
    }

    private static bool BuildsWeapon(CraftingRecipeDataWeapon recipe)
    {
        return recipe != null && WorldOptions.WeaponMode == WeaponGrantMode.Crafting &&
            recipe.Id != "R_W_CROSSBOW" && !Singleton<WeaponsInventory>.Instance.HasWeapon(recipe.result);
    }

    // The station filters by native progression before asking the recipe whether
    // it's unlocked. I put unsold tiers back at the station as well as in the UI.
    [HarmonyPatch]
    private static class VendorAvailability
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(CraftingRecipeDataBags), "IsRecipeUnlocked");
            yield return AccessTools.Method(typeof(CraftingRecipeDataWeapon), "IsRecipeUnlocked");
            yield return AccessTools.Method(typeof(CraftingRecipeDataWeaponUpgrade), "IsRecipeUnlocked");
        }

        static bool Prefix(CraftingRecipeDataBase __instance, ref bool __result)
        {
            APLocationDefinition location;
            if (!VendorRecipe(__instance, out location)) return true;
            __result = AvailableForPurchase(location);
            return false;
        }
    }

    // Direct seeds don't contain the unique weapon parts. Keep the native price
    // and common ingredients on a separate recipe so AP Off never inherits edits.
    private static readonly Dictionary<string, CraftingRecipeDataWeapon> directRecipes =
        new Dictionary<string, CraftingRecipeDataWeapon>();

    private static CraftingRecipeDataWeapon PurchaseRecipe(CraftingRecipeDataWeapon source)
    {
        CraftingRecipeDataWeapon recipe;
        if (directRecipes.TryGetValue(source.Id, out recipe) && recipe != null) return recipe;
        recipe = ScriptableObject.CreateInstance<CraftingRecipeDataWeapon>();
        recipe.hideFlags = HideFlags.HideAndDontSave;
        recipe.Id = source.Id;
        recipe.Price = source.Price;
        recipe.result = source.result;
        recipe.Ingredients = new ItemDataIntDictionary();
        foreach (var ingredient in source.Ingredients)
            if (!ingredient.Key.id.StartsWith("I_MATERIAL_", StringComparison.Ordinal))
                recipe.Ingredients.Add(ingredient.Key, ingredient.Value);
        directRecipes[source.Id] = recipe;
        return recipe;
    }

    [HarmonyPatch(typeof(CraftingStation), "GetUnlockedRecipes")]
    private static class VendorStock
    {
        static void Postfix(List<ProgressionActivatedRecipe> ___progressionActivatedRecipes,
            List<CraftingRecipeDataBase> __result)
        {
            if (!RandomShops || ___progressionActivatedRecipes == null) return;
            foreach (var gated in ___progressionActivatedRecipes)
            {
                APLocationDefinition location;
                if (gated == null || !VendorRecipe(gated.Recipe, out location)) continue;
                var weapon = gated.Recipe as CraftingRecipeDataWeapon;
                if (BuildsWeapon(weapon)) continue; // Vanilla requires the blueprint and matching part.
                __result.Remove(gated.Recipe);
                if (AvailableForPurchase(location))
                    __result.Add(weapon != null ? PurchaseRecipe(weapon) : gated.Recipe);
            }
        }
    }

    [HarmonyPatch]
    private static class VendorCheckIcon
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.PropertyGetter(typeof(CraftingRecipeDataBags), "RecipeIcon");
            yield return AccessTools.PropertyGetter(typeof(CraftingRecipeDataWeapon), "RecipeIcon");
            yield return AccessTools.PropertyGetter(typeof(CraftingRecipeDataWeaponUpgrade), "RecipeIcon");
        }

        static void Postfix(CraftingRecipeDataBase __instance, ref Sprite __result)
        {
            APLocationDefinition location;
            if (VendorRecipe(__instance, out location))
                __result = GetRenatoPopupLogoSprite() ?? __result;
        }
    }

    [HarmonyPatch]
    private static class VendorCheckLabel
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.PropertyGetter(typeof(CraftingRecipeDataBags), "RecipeTitle");
            yield return AccessTools.PropertyGetter(typeof(CraftingRecipeDataWeapon), "RecipeTitle");
            yield return AccessTools.PropertyGetter(typeof(CraftingRecipeDataWeaponUpgrade), "RecipeTitle");
        }

        static void Postfix(CraftingRecipeDataBase __instance, ref string __result)
        {
            APLocationDefinition location;
            if (VendorRecipe(__instance, out location))
                __result = (BuildsWeapon(__instance as CraftingRecipeDataWeapon) ? "[Craft + AP] " : "[AP check] ") + __result;
        }
    }

    // Only the highlighted offer is scouted. I cancel stale previews when
    // the player moves the cursor, closes the shop or changes sessions.
    [HarmonyPatch(typeof(CraftingRecipePreviewWidget), "SetUp")]
    private static class VendorPreview
    {
        private static int selection;

        static void Postfix(CraftingRecipePreviewWidget __instance, object data, TextMeshProUGUI ___descriptionLabel)
        {
            int token = ++selection;
            var recipe = data as CraftingRecipeDataBase;
            APLocationDefinition location;
            if (!VendorRecipe(recipe, out location) || ___descriptionLabel == null) return;

            string label = BuildsWeapon(recipe as CraftingRecipeDataWeapon) ? "Craft + send" : "Send";
            APLocationPreview cached;
            var client = ArchipelagoClientManager.Instance;
            if (client != null && client.QuestRecoveryConnectionMatches &&
                client.TryGetCachedLocationPreview(location.LocationId, out cached))
            {
                ___descriptionLabel.text = label + " " + APPresentationPlainText(cached.DisplayText);
                return;
            }
            ___descriptionLabel.text = label + " an Archipelago check.";
            if (CoroutineRunner != null)
                CoroutineRunner.StartCoroutine(Preview(__instance, ___descriptionLabel, location, token, label));
        }

        private static IEnumerator Preview(CraftingRecipePreviewWidget widget, TextMeshProUGUI description,
            APLocationDefinition location, int token, string label)
        {
            var state = SessionState;
            string identity = state.SessionIdentityKey;
            var wait = new WaitForSecondsRealtime(0.2f);
            for (int attempt = 0; attempt < 25; ++attempt)
            {
                yield return wait;
                if (token != selection || widget == null || !widget.isActiveAndEnabled ||
                    !RandomShops || state != SessionState || identity != state.SessionIdentityKey) yield break;
                var client = ArchipelagoClientManager.Instance;
                if (client == null || !client.QuestRecoveryConnectionMatches) yield break;
                var item = client.GetLocationPreview(location.LocationId, WorldOptions.AutomaticPurchaseHints, "Camp purchase");
                if (item == null) continue;
                description.text = label + " " + APPresentationPlainText(item.DisplayText);
                yield break;
            }
        }
    }

    // Result runs after the game's price and ingredient checks. Only returning
    // true lets CraftingStation deduct the cost and save. An offline purchase
    // must have durable evidence before I let that happen.
    [HarmonyPatch]
    private static class VendorResult
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(CraftingRecipeDataBags), "Result");
            yield return AccessTools.Method(typeof(CraftingRecipeDataWeapon), "Result");
            yield return AccessTools.Method(typeof(CraftingRecipeDataWeaponUpgrade), "Result");
        }

        static bool Prefix(CraftingRecipeDataBase __instance, ref bool __result)
        {
            APLocationDefinition location;
            if (!VendorRecipe(__instance, out location)) return true;
            __result = false;
            APQuestSaveBinding binding;
            APQuestCheckJournal journal;
            var client = ArchipelagoClientManager.Instance;
            if (!TryGetQuestRecoveryContext(out binding, out journal) || !AvailableForPurchase(location) ||
                (client != null && client.QuestRecoveryConnectionMatches && !client.HasRoomLocation(location.LocationId)))
            {
                AnnounceAPWarning("Shop unavailable. Check the AP save and connection or reopen the shop.");
                return false;
            }

            var weapon = __instance as CraftingRecipeDataWeapon;
            bool build = BuildsWeapon(weapon);
            if (build && !CompletedFlag("G_GUN_RECEIVED")) return false;

            if (!RecordEarnedLocationForRecovery(location))
            {
                journal.EarnedLocations.Remove(location.LocationId);
                AnnounceAPWarning("Purchase could not be recorded. No materials were charged.");
                return false;
            }

            // This is the only mode in which the unique part goes into a real
            // weapon. Leave the station to charge it once, just like vanilla.
            if (build && !Singleton<WeaponsInventory>.Instance.AddWeapon(weapon.result))
            {
                journal.EarnedLocations.Remove(location.LocationId);
                journal.Dirty = true;
                CommitQuestJournal(journal);
                LogWarning($"Zoey could not build {location.DisplayName}. Purchase cancelled.");
                return false;
            }
            __result = true;
            return false;
        }
    }

    [HarmonyPatch(typeof(CraftingStation), "TryCraftRecipe", new Type[] { typeof(CraftingRecipeDataBase) })]
    private static class SendPurchaseAfterPayment
    {
        static void Postfix(CraftingRecipeDataBase recipe, bool __result)
        {
            APLocationDefinition location;
            if (__result && VendorRecipe(recipe, out location))
            {
                TrySendLocationCheck(location, "Camp purchase", false);
                // CraftingView opens its own popup synchronously after payment.
                vendorPopupFrame = Time.frameCount;
                vendorPopupLocation = location;
            }
        }
    }
}
