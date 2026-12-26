from dataclasses import dataclass

from .Locations import RECIPE_INGREDIENTS

from Options import Choice, DefaultOnToggle, OptionSet, PerGameCommonOptions, Range, StartInventoryPool, Toggle


GOAL_CATEGORY_BOSSES = "bosses"
GOAL_CATEGORY_PUPPY_GIFTS = "puppy_gifts"
GOAL_CATEGORY_WASTELANDERS = "wastelanders"

GOAL_CATEGORY_RECIPES = "recipes"

DEFAULT_GOAL_CATEGORIES = frozenset({
    GOAL_CATEGORY_BOSSES,
    GOAL_CATEGORY_PUPPY_GIFTS,
    GOAL_CATEGORY_WASTELANDERS,
    GOAL_CATEGORY_RECIPES,
})

ALL_GOAL_CATEGORIES = DEFAULT_GOAL_CATEGORIES

ALL_BOSS_NAMES = frozenset({
    "A Hundred Hungry Beaks",
    "A Long Lost Woodcrawler",
    "A Caterpillar Made of Sadness",
    "A Gargantuan Swimcrab",
    "Pope Melva VIII",
    "Two-Beak God",
})

PUPPY_GIFT_ITEM_NAMES = (
    "Puppy Gift: Toy Bike",
    "Puppy Gift: Handheld Console",
    "Puppy Gift: Tangerine Tree",
    "Puppy Gift: Toy Animal",
    "Puppy Gift: Great-Great-Grandma's Novella",
    "Puppy Gift: Dreamcatcher",
    "Puppy Gift: Ukulele",
)

WASTELANDER_QUEST_LOCATIONS = (
    "Quest Complete: Fogg's Only Wish",
    "Quest Complete: The Last Erhu",
    "Quest Complete: Clean Your Beak",
    "Quest Complete: Desperately in Need of Music",
    "Quest Complete: Sober Up",
    "Quest Complete: Oooo Ooo Oo O Ooo",
)


class Goals(OptionSet):
    """Choose which victory categories are enabled for this seed.

    ``bosses``
        Defeat enough of the bosses listed in the ``bosses`` option.

    ``puppy_gifts``
        Receive enough distinct Puppy Gift items from Archipelago.

    ``wastelanders``
        Complete enough of the six Wastelander band side quests.

    ``recipes``
        Discover distinct campfire recipes, even with recipe checks off.
    ``goal_amount`` controls how many enabled categories must be completed.
    """

    display_name = "Victory Goals"
    valid_keys = ALL_GOAL_CATEGORIES
    default = DEFAULT_GOAL_CATEGORIES


class GoalAmount(Range):
    """How many enabled victory categories are required to win."""

    display_name = "Goal Amount"
    range_start = 1
    range_end = len(ALL_GOAL_CATEGORIES)
    default = 1


class Bosses(OptionSet):
    """Choose which bosses are allowed to count toward the Bosses goal."""

    display_name = "Bosses"
    valid_keys = ALL_BOSS_NAMES
    default = frozenset({"Two-Beak God"})


class BossGoalAmount(Range):
    """How many selected bosses must be defeated to complete the Bosses goal."""

    display_name = "Boss Goal Amount"
    range_start = 1
    range_end = 6
    default = 1


class PuppyGiftGoalAmount(Range):
    """How many distinct Puppy Gift AP items are required for the Puppy Gifts goal."""

    display_name = "Puppy Gift Goal Amount"
    range_start = 1
    range_end = len(PUPPY_GIFT_ITEM_NAMES)
    default = len(PUPPY_GIFT_ITEM_NAMES)


class WastelanderGoalAmount(Range):
    """How many Wastelander band side quests are required for that goal."""

    display_name = "Wastelander Goal Amount"
    range_start = 1
    range_end = len(WASTELANDER_QUEST_LOCATIONS)
    default = len(WASTELANDER_QUEST_LOCATIONS)


class RecipeGoalAmount(Range):
    """Number of different recipes to discover for the optional recipes goal."""
    display_name = "Recipe Goal Amount"
    range_start = 1
    range_end = len(RECIPE_INGREDIENTS)
    default = range_end


class RecipeChecks(DefaultOnToggle):
    """Send a check the first time you learn each dish at any campfire."""
    display_name = "Recipe Checks"


class RecipeBuffs(DefaultOnToggle):
    """Allow random temporary cooking effects as filler. They do not teach recipes."""
    display_name = "Recipe Buffs"


class RandomizeCookingBuffs(DefaultOnToggle):
    """Roll a random buff each time you cook, including repeat meals.
    Ingredients and recipe discoveries stay the same. Disable for each dish's usual effect.
    This works independently of recipe checks and Random Recipe Buff items.
    """
    display_name = "Randomize Cooking Buffs"


class WeaponMode(Choice):
    """Choose how Archipelago sends major weapons.

    ``direct``
        Weapons are sent as complete usable weapons. This is the simpler mode.

    ``crafting``
        Most weapons are split into two Archipelago items: the weapon blueprint
        and that weapon's unique crafting material. You must receive both before
        the weapon can be crafted in-game.

    The Crossbow is always sent directly because it does not use the same
    blueprint/material crafting path as the other major weapons.
    """

    display_name = "Weapon Mode"
    option_direct = 0
    option_crafting = 1
    default = 0


class ZootZoeyLegacy(Toggle):
    """Keep manual purchases and remove purchase checks, AP weapon levels and bag/slot upgrades.
    Otherwise each purchase checks one location. Crafting mode still builds the weapon.
    """
    display_name = "Zoot and Zoey Legacy"


class RandomizeFirstWeapon(DefaultOnToggle):
    """Jakob's handoff is a check with a guaranteed local Pistol, Sniper Rifle or Machine Gun.
    It arrives ready to use even in crafting mode. Other weapons stay in the pool.
    """
    display_name = "Randomize First Weapon"


class MapChecks(DefaultOnToggle):
    """Send a check for each map piece. Disable to collect maps normally."""
    display_name = "Map Piece Checks"


class CassetteChecks(DefaultOnToggle):
    """Send a check for each cassette. Disable to collect tapes normally."""
    display_name = "Cassette Tape Checks"


class MapItems(DefaultOnToggle):
    """Include map pieces in the item pool. When off, pickups still reveal their maps."""
    display_name = "Map Pieces in Item Pool"


class CassetteItems(DefaultOnToggle):
    """Include cassette tapes in the item pool. When off, pickups still give their tapes."""
    display_name = "Cassette Tapes in Item Pool"


class TeleportShrineChecks(DefaultOnToggle):
    """Check each large bone shrine once by using it. Visiting a map marker does not count."""
    display_name = "Teleport Shrine Checks"


class TeleportAnywhere(DefaultOnToggle):
    """Travel from the regular map to discovered shrines. Candle and pendant rules still apply."""
    display_name = "Teleport Anywhere"


class RandomizeViscera(DefaultOnToggle):
    """Roll 100, 200, 300, 400 or 500 for each random viscera pack when generating the seed.
    Turn this off for fixed 300 packs. Explicit starting amounts are always preserved.
    """
    display_name = "Randomize Viscera"


class LaikaStartInventoryPool(StartInventoryPool):
    """Start with items removed from your randomized pool and replaced by filler.

    Fixed items are limited to their pool counts. Named viscera packs and ingredients
    are supported too; their combined requested count cannot exceed the pool's
    random filler slots. Each pack grants its named amount.

    Blueprint weapon names work in both weapon modes, using the existing
    mode-aware unlock behavior. Direct weapon names are accepted as aliases.
    In Crafting mode, a blueprint grants only that blueprint; its material is
    a separate pool item. In Direct mode, the unlock grants the weapon and
    crafting materials are excluded from the generated pool.

    Heartglaze Flower and Harpoon Pieces still wait for their safe quest states
    in-game. Weapon upgrades may wait for their weapon. Use exact item names.
    """

    display_name = "Starting Inventory from Pool"


class DeathLink(Toggle):
    """Choose whether this slot starts with DeathLink enabled.

    Set this to ``true`` if you want your deaths to be shared with other
    DeathLink players, and set it to ``false`` if you do not.

    The in-game Archipelago menu can still toggle DeathLink after connecting,
    but this YAML option controls the starting value for the seed.
    """

    display_name = "DeathLink"


class DeathAmnesty(Toggle):
    """Choose whether DeathLink should wait for multiple deaths before sending.

    Set this to ``true`` if you want Laika to have a grace counter before
    sending a DeathLink. Set it to ``false`` if every eligible death should send
    immediately while DeathLink is enabled.

    This option only matters when DeathLink is enabled.
    """

    display_name = "Death Amnesty"


class DeathAmnestyCount(Range):
    """Choose how many local deaths are required before sending a DeathLink.

    Lower numbers are harsher. For example, ``1`` means every eligible death
    sends immediately, while ``3`` means the third eligible death sends.

    This option only matters when both DeathLink and Death Amnesty are enabled.
    """

    display_name = "Death Amnesty Count"
    range_start = 1
    range_end = 99
    default = 5

class SkipJakobTransition(DefaultOnToggle):
    """Skip the long road transition following Jakob's death.

    Recommended enabled for repeat playthroughs.
    Disabling this restores the vanilla transition.
    """

    display_name = "Skip Jakob Transition"


class SkipOrellaTransition(DefaultOnToggle):
    """Skip the long road transition following the Orella encounter.

    Recommended enabled for repeat playthroughs.
    Disabling this restores the vanilla transition.
    """

    display_name = "Skip Orella Transition"


class SkipRoyBoat(DefaultOnToggle):
    """Enable both existing Roy boat skips.

    Skips the long outbound presentation and the later return dialogue.
    Disabling this restores both sequences.
    Softlock prevention remains enabled regardless of this setting.
    """

    display_name = "Skip Roy Boat Sequences"


class AutomaticPurchaseHints(Toggle):
    """Automatically create Archipelago hints for AP-aware purchase previews.

    When enabled, opening a randomized purchase preview creates and announces
    a hint for that location if the hint does not already exist.

    Previewing an offer never purchases it or sends its location check.
    """

    display_name = "Automatic Purchase Hints"
    default = 0


class ShowGoalChecklist(DefaultOnToggle):
    """Show the live victory-goal checklist beneath the AP connection status.

    The checklist tracks enabled goal categories, remaining required categories,
    selected bosses, Puppy Gifts, Wastelander band quests, and recipes.
    """

    display_name = "Show Goal Checklist"


class VisceraProtection(Choice):
    """Choose which deaths preserve carried viscera.

    off: Use vanilla money-sack behavior.
    deathlink_only: Protect against deaths caused by incoming DeathLink.
    all_deaths: Protect against every death, including without DeathLink.

    Previously dropped bags are unaffected.
    """

    display_name = "Viscera Protection"
    option_off = 0
    option_deathlink_only = 1
    option_all_deaths = 2
    default = 0

@dataclass
class LaikaOptions(PerGameCommonOptions):
    # These field names become the player-facing YAML keys.
    #
    # Example YAML:
    #   weapon_mode: direct        # valid values: direct, crafting
    #   death_link: false          # valid values: true, false
    #   death_amnesty: false       # valid values: true, false
    #   death_amnesty_count: 5     # valid values: 1 through 99
    #
    # The option classes above define each key's display name, valid values,
    # default value, and WebHost/YAML documentation.
    goals: Goals
    goal_amount: GoalAmount
    bosses: Bosses
    boss_goal_amount: BossGoalAmount
    puppy_gift_goal_amount: PuppyGiftGoalAmount
    wastelander_goal_amount: WastelanderGoalAmount
    recipe_goal_amount: RecipeGoalAmount
    weapon_mode: WeaponMode
    zoot_zoey_legacy: ZootZoeyLegacy
    randomize_first_weapon: RandomizeFirstWeapon
    map_checks: MapChecks
    cassette_checks: CassetteChecks
    map_items: MapItems
    cassette_items: CassetteItems
    teleport_shrine_checks: TeleportShrineChecks
    recipe_checks: RecipeChecks
    recipe_buffs: RecipeBuffs
    randomize_cooking_buffs: RandomizeCookingBuffs
    teleport_anywhere: TeleportAnywhere
    randomize_viscera: RandomizeViscera
    start_inventory_from_pool: LaikaStartInventoryPool
    death_link: DeathLink
    death_amnesty: DeathAmnesty
    death_amnesty_count: DeathAmnestyCount
    skip_jakob_transition: SkipJakobTransition
    skip_orella_transition: SkipOrellaTransition
    skip_roy_boat: SkipRoyBoat
    automatic_purchase_hints: AutomaticPurchaseHints
    show_goal_checklist: ShowGoalChecklist
    viscera_protection: VisceraProtection
