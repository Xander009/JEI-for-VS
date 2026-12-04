# Release test checklist

Run before every public release. Tick each line in-game; note failures with the `client-main.log` lines.

## Setups

- [ ] Vanilla 1.22.7, no other mods: world loads, list opens with the inventory, no errors in the log.
- [ ] Big pack (the VSL test install): note the `Indexed ... stacks` line (load time per phase) and vspt's `OnLevelFinalize` time.
- [ ] Dedicated server **without** JEI: join, list works, Plan / + / All work from your own inventory.
- [ ] Dedicated server **with** JEI: `ModConfig/jeiforvs-server.json` is created; **All** pulls from a nearby chest you opened; nothing is pulled from a chest in someone else's claim or a locked chest.
- [ ] Player without JEI joins a server with JEI: no error, no kick.
- [ ] Creative mode: creative inventory and the list don't cover each other.
- [ ] Immersive mouse mode on: list on the left, block dialogs still float over their block.
- [ ] GUI scale smallest and largest, and a 1366x768 window: list, recipe view and settings fit on screen.
- [ ] Minimap on: it doesn't hide the list's search field.

## Item list

- [ ] Search: words in any order, `"phrase"`, `@game`, `#durability` (shows "indexing tooltips n%" first, then results), `$tool`, `$food`, `&ingot`, `-copper`, `axe | pick`.
- [ ] Egg shelves: one slot per shelf type, woods in the variants row.
- [ ] Recipes filter: "Unusable cutter" (clutter) not listed.
- [ ] Sort button cycles A-Z / Mod / ID / Type / Game.
- [ ] Search match tint appears in the inventory and an open chest, and goes away when the search is cleared or the list closes; backpack slot colours come back.
- [ ] Ctrl+click: containers holding the item are highlighted, highlight ends after 15 s.
- [ ] Ctrl+Shift+click hides an item; `.jeiunhide` brings it back.
- [ ] Ctrl+F puts the cursor into the search field.
- [ ] Shift+wheel over the list cycles the hover preview's recipes.
- [ ] Settings window ("..." and `.jeiconfig`): changing MaxColumns resizes the list; values survive a restart.
- [ ] Opening a chest with the list open: the chest moves beside the list or to the left, never on top.

## Recipe view

- [ ] New categories show sensible entries: Meals (meat stew), Breaking (copper ore, gravel), Creature drops (wolf, chicken), Panning, Drying / Curing / Ripening, Info, at least one other mod's recipe type (e.g. A Culinary Artillery).
- [ ] Knapping / clay forming / smithing show layer patterns that match the in-world picker.
- [ ] Bronze alloy shows 18 copper + 2 tin nuggets.
- [ ] Right click on the quern workstation slot lists every grinding recipe.
- [ ] Plan: shopping list appears top left, counts go up as you pick items, "craft n" for missing intermediates; Plan again closes it.
- [ ] Backspace goes back; typing in the Crafts box does not.
- [ ] + / All still fill the grid; Shift-click + fills the maximum.
