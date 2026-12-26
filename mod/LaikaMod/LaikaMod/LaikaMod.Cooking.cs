using HarmonyLib;
using Laika.Cooking;
using Laika.Persistence;
using Laika.UI.InGame;
using Laika.UI.InGame.Cooking;
using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using TMPro;
using UnityEngine.UI;

public partial class LaikaMod
{
    internal const int RecipeCount = 17;
    private static readonly HashSet<string> learnedRecipes = new HashSet<string>(StringComparer.Ordinal);
    private static SaveData recipeSave;
    private static string recipeRun;
    private static int CurrentRecipeCount =>
        recipeSave != null && ReferenceEquals(recipeSave, APItemDeliverySaveData) &&
        APItemDeliverySaveSlot == ActiveSaveSlotIndex && SessionState?.APEnabled == true &&
        recipeRun == SessionState.QuestCheckJournal?.RunId ? learnedRecipes.Count : 0;

    private static void ResetRecipeProgress()
    {
        learnedRecipes.Clear();
        recipeSave = null;
        recipeRun = null;
    }

    // Use the game's stable IDs even with a translated UI. Reading the registry
    // directly here allows a goal to count dishes with their checks disabled.
    private static bool KnownDish(CookingRecipeBase dish)
    {
        APLocationDefinition definition;
        return dish != null && LocationDefinitionsByInternalId.TryGetValue("COOK_" + dish.Id, out definition)
            && definition.Category == "Recipe";
    }

    [HarmonyPatch(typeof(CookingRecipeBase), nameof(CookingRecipeBase.Cook))]
    private static class AfterCampfireMeal
    {
        // Only replace the buff application inside Cook. The game's original
        // recipe, achievement and discovery logic all run exactly once.
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var add = AccessTools.Method(typeof(LaikaUpgradesManager), nameof(LaikaUpgradesManager.AddUpgrade));
            var apply = AccessTools.Method(typeof(LaikaMod), nameof(ApplyCampfireBuff));
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(add))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = apply;
                }
                yield return instruction;
            }
        }

        static void Postfix(CookingRecipeBase __instance)
        {
            if (SessionState?.APEnabled != true || (!WorldOptions.RecipeChecks && !IsGoalCategoryEnabled("recipes")) ||
                !KnownDish(__instance) || learnedRecipes.Contains(__instance.Id)) return;
            // Submit the check before reporting victory (some rooms release
            // the remaining locations automatically as soon as a player wins).
            try
            {
                APLocationDefinition location;
                if (TryGetLocationDefinition("COOK_" + __instance.Id, out location) && !AlreadyEarned(location))
                    TrySendLocationCheck(location, "Campfire discovery", false);
                PollQuestCheckRecovery(true);
            }
            catch (Exception ex)
            {
                LogWarningOccasionally("cook", "Campfire check will retry from the recipe book. " + ex.Message);
            }
        }
    }

    private static void SyncLearnedRecipes(APQuestCheckJournal journal)
    {
        bool goal = IsGoalCategoryEnabled("recipes");
        if (!goal && !WorldOptions.RecipeChecks) return;
        var manager = MonoSingleton<LaikaUpgradesManager>.Instance;
        if (manager == null || manager.unlockedRecipes == null) return;
        if (!ReferenceEquals(recipeSave, APItemDeliverySaveData) || recipeRun != journal.RunId)
        {
            ResetRecipeProgress();
            recipeSave = APItemDeliverySaveData;
            recipeRun = journal.RunId;
        }

        int before = learnedRecipes.Count;
        foreach (var dish in manager.unlockedRecipes)
        {
            if (!KnownDish(dish) || !learnedRecipes.Add(dish.Id)) continue;
            if (WorldOptions.RecipeChecks)
                EarnQuestLocation(journal, "COOK_" + dish.Id);
        }
        if (before == learnedRecipes.Count) return;
        LogInfo($"Campfire discoveries in this save: {learnedRecipes.Count}/{RecipeCount}.");
        if (goal) EvaluateAPGoalCompletion("campfire recipes");
    }

    // Choose from native data, never Cook() or TryUnlockRecipe(). Prefer a new
    // effect and never shorten or weaken an active one if every type is active.
    private static readonly Random recipeRandom = new Random();
    private static CookingRecipeBase ChooseRecipeBuff(LaikaUpgradesManager manager)
    {
        if (manager == null || manager.recipes == null || manager.activeUpgrades == null) return null;
        var fresh = new List<CookingRecipeBase>();
        var refresh = new List<CookingRecipeBase>();
        foreach (var recipe in manager.recipes)
        {
            if (!KnownDish(recipe) || recipe.Duration <= 0) continue;
            Upgrade active;
            if (!manager.activeUpgrades.TryGetValue(recipe.UpgradeType, out active))
                fresh.Add(recipe);
            else if (active != null && recipe.Value >= active.Value && recipe.Duration >= active.Duration - active.CurrentTime)
                refresh.Add(recipe);
        }
        var choices = fresh.Count > 0 ? fresh : refresh;
        return choices.Count == 0 ? null : choices[recipeRandom.Next(choices.Count)];
    }

    private static Upgrade BuildBuff(CookingRecipeBase dish) =>
        new Upgrade(dish.UpgradeType, dish.Tier, dish.Value, dish.Duration, dish.IsPercentage);

    private static void AnnounceRecipeBuff(CookingRecipeBase dish)
    {
        // The game's localized description can wrap the number in a red TMP tag.
        string effect = Regex.Replace(dish.RecipeDescription, "<[^>]+>", "").Trim().TrimEnd('.');
        AnnounceAPActivity(BuildGrantedOverlayLine(
            $"{dish.RecipeTitle} buff ({dish.Duration / 60} min) - {effect}", 2120L));
    }

    private static bool RandomizeMeals => SessionState?.APEnabled == true && WorldOptions.RandomizeCookingBuffs;

    // The result popup is shown before the player presses Eat. Keep the roll
    // on that popup's callback so closing a menu can't affect a later meal.
    private static CookingRecipeBase confirmedBuff;

    [HarmonyPatch(typeof(CookingRecipePreview), "ShowRecipe")]
    private static class CampfireBuffPreview
    {
        static void Postfix(CookingRecipePreview __instance, TextMeshProUGUI ___recipeDescription,
            UpgradeTierDisplay ___tierDisplay, TextMeshProUGUI ___duration, Image ___durationBg)
        {
            if (!RandomizeMeals || !KnownDish(__instance.Recipe)) return;
            var popup = __instance.GetComponentInParent<CookedRecipePopup>(true);
            if (popup == null)
            {
                // The recipe book and ingredient preview do not roll a buff.
                if (___recipeDescription) ___recipeDescription.text = "Random buff when cooked";
                if (___tierDisplay) ___tierDisplay.gameObject.SetActive(false);
                if (___duration) ___duration.text = "";
                if (___durationBg) ___durationBg.gameObject.SetActive(false);
                return;
            }

            var data = Traverse.Create(popup).Field("cookingData").GetValue<CookedRecipePopup.Data>();
            if (data?.OnCookingComplete == null || data.Recipe != __instance.Recipe) return;
            var buff = ChooseRecipeBuff(MonoSingleton<LaikaUpgradesManager>.Instance);
            if (buff == null) return;
            if (___recipeDescription) ___recipeDescription.text = buff.RecipeDescription;
            if (___tierDisplay) ___tierDisplay.SetUp(buff);
            if (___duration) ___duration.text = TimeSpan.FromSeconds(buff.Duration).ToString(@"mm\:ss");
            var complete = data.OnCookingComplete;
            data.OnCookingComplete = recipe =>
            {
                confirmedBuff = buff;
                try { complete(recipe); }
                finally { confirmedBuff = null; }
            };
        }
    }

    private static void ApplyCampfireBuff(LaikaUpgradesManager manager, Upgrade original)
    {
        var buff = RandomizeMeals ? confirmedBuff ?? ChooseRecipeBuff(manager) : null;
        manager.AddUpgrade(buff == null ? original : BuildBuff(buff));
        if (buff != null) AnnounceRecipeBuff(buff);
    }

    private static bool GrantRecipeBuff(PendingItem item)
    {
        SaveData save;
        string marker;
        bool applied;
        if (!PrepareAPConsumableGrant(item, out save, out marker, out applied)) return false;
        if (applied) return true;
        var manager = MonoSingleton<LaikaUpgradesManager>.Instance;
        var dish = ChooseRecipeBuff(manager);
        if (dish == null) return false;
        var upgrade = BuildBuff(dish);
        // AddUpgrade saves synchronously. Persist the receipt with it so an
        // expired or consumed effect cannot be renewed by reconnecting.
        var receipt = AddAPConsumableMarker(save, marker, item.Amount);
        try
        {
            manager.AddUpgrade(upgrade);
        }
        catch
        {
            Upgrade current;
            if (!manager.activeUpgrades.TryGetValue(dish.UpgradeType, out current) ||
                current.Value != dish.Value || current.Duration != dish.Duration || current.CurrentTime > 0)
                save.values.Remove(receipt);
            throw;
        }
        AnnounceRecipeBuff(dish);
        return true;
    }
}
