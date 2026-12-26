using HarmonyLib;
using Laika.Inventory;
using Laika.Persistence;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

public partial class LaikaMod
{
    // v0.1.7: Blueprint/material receipts are independent in Crafting;
    // Direct keeps full weapon grants. Legacy combo receipts cannot refund materials.
    // Weapon-mode helpers.
    //
    // Direct mode:
    // Returns the weapon itself.
    //
    // Crafting mode:
    // Returns only the blueprint. Its material has a separate AP item and receipt.
    //
    // Note:
    // Crossbow does not currently have a clean one-to-one unique crafting material,
    // so it should remain direct-only until a better crafting-mode design is decided.
    internal static PendingItem GetWeaponUnlockItem(
        string directWeaponId,
        string directDisplayName,
        string craftingMaterialId,
        string craftingDisplayName)
    {
        if (WorldOptions.WeaponMode == WeaponGrantMode.Crafting)
        {
            return new PendingItem(ItemKind.KeyItem, craftingMaterialId.Replace("I_MATERIAL_", "I_RECIPE_"), 1, "Blueprint: " + directDisplayName);
        }

        return new PendingItem(ItemKind.Weapon, directWeaponId, 1, directDisplayName);
    }

    internal static bool IsWeaponBlueprint(string itemId)
    {
        return itemId == "I_RECIPE_SHOTGUN" || itemId == "I_RECIPE_SNIPER" ||
            itemId == "I_RECIPE_UZI" || itemId == "I_RECIPE_ROCKETLAUNCHER";
    }

    internal static bool HasLearnedWeaponBlueprint(string itemId)
    {
        if (!IsWeaponBlueprint(itemId))
            return false;
        var progression = MonoSingleton<ProgressionManager>.Instance;
        return progression != null && progression.ProgressionData != null &&
            progression.ProgressionData.GetAchievementCompleted(itemId);
    }

    // Older builds journaled blueprint unlocks as materials. Do not replay
    // those erroneous consumable grants. Standalone material receipts remain valid.
    internal static bool IsLegacyWeaponUnlockMaterial(ItemKind kind, long apItemId)
    {
        return kind == ItemKind.Material &&
            ((apItemId >= 1100L && apItemId <= 1103L) ||
             (apItemId >= 1160L && apItemId <= 1163L));
    }

    internal static string StarterWeaponId(string name)
    {
        switch (name)
        {
            case "Pistol (Weapon)": return "I_W_PISTOL";
            case "Sniper Rifle (Weapon)": return "I_W_SNIPER";
            case "Machine Gun (Weapon)": return "I_W_UZI";
            default: return "";
        }
    }

    private static bool ShuffleStarter => SessionState?.APEnabled == true &&
        !string.IsNullOrEmpty(WorldOptions?.FirstWeapon);

    private static void CheckFirstWeapon(string source)
    {
        APLocationDefinition check;
        if (ShuffleStarter && TryGetLocationDefinition("AP_FIRST_WEAPON", out check) && !AlreadyEarned(check))
            TrySendLocationCheck(check, source, false);
    }

    // Only the scripted handoff may substitute the gun. Let vanilla set the alarm,
    // update the camera and equip the bike, then put the prefab reference back.
    [HarmonyPatch(typeof(D_0_Dying_Functions), "EquipWeapon")]
    private static class JakobWeaponHandoff
    {
        static void Prefix(ref ItemDataWeapon ___basicPistol, out ItemDataWeapon __state)
        {
            __state = null;
            if (!ShuffleStarter || IsGrantingAPItem || ___basicPistol == null) return;
            var replacement = Singleton<ItemDataLoader>.Instance.FindWeapon(WorldOptions.FirstWeapon);
            if (replacement == null)
            {
                LogWarning("Jakob could not find the rolled weapon. Keeping the tutorial pistol for safety.");
                return;
            }
            __state = ___basicPistol;
            ___basicPistol = replacement;
        }

        static Exception Finalizer(ref ItemDataWeapon ___basicPistol, ItemDataWeapon __state, Exception __exception)
        {
            if (__state != null)
            {
                ___basicPistol = __state;
                if (__exception == null && CompletedFlag("G_GUN_RECEIVED"))
                {
                    CheckFirstWeapon("Jakob handoff");
                    RequestReceivedItemPump("tutorial weapon equipped");
                }
            }
            return __exception;
        }
    }

    // Preserve the vanilla pistol repair in unshuffled rooms only.
    internal static void EnqueueRequiredStartingItems()
    {
        if (ShuffleStarter) return;
        if (SessionState == null || !SessionState.APEnabled)
            return;

        try
        {
            ProgressionManager progression =
                MonoSingleton<ProgressionManager>.Instance;

            WeaponsInventory weapons =
                Singleton<WeaponsInventory>.Instance;

            if (progression == null ||
                progression.ProgressionData == null ||
                weapons == null)
            {
                return;
            }

            // Adding a first weapon changes vanilla tutorial progression.
            // Only repair the Pistol once this flag is already active.
            if (!progression.ProgressionData.GetAchievementCompleted(
                "G_GUN_RECEIVED"))
            {
                return;
            }

            if (weapons.HasWeapon("I_W_PISTOL"))
                return;

            foreach (PendingItem queuedItem in PendingItemQueue)
            {
                if (queuedItem != null &&
                    queuedItem.Kind == ItemKind.Weapon &&
                    queuedItem.Id == "I_W_PISTOL")
                {
                    return;
                }
            }

            LogInfo(
                "PISTOL SAFETY: G_GUN_RECEIVED is already active, " +
                "but the Pistol is missing. Queueing the safety Pistol."
            );

            EnqueueItem(
                new PendingItem(ItemKind.Weapon, "I_W_PISTOL", 1, "Pistol")
            );
        }
        catch (Exception ex)
        {
            LogWarning($"EnqueueRequiredStartingItems failed:\n{ex}");
        }
    }

    internal static PendingItem GetRocketLauncherUnlockItem()
    {
        return GetWeaponUnlockItem(
            "I_W_ROCKETLAUNCHER",
            "Rocket Launcher",
            "I_MATERIAL_ROCKETLAUNCHER",
            "Weapon Crafting Material: Missile"
        );
    }

    internal static PendingItem GetShotgunUnlockItem()
    {
        return GetWeaponUnlockItem(
            "I_W_SHOTGUN",
            "Shotgun",
            "I_MATERIAL_SHOTGUN",
            "Weapon Crafting Material: Rusty Spring"
        );
    }

    internal static PendingItem GetSniperUnlockItem()
    {
        return GetWeaponUnlockItem(
            "I_W_SNIPER",
            "Sniper Rifle",
            "I_MATERIAL_SNIPER",
            "Weapon Crafting Material: Magnifying Glass"
        );
    }

    internal static PendingItem GetMachineGunUnlockItem()
    {
        return GetWeaponUnlockItem(
            "I_W_UZI",
            "Machine Gun",
            "I_MATERIAL_UZI",
            "Weapon Crafting Material: Titanium Plates"
        );
    }
}
