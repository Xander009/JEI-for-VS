# JEI for VS

Item list and recipe viewer for Vintage Story 1.22.7, inspired by Minecraft's [Just Enough Items](https://github.com/mezz/JustEnoughItems). Not affiliated with JEI or its authors.

A lightweight item list opens next to the inventory. H still opens the vanilla handbook (set `HandbookOpensJei` to use JEI instead). Works on any server as a client-only mod; if the server installs it too, the crafting grid can also be filled from nearby chests.

## Item list (opens with the inventory)

- **Ctrl+O** toggles opening with the inventory. **H** opens the list on its own (or the recipes of the hovered item). **Ctrl+F** jumps to the search field.
- **Search**: words match in any order (`helve hammer` = `hammer helve`). Same prefixes as JEI:
  - `"copper ingot"`: exact phrase
  - `@mod`: mod id or name
  - `#text`: tooltip text (indexed in the background the first time you use it)
  - `$tag`: tags and categories, e.g. `$tool`, `$weapon`, `$food`, `$fruit`, `$liquid`, `$armor`, `$block`, `$item`, a tool type (`$axe`), a creative tab or a game tag
  - `&code`: item code
  - `-term`: exclude
  - `axe | pick`: either side
- While searching, matching items in your inventory and open containers are tinted green.
- **Variants**: items that differ only in wood, metal, rock, colour or style share one slot, marked **+** (one slot for all pickaxe heads, all pounder caps, all egg shelves, all shirts, ...). Variants from other mods join too (titanium pickaxe head). **Left click** a **+** slot to show every variant right after it (tinted blue); the list scrolls down if they would run onto the next page. Click its **-** slot to fold them again. **Ctrl+click** / **Ctrl+Shift+click** on a **+** slot finds / hides every variant. A search lists every matching variant on its own slot.
- **Tabs**: **Items**, **Marks** (bookmarks), **Recent** (items you looked up, newest first). Bookmarks and history are kept across sessions. **...** opens the settings.
- **Filter button** cycles through:
  - **All**
  - **Recipes**: only items that have a recipe (drops and transitions count)
  - **Craftable**: what you can craft right now from your inventory, open containers and nearby storage. Refreshes every 3 s while it is shown.
- **Sort button**: **A-Z**, **Mod**, **ID**, **Type** (blocks, then items), **Game** (registration order).
- **Mod dropdown**: show only one mod's items.
- **Hover preview**: hover an item to see a recipe and its recipe and use counts. **Shift+wheel** cycles through its recipes. Hold **Shift** to preview any slot, including your inventory.
- **Ctrl+click** an item (in the list or the recipe view): highlights nearby containers holding it, for 15 seconds. The **T** key of the TSearch mod (if installed) also works on JEI's slots.
- **Ctrl+Shift+click** an item: hides it from the Items tab. `.jeiunhide` shows all hidden items again.
- **Cheat mode**: the button only appears if you have the `give` privilege. Left click gives a full stack, right click gives one. It uses `/giveitem` and `/giveblock`, so the server checks every give.
- Mouse wheel turns pages.
- Windows that open on top of the list (a chest, a firepit, another mod's dialog) are moved beside it, or to the other side of the screen if the inventory is in the way. Windows you placed yourself (title bar set to movable) stay where you put them.

## Recipe view

- **Left click** or **R**: recipes for an item. **Right click** or **U**: uses of an item. Both work on any hovered slot, including your own inventory.
- **A** over any item, or the **+B / -B** button, toggles a bookmark. **Backspace** or **Back** returns to the previous item.
- Recipes you can craft right now come first, then those needing items from nearby storage, then the rest by fewest missing ingredients.
- Recipe types:
  - crafting grid, smelting / cooking / baking / firing, knapping, clay forming, smithing, alloys, barrel, quern, pulverizer
  - cooking pot meals, with the amount range of each ingredient
  - drying, curing, ripening, melting, rotting and other transitions, with the time they take
  - block drops ("Breaking": ores, gravel to flint, leaves to sticks, ...), creature drops (killed and butchered), panning
  - recipe types added by other mods (any 1.22 recipe list a mod keeps in its mod system)
  - **Info**: the item's description and handbook sections
- Knapping, clay forming and smithing show the shape layer by layer (bottom layer first) with the voxel count.
- Alloys show the allowed ratios and a nugget split for one ingot (20 nuggets).
- A **workstation** slot (firepit, anvil, barrel, quern, cooking pot, pan, ...) appears next to each category. Left click: its recipes. Right click or **U** on a workstation: every recipe made there.
- Wildcard ingredients cycle through their variants. Hold **Shift** to pause cycling.
- **Crafts** box: how many crafts **+** adds and **Plan** plans for.
- **+** / **All** fill the crafting grid from your hotbar, your backpack and any container you have open (and nearby containers, if the server has JEI). Shift-click **+** to fill as many crafts as possible.
- **Plan**: a shopping list for the recipe, top left: what you have, what is missing, and which intermediates to craft first (up to 4 levels). Tools (saw, knife, hammer) are left out, since crafting keeps them. Extra output counts too (one log makes 12 boards). Recounts every 2 s while you gather. **-1** / **+1** change how many crafts it plans (Shift: 10). **Craft** crafts the plan into your inventory, missing intermediates (boards) first, from your inventory and open containers (nearby containers too if the server runs JEI); keep the inventory open while it works. Each step waits for the server's result before the next one starts, and when your inventory can't take the result, it crafts what fits and stops instead of dropping items. Click an item in the list for its recipes (right click: uses). Click **Plan** again to close it.
- Ingredient tints:
  - **red**: missing
  - **amber**: only in nearby storage, so go and get it (Ctrl+click it to see where)

All hotkeys can be rebound in the game's controls menu.

## Settings

The **...** button in the list (or `.jeiconfig`) opens a settings window. Everything is also in `VintagestoryData/ModConfig/jeiforvs.json`:

| Key | Default | |
|---|---|---|
| `HandbookOpensJei` | `false` | H / Shift+H open JEI instead of the handbook (after rejoining) |
| `ShowWithInventory` | `true` | open the list with the inventory |
| `Filter` | `All` | `All`, `HasRecipe`, `CraftableNow` |
| `Sort` | `Name` | `Name`, `Mod`, `Id`, `Type`, `Game` |
| `MaxColumns` | `10` | upper limit for list columns |
| `CycleMs` | `1000` | ingredient cycle speed |
| `StorageRadius` | `20` | blocks scanned for nearby storage (0 = off) |
| `HoverPreview`, `HoverPreviewMs` | `true`, `400` | recipe preview on hover |
| `HighlightMatches` | `true` | tint search matches in your inventory |
| `CheatMode` | `false` | |
| `Bookmarks`, `History`, `HistorySize`, `Hidden` | | |

## Multiplayer

- JEI is client-only by default: join any server with it, the server needs nothing.
- Nearby storage: on a server, only containers you opened yourself this session are counted. Your client also receives the contents of other players' chests, and the tints must not reveal what is in them.
- **Optional server install**: put the same zip on the server and players with JEI can fill the crafting grid from nearby containers too. The server checks every move like opening the container by hand: distance, land claim access and reinforcement locks. Server config `ModConfig/jeiforvs-server.json`: `PullRadius` (default 16 blocks, 0 = off). Players without JEI can still join.

## For mod authors

Other mods can add recipes, info pages, workstations and hidden items:

```csharp
var jei = capi.ModLoader.GetModSystem<JeiForVS.JeiSystem>();   // null if JEI isn't installed
if (jei != null) jei.Indexed += j =>
{
    j.AddRecipe("Kneading", new[] { doughStack }, breadStack, "Knead on a table");
    j.AddInfo(myStack, "Found in caves below y 80.");
    j.SetCatalyst("Kneading", tableStack);
    j.Hide(technicalBlockStack);
};
```

Recipe lists a mod keeps in its mod system (`List<T>` or `RecipeRegistryGeneric<T>` of any 1.22 `IRecipeBase`) show up automatically, under the class name ("KneadingRecipe" becomes "Kneading").

## Translations

Text lives in `assets/jeiforvs/lang/en.json`. Copy it to your language (`de.json`, `ru.json`, ...) and translate the values; keep the keys and the `{0}` placeholders. Developers: after changing text in the code, run `python tools/gen_lang.py`.

## Limits

- JEI indexes everything while the world loads. Item names are kept in `VintagestoryData/Cache/jeiforvs-names.json`, so loads after the first are faster; the file rebuilds itself when the game version, language or any mod's version changes. Delete it if names ever look outdated (e.g. after editing a mod's lang file by hand).

- Without the server install, nearby storage is counted only, never pulled from: the client can't move items out of a container that isn't open. Open the chest, then press **+** / **All**.
- "Craftable" covers crafting-grid recipes only.
- The anvil and clay-forming pickers in the world are unchanged. Their shapes are shown in the recipe view.
- Recipe types from other mods are found when the mod keeps its recipe list in a mod system; others need the API above.

## Building

The game DLLs are not in the repo. Copy these from a 1.22.7 install (or the official 1.22.7 server package) into `refs/1.22.7/`:

```
VintagestoryAPI.dll
Mods/VSSurvivalMod.dll      -> refs/1.22.7/VSSurvivalMod.dll
Mods/VSEssentials.dll       -> refs/1.22.7/VSEssentials.dll
Lib/cairo-sharp.dll         -> refs/1.22.7/cairo-sharp.dll
Lib/Newtonsoft.Json.dll     -> refs/1.22.7/Newtonsoft.Json.dll
Lib/protobuf-net.dll        -> refs/1.22.7/protobuf-net.dll
```

Or point `-p:GameRefs=<folder>` at a folder containing them. Then:

```
dotnet build -c Release
```

The zip `JeiForVS_<version>.zip` is written to `VintagestoryData/Mods` (override with `-p:ModOutputDir=<folder>`) and copied to the project folder.

## License

MIT, see `LICENSE`.
