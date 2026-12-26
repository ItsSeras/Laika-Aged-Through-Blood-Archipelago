from __future__ import annotations

from collections import Counter

from Options import OptionError


STARTING_PROGRESSION_ITEMS = [
    "Bike Upgrade: Dash",
    "Bike Upgrade: Hook",
    "Bike Upgrade: Maya's Pendant",
]


CRAFTING_WEAPON_UNLOCKS = [
    "Blueprint: Shotgun",
    "Weapon Crafting Material: Rusty Spring",

    "Blueprint: Sniper",
    "Weapon Crafting Material: Magnifying Glass",

    "Blueprint: Machine Gun",
    "Weapon Crafting Material: Titanium Plates",

    "Blueprint: Rocket Launcher",
    "Weapon Crafting Material: Missile",

    # Crossbow does not use the crafting-mode blueprint/material split.
    "Crossbow (Weapon)",
]


DIRECT_WEAPON_UNLOCKS = [
    "Shotgun (Weapon)",
    "Sniper Rifle (Weapon)",
    "Machine Gun (Weapon)",
    "Rocket Launcher (Weapon)",
    "Crossbow (Weapon)",
]


PROGRESSION_KEY_ITEMS = [
    "Key Item: Jakob's Ashes",
    "Key Item: Guitar Strings",
    "Key Item: Fogg's Drumstick",
    "Key Item: Gutsy Gus's Gushing Gunfights",
    "Key Item: Iris",
    "Key Item: Camilla's Special Herbs",
    "Key Item: Flute Cleaning Brush",
    "Key Item: Vitamin-Coated Bones",
    "Key Item: Erhu Strings",
    "Key Item: Sheet Music",
    "Key Item: Petey's Letter",
    "Key Item: Thistle Stems",
    "Key Item: Family Braid",
    "Key Item: Bluelemon Berries",
    "Key Item: Magical Book",
    "Key Item: Phalseria Sap",
    "Key Item: Jar Filled With Bugs",
    "Key Item: Seashell",
    "Key Item: Heartglaze Flower",
    "Key Item: 1st Key To The Pit",
    "Key Item: 2nd Key To The Pit",
    "Key Item: 3rd Key To The Pit",
    "Key Item: Brand-New Notebook",
    "Key Item: Pads",
    "Key Item: Moon Blossom",
    "Key Item: Lhey's Diary",
    "Key Item: Large Seed",
    "Key Item: Gallon of Gasoline",
    "Key Item: Banana Leaves",
    "Key Item: Ultra Fast Cough Syrup",
    "Key Item: Carved Whale Tooth",
    "Key Item: Long Rope",
    "Key Item: Mountainheart Card",
    "Key Item: Birthday Invitation",
    "Key Item: Rainbow Pebble",
    "Key Item: Poochie's Ashes",
    "Key Item: Radio Transmitter",
]


# v0.1.7: Each weapon gets three separate +1 upgrade receipts, including Pistol.
# The extra eleven fixed entries replace random filler; location count is unchanged.
WEAPON_UPGRADES = [
    f"Weapon Upgrade: {weapon}"
    for weapon in ("Pistol", "Shotgun", "Sniper Rifle", "Machine Gun", "Rocket Launcher", "Crossbow")
    for _ in range(3)
]


UNIQUE_FILLER_ITEMS = [
    # Puppy gifts
    "Puppy Gift: Toy Bike",
    "Puppy Gift: Handheld Console",
    "Puppy Gift: Tangerine Tree",
    "Puppy Gift: Toy Animal",
    "Puppy Gift: Great-Great-Grandma's Novella",
    "Puppy Gift: Dreamcatcher",
    "Puppy Gift: Ukulele",

    # Cassettes
    "Cassette: Bloody Sunset",
    "Cassette: Playing in the Sun",
    "Cassette: Lullaby of the Dead",
    "Cassette: Blue Limbo",
    "Cassette: Trust Them",
    "Cassette: My Destiny",
    "Cassette: The End of the Road",
    "Cassette: The Whisper",
    "Cassette: Heartglaze Hope",
    "Cassette: The Hero",
    "Cassette: Visions of Red",
    "Cassette: Through the Wind",
    "Cassette: Heartbeat from the Last Century",
    "Cassette: Coming Home",
    "Cassette: Mother",
    "Cassette: The Last Tear",
    "Cassette: The Final Hours",
    "Cassette: Overthinker",
    "Cassette: Recurring Dream",
    "Cassette: Lonely Mountain",

    # Map unlocks
    "Map: Where Our Bikes Growl",
    "Map: Where All Was Lost (Bottom)",
    "Map: Where All Was Lost (Top)",
    "Map: Where Doom Fell",
    "Map: Where Rust Weaves (Left)",
    "Map: Where Rust Weaves (Center)",
    "Map: Where Rust Weaves (Right)",
    "Map: Where Iron Caresses the Sky (Bottom)",
    "Map: Where Iron Caresses the Sky (Top)",
    "Map: Where the Waves Die (Left)",
    "Map: Where the Waves Die (Right)",
    "Map: Where Our Ancestors Rest (Bottom)",
    "Map: Where Our Ancestors Rest (Top)",
    "Map: Where Birds Came From (Left/Bottom)",
    "Map: Where Birds Came From (Right/Top)",
    "Map: Where Birds Lurk (Left)",
    "Map: Where Birds Lurk (Right)",
    "Map: Where Rock Bleeds (Left)",
    "Map: Where Rock Bleeds (Center)",
    "Map: Where Rock Bleeds (Right)",
    "Map: Where Water Glistened (Borders)",
    "Map: Where Water Glistened (1st Ship)",
    "Map: Where Water Glistened (2nd Ship)",
    "Map: Where Water Glistened (3rd Ship)",
    "Map: Where Water Glistened (4th Ship)",
    "Map: The Big Tree",
    "Map: Floating City (Control Area)",
    "Map: Floating City (Old Town)",
    "Map: Floating City (Hangar)",
    "Map: Floating City (Factory)",
    "Map: Floating City (City Facilities)",
]


FILLER_ITEM_NAMES = [
    "Viscera x300",
    "Ingredient: Beans",
    "Ingredient: Corn",
    "Ingredient: Worms",
    "Ingredient: Onion",
    "Ingredient: Chilly Pepper",
    "Ingredient: Ghost Pepper",
    "Ingredient: Lemon",
    "Ingredient: Garlic",
    "Ingredient: Meat",
    "Ingredient: Jackfruit",
    "Ingredient: Sardine",
    "Ingredient: Coconut Milk",
    "Ingredient: Coffee Beans",
    "Ingredient: Whiskey",
    "Ingredient: Tomato",
]


FILLER_ITEM_WEIGHTS = [
    10,
    8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
]


def get_weapon_unlock_pool(weapon_mode: str) -> list[str]:
    """Return the weapon unlock items used by the selected weapon mode."""
    if weapon_mode == "crafting":
        return list(CRAFTING_WEAPON_UNLOCKS)

    return list(DIRECT_WEAPON_UNLOCKS)


VISCERA_PACKS = [f"Viscera x{amount}" for amount in (100, 200, 300, 400, 500)]
RECIPE_BUFF = "Random Recipe Buff"
START_FILLER_NAMES = list(dict.fromkeys(FILLER_ITEM_NAMES + VISCERA_PACKS + [RECIPE_BUFF]))


def get_filler_item_name(world) -> str:
    """Choose a weighted filler item using Archipelago's seeded world RNG."""
    names, weights = FILLER_ITEM_NAMES, FILLER_ITEM_WEIGHTS
    if world.options.recipe_buffs.value:
        names, weights = names + [RECIPE_BUFF], weights + [10]
    name = world.random.choices(
        population=names,
        weights=weights,
        k=1,
    )[0]
    if name == "Viscera x300" and world.options.randomize_viscera.value:
        return world.random.choice(VISCERA_PACKS)
    return name


WEAPON_START_ALIASES = {
    "Blueprint: Shotgun": "Shotgun (Weapon)",
    "Blueprint: Sniper": "Sniper Rifle (Weapon)",
    "Blueprint: Machine Gun": "Machine Gun (Weapon)",
    "Blueprint: Rocket Launcher": "Rocket Launcher (Weapon)",
}


def get_fixed_item_names(weapon_mode: str, legacy: bool = False) -> list[str]:
    """The fixed pool, in its original order, shared by validation and creation."""
    return (
        STARTING_PROGRESSION_ITEMS
        + PROGRESSION_KEY_ITEMS
        + get_weapon_unlock_pool(weapon_mode)
        + ([] if legacy else (
            WEAPON_UPGRADES
            + ["Progressive Viscera Bag Upgrade"] * 4
            + ["Progressive Weapon Slot Upgrade"] * 2
        ))
        + UNIQUE_FILLER_ITEMS
    )


STARTER_WEAPONS = ("Pistol (Weapon)", "Sniper Rifle (Weapon)", "Machine Gun (Weapon)")


def selected_pool(world):
    options = world.options
    fixed = get_fixed_item_names(options.weapon_mode.current_key, options.zoot_zoey_legacy.value)
    if options.randomize_first_weapon.value:
        fixed.append("Pistol (Weapon)")
    return [name for name in fixed
            if (options.map_items.value or not name.startswith("Map: "))
            and (options.cassette_items.value or not name.startswith("Cassette: "))
            and (options.viscera_protection.current_key != "all_deaths" or name != "Progressive Viscera Bag Upgrade")]


def starter_cost(world, weapon):
    # The playable gun replaces both unique crafting components.
    from .Rules import CRAFTING_PARTS
    if world.options.weapon_mode.current_key == "crafting":
        return CRAFTING_PARTS.get(weapon.removesuffix(" (Weapon)"), (weapon,))
    return (weapon,)


def choose_starter(world):
    reserved = world.options.start_inventory_from_pool.value
    eligible = [gun for gun in STARTER_WEAPONS
                if not any(reserved.get(part) for part in starter_cost(world, gun))]
    if not eligible:
        raise OptionError("Leave one of Pistol, Sniper Rifle or Machine Gun available for Jakob's check.")
    return world.random.choice(eligible)


def validate_start_inventory(world) -> None:
    """Resolve weapon aliases before Core precollects and removes matching names."""
    mode = world.options.weapon_mode.current_key
    aliases = WEAPON_START_ALIASES if mode == "direct" else {
        direct: blueprint for blueprint, direct in WEAPON_START_ALIASES.items()
    }
    available = Counter(selected_pool(world))
    requested = Counter()
    for name, count in world.options.start_inventory_from_pool.value.items():
        if type(count) is not int or count < 0:
            raise OptionError(
                f"Laika slot {world.player}: start_inventory_from_pool quantity for "
                f"{name!r} must be a non-negative whole number."
            )
        if count == 0:
            continue
        canonical = aliases.get(name, name)
        if canonical == RECIPE_BUFF and not world.options.recipe_buffs.value:
            raise OptionError("Enable recipe_buffs to request Random Recipe Buff as a starting item.")
        if canonical not in available and canonical not in START_FILLER_NAMES:
            raise OptionError(
                f"Laika slot {world.player}: start_inventory_from_pool item {name!r} "
                f"is not in the {mode} pool. Blueprint weapon names work in both "
                "modes; separate weapon crafting materials require crafting mode."
            )
        requested[canonical] += count

    for name, count in requested.items():
        if name in available and count > available[name]:
            raise OptionError(
                f"Laika slot {world.player}: start_inventory_from_pool requests "
                f"{count} copies of {name!r}, but the pool contains {available[name]}. "
                "Blueprint and direct weapon aliases count as the same unlock."
            )
    world.options.start_inventory_from_pool.value = dict(requested)


def create_item_pool(world) -> list:
    """
    Build the complete Laika item pool for one player.

    This keeps the World class focused on Archipelago lifecycle methods while
    leaving the static item-pool composition in one easy-to-audit place.
    """
    fixed_names = selected_pool(world)
    if world.first_weapon:
        for part in starter_cost(world, world.first_weapon):
            fixed_names.remove(part)
        world.multiworld.get_location("First Weapon: Jakob", world.player).place_locked_item(
            world.create_item(world.first_weapon)
        )
    total_locations = len(world.multiworld.get_unfilled_locations(world.player))
    filler_slots = total_locations - len(fixed_names)
    requested = world.options.start_inventory_from_pool.value
    reserved_filler = sum(requested.get(name, 0) for name in START_FILLER_NAMES)
    if filler_slots < 0 or reserved_filler > filler_slots:
        raise OptionError(
            f"Laika slot {world.player}: start_inventory_from_pool requests "
            f"{reserved_filler} filler copies, but this pool has "
            f"{max(0, filler_slots)} random filler slots. Reduce their combined quantity."
        )

    pool = [world.create_item(name) for name in fixed_names]
    # Guarantee these copies exist even when weighted filler would not roll them.
    # Core owns precollection, removal, and replacement; do not do those twice.
    for name in START_FILLER_NAMES:
        pool.extend(world.create_item(name) for _ in range(requested.get(name, 0)))

    while len(pool) < total_locations:
        pool.append(world.create_item(get_filler_item_name(world)))

    return pool
