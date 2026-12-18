# Faded Copy Check

> [!NOTE]
> **AI disclosure:** This plugin was created with the use of AI (Anthropic's Claude).

Dalamud plugin that adds a line to every **faded copy** tooltip saying whether you've already learned the
orchestrion roll it makes:

```
Orchestrion roll: Already Learned        (green)
Orchestrion roll: Not Learned            (red)
```

Some copies can be crafted into more than one roll (e.g. *Faded Copy of the Jade Stoa* makes *Amatsu Kaze* or
*Answer on High*; *Thunderer* also goes into the 3-copy *Answers* recipe). Those list every roll:

```
Orchestrion rolls this can make:
  Amatsu Kaze: Already Learned
  Answer on High: Not Learned
```

Below that it shows the recipe and where your materials are (turn off with the checkbox at the top of the window):

```
Craft: ALC 60 (2 stars) - needs Master Alchemist IV        (book/level warnings only when you're short)
  Blank Grade 3 Orchestrion Roll: 1 in bags, 4 on a retainer
  Enchanted Aurum Regis Ink: none - buy from a vendor (3,654 gil)
```

Missing materials say how to get them: a gil vendor and price if any NPC sells it (Mythrite, Hardsilver, Aurum Regis
and Palladium inks), otherwise the crafter and level that makes it (blank rolls are CRP) or the market board. Copies
whose rolls use different recipes print a block per recipe; the 3-copy *Answers* recipe lists the other two copies.

**Counts** come from Allagan Tools (InventoryTools) when it's installed: bags, saddlebags and every retainer it has
seen. Retainer names are remembered from the last time you used a summoning bell with this plugin on. Without
Allagan Tools only your bags (and the saddlebag once opened) are counted. Items a retainer has listed on the market
board aren't counted.

**Shopping list** (`/fadedcopy`, first tab): counts every faded copy you hold across bags, saddlebags and retainers,
works out which unlearned rolls they make, and totals what that takes: "N rolls to craft: you need X blank orchestrion
rolls and Y inks", then a table of each blank roll grade and ink with need / have / short and where to get the rest.
Below that: the rolls to craft (recipe level, missing master book), multi-copy rolls still waiting on copies, the
copies held toward those (keep them), and spare copies (every roll they make is learned or already planned; sellable). Each copy is used once: one-copy rolls
first, then 3-copy *Answers*/*Eternal Wind* from what's left; a copy that makes two unlearned rolls (e.g. Jade Stoa)
plans the first alphabetically, and a second copy plans the other. Crystals aren't counted anywhere.

The list is counted when the window opens; press **Rescan** after moving items. It clears on logout, so it never shows
another character's copies.

`/fadedcopy` (or the plugin's Open / Settings buttons) opens the window; the second tab lists every faded copy and roll with its status;
`/fadedcopy inv` prints the status of the copies in your inventory and saddlebags to chat.

## How it works

- **Copy → roll mapping** (`RollIndex.cs`) comes from the game's recipes, not item names:
  a roll recipe is one whose result has the orchestrion-unlock item action (25183); the faded copy
  is the ingredient in the same UI category that isn't a roll and isn't shared by lots of recipes (the blank rolls).
  The roll's `Item.AdditionalData` is its Orchestrion row.
- **Learned?** `PlayerState.IsOrchestrionRollUnlocked(orchestrionId)` — the same flag the game uses for
  "Already acquired" on the roll itself.
- **Recipe and materials** (`RollIndex.cs`, `Stock.cs`): recipe level, stars and master book from the Recipe sheet;
  vendor price when a GilShopItem sells it; counts via Allagan Tools IPC `GetItemCountsByCharacter` (categories
  1 bags, 2+3 saddlebags, 4 retainer bags) and `GetCharactersOwnedByActive` for which ids are your retainers.
- **Tooltip** (`Tooltip.cs`): `PreRequestedUpdate` on the `ItemDetail` addon appends to the description field.
  The string array and field numbers aren't hard-coded: the first time a faded copy is hovered, the plugin searches the
  string arrays for that item's name and description, logs where it found them, and shows them at the top of the **All faded copies** tab.

## Language support

English game clients only, for now. Want another language? [Open an issue](https://github.com/RancourousIvory/FadedCopyCheck/issues/new) and say which one you play in.

## Install

Faded Copy Check isn't in the official Dalamud plugin list. Add the [Mammet Plugins](https://github.com/RancourousIvory/MammetPlugins) custom repository instead; it covers all my plugins, so skip to step 3 if you already have it:

1. In game, type `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, paste this URL into an empty row, click **+**, tick **Enabled**, and **Save**:
   ```
   https://raw.githubusercontent.com/RancourousIvory/MammetPlugins/main/repo.json
   ```
3. Type `/xlplugins`, search for **Faded Copy Check** and install it. Updates arrive through the plugin installer like any other plugin.

Custom repositories aren't reviewed by the Dalamud team. Only add repositories you trust.

## Building from source

1. Build: `dotnet build -c Release` in the inner `FadedCopyCheck` folder (needs the .NET 10 SDK and XIVLauncher installed).
2. In game: `/xlsettings` → **Experimental** → **Dev Plugin Locations** → add
   the full path to `FadedCopyCheck\bin\Release\FadedCopyCheck.dll` in your clone → Save.
3. `/xlplugins` → **Dev Tools** → **Installed Dev Plugins** → enable **Faded Copy Check**.

After a rebuild, disable and re-enable the plugin (or turn on auto-reload in the dev plugin list).

## Releasing

Push a version tag such as `v0.4.0.0`. The Release workflow builds the plugin with that version, attaches `latest.zip` to a GitHub release, and updates `repo.json` on `main`. [Mammet Plugins](https://github.com/RancourousIvory/MammetPlugins) picks that file up within the hour.

## Testing

`dotnet run` in `tests\RollHarness` builds the index from the installed game data and checks it: exactly the 75
"Faded Copy of" items are found, every one maps to a roll with an Orchestrion id, Revenge of the Horde → its own roll,
Jade Stoa → two rolls, Horde's recipe (ALC 60, Master Alchemist IV, Blank Grade 3, vendor Aurum Regis ink), Answers
takes three copies, every recipe has one blank roll and one ink. All checks passed on 2026-12-09.

## License

Faded Copy Check is licensed under the [GNU Affero General Public License v3.0](LICENSE).
