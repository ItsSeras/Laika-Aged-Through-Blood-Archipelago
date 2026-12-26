from worlds.generic.Rules import set_rule as apply_rule, forbid_item
from .Locations import RECIPE_INGREDIENTS, enabled_location

from .Options import (
    GOAL_CATEGORY_BOSSES,
    GOAL_CATEGORY_PUPPY_GIFTS,
    GOAL_CATEGORY_WASTELANDERS,
    GOAL_CATEGORY_RECIPES,
    PUPPY_GIFT_ITEM_NAMES,
    WASTELANDER_QUEST_LOCATIONS,
)

BOSS_GOAL_LOCATIONS = {
    "A Hundred Hungry Beaks": "Boss Defeated: A Hundred Hungry Beaks",
    "A Long Lost Woodcrawler": "Boss Defeated: A Long Lost Woodcrawler",
    "A Caterpillar Made of Sadness": "Boss Defeated: A Caterpillar Made of Sadness",
    "A Gargantuan Swimcrab": "Boss Defeated: A Gargantuan Swimcrab",
    "Pope Melva VIII": "Boss Defeated: Pope Melva VIII",
    "Two-Beak God": "Boss Defeated: Two-Beak God",
}

# v0.1.76: Bones access follows the physical Flower check route.
# Direct weapons do not need crafting-resource access.
def has_flower_check_access(state, player) -> bool:
    """Own-slot confirmed Flower check in UT; reachable pickup route in generation."""
    if getattr(state.multiworld, "generation_is_fake", False):
        from .Locations import LOCATION_TABLE
        world = state.multiworld.worlds[player]
        checked = getattr(world, "_laika_server_checked_locations", frozenset())
        return LOCATION_TABLE["Key Item: Heartglaze Flower"] in checked
    return state.can_reach_location("Key Item: Heartglaze Flower", player)


def has_shotgun_access(state, player) -> bool:
    return (
        state.has("Shotgun (Weapon)", player)
        or (
            state.has("Blueprint: Shotgun", player)
            and state.has("Weapon Crafting Material: Rusty Spring", player)
            and has_flower_check_access(state, player)
        )
    )

def has_shotgun_level_2(state, player) -> bool:
    return (
        has_shotgun_access(state, player)
        and state.has("Weapon Upgrade: Shotgun", player)
    )

def has(state, player, item_name: str, count: int = 1) -> bool:
    return state.has(item_name, player, count)


def can_reach_loc(state, player, name: str) -> bool:
    return state.can_reach_location(name, player)


# Each tier opens after buying the preceding recipe. Receiving a level never
# buys a recipe. UT can distinguish reaching the counter from actually paying.
SHOP_PREVIOUS = {
    "Zoot: Viscera Bag Upgrade 2": "Zoot: Viscera Bag Upgrade 1",
    "Zoot: Viscera Bag Upgrade 3": "Zoot: Viscera Bag Upgrade 2",
    "Zoot: Viscera Bag Upgrade 4": "Zoot: Viscera Bag Upgrade 3",
    "Zoot: Weapon Slot Upgrade 2": "Zoot: Weapon Slot Upgrade 1",
    "Zoey: Pistol Level 3": "Zoey: Pistol Level 2",
    "Zoey: Pistol Level 4": "Zoey: Pistol Level 3",
    "Zoey: Shotgun Level 3": "Zoey: Shotgun Level 2",
    "Zoey: Shotgun Level 4": "Zoey: Shotgun Level 3",
    "Zoey: Sniper Rifle Level 3": "Zoey: Sniper Rifle Level 2",
    "Zoey: Sniper Rifle Level 4": "Zoey: Sniper Rifle Level 3",
    "Zoey: Machine Gun Level 3": "Zoey: Machine Gun Level 2",
    "Zoey: Machine Gun Level 4": "Zoey: Machine Gun Level 3",
    "Zoey: Rocket Launcher Level 3": "Zoey: Rocket Launcher Level 2",
    "Zoey: Rocket Launcher Level 4": "Zoey: Rocket Launcher Level 3",
    "Zoey: Crossbow Level 3": "Zoey: Crossbow Level 2",
    "Zoey: Crossbow Level 4": "Zoey: Crossbow Level 3",
}

SHRINE_REQUIREMENTS = {
    "Teleport Shrine: Camp": [],
    "Teleport Shrine: Where Birds Lurk": [("flower_check",)],
    "Teleport Shrine: Where Doom Fell": [],
    "Teleport Shrine: Where Iron Caresses the Sky": [],
    "Teleport Shrine: Ancestors - Lower": [],
    "Teleport Shrine: Ancestors - Upper": [("item", "Bike Upgrade: Dash")],
    "Teleport Shrine: Mines Entrance": [],
    "Teleport Shrine: Mines Laboratory": [("pit_items",)],
    "Teleport Shrine: Seaport Entrance": [],
    "Teleport Shrine: Lighthouse": [("radio_route",)],
    "Teleport Shrine: Big Tree Entrance": [],
    "Teleport Shrine: Big Tree Library": [("item", "Bike Upgrade: Hook"), ("shotgun",)],
    "Teleport Shrine: Big Tree Summit": [("item", "Bike Upgrade: Hook"), ("shotgun",)],
    "Teleport Shrine: Floating City": [],
}

CRAFTING_PARTS = {
    "Shotgun": ("Blueprint: Shotgun", "Weapon Crafting Material: Rusty Spring"),
    "Sniper Rifle": ("Blueprint: Sniper", "Weapon Crafting Material: Magnifying Glass"),
    "Machine Gun": ("Blueprint: Machine Gun", "Weapon Crafting Material: Titanium Plates"),
    "Rocket Launcher": ("Blueprint: Rocket Launcher", "Weapon Crafting Material: Missile"),
}


def shop_requirements(world, name):
    # I use the physical flower for access to farmable crafting resources.
    requirements = [("flower_check",)]
    if name in SHOP_PREVIOUS:
        requirements.append(("purchase", SHOP_PREVIOUS[name]))
    if name.startswith("Zoey: "):
        weapon = name[6:].removeprefix("Craft ").split(" Level ")[0]
        upgrade = " Level " in name
        starter = world.first_weapon == f"{weapon} (Weapon)"
        if upgrade and not world.weapon_owned_upgrades and weapon != "Pistol":
            requirements.append(("purchase", f"Zoey: Craft {weapon}"))
        if world.options.weapon_mode.current_key == "crafting" and weapon in CRAFTING_PARTS and not starter:
            requirements.extend(("item", part) for part in CRAFTING_PARTS[weapon])
            if upgrade and world.weapon_owned_upgrades:
                requirements.append(("purchase", f"Zoey: Craft {weapon}"))
        elif upgrade and world.weapon_owned_upgrades and (weapon != "Pistol" or world.first_weapon):
            requirements.append(("item", f"{weapon} (Weapon)"))
    return requirements


def check_available(state, player, name):
    if getattr(state.multiworld, "generation_is_fake", False):
        from .Locations import LOCATION_TABLE
        world = state.multiworld.worlds[player]
        return LOCATION_TABLE[name] in getattr(world, "_laika_server_checked_locations", ())
    return state.can_reach_location(name, player)


def set_rules(world):
    player = world.player
    mw = world.multiworld

    def loc(name: str):
        return mw.get_location(name, player) if enabled_location(world, name) else None

    def set_rule(target, rule):
        if target is not None:
            apply_rule(target, rule)

    def ent(name: str):
        return mw.get_entrance(name, player)

    def set_region_rule(region_a: str, region_b: str, rule):
        set_rule(ent(f"{region_a} -> {region_b}"), rule)

    def set_two_way_region_rule(region_a: str, region_b: str, rule):
        set_region_rule(region_a, region_b, rule)
        set_region_rule(region_b, region_a, rule)

    def has_birds_route_access(state):
        # Vanilla route:
        # Shotgun gets the player into the route and Hook handles the statue.
        #
        # AP route:
        # Dash can bypass the intended obstacles and reach the area early.
        return (
            has_dash_access(state)
            or (
                has_shotgun_access(state, player)
                and has_hook_access(state)
            )
        )

    # v0.1.7: Explicit placement safeguard in Crafting, in addition to the
    # resource-access rule. Even relaxed accessibility must not self-lock Flower.
    if world.options.weapon_mode.current_key == "crafting":
        forbid_item(loc("Quest Complete: Old Warfare"), "Key Item: Heartglaze Flower", player)

    # Explicit own-item safeguard, including minimal accessibility.
    forbid_item(loc("Quest Complete: A Heart for Poochie"), "Key Item: Heartglaze Flower", player)

    # Main opening
    # Vanilla provides the Pistol + reflect before Hundred Hungry Beaks,
    # so the boss does not need an additional AP item requirement.
    set_rule(
        loc("Boss Defeated: A Hundred Hungry Beaks"),
        lambda state: True
    )

    set_rule(
        loc("Quest Complete: Rage and Sorrow"),
        lambda state: can_reach_loc(state, player, "Boss Defeated: A Hundred Hungry Beaks")
    )

    # Post Rage and Sorrow
    set_rule(
        loc("Quest Complete: A Heart for Poochie"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Rage and Sorrow")
            and has_flower_check_access(state, player)
            and has(state, player, "Key Item: Heartglaze Flower")
        )
    )

    # Starting Jakob collection cassettes require the post-Rage route.
    # Story order alone does not force a later item-progression sphere.
    for name in [
        "Cassette Tape: Bloody Sunset",
        "Cassette Tape: Playing in the Sun",
        "Cassette Tape: Lullaby of the Dead",
        "Cassette Tape: Blue Limbo",
        "Cassette Tape: The Whisper",
    ]:
        set_rule(loc(name), lambda state: post_rage(state))

    set_rule(
        loc("Quest Complete: The Remnants"),
        lambda state: (
            post_rage(state)
            and has(state, player, "Key Item: Jakob's Ashes")
        )
    )

    set_rule(
        loc("Quest Complete: Shake Off the Dead Leaves"),
        lambda state: (
            post_rage(state)
            and has(state, player, "Key Item: Jakob's Ashes")
        )
    )

    set_rule(
        loc("Boss Defeated: A Long Lost Woodcrawler"),
        lambda state: can_reach_loc(state, player, "Quest Complete: Rage and Sorrow")
    )

    set_rule(
        loc("Key Item: Heartglaze Flower"),
        lambda state: can_reach_loc(state, player, "Boss Defeated: A Long Lost Woodcrawler")
    )

    # v0.1.76: War chapter uses Rage + the physical Flower check route.
    def war_chapter(state) -> bool:
        return (
            can_reach_loc(state, player, "Quest Complete: Rage and Sorrow")
            and has_flower_check_access(state, player)
        )

    def has_dash_access(state) -> bool:
        return has(state, player, "Bike Upgrade: Dash")


    def has_hook_access(state) -> bool:
        return has(state, player, "Bike Upgrade: Hook")


    def has_radio_silence_route(state) -> bool:
        return (
            has_dash_access(state)
            or (
                has(state, player, "Key Item: Carved Whale Tooth")
                and has(state, player, "Key Item: Long Rope")
            )
        )

    def has_radio_silence_field_access(state) -> bool:
        """
        Access to the actionable Radio Silence / Where Water Glistened route.

        The player needs:
        - Physical Heartglaze Flower pickup (server-confirmed in live UT)
        - Shotgun access
        - Either Dash OR both harpoon repair parts
        """
        return (
            has_flower_check_access(state, player)
            and has_shotgun_access(state, player)
            and has_radio_silence_route(state)
        )

    def has_all_pit_access_items(state) -> bool:
        return (
            has(state, player, "Key Item: Mountainheart Card")
            and has(state, player, "Key Item: 1st Key To The Pit")
            and has(state, player, "Key Item: 2nd Key To The Pit")
            and has(state, player, "Key Item: 3rd Key To The Pit")
        )

    def meets_purchase_or_shrine_requirement(state, requirement):
        kind = requirement[0]
        if kind == "flower_check":
            return has_flower_check_access(state, player)
        if kind == "purchase":
            return check_available(state, player, requirement[1])
        if kind == "item":
            return has(state, player, requirement[1])
        if kind == "pit_items":
            return has_all_pit_access_items(state)
        if kind == "radio_route":
            return has_radio_silence_route(state)
        if kind == "shotgun":
            return has_shotgun_access(state, player)
        raise ValueError(f"Unknown Laika requirement {kind!r}")

    for location in mw.get_locations(player):
        if location.name.startswith(("Zoot: ", "Zoey: ")):
            requirements = shop_requirements(world, location.name)
        else:
            requirements = SHRINE_REQUIREMENTS.get(location.name)
        if requirements:
            set_rule(location, lambda state, reqs=requirements: all(
                meets_purchase_or_shrine_requirement(state, req) for req in reqs
            ))

    for name in [
        "Radio Silence: Destroy Antenna 1",
        "Radio Silence: Destroy Antenna 2",
        "Radio Silence: Destroy Antenna 3",
        "Radio Silence: Destroy Antenna 4",
    ]:
        set_rule(
            loc(name),
            lambda state: has_radio_silence_field_access(state)
        )

    for name in [
        "The Big Tree: Collapse Floor A",
        "The Big Tree: Collapse Floor B",
        "The Big Tree: Collapse Floor C",
        "The Big Tree: Collapse Floor D",
    ]:
        set_rule(
            loc(name),
            lambda state: (
                has_flower_check_access(state, player)
                and can_reach_loc(state, player, "Quest Complete: The Bonehead's Hook")
                and has(state, player, "Bike Upgrade: Hook")
                and has_shotgun_access(state, player)
            )
        )

    def main_quest_diplomacy(state) -> bool:
        return can_reach_loc(state, player, "Quest Complete: Diplomacy")


    def main_quest_big_tree(state) -> bool:
        return can_reach_loc(state, player, "Quest Complete: The Big Tree")


    def main_quest_radio_silence(state) -> bool:
        return (
            war_chapter(state)
            and has_shotgun_access(state, player)
            and has_radio_silence_route(state)
        )


    def completed_main_quest_count(state) -> int:
        count = 0

        if can_reach_loc(state, player, "Quest Complete: Diplomacy"):
            count += 1

        if can_reach_loc(state, player, "Quest Complete: The Big Tree"):
            count += 1

        if can_reach_loc(state, player, "Quest Complete: Radio Silence"):
            count += 1

        return count


    def any_main_quest_complete(state) -> bool:
        return completed_main_quest_count(state) >= 1


    def two_main_quests_complete(state) -> bool:
        return completed_main_quest_count(state) >= 2


    def all_three_main_quests_complete(state) -> bool:
        return completed_main_quest_count(state) >= 3

    def post_rage(state) -> bool:
        return can_reach_loc(state, player, "Quest Complete: Rage and Sorrow")

    def war_chapter_access(state) -> bool:
        return war_chapter(state)

    def post_diplomacy(state) -> bool:
        return can_reach_loc(state, player, "Quest Complete: Diplomacy")

    def post_radio_silence(state) -> bool:
        return can_reach_loc(state, player, "Quest Complete: Radio Silence")

    def post_big_tree(state) -> bool:
        return can_reach_loc(state, player, "Quest Complete: The Big Tree")

    def post_childless(state) -> bool:
        return can_reach_loc(state, player, "Quest Complete: Childless")

    # =========================
    # Region / map access rules
    # =========================

    # Tutorial -> Where We Live is a story teleport after Rage and Sorrow.
    set_region_rule(
        "Start / Tutorial Area",
        "Where We Live",
        lambda state: post_rage(state)
    )

    # Early post-Rage route.
    set_two_way_region_rule(
        "Where We Live",
        "Where Our Bikes Growl",
        lambda state: post_rage(state)
    )

    set_two_way_region_rule(
        "Where Our Bikes Growl",
        "Where Our Ancestors Rest",
        lambda state: post_rage(state)
    )

    # Where We Live interiors are physically available from camp.
    set_two_way_region_rule(
        "Where We Live",
        "Where Mother Groans",
        lambda state: post_rage(state)
    )

    set_two_way_region_rule(
        "Where We Live",
        "Where We Dream",
        lambda state: post_rage(state)
    )

    set_two_way_region_rule(
        "Where We Live",
        "Where Shaza Tinkers",
        lambda state: post_rage(state)
    )

    set_two_way_region_rule(
        "Where We Live",
        "Where Rules Are Made",
        lambda state: post_rage(state)
    )

    set_two_way_region_rule(
        "Where We Live",
        "Where We Forget",
        lambda state: post_rage(state)
    )

    # v0.1.76: War chapter opens through the physical Flower check route.
    # This is the point where the broader wasteland starts becoming traversable.
    set_two_way_region_rule(
        "Where Our Bikes Growl",
        "Where Doom Fell",
        lambda state: war_chapter_access(state)
    )

    set_two_way_region_rule(
        "Where Doom Fell",
        "Where Rust Weaves",
        lambda state: war_chapter_access(state)
    )

    set_two_way_region_rule(
        "Where Doom Fell",
        "Where All Was Lost",
        lambda state: war_chapter_access(state)
    )

    set_two_way_region_rule(
        "Where Rust Weaves",
        "Where All Was Lost",
        lambda state: war_chapter_access(state)
    )

    set_two_way_region_rule(
        "Where Rust Weaves",
        "Where Rock Bleeds",
        lambda state: war_chapter_access(state)
    )

    set_two_way_region_rule(
        "Where All Was Lost",
        "Where Birds Lurk",
        lambda state: war_chapter_access(state)
    )

    set_two_way_region_rule(
        "Where Doom Fell",
        "Where Iron Caresses the Sky",
        lambda state: war_chapter_access(state)
    )

    set_two_way_region_rule(
        "Where Iron Caresses the Sky",
        "Where All Was Lost",
        lambda state: war_chapter_access(state)
    )

    # Shotgun route connections.
    set_two_way_region_rule(
        "Where Our Bikes Growl",
        "Where the Waves Die",
        lambda state: (
            war_chapter_access(state)
            and has_shotgun_access(state, player)
        )
    )

    set_two_way_region_rule(
        "Where the Waves Die",
        "Where Doom Fell",
        lambda state: (
            war_chapter_access(state)
            and has_shotgun_access(state, player)
        )
    )

    set_two_way_region_rule(
        "Where the Waves Die",
        "Where Water Glistened",
        lambda state: (
            war_chapter_access(state)
            and has_shotgun_access(state, player)
        )
    )

    set_two_way_region_rule(
        "Where Our Ancestors Rest",
        "Where Iron Caresses the Sky",
        lambda state: (
            war_chapter_access(state)
            and has_shotgun_access(state, player)
        )
    )

    # Hook + Shotgun route connections or dash access.
    set_two_way_region_rule(
        "Where Iron Caresses the Sky",
        "Where Birds Came From",
        lambda state: (
            war_chapter_access(state)
            and has_birds_route_access(state)
        )
    )

    set_two_way_region_rule(
        "Where Birds Came From",
        "The Big Tree",
        lambda state: (
            war_chapter_access(state)
            and has_birds_route_access(state)
        )
    )

    # The chapter routes read a location in a different region. The first
    # search can reach the fork before it has visited the flower or the mine.
    # Revisit just these exits when their dependencies open.
    for destination in ("Where Doom Fell", "Where the Waves Die"):
        mw.register_indirect_condition(
            loc("Key Item: Heartglaze Flower").parent_region,
            ent(f"Where Our Bikes Growl -> {destination}"),
        )
    for dependency in ("Quest Complete: Diplomacy", "Boss Defeated: A Caterpillar Made of Sadness"):
        mw.register_indirect_condition(
            loc(dependency).parent_region,
            ent("Where Our Ancestors Rest -> Floating City"),
        )

    # Late-game Floating route.
    set_two_way_region_rule(
        "Where Our Ancestors Rest",
        "Floating City",
        lambda state: all_three_main_quests_complete(state)
    )

    # Childless One Way Progression
    set_region_rule(
        "Floating City",
        "Where They Keep Puppy",
        lambda state: all_three_main_quests_complete(state)
    )

    set_region_rule(
        "Where They Keep Puppy",
        "Where We Dream",
        lambda state: can_reach_loc(state, player, "Quest Complete: Childless")
    )

    set_rule(
        loc("Quest Complete: Diplomacy"),
        lambda state: (
            war_chapter(state)
            and has_all_pit_access_items(state)
            and can_reach_loc(state, player, "Boss Defeated: A Caterpillar Made of Sadness")
        )
    )

    set_rule(
        loc("Key Item: Flute Cleaning Brush"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Desperately in Need of Music")
            and has_shotgun_access(state, player)
        )
    )

    set_rule(
        loc("Key Item: Mountainheart Card"),
        lambda state: (
            has_flower_check_access(state, player)
        )
    )

    set_rule(
        loc("Quest Complete: Radio Silence"),
        lambda state: main_quest_radio_silence(state)
    )

    set_rule(
        loc("Boss Defeated: A Gargantuan Swimcrab"),
        lambda state: has_radio_silence_field_access(state)
    )

    set_rule(
        loc("Quest Complete: The Big Tree"),
        lambda state: (
            war_chapter(state)
            and has_hook_access(state)
        )
    )

    set_rule(
        loc("Boss Defeated: Pope Melva VIII"),
        lambda state: post_big_tree(state)
    )

    set_rule(
        loc("Quest Complete: Old Warfare"),
        lambda state: (
            has_shotgun_access(state, player)
        )
    )

    set_rule(
        loc("Quest Complete: Stargazing"),
        lambda state: (
            war_chapter(state)
            and has_shotgun_access(state, player)
            and has(state, player, "Key Item: Brand-New Notebook")
        )
    )

    set_rule(
        loc("Boss Defeated: A Caterpillar Made of Sadness"),
        lambda state: (
            war_chapter(state)
            and has_all_pit_access_items(state)
        )
    )

    set_rule(
        loc("Quest Complete: The Bonehead's Hook"),
        lambda state:
            has_flower_check_access(state, player)
            and has_shotgun_access(state, player)
            and has(state, player, "Bike Upgrade: Hook")
    )

    set_rule(
        loc("Key Item: Hook Head"),
        lambda state:
            has_flower_check_access(state, player)
            and has_shotgun_access(state, player)
            and has(state, player, "Bike Upgrade: Hook")
    )

    set_rule(
        loc("Key Item: Hook Body"),
        lambda state:
            has_flower_check_access(state, player)
            and has_shotgun_access(state, player)
            and has(state, player, "Bike Upgrade: Hook")
    )

    set_rule(
        loc("Puppy Gift: Dreamcatcher"),
        lambda state: can_reach_loc(state, player, "Quest Complete: Stargazing")
    )

    # Escalation
    set_rule(
        loc("Quest Complete: Childless"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: A Heart for Poochie")
            and can_reach_loc(state, player, "Quest Complete: Diplomacy")
            and can_reach_loc(state, player, "Quest Complete: Radio Silence")
            and can_reach_loc(state, player, "Quest Complete: The Big Tree")
        )
    )

    set_rule(
        loc("Quest Complete: Closure"),
        lambda state: can_reach_loc(state, player, "Quest Complete: Childless")
    )

    # Finale
    set_rule(
        loc("Quest Complete: Hell High"),
        lambda state: can_reach_loc(state, player, "Quest Complete: Childless")
    )

    set_rule(
        loc("Quest Complete: Floating"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Hell High")
            and has(state, player, "Bike Upgrade: Dash")
        )
    )

    # Side quests
    set_rule(
        loc("Quest Complete: A New Sheriff in Town"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Diplomacy")
            and has(state, player, "Key Item: Gutsy Gus's Gushing Gunfights")
        )
    )

    set_rule(
        loc("Quest Complete: A Little Tomb Stone"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Diplomacy")
            and has(state, player, "Key Item: Iris")
        )
    )

    set_rule(
        loc("Quest Complete: First Blood"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: The Big Tree")
            and has(state, player, "Key Item: Pads")
            and has(state, player, "Key Item: Moon Blossom")
        )
    )

    set_rule(
        loc("Quest Complete: Life of the Party"),
        lambda state: (
            post_big_tree(state)
            and has_shotgun_access(state, player)
            and has(state, player, "Key Item: Birthday Invitation")
            and has(state, player, "Key Item: Jar Filled With Bugs")
        )
    )

    set_rule(
        loc("Quest Complete: Bone Flour"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: The Big Tree")
            and has_shotgun_access(state, player)
            and has(state, player, "Key Item: Vitamin-Coated Bones")
        )
    )

    set_rule(
        loc("Quest Complete: A Break for Camilla"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Diplomacy")
            and has_shotgun_access(state, player)
            and has(state, player, "Key Item: Camilla's Special Herbs")
        )
    )

    set_rule(
        loc("Quest Complete: From Mother to Daughter"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Radio Silence")
            and has(state, player, "Key Item: Family Braid")
        )
    )

    set_rule(
        loc("Quest Complete: The Prophecy"),
        lambda state: (
            post_radio_silence(state)
            and has(state, player, "Key Item: Petey's Letter")
        )
    )

    set_rule(
        loc("Quest Complete: Last Meal"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Radio Silence")
            and has(state, player, "Key Item: Bluelemon Berries")
        )
    )

    set_rule(
        loc("Key Item: Bluelemon Berries"),
        lambda state:
            can_reach_loc(state, player, "Quest Complete: Radio Silence")
    )

    # Childless side branch
    for name in [
        "Quest Complete: For the Cash",
        "Quest Complete: Death on Demand",
        "Quest Complete: Family Tree",
        "Quest Complete: Fade Out",
    ]:
        set_rule(
            loc(name),
            lambda state: can_reach_loc(state, player, "Quest Complete: Childless")
        )

    set_rule(
        loc("Quest Complete: Just a little girl"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Childless")
            and has(state, player, "Key Item: Lhey's Diary")
        )
    )

    set_rule(
        loc("Quest Complete: We'll Never Know"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Childless")
            and has(state, player, "Key Item: Large Seed")
        )
    )

    set_rule(
        loc("Quest Complete: High Spirits"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Childless")
            and has(state, player, "Key Item: Gallon of Gasoline")
        )
    )

    set_rule(
        loc("Quest Complete: Water Whispers"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Childless")
            and has_shotgun_access(state, player)
            and has(state, player, "Key Item: Seashell")
        )
    )

    # Nightmares
    set_rule(
        loc("Quest Complete: Worse than Nightmares"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Radio Silence")
            and has(state, player, "Key Item: Thistle Stems")
        )
    )

    set_rule(
        loc("Quest Complete: Worse than Hives"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Radio Silence")
            and has(state, player, "Key Item: Phalseria Sap")
        )
    )

    set_rule(
        loc("Quest Complete: Worse than Stomach Flu"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Radio Silence")
            and has(state, player, "Key Item: Banana Leaves")
        )
    )

    # Musicians
    set_rule(
        loc("Quest Complete: Fogg's Only Wish"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Desperately in Need of Music")
            and has(state, player, "Key Item: Fogg's Drumstick")
        )
    )

    set_rule(
        loc("Quest Complete: The Last Erhu"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Desperately in Need of Music")
            and has_flower_check_access(state, player)
            and can_reach_loc(state, player, "Quest Complete: The Bonehead's Hook")
            and has_hook_access(state)
            and has_shotgun_access(state, player)
            and has(state, player, "Key Item: Erhu Strings")
        )
    )

    set_rule(
        loc("Quest Complete: Clean Your Beak"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Desperately in Need of Music")
            and has_shotgun_access(state, player)
            and has(state, player, "Key Item: Flute Cleaning Brush")
        )
    )

    set_rule(
        loc("Quest Complete: Desperately in Need of Music"),
        lambda state: (
            has_flower_check_access(state, player)
            and has(state, player, "Key Item: Guitar Strings")
        )
    )

    set_rule(
        loc("Quest Complete: Sober Up"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Desperately in Need of Music")
            and can_reach_loc(state, player, "Quest Complete: Radio Silence")
            and has(state, player, "Key Item: Sheet Music")
        )
    )

    set_rule(
        loc("Quest Complete: Oooo Ooo Oo O Ooo"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Desperately in Need of Music")
            and has_flower_check_access(state, player)
            and has_dash_access(state)
            and has(state, player, "Key Item: Ultra Fast Cough Syrup")
        )
    )


    # Flashbacks
    # One flashback unlocks per completed main quest.
    set_rule(
        loc("Quest Complete: Where We Used to Live"),
        lambda state: any_main_quest_complete(state)
    )

    set_rule(
        loc("Quest Complete: Target Practice"),
        lambda state: (
            two_main_quests_complete(state)
            and can_reach_loc(state, player, "Quest Complete: Where We Used to Live")
        )
    )

    set_rule(
        loc("Quest Complete: Ava"),
        lambda state: (
            all_three_main_quests_complete(state)
            and can_reach_loc(state, player, "Quest Complete: Where We Used to Live")
            and can_reach_loc(state, player, "Quest Complete: Target Practice")
        )
    )

    # Final boss goal
    set_rule(
        loc("Boss Defeated: Two-Beak God"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Floating")
            and has(state, player, "Key Item: Radio Transmitter")
            and has(state, player, "Bike Upgrade: Dash")
            and has(state, player, "Bike Upgrade: Hook")
            and has_shotgun_access(state, player)
        )
    )

    # ===== Post Rage and Sorrow collectibles =====
    for name in [
        "Cassette Tape: Heartglaze Hope",
        "Cassette Tape: Overthinker",
        "Map Piece: Where Our Bikes Growl",
        "Map Piece: Where Our Ancestors Rest (Bottom)",
        "Map Piece: Where Our Ancestors Rest (Top)",
        "Puppy Gift: Handheld Console",
        "Puppy Gift: Toy Bike",
        "Blueprint: Shotgun",
        "Blueprint: Machine Gun",
    ]:
        set_rule(loc(name), lambda state: post_rage(state))

    # ===== War chapter collectibles =====
    for name in [
        "Cassette Tape: Lonely Mountain",
        "Map Piece: Where All Was Lost (Bottom)",
        "Map Piece: Where All Was Lost (Top)",
        "Map Piece: Where Iron Caresses the Sky (Bottom)",
        "Map Piece: Where Doom Fell",
        "Map Piece: Where Rock Bleeds (Left)",
        "Map Piece: Where Rock Bleeds (Center)",
        "Weapon Crafting Material: Rusty Spring",
    ]:
        set_rule(loc(name), lambda state: war_chapter_access(state))

    # ===== Shotgun-gated war collectibles =====
    for name in [
        "Cassette Tape: Heartbeat from the Last Century",
        "Map Piece: Where Iron Caresses the Sky (Top)",
        "Blueprint: Sniper",
    ]:
        set_rule(
            loc(name),
            lambda state: war_chapter_access(state) and has_shotgun_access(state, player)
        )


    for water_glistened_ship_map in [
        "Map Piece: Where Water Glistened (1st Ship)",
        "Map Piece: Where Water Glistened (2nd Ship)",
        "Map Piece: Where Water Glistened (3rd Ship)",
        "Map Piece: Where Water Glistened (4th Ship)",
    ]:
        set_rule(
            loc(water_glistened_ship_map),
            lambda state: (
                has_flower_check_access(state, player)
                and has_shotgun_access(state, player)
                and has_radio_silence_route(state)
            )
        )

    set_rule(
        loc("Map Piece: Where the Waves Die (Left)"),
        lambda state: (
            has_flower_check_access(state, player)
            and has_shotgun_access(state, player)
        )
    )

    set_rule(
        loc("Map Piece: Where the Waves Die (Right)"),
        lambda state: (
            has_flower_check_access(state, player)
            and has_shotgun_access(state, player)
        )
    )


    set_rule(
        loc("Map Piece: Where Water Glistened (Borders)"),
        lambda state: (
            has_flower_check_access(state, player)
            and has_shotgun_access(state, player)
        )
    )

    set_rule(
        loc("Puppy Gift: Great-Great-Grandma's Novella"),
        lambda state: (
            has_flower_check_access(state, player)
            and has_shotgun_access(state, player)
        )
    )

    # ===== Hook-gated collectibles =====
    set_rule(
        loc("Weapon Crafting Material: Magnifying Glass"),
        lambda state: (
            has_flower_check_access(state, player)
            and has_hook_access(state)
        )
    )

# ===== Shotgun + Hook collectibles =====
# These are Big Tree / hook-route pickups, but they do not require Diplomacy.
    for name in [
        "Cassette Tape: The Hero",
        "Cassette Tape: The Final Hours",
        "Map Piece: The Big Tree",
        "Map Piece: Where Birds Came From (Left/Bottom)",
        "Map Piece: Where Birds Came From (Right/Top)",
        "Puppy Gift: Toy Animal",
    ]:
        set_rule(
            loc(name),
            lambda state: (
                war_chapter_access(state)
                and has_shotgun_access(state, player)
                and has_hook_access(state)
            )
        )

    # Map pieces for Where Birds Lurk don't actually
    # require the shotgun like we initially believed.
    for name in [
        "Map Piece: Where Birds Lurk (Left)",
        "Map Piece: Where Birds Lurk (Right)",
    ]:
        set_rule(
            loc(name),
            lambda state: has_flower_check_access(state, player)
        )

    # ===== Shotgun-gated post-Heartglaze collectibles =====
    for name in [
        "Cassette Tape: Coming Home",
        "Weapon Crafting Material: Titanium Plates",
    ]:
        set_rule(
            loc(name),
            lambda state: (
                has_flower_check_access(state, player)
                and has_shotgun_access(state, player)
            )
        )

    # Radio Silence harpoon-piece locations remain physical pickup checks.
    # Dash can bypass the repair sequence without collecting these locations.
    # Both pickups remain obtainable after the quest; quest completion alone
    # should not automatically award their checks.
    for name in [
        "Key Item: Carved Whale Tooth",
        "Key Item: Long Rope",
    ]:
        set_rule(
            loc(name),
            lambda state: (
                has_flower_check_access(state, player)
                and has_shotgun_access(state, player)
            )
        )

    # ===== Post-diplomacy loose collectibles =====
    for name in [
        # Placeholder
    ]:
        set_rule(loc(name), lambda state: post_diplomacy(state))

    set_rule(
        # The parent region is the entire requirement for this pickup.
        loc("Cassette Tape: The Last Tear"),
        lambda state: True
    )
 
    set_rule(
        loc("Cassette Tape: Through the Wind"),
        lambda state: has_flower_check_access(state, player)
    )

    # ===== Later chapter collectibles =====
    set_rule(
        loc("Map Piece: Where Rust Weaves (Left)"),
        lambda state: war_chapter_access(state)
    )

    set_rule(
        loc("Map Piece: Where Rust Weaves (Center)"),
        lambda state: war_chapter_access(state)
    )

    set_rule(
        loc("Map Piece: Where Rust Weaves (Right)"),
        lambda state: war_chapter_access(state)
    )

    set_rule(
        loc("Map Piece: Where Rock Bleeds (Right)"),
        lambda state: (
            war_chapter_access(state)
            and has(state, player, "Key Item: Mountainheart Card")
        )
    )

    set_rule(
        loc("Map Piece: Floating City (Control Area)"),
        lambda state: post_childless(state)
    )

    set_rule(
        loc("Map Piece: Floating City (Old Town)"),
        lambda state: post_childless(state)
    )

    set_rule(
        loc("Map Piece: Floating City (Hangar)"),
        lambda state: post_childless(state) and has_dash_access(state)
    )

    set_rule(
        loc("Map Piece: Floating City (Factory)"),
        lambda state: post_childless(state) and has_dash_access(state)
    )

    set_rule(
        loc("Map Piece: Floating City (City Facilities)"),
        lambda state: post_childless(state) and has_dash_access(state)
    )

    set_rule(
        loc("Weapon Crafting Material: Missile"),
        lambda state: (
            has_dash_access(state)
            and has_flower_check_access(state, player)
            and has_shotgun_access(state, player)
        )
    )

    set_rule(
        loc("Blueprint: Rocket Launcher"),
        lambda state: post_rage(state) and has_dash_access(state)
    )

    # ===== Progression key item pickup/check logic =====

    # Post Rage and Sorrow key items
    for name in [
        "Key Item: Jakob's Ashes",
        "Key Item: Guitar Strings",
    ]:
        set_rule(loc(name), lambda state: post_rage(state))

    # War chapter key items
    for name in [
        "Key Item: Brand-New Notebook",
    ]:
        set_rule(loc(name), lambda state: war_chapter_access(state))

    # Diplomacy Access
    set_rule(
        loc("Key Item: 1st Key To The Pit"),
        lambda state: (
            war_chapter_access(state)
            and (
                has_dash_access(state)
                or has(state, player, "Key Item: Mountainheart Card")
            )
        )
    )

    for name in [
        "Key Item: 2nd Key To The Pit",
        "Key Item: 3rd Key To The Pit",
    ]:
        set_rule(
            loc(name),
            lambda state: (
                war_chapter_access(state)
                and has(state, player, "Key Item: Mountainheart Card")
            )
        )

    set_rule(
        loc("Key Item: Erhu Strings"),
        lambda state: (
            has_flower_check_access(state, player)
            and can_reach_loc(state, player, "Quest Complete: The Bonehead's Hook")
            and has_hook_access(state)
            and has_shotgun_access(state, player)
        )
    )

    set_rule(
        loc("Key Item: Iris"),
        lambda state: post_diplomacy(state)
    )

    set_rule(
        loc("Key Item: Sheet Music"),
        lambda state: post_radio_silence(state)
    )

    set_rule(
        loc("Key Item: Fogg's Drumstick"),
        lambda state: (
            has_flower_check_access(state, player)
            and can_reach_loc(state, player, "Quest Complete: Desperately in Need of Music")
        )
    )
    
    set_rule(
        loc("Key Item: Ultra Fast Cough Syrup"),
        lambda state: (
            post_childless(state)
            and has_dash_access(state)
        )
    )

    set_rule(
        loc("Key Item: Rainbow Pebble"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: A Little Tomb Stone")
        )
    )

    set_rule(
        loc("Key Item: Poochie's Ashes"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Childless")
        )
    )

    set_rule(
        loc("Key Item: Maya's Pendant"),
        lambda state: all_three_main_quests_complete(state)
    )

    # Diplomacy side quest key items
    for name in [
        "Key Item: Petey's Letter",
        "Key Item: Camilla's Special Herbs",
    ]:
        set_rule(loc(name), lambda state: post_diplomacy(state))

    set_rule(
        loc("Key Item: Gutsy Gus's Gushing Gunfights"),
        lambda state: can_reach_loc(state, player, "Quest Complete: Diplomacy")
    )

    # The Big Tree side quest key items
    for name in [
        "Key Item: Vitamin-Coated Bones",
        "Key Item: Jar Filled With Bugs",
        "Key Item: Pads",
        "Key Item: Moon Blossom",
        "Key Item: Birthday Invitation",        
    ]:
        set_rule(loc(name), lambda state: post_big_tree(state))

    # Radio Silence side quest key items
    for name in [
        "Key Item: Family Braid",
        "Key Item: Thistle Stems",
        "Key Item: Phalseria Sap",
        "Key Item: Banana Leaves",
    ]:
        set_rule(loc(name), lambda state: post_radio_silence(state))

    # Childless side quest key items
    for name in [
        "Key Item: Lhey's Diary",
        "Key Item: Large Seed",
        "Key Item: Gallon of Gasoline",
        "Key Item: Seashell",
    ]:
        set_rule(loc(name), lambda state: post_childless(state))

    # Hook / Big Tree area key items
    set_rule(
        loc("Key Item: Magical Book"),
        lambda state: post_childless(state)
    )

    # Puppy gift completion reward
    set_rule(
        loc("Puppy Gift: Ukulele"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Fogg's Only Wish")
            and can_reach_loc(state, player, "Quest Complete: The Last Erhu")
            and can_reach_loc(state, player, "Quest Complete: Clean Your Beak")
            and can_reach_loc(state, player, "Quest Complete: Desperately in Need of Music")
            and can_reach_loc(state, player, "Quest Complete: Sober Up")
            and can_reach_loc(state, player, "Quest Complete: Oooo Ooo Oo O Ooo")
        )
    )

    set_rule(
        loc("Puppy Gift: Tangerine Tree"),
        lambda state: has_flower_check_access(state, player)
    )

    set_rule(
        loc("Cassette Tape: Visions of Red"),
        lambda state: war_chapter_access(state)
    )

    set_rule(
        loc("Cassette Tape: Trust Them"),
        lambda state: post_diplomacy(state)
    )

    set_rule(
        loc("Cassette Tape: My Destiny"),
        lambda state: post_radio_silence(state)
    )

    set_rule(
        loc("Cassette Tape: The End of the Road"),
        lambda state: post_big_tree(state)
    )

    set_rule(
        loc("Cassette Tape: Mother"),
        lambda state: can_reach_loc(state, player, "Quest Complete: Floating")
    )

    set_rule(
        loc("Key Item: Radio Transmitter"),
        lambda state: (
            can_reach_loc(state, player, "Quest Complete: Floating")
            and has(state, player, "Bike Upgrade: Dash")
        )
    )

    set_rule(
        loc("Cassette Tape: Recurring Dream"),
        lambda state: post_rage(state)
    )

    # ===== Configurable completion condition =====
    #
    # Each enabled category evaluates independently. goal_amount then decides
    # how many completed categories are required for victory. This mirrors the
    # runtime C# goal evaluator while giving Archipelago a matching logical
    # completion condition for generation and accessibility.
    enabled_goals = set(world.options.goals.value)
    selected_bosses = set(world.options.bosses.value)
    required_goal_categories = int(world.options.goal_amount.value)
    required_bosses = int(world.options.boss_goal_amount.value)
    required_puppy_gifts = int(world.options.puppy_gift_goal_amount.value)
    required_wastelanders = int(world.options.wastelander_goal_amount.value)

    def bosses_goal_complete(state) -> bool:
        if GOAL_CATEGORY_BOSSES not in enabled_goals:
            return False

        defeated = sum(
            1
            for boss_name in selected_bosses
            if can_reach_loc(state, player, BOSS_GOAL_LOCATIONS[boss_name])
        )
        return defeated >= required_bosses

    def puppy_gifts_goal_complete(state) -> bool:
        if GOAL_CATEGORY_PUPPY_GIFTS not in enabled_goals:
            return False

        received = sum(
            1
            for item_name in PUPPY_GIFT_ITEM_NAMES
            if state.has(item_name, player)
        )
        return received >= required_puppy_gifts

    def wastelanders_goal_complete(state) -> bool:
        if GOAL_CATEGORY_WASTELANDERS not in enabled_goals:
            return False

        completed = sum(
            1
            for location_name in WASTELANDER_QUEST_LOCATIONS
            if can_reach_loc(state, player, location_name)
        )
        return completed >= required_wastelanders

    def recipes_goal_complete(state) -> bool:
        if GOAL_CATEGORY_RECIPES not in enabled_goals:
            return False
        # Ingredients come from world pickups. Never require random filler.
        # With checks on, UT knows the discovered dishes even after cooking.
        if world.options.recipe_checks.value:
            return sum(check_available(state, player, dish) for dish in RECIPE_INGREDIENTS) >= int(
                world.options.recipe_goal_amount.value)
        return state.can_reach_region("Where Doom Fell", player)

    def laika_goal_complete(state) -> bool:
        completed_categories = 0

        if bosses_goal_complete(state):
            completed_categories += 1

        if puppy_gifts_goal_complete(state):
            completed_categories += 1

        if wastelanders_goal_complete(state):
            completed_categories += 1

        if recipes_goal_complete(state):
            completed_categories += 1

        return completed_categories >= required_goal_categories

    mw.completion_condition[player] = laika_goal_complete
