# WARNING! PLEASE READ BEFORE USE IN *ANY* RUNS
The current build is significantly more stable, but you may or may not run into some minor issues when using this Archipelago mod. As a result, please warn others when using this in public runs with random players.

![Intro](Images&Icons/laikabanner.png)
# Laika:Aged Through Blood Archipelago Randomizer
A *Laika: Aged Through Blood* mod for the [Archipelago multi-game randomizer system](https://archipelago.gg).

# Status
[Laika AP v0.1.8](https://github.com/ItsSeras/Laika-Aged-Through-Blood-Archipelago/releases/tag/v-0.1.8) adds campfire recipes, randomized shop purchases, shrine checks and a new way to win. Thank you to everyone who tested, shared saves and reported issues!

# Contact
For questions, feedback, or discussion related to the randomizer, please visit the "`Laika: Aged Through Blood`" thread in the [Archipelago Discord server](https://discord.com/channels/731205301247803413/1491947867345129522), or message me (`@itsseras`) directly on Discord.

# What is an "Archipelago Randomizer", and why would I want one?
![apicon](Images&Icons/archipelago.png)

Archipelago allows for various games to be randomized in a vast amount of ways. Not only that, but Archipelago allows these games to link to each other and send various in game items to one another.

For example, say you're playing *Laika: Aged Through Blood* and buy a map upgrade from Renato. That map upgrade could instead give a legendary item to a *Risk of Rain 2* player in their game. In the same vein, the Risk of Rain 2 player could open a chest and send a Sniper Rifle to you in your game. This allows for unique and dynamic gameplay styles and a wide variety of approaching games that were not possible prior. 

# What This Specific Mod Changes
Nearly everything from Map purchases from Renato, cassette tapes, bike upgrades, and even key items are randomized.

Depending on your `yaml` options, you can either receive weapons outright, or you can receive materials to craft the weapon instead.

The default game has four ways to win. Defeat the Two-Beak God, collect all seven Puppy Gifts, finish the six Wastelander band quests, or discover all 17 campfire recipes. Any **one** of these wins the game. Choose your goals and how many you need in the player YAML.

# Installation
### Prerequisites
- Make sure you have Laika: Aged Through Blood installed.
- Download the [latest version of BepInEx](https://github.com/BepInEx/BepInEx/releases) for your respective system (for most Windows users, that will be the file called BepInEx_win_x64_X.X.X.X.zip)
- Install the core Archipelago tools from [Archipelago's Github Releases page](https://github.com/ArchipelagoMW/Archipelago/releases). On that page, scroll down to the "Assets" section for the release you want, click on the appropriate installer for your system to start downloading it (for most Windows users, that will be the file called Setup.Archipelago.X.Y.Z.exe), then run it.
- Download these five files from the [latest release](https://github.com/ItsSeras/Laika-Aged-Through-Blood-Archipelago/releases/latest) under **Assets** — `LaikaMod.dll`, `Archipelago.MultiClient.Net.dll`, `Newtonsoft.Json.dll`, `laika_aged_through_blood.apworld`, and `LaikaAgedThroughBlood.yaml`. Save your own copy of the YAML before editing.

### Archipelago tools setup
- Go to your Archipelago installation folder. Typically that will be `C:\ProgramData\Archipelago`.
- Put the `LaikaAgedThroughBlood.yaml` file in `Archipelago\Players`. You may leave the `.yaml` unchanged to play on default settings, or use your favorite text editor to read and change the settings in it.
- Double click on the `laika_aged_through_blood.apworld` file. Archipelago should display a popup saying it installed the apworld. Optionally, you can double-check that there's now an `laika_aged_through_blood.apworld` file in `Archipelago\custom_worlds\`.

**I've never used Archipelago before. How do I generate a multiworld?**
Let's create a randomized "multiworld" with only a single Laika: Aged Through Blood world in it.
- Make sure `LaikaAgedThroughBlood.yaml` is the only file in `Archipelago\Players` (subfolders here are fine).
- Double-click on `Archipelago\ArchipelagoGenerate.exe`. You should see a console window appear and then disappear after a few seconds.
- In `Archipelago\output\` there should now be a file with a name like `AP_95887452552422108902.zip`.
- Open https://archipelago.gg/uploads in your favorite web browser, and upload the output .zip you just generated. Click "Create New Room".
- The room page should give you a hostname and port number to connect to, e.g. "archipelago.gg:12345".

For a more complex multiworld, you'd put one `.yaml` file in the `\Players` folder for each world you want to generate. You can have multiple worlds of the same game (each with different options), as well as several different games, as long as each `.yaml` file has a unique player/slot name. It also doesn't matter who plays which game; it's common for one human player to play more than one game in a multiworld.

### Modding and Running Laika: Aged Through Blood
- Extract the downloaded BepInEx in your Laika:Aged Through Blood directory (default is C:\ProgramFiles (x86)\Steam\SteamApps\Common\Laika - Aged Through Blood). You can also right click on Laika in your Steam library > Properties > Installed Files > Browse and it will take you to the root folder.
- Launch the game once to allow BepInEx to install required folders. Once the game successfully boots, close the game.
- Return back to the root folder. Inside the newly extracted BepInEx, put all three of your downloaded .dll files (`LaikaMod.dll`, `Archipelago.MultiClient.Net.dll`, and `Newtonsoft.Json.dll`) inside the plugins folder (Should be ...Steam\steamapps\common\Laika - Aged Through Blood\BepInEx\plugins)
- Launch the game and hit the `Play` button. If you see "Archipelago Edition" under the title alongside a version number on the bottom left, then congrats! You successfully installed the Laika Archipelago mod!

[This video](https://youtu.be/-YUsdD3nlbU) may assist with installation if you are unfamiliar with installing BepInEx or modding Unity games.

## Connect from the save screen

Highlight your save, press **F1** and turn on Archipelago. For a new room, use a fresh save.

| Field | Server running on this PC | Room on the Archipelago website |
| --- | --- | --- |
| Host | `127.0.0.1` | `archipelago.gg` or the host shown on the room page |
| Port | The port in the server console, usually `38281` | The room page's port |
| Slot Name | The exact player name from the YAML | The exact player name from the YAML |
| Password | Leave blank unless the room has a password | Leave blank unless the room has a password |

Keep a local server open while playing. `0.0.0.0` and `[::]` in its console describe where it listens. On another computer on your home network, use the server computer's LAN address.

Click **Connect** and look below **Disconnect** for **Connected Successfully!** or an explanation. You can cancel a pending login with **Disconnect**. Disconnect before editing a live connection. If you lose the connection, check that the room is running and the port is current. The title screen keeps the recent activity log hidden.

# Campfires, shops and travel in 0.1.8

Use the matching mod and world for new seeds. Existing rooms keep their original locations. Install the new DLL with the game closed. Room hosts only need the new world when generating a new seed.

New seeds default to 224 checks. Turning off recipe checks removes 17. Turning off the randomized starter removes one more. Changes to the pool and location list take effect when you generate a new seed.

- **Vanilla saves** - Turn off Archipelago for that slot with F1 at save select. Gameplay hooks, item delivery, DeathLink, viscera protection, shop changes, skips and AP shortcuts stay off. Disconnecting alone keeps offline AP play enabled. Turning AP off preserves whatever is already in the native save.
- **Campfires** — Discover a dish at any campfire for one check. Each dish counts once. Set `recipe_checks: false` to remove all 17 checks. Recipes have no fixed map squares in Universal Tracker. Try `/explain Recipe: Carajillo` for an ingredient combination.
- **Cooking** — Each meal rolls a random buff, including repeat dishes. The result shows the dish you made and the effect you will get when you eat it. Ingredients and discoveries still follow the recipe. Set `randomize_cooking_buffs: false` for each dish's usual effect. This setting works independently of recipe checks and filler.
- **Recipe buffs** - A `Random Recipe Buff` applies a temporary effect directly, without using ingredients or teaching a dish. Both AP buffs and randomized meals favor unused effect types. If all are active, they refresh a compatible effect without weakening it. Look for the green `[AP] Granted:` prefix and lemon-yellow buff details in Recent AP Activity. Set `recipe_buffs: false` to remove this filler.
- **Victory** — By default, complete **any one** of Bosses, Puppy Gifts, Wastelanders or Recipes to win. The Recipes goal counts all 17 different dishes by default, even with checks off. Set `recipe_goal_amount` from 1 to 17, or remove `recipes` from `goals` to exclude it. Set `goal_amount` from 1 to the number of enabled categories (up to 4).
- **First weapon** — Set `randomize_first_weapon: true` (the new default) to roll a guaranteed local Pistol, Sniper Rifle or Machine Gun at Jakob. That weapon arrives ready to use in both modes. In Crafting it takes the place of its blueprint and unique part. The Pistol can turn up elsewhere. Weapons sent early wait for the tutorial handoff, and defeating A Hundred Hungry Beaks recovers a missed check.
- **Maps and tapes** — `map_checks` and `cassette_checks` control locations. `map_items` and `cassette_items` control rewards. All four default to true. Turn off the checks to collect that category normally. Turn off only its rewards to keep the original pickup and send a check. Turn off both for vanilla behavior.
- **Zoot and Zoey** — Each of the 29 purchases checks a location. Buying a tier opens the next one even if its upgrade went to someone else. Receiving an upgrade never closes an offer. Zoot's four bag upgrades and two weapon slots are progressive. With `viscera_protection: all_deaths`, all six purchases still count, but only the two weapon slots enter the pool. Zoey shows Level 2 for guns you own. A separate craft offer can still send a check without giving you a duplicate gun. Each weapon has three levels in the pool.
- **Crafting** — A weapon marked **Craft + AP** still requires its blueprint and matching part. The purchase builds the weapon and sends a check. **AP check** purchases only send a check. I kept the normal prices and common materials and omitted unique parts on offers that do not build a weapon. The preview follows `automatic_purchase_hints`.
- **Legacy shops** — Set `zoot_zoey_legacy: true` for manual upgrades. This removes the purchase locations, weapon levels and capacity upgrades from randomization. The existing weapon mode still controls base weapons.
- **Shrines** — Tap or hold interact at a large bone shrine for one check per destination. Travel and viewing the map do not count. Set `teleport_shrine_checks: false` to remove all 14 checks.
- **Travel** — Select a discovered shrine on the regular map. Click empty map space to deselect it. The game still checks for a candle and asks for confirmation, or uses Maya's pendant. Set `teleport_anywhere: false` to travel only from a shrine. At save select, press **F1** and cycle **Teleport Anywhere** between local on, local off and the YAML setting. The room supplies its value on connection. This setting is saved per slot.
- **Viscera** — Random packs roll 100 to 500 in steps of 100 when the seed is created. Explicit starting packs keep their named value. Set `randomize_viscera: false` for fixed 300 filler.
- **A Heart for Poochie** — Pick up the flower after Woodcrawler to open the exit. Puppy also needs the actual AP flower. The quest can stay open while other checks become available.

# Troubleshooting LaikaMod 0.1.8

If something goes wrong, press **Ctrl + Shift + F7** while it is happening. Copy `BepInEx/LogOutput.log` before restarting. Include the last action you took and the approximate time. Review the log for personal details before sharing. Keep your save files and AP slot JSON private.

- **Room reopened on another port** — Update the port and reconnect with the same host, seed, team, player name and slot. Load the matching save. The mod keeps your receipt history and retries checks recorded for this run. If the log reports a different save or seed, stop and verify the room.
- **Missing Renato purchase from an older build** — Load the matching AP save while connected. Press **Ctrl + Shift + F10** once to preview missing purchases. Review the list in the log. Repeat within 15 seconds only if every listed purchase belongs to this AP run. This sends the missing checks without buying the maps again. Receiving a map from AP only reveals its graphics.
- **Gift already placed at home** — Revisit the original pickup area and wait a few seconds after loading. Look for the location ID and server confirmation in the log.
- **Mina's brother** — The jar pickup and receiving the randomized jar are separate. Once the pickup is recorded, you can leave. Check your AP inventory if the quest still needs the jar.

F7 and F8 show a short confirmation on screen. **Ctrl + Shift + F8** is a manual recovery action for a missing Rage and Sorrow check on a save where the quest is already complete. For a doubled enemy report, use **Ctrl + Shift + F7** while both enemies are visible and include the scene and spawner counts.

For more detail, set `VerboseLogging = true` under `[Diagnostics]` in `BepInEx/config/com.seras.laikaap.cfg` while the game is closed. Turn it off again after reproducing the issue. **Ctrl + Shift + F9** still writes the detailed chapter audit.

# Other Suggested Mods and Tools
Universal Tracker is supported! I highly recommend to use it alongside `Laika: Aged Through Blood`. You can find the instructions on how to install it [here!](https://discord.com/channels/731205301247803413/1367270230635839539)

# Credits
![Credits Gif](Images&Icons/laikacreditsbanner.png)
- @ndubs103 for proposing the idea in the `future-game-design` thread on the Archipelago Discord server and assisting with the logic. They have been a great help!
- @ixrec for his inspirational support for the Nine Sols and Outer Wilds Archipelago. His work motivated me to look into working on AP modding (Plus, he's just a really cool cat!).
- [@kennethbchen](https://github.com/kennethbchen)/@carmineaccidenti for their assistance with bugfixes.
- @Rixor and everyone in *Paradise* who motivated me to continue working on the project.
- Everyone at *Brainwash Gang* who made this great game <3.
