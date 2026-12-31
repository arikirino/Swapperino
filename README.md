# Swapperino

Easy batch gear, item, and emote animation swaps for Penumbra mods in Final Fantasy XIV.

## Features
- **Whole-mod batch gear swaps:** Lists every gear piece, accessory, and weapon a Penumbra mod touches in one table, so you can retarget an entire outfit set in a single click instead of swapping one item at a time.
- **Emote and animation swaps:** Detects `.pap` and `.tmb` emote animations in a mod, groups them by emote, patches `.pap` animation headers automatically, and lets you retarget to any emote in the game.
- **Equipped gear shortcuts:** Fill target slots directly from what your character is wearing, or pick from searchable game items with real icons.
- **Safe by default:** Creates a clean swapped copy of the mod without touching the original, or edits in place with an automatic backup and one-click undo.
- **Works with Penumbra 1.x:** Supports both Penumbra v4 (`meta.json`) and v3 (`default_mod.json` / `group_*.json`) mod formats, reloads mods automatically, and redraws your character on demand.

## Install in Dalamud
Add the [Noirons](https://github.com/arikirino/Noirons) custom plugin repository in `/xlsettings` → **Experimental**:
```text
https://raw.githubusercontent.com/arikirino/Noirons/main/repo.json
```
Then open `/xlplugins` and install **Swapperino**.

## Commands
- `/swap` or `/swapperino` — Toggle the Swapperino window.
- `/swap gear` — Open directly to the Gear & Items tab.
- `/swap emote` — Open directly to the Emotes & Anims tab.
