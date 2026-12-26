"""Run from an Archipelago 0.6.8 source checkout with Laika installed."""
import unittest
from collections import Counter
from itertools import product
from types import SimpleNamespace

from BaseClasses import CollectionState
from test.general import setup_multiworld
from worlds.laika_aged_through_blood import LaikaWorld
from worlds.laika_aged_through_blood.ItemPools import VISCERA_PACKS
from worlds.laika_aged_through_blood.Locations import LOCATION_TABLE
from worlds.laika_aged_through_blood.TrackerChecks import bind_confirmed_checks


class LaikaRegression(unittest.TestCase):
    def test_options(self):
        for mode, legacy, shrines, anywhere, randomize in product(("direct", "crafting"), *[(False, True)] * 4):
            options = dict(weapon_mode=mode, zoot_zoey_legacy=legacy, teleport_shrine_checks=shrines,
                           teleport_anywhere=anywhere, randomize_viscera=randomize)
            with self.subTest(**options):
                mw = setup_multiworld(LaikaWorld, seed=479, options=options)
                world = mw.worlds[1]
                self.assertLessEqual(options.items(), world.fill_slot_data().items())
                self.assertEqual(len(mw.get_locations()), 163 + 29 * (not legacy) + 14 * shrines + 1 + 17)
                self.assertEqual(len(mw.itempool), len(mw.get_unfilled_locations()))
                counts = Counter(item.name for item in mw.itempool)
                self.assertEqual(counts["Progressive Viscera Bag Upgrade"], 0 if legacy else 4)
                self.assertEqual(counts["Progressive Weapon Slot Upgrade"], 0 if legacy else 2)
                self.assertEqual(sum(n for k, n in counts.items() if k.startswith("Weapon Upgrade: ")),
                                 0 if legacy else 18)
                if not randomize:
                    self.assertFalse(any(counts[n] for n in VISCERA_PACKS if n != "Viscera x300"))
                full = mw.get_all_state()
                self.assertEqual([loc.name for loc in mw.get_locations() if not loc.can_reach(full)], [])
                self.assertTrue(mw.can_beat_game(full))

    def test_tracker_and_flower(self):
        mw = setup_multiworld(LaikaWorld, seed=72)
        world = mw.worlds[1]
        state = CollectionState(mw)
        tape = "Cassette Tape: The Last Tear"
        puppy = "Quest Complete: A Heart for Poochie"
        flower = "Key Item: Heartglaze Flower"
        self.assertTrue(state.can_reach_location(tape, 1))
        self.assertNotIn("shotgun", str(world.explain_rule(tape, state)).lower())
        self.assertFalse(mw.get_location(puppy, 1).access_rule(state))
        mw.generation_is_fake = True
        state.collect(world.create_item(flower))
        self.assertFalse(mw.get_location(puppy, 1).access_rule(state))
        first = "Zoot: Viscera Bag Upgrade 1"
        second = "Zoot: Viscera Bag Upgrade 2"
        core = SimpleNamespace(slot=1, team=0, get_current_world=lambda: world)
        ctx = SimpleNamespace(slot=1, team=0, game=world.game, tracker_core=core,
                              checked_locations={LOCATION_TABLE[flower]})
        bind_confirmed_checks(ctx)
        self.assertTrue(mw.get_location(puppy, 1).access_rule(state))
        self.assertTrue(mw.get_location(first, 1).access_rule(state))
        self.assertFalse(mw.get_location(second, 1).access_rule(state))
        ctx.checked_locations.add(LOCATION_TABLE[first])
        bind_confirmed_checks(ctx)
        self.assertTrue(mw.get_location(second, 1).access_rule(state))
        ctx.slot = 2
        bind_confirmed_checks(ctx)
        self.assertFalse(mw.get_location(second, 1).access_rule(state))

    def test_crafting(self):
        mw = setup_multiworld(LaikaWorld, seed=443, options={"weapon_mode": "crafting"})
        world = mw.worlds[1]
        state = CollectionState(mw)
        check = mw.get_location("Zoey: Craft Shotgun", 1)
        self.assertFalse(check.can_reach(state))
        state.collect(world.create_item("Blueprint: Shotgun"))
        self.assertFalse(check.can_reach(state))
        state.collect(world.create_item("Weapon Crafting Material: Rusty Spring"))
        self.assertTrue(check.can_reach(state))
        self.assertTrue(mw.get_location("Zoey: Shotgun Level 4", 1).can_reach(state))
        self.assertIn("Rusty Spring", str(world.explain_rule(check.name, state)))

    def test_tracker_regeneration(self):
        from unittest.mock import patch
        from worlds.AutoWorld import call_all
        from test.general import gen_steps
        current = setup_multiworld(LaikaWorld, seed=57).worlds[1].fill_slot_data()
        shuffled = setup_multiworld(LaikaWorld, seed=31, options=dict(
            randomize_first_weapon=True, weapon_mode="crafting", map_checks=False,
            cassette_checks=False, map_items=True, cassette_items=False))
        custom = shuffled.worlds[1].fill_slot_data()
        for slot, size in ((current, 224), (custom, len(shuffled.get_locations())),
                           ({"weapon_mode": "direct"}, 163),
                           ({"weapon_mode": "crafting", "zoot_zoey_legacy": False,
                             "teleport_shrine_checks": True}, 206)):
            mw = setup_multiworld(LaikaWorld, steps=(), seed=773)
            mw.generation_is_fake = True
            mw.re_gen_passthrough = {LaikaWorld.game: LaikaWorld.interpret_slot_data(slot)}
            with patch("worlds.laika_aged_through_blood.TrackerChecks.install_tracker_check_bridge"):
                for step in gen_steps:
                    call_all(mw, step)
            self.assertEqual(len(mw.get_locations()), size)
            self.assertEqual(mw.worlds[1].options.weapon_mode.current_key, slot["weapon_mode"])
            if slot is custom:
                self.assertEqual(mw.get_location("First Weapon: Jakob", 1).item.name, slot["first_weapon"])
                self.assertEqual({loc.name for loc in mw.get_locations()}, {loc.name for loc in shuffled.get_locations()})
                self.assertFalse(any(i.name.startswith("Cassette: ") for i in mw.itempool))
                self.assertTrue(any(i.name.startswith("Map: ") for i in mw.itempool))

    def test_optional_collectibles(self):
        for mode, legacy, shrines, maps, tapes, map_items, tape_items in product(
                ("direct", "crafting"), *[(False, True)] * 6):
            options = dict(weapon_mode=mode, zoot_zoey_legacy=legacy, teleport_shrine_checks=shrines,
                           map_checks=maps, cassette_checks=tapes, map_items=map_items,
                           cassette_items=tape_items, viscera_protection="all_deaths")
            with self.subTest(**options):
                mw = setup_multiworld(LaikaWorld, seed=791, options=options)
                self.assertEqual(len(mw.itempool), len(mw.get_unfilled_locations()))
                self.assertFalse(any(i.name == "Progressive Viscera Bag Upgrade" for i in mw.itempool))
                self.assertEqual(sum(i.name == "Progressive Weapon Slot Upgrade" for i in mw.itempool),
                                 0 if legacy else 2)
                for key, loc_prefix, item_prefix, checks, items in (
                    ("map", "Map Piece: ", "Map: ", maps, map_items),
                    ("cassette", "Cassette Tape: ", "Cassette: ", tapes, tape_items)
                ):
                    self.assertEqual(any(loc.name.startswith(loc_prefix) for loc in mw.get_locations()), checks)
                    self.assertEqual(any(i.name.startswith(item_prefix) for i in mw.itempool), items)
                    self.assertEqual(mw.worlds[1].fill_slot_data()[key + "_items"], items)
                state = mw.get_all_state()
                self.assertTrue(all(loc.can_reach(state) for loc in mw.get_locations()))
                self.assertTrue(mw.can_beat_game(state))

    def test_first_weapon(self):
        from worlds.laika_aged_through_blood.ItemPools import STARTER_WEAPONS, starter_cost
        for mode in ("direct", "crafting"):
            rolls = set()
            for seed in range(20):
                options = dict(randomize_first_weapon=True, weapon_mode=mode)
                mw = setup_multiworld(LaikaWorld, seed=seed + 100, options=options)
                world = mw.worlds[1]
                first = mw.get_location("First Weapon: Jakob", 1)
                self.assertTrue(first.locked and first.can_reach(CollectionState(mw)))
                self.assertEqual(first.item.player, 1)
                self.assertEqual(first.item.name, world.fill_slot_data()["first_weapon"])
                rolls.add(first.item.name)
                names = [item.name for item in mw.itempool]
                self.assertTrue(set(starter_cost(world, first.item.name)).isdisjoint(names))
                self.assertEqual(names.count("Pistol (Weapon)"), int(first.item.name != "Pistol (Weapon)"))
                for other in set(STARTER_WEAPONS) - {first.item.name}:
                    for part in starter_cost(world, other):
                        self.assertEqual(names.count(part), 1, (mode, first.item.name, other, part))
                self.assertEqual(len(mw.get_locations()), 224)
                self.assertEqual(len(mw.itempool), len(mw.get_unfilled_locations()))
                state = mw.get_all_state()
                self.assertTrue(all(loc.can_reach(state) for loc in mw.get_locations()))
            self.assertEqual(rolls, set(STARTER_WEAPONS))
            reserved = {"Blueprint: Sniper": 1, "Blueprint: Machine Gun": 1}
            mw = setup_multiworld(LaikaWorld, seed=15, options=dict(
                weapon_mode=mode, randomize_first_weapon=True, start_inventory_from_pool=reserved))
            self.assertEqual(mw.worlds[1].first_weapon, "Pistol (Weapon)")

    def test_shrine_and_upgrade_requirements(self):
        mw = setup_multiworld(LaikaWorld, seed=43)
        world = mw.worlds[1]
        state = CollectionState(mw)
        sniper = mw.get_location("Zoey: Sniper Rifle Level 2", 1)
        self.assertTrue(mw.get_location("Zoey: Craft Sniper Rifle", 1).can_reach(state))
        self.assertFalse(sniper.can_reach(state))
        state.collect(world.create_item("Sniper Rifle (Weapon)"))
        self.assertTrue(sniper.can_reach(state))
        self.assertTrue(mw.get_location("Zoey: Craft Sniper Rifle", 1).can_reach(state))
        top = mw.get_location("Teleport Shrine: Ancestors - Upper", 1)
        self.assertFalse(top.access_rule(state))
        self.assertIn("Bike Upgrade: Dash", str(world.explain_rule(top.name, state)))
        birds = mw.get_location("Teleport Shrine: Where Birds Lurk", 1)
        self.assertEqual(birds.parent_region.name, "Where Birds Lurk")
        for _ in range(2):
            self.assertEqual(birds.can_reach(state),
                             mw.get_location("Map Piece: Where Birds Lurk (Left)", 1).can_reach(state))
            state.collect(world.create_item("Bike Upgrade: Dash"))
        self.assertTrue(top.access_rule(state))

    def test_recipes(self):
        from worlds.laika_aged_through_blood.Locations import RECIPE_INGREDIENTS
        from worlds.laika_aged_through_blood.Options import ALL_GOAL_CATEGORIES, RecipeGoalAmount
        self.assertEqual(len(RECIPE_INGREDIENTS), 17)
        self.assertEqual((RecipeGoalAmount.range_start, RecipeGoalAmount.range_end), (1, 17))
        default = setup_multiworld(LaikaWorld, seed=303).worlds[1].fill_slot_data()
        self.assertTrue(default["recipe_checks"] and default["recipe_buffs"] and default["randomize_first_weapon"])
        self.assertEqual((default["goal_amount"], default["recipe_goal_amount"]), (1, 17))
        self.assertEqual(set(default["goals"]), {"bosses", "puppy_gifts", "wastelanders", "recipes"})
        self.assertTrue(default["randomize_cooking_buffs"])
        self.assertFalse(LaikaWorld.interpret_slot_data({})["randomize_cooking_buffs"])
        for checks, buffs, randomize, count, all_goals in product(
                (True, False), (True, False), (True, False), (1, 9, 17), (True, False)):
            options = dict(recipe_checks=checks, recipe_buffs=buffs, recipe_goal_amount=count,
                           randomize_cooking_buffs=randomize,
                           goals=set(ALL_GOAL_CATEGORIES) if all_goals else {"recipes"},
                           goal_amount=4 if all_goals else 1)
            with self.subTest(**options):
                mw = setup_multiworld(LaikaWorld, seed=225, options=options)
                world = mw.worlds[1]
                self.assertEqual(len(mw.get_locations()), 207 + 17 * checks)
                self.assertEqual(len(mw.itempool), len(mw.get_unfilled_locations()))
                slot = world.fill_slot_data()
                self.assertEqual(slot["recipe_goal_amount"], count)
                self.assertEqual(slot["randomize_cooking_buffs"], randomize)
                self.assertEqual(LaikaWorld.interpret_slot_data(slot)["randomize_cooking_buffs"], randomize)
                self.assertEqual("Random Recipe Buff" in {world.get_filler_item_name() for _ in range(400)}, buffs)
                self.assertFalse(world.create_item("Random Recipe Buff").advancement)
                full = mw.get_all_state()
                self.assertTrue(mw.completion_condition[1](full))
                for dish, ingredients in RECIPE_INGREDIENTS.items():
                    explanation = world.explain_rule(dish, full)
                    if checks:
                        self.assertIn(ingredients, str(explanation))
                    else:
                        self.assertIsNone(explanation)
                if checks and not all_goals:
                    mw.generation_is_fake = True
                    ids = [LOCATION_TABLE[n] for n in RECIPE_INGREDIENTS]
                    world._laika_server_checked_locations = frozenset(ids[:count-1])
                    self.assertFalse(mw.completion_condition[1](full))
                    world._laika_server_checked_locations = frozenset(ids[:count])
                    self.assertTrue(mw.completion_condition[1](full))

    def test_filler(self):
        def draws(enabled):
            world = setup_multiworld(LaikaWorld, seed=509, options={"randomize_viscera": enabled}).worlds[1]
            return [world.get_filler_item_name() for _ in range(500)]
        self.assertEqual(draws(True), draws(True))
        self.assertEqual(set(draws(True)).intersection(VISCERA_PACKS), set(VISCERA_PACKS))
        self.assertEqual(set(draws(False)).intersection(VISCERA_PACKS), {"Viscera x300"})


if __name__ == "__main__":
    unittest.main(argv=["laika"], verbosity=2)
