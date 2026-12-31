# Swapperino

Swap all the gear, accessories, weapons, or emotes in a Penumbra mod at once.

## What it does
- **Swap a whole mod at once:** Lists every gear piece, accessory, and weapon a mod touches in one table so you don't have to swap items one by one.
- **Swap emotes and animations:** Groups a mod's animation files by emote so you can move them to another emote in a couple clicks.
- **Use what you're wearing:** Fill target slots straight from your equipped gear, or browse by slot with real item icons.
- **Safe by default:** Saves a swapped copy so your original mod stays untouched, or edits in place with a backup you can undo from History.

## Install in Dalamud
Open `/xlsettings` -> **Experimental** -> **Custom Plugin Repositories** and add either:

- **Swapperino only:**
  ```text
  https://raw.githubusercontent.com/arikirino/Swapperino/main/repo.json
  ```
- **Noirons (all of ari's plugins in one):**
  ```text
  https://raw.githubusercontent.com/arikirino/Noirons/main/repo.json
  ```

Click **+**, save, then open `/xlplugins` and install **Swapperino**.

## Commands
- `/swap` or `/swapperino`: Open or close Swapperino.
- `/swap gear`: Open the Gear & Items tab.
- `/swap emote`: Open the Emotes & Anims tab.
- `/swap history`: Open History.
- `/swap redraw`: Redraw your character.

## Credits
Special thanks to **Chocomisu**, creator of [Idle Pocket](https://github.com/Nainaiowo/IdlePocket), for graciously granting permission to borrow and adapt animation features for Swapperino (structured `.pap`/TMLB renaming, default standing idle hit-reaction handling, skip-intro timelines, in-game Play previews, and sync-plugin refresh nudging).
