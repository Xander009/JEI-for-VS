# JEI for VS

JEI-style item list and recipe viewer for Vintage Story 1.22.7. A lightweight item list that opens next to the inventory; H still opens the vanilla handbook (set `HandbookOpensJei` to use JEI instead). Nothing is added to the handbook: everything lives in the side window and the recipe view.

## Item list (opens with the inventory)

- **Ctrl+O** toggles opening with the inventory. **H** opens the list on its own (or the recipes of the hovered item).
- **Search**: words match in any order (`helve hammer` = `hammer helve`).
  - `"copper ingot"`: exact phrase
  - `@mod`: mod id or name
  - `#code`: item code
  - `$text`: tooltip text (built the first time you use it)
  - `-term`: exclude
  - `axe | pick`: either side
- **Tabs**: **Items**, **Marks** (bookmarks), **Recent** (items you looked up, newest first). Both bookmarks and history are kept across sessions.
- **Filter button** cycles through:
  - **All**
  - **Recipes**: only items that have a recipe
  - **Craftable**: what you can craft right now from your inventory, open containers and storage within `StorageRadius` blocks. Refreshes every 3 s while it is shown.
- **Sort button** cycles the item order: **A-Z** (name), **Mod** (mod name, then name), **ID** (item code), **Type** (blocks, then items), **Game** (the order the game registers items in).
- **Mod dropdown**: show only one mod's items.
- **Hover preview**: hover an item in the list to see its first recipe and its recipe and use counts. Hold **Shift** to preview any slot, including your inventory.
- **Cheat mode**: the button only appears if you have the `give` privilege. Left click gives a full stack, right click gives one. It uses `/giveitem` and `/giveblock`, so the server checks every give.
- Mouse wheel turns pages.

## Recipe view

- **Left click** or **R**: recipes for an item. **Right click** or **U**: uses of an item. Both work on any hovered slot, including your own inventory.
- **A** over any item, or the **+B / -B** button, toggles a bookmark.
- Recipes you can craft right now come first, then those needing items from nearby storage, then the rest by fewest missing ingredients.
- The window keeps the same size and position while paging.
- **Recipes / Uses** swaps between the two lists for the current item. **Back** returns to the previous item.
- Recipe types: crafting grid, smelting/cooking/baking/firing, knapping, clay forming, smithing, alloys, barrel, quern, pulverizer.
- A **workstation** slot (firepit, anvil, barrel, quern, …) appears next to each category. Click it for its own recipes.
- Wildcard ingredients cycle through their variants. Hold **Shift** to pause cycling.
- **+1** / **All** fill the crafting grid from your hotbar, your backpack and any container you have open. Shift-click **+1** to fill as many crafts as possible.
- Ingredient tints:
  - **red**: missing
  - **amber**: only in nearby storage, so go and get it

All hotkeys can be rebound in the game's controls menu.

## Config

`VintagestoryData/ModConfig/jeiforvs.json`:

| Key | Default | |
|---|---|---|
| `HandbookOpensJei` | `false` | H / Shift+H open JEI instead of the handbook |
| `ShowWithInventory` | `true` | open the list with the inventory |
| `Filter` | `All` | `All`, `HasRecipe`, `CraftableNow` |
| `Sort` | `Name` | `Name`, `Mod`, `Id`, `Type`, `Game` |
| `MaxColumns` | `10` | upper limit for list columns |
| `CycleMs` | `1000` | ingredient cycle speed |
| `StorageRadius` | `20` | blocks scanned for nearby storage (0 = off) |
| `HoverPreview`, `HoverPreviewMs` | `true`, `400` | recipe preview on hover |
| `CheatMode` | `false` | |
| `Bookmarks`, `History`, `HistorySize` | | |

## Limits

- Nearby storage is counted only, never pulled from: the client can't move items out of a container that isn't open. Open the chest, then press **+1** / **All**.
- "Craftable" covers crafting-grid recipes only.
- The anvil and clay-forming pickers in the world are unchanged. Their recipes are in the recipe view.

## Building

The game DLLs are not in the repo. Copy these from a 1.22.7 install (or the official 1.22.7 server package) into `refs/1.22.7/`:

```
VintagestoryAPI.dll
Mods/VSSurvivalMod.dll      -> refs/1.22.7/VSSurvivalMod.dll
Mods/VSEssentials.dll       -> refs/1.22.7/VSEssentials.dll
Lib/cairo-sharp.dll         -> refs/1.22.7/cairo-sharp.dll
Lib/Newtonsoft.Json.dll     -> refs/1.22.7/Newtonsoft.Json.dll
```

Or point `-p:GameRefs=<folder>` at a folder containing them. Then:

```
dotnet build -c Release
```

The zip is written to `VintagestoryData/Mods/JeiForVS.zip` (override with `-p:ModOutputDir=<folder>`).
