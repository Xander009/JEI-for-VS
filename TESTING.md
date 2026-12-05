# Release test checklist

Run before every public release. Tick each line in-game; note failures with the `client-main.log` lines.

## Setups

- [ ] Vanilla 1.22.7, no other mods: world loads, list opens with the inventory, no errors in the log.
- [ ] Big pack (the VSL test install): note the `Indexed ... stacks` line (load time per phase) and vspt's `OnLevelFinalize` time. Load twice: the second load says `names ... (all from cache)` and is faster. `client-main.log` has no `Translation string format exception` lines.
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
- [ ] Variant groups: no search = one "+" slot for pickaxe heads (titanium and Improved Metallurgy heads included), pounder caps, bald cypress crates and scroll racks with the other woods. Left click opens the group right after the slot (blue tint, "-" on the first slot), left click on "-" folds it. Right click still shows uses.
- [ ] Search `pounder cap`: every pounder cap has its own slot, no "+".
- [ ] "+" / "-" badges (round, gold sign) are easy to see at the smallest and largest GUI scale; changing the GUI scale redraws them at the new size.
- [ ] Open a "+" group in the last row of a page: the list scrolls down so all its variants show and the "-" slot stays on screen; "<" / ">" and the wheel still page normally afterwards.
- [ ] Ctrl+Shift+click a "+" slot: the whole group disappears (chat says "and n variants"); `.jeiunhide` brings it back. Ctrl+click a "+" slot highlights containers holding any of its variants.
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
- [ ] Plan for a bookshelf with 1 board, logs and a saw: "1/7 Board (craft 6)" and "1/1 log", no saw, saw blade or stick. Plan for a papyrus hand basket: only "0/10 Papyrus", no knife, no hand basket.
- [ ] Plan window: -1 / +1 change the count (Shift: 10, never below 1) and the list follows. Craft with logs and a saw in the inventory: boards are crafted first, then the bookshelves land in the inventory, chat says "Crafted ..."; the saw stays in the grid. With a missing ingredient it stops with "Crafting stopped at ...". Closing the inventory mid-way stops it. Clicking an item in the plan opens its recipes and never puts it on the cursor. Also on a server with and without JEI.
- [ ] Craft with an almost full inventory: it crafts what fits, then stops with "no room in your inventory"; nothing lands on the ground. In singleplayer the steps follow each other without a noticeable pause.
- [ ] Backspace goes back; typing in the Crafts box does not.
- [ ] + / All still fill the grid; Shift-click + fills the maximum.
