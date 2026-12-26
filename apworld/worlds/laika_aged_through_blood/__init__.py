from typing import ClassVar

from BaseClasses import ItemClassification
from Options import OptionError, PerGameCommonOptions
from worlds.AutoWorld import World, WebWorld

from .Items import ITEM_TABLE, LaikaItem
from .ItemPools import choose_starter, create_item_pool, get_filler_item_name, validate_start_inventory
from .Locations import LOCATION_TABLE
from .LogicExplanations import explain_rule as explain_laika_rule
from .Options import (
    GOAL_CATEGORY_BOSSES,
    GOAL_CATEGORY_PUPPY_GIFTS,
    PUPPY_GIFT_ITEM_NAMES,
    LaikaOptions,
)
from .Regions import create_regions
from .Rules import set_rules
from .UniversalTracker import tracker_world as LAIKA_TRACKER_WORLD


class LaikaWebWorld(WebWorld):
    rich_text_options_doc = True


class LaikaWorld(World):
    game = "Laika: Aged Through Blood"
    release_version = "0.1.8"
    first_weapon = ""
    weapon_owned_upgrades = True
    web = LaikaWebWorld()

    options_dataclass = LaikaOptions
    options: LaikaOptions

    item_name_to_id = {name: data["id"] for name, data in ITEM_TABLE.items()}
    location_name_to_id = LOCATION_TABLE

    tracker_world: ClassVar = LAIKA_TRACKER_WORLD

    @staticmethod
    def interpret_slot_data(slot_data):
        # UT rebuilds from the connected room. An older room has no shop or
        # shrine checks even if the local YAML has since been updated.
        settings = dict(slot_data)
        settings.setdefault("zoot_zoey_legacy", True)
        settings.setdefault("teleport_shrine_checks", False)
        settings.setdefault("recipe_checks", False)
        settings.setdefault("recipe_buffs", False)
        settings.setdefault("randomize_cooking_buffs", False)
        settings.setdefault("teleport_anywhere", False)
        settings.setdefault("randomize_viscera", False)
        settings.setdefault("randomize_first_weapon", False)
        for name in ("map_checks", "cassette_checks", "map_items", "cassette_items"):
            settings.setdefault(name, True)
        return settings

    def generate_early(self):
        if getattr(self.multiworld, "generation_is_fake", False):
            from .TrackerChecks import install_tracker_check_bridge
            settings = getattr(self.multiworld, "re_gen_passthrough", None) or {}
            for key, value in settings.get(self.game, {}).items():
                option = LaikaOptions.type_hints.get(key)
                if option is not None and key not in PerGameCommonOptions.type_hints:
                    setattr(self.options, key, option.from_any(value))
            slot = settings.get(self.game, {})
            self.first_weapon = slot.get("first_weapon", "")
            self.weapon_owned_upgrades = slot.get("weapon_owned_upgrades", False)
            self._laika_server_checked_locations = frozenset()
            install_tracker_check_bridge()
        validate_start_inventory(self)
        if self.options.randomize_first_weapon.value and not self.first_weapon:
            self.first_weapon = choose_starter(self)
        enabled_goals = set(self.options.goals.value)

        if not enabled_goals:
            raise OptionError(
                f"Laika slot {self.player} must enable at least one victory goal."
            )

        goal_amount = int(self.options.goal_amount.value)
        if goal_amount > len(enabled_goals):
            raise OptionError(
                f"Laika slot {self.player} has goal_amount={goal_amount}, "
                f"but only {len(enabled_goals)} victory goal categor{'y is' if len(enabled_goals) == 1 else 'ies are'} enabled."
            )

        if GOAL_CATEGORY_BOSSES in enabled_goals:
            selected_bosses = set(self.options.bosses.value)

            if not selected_bosses:
                raise OptionError(
                    f"Laika slot {self.player} enabled the bosses goal but selected no bosses."
                )

            boss_goal_amount = int(self.options.boss_goal_amount.value)
            if boss_goal_amount > len(selected_bosses):
                raise OptionError(
                    f"Laika slot {self.player} has boss_goal_amount={boss_goal_amount}, "
                    f"but only {len(selected_bosses)} boss{' is' if len(selected_bosses) == 1 else 'es are'} selected."
                )

        if self.options.weapon_mode.current_key == "crafting":
            early_item = "Weapon Crafting Material: Rusty Spring"
        else:
            early_item = "Shotgun (Weapon)"

        # Do not require a pool copy of an item that Core will precollect/remove.
        if not self.options.start_inventory_from_pool.value.get(early_item, 0):
            self.multiworld.local_early_items[self.player][early_item] = 1

    def get_filler_item_name(self) -> str:
        return get_filler_item_name(self)

    def create_item(self, name: str):
        data = ITEM_TABLE[name]
        classification = data["classification"]
        # Level checks can hold progression, so the matching weapon has to be placed first.
        if not self.options.zoot_zoey_legacy.value and name.endswith(" (Weapon)"):
            classification = ItemClassification.progression
        if (not self.options.zoot_zoey_legacy.value
                and self.options.weapon_mode.current_key == "crafting"
                and name.startswith(("Blueprint: ", "Weapon Crafting Material: "))):
            classification = ItemClassification.progression

        # Puppy Gifts are normally harmless filler, but when the Puppy Gifts
        # victory category is enabled they become a real path to victory.
        # Mark all seven as progression so that enabled route is actually
        # supported by generation rather than being treated as disposable filler.
        if (
            GOAL_CATEGORY_PUPPY_GIFTS in self.options.goals.value
            and name in PUPPY_GIFT_ITEM_NAMES
        ):
            classification = ItemClassification.progression

        return LaikaItem(
            name,
            classification,
            data["id"],
            self.player,
        )

    def create_regions(self):
        create_regions(self)

    def create_items(self):
        self.multiworld.itempool += create_item_pool(self)

    def set_rules(self):
        set_rules(self)

    def explain_rule(self, target_name: str, state):
        return explain_laika_rule(self, target_name, state)

    def fill_slot_data(self) -> dict:
        return {
            "apworld_version": self.release_version,
            "weapon_owned_upgrades": self.weapon_owned_upgrades,
            "randomize_first_weapon": bool(self.options.randomize_first_weapon.value),
            "first_weapon": self.first_weapon,
            "map_checks": bool(self.options.map_checks.value),
            "cassette_checks": bool(self.options.cassette_checks.value),
            "map_items": bool(self.options.map_items.value),
            "cassette_items": bool(self.options.cassette_items.value),
            "chapter_logic": "vanilla_flower_confirmed_chapter",
            "goals": sorted(self.options.goals.value),
            "goal_amount": int(self.options.goal_amount.value),
            "recipe_goal_amount": int(self.options.recipe_goal_amount.value),
            "recipe_checks": bool(self.options.recipe_checks.value),
            "recipe_buffs": bool(self.options.recipe_buffs.value),
            "randomize_cooking_buffs": bool(self.options.randomize_cooking_buffs.value),
            "bosses": sorted(self.options.bosses.value),
            "boss_goal_amount": int(self.options.boss_goal_amount.value),
            "puppy_gift_goal_amount": int(self.options.puppy_gift_goal_amount.value),
            "wastelander_goal_amount": int(self.options.wastelander_goal_amount.value),
            "weapon_mode": self.options.weapon_mode.current_key,
            "zoot_zoey_legacy": bool(self.options.zoot_zoey_legacy.value),
            "teleport_shrine_checks": bool(self.options.teleport_shrine_checks.value),
            "teleport_anywhere": bool(self.options.teleport_anywhere.value),
            "randomize_viscera": bool(self.options.randomize_viscera.value),
            "death_link": bool(self.options.death_link.value),
            "death_amnesty": bool(self.options.death_amnesty.value),
            "death_amnesty_count": int(self.options.death_amnesty_count.value),
            "skip_jakob_transition": bool(
                self.options.skip_jakob_transition.value
            ),
            "skip_orella_transition": bool(
                self.options.skip_orella_transition.value
            ),
            "skip_roy_boat": bool(self.options.skip_roy_boat.value),
            "automatic_purchase_hints": bool(
                self.options.automatic_purchase_hints.value
            ),
            "show_goal_checklist": bool(
                self.options.show_goal_checklist.value
            ),
            "viscera_protection": self.options.viscera_protection.current_key,
        }
