# NEI for VS

JEI/NEI-style item list and recipe viewer for Vintage Story 1.22.7. Replaces the handbook (which lags with large modpacks) with a lightweight list that opens next to the inventory.

## Features

- Item list opens with the inventory (Ctrl+O toggles this). H opens it on its own.
- Search: plain text matches names, `@mod` matches mod id/name, `#code` matches item code, `-term` excludes.
- **Craftable** toggle: show only items that have a recipe, or all items.
- Left click or **R**: recipes for an item. Right click or **U**: uses of an item. Works on any hovered slot.
- Recipe types: crafting grid, smelting/cooking/baking/firing, knapping, clay forming, smithing, alloys, barrel, quern, pulverizer.
- **+1** / **All** fill the crafting grid from hotbar and backpack. Missing ingredients are tinted red.
- [TSearch](https://github.com/Xander009/TSearch) works on every item in the list and recipe view (press T).
- Everything is indexed once at world load; opening the list only renders one page.

## Config

`VintagestoryData/ModConfig/neiforvs.json`: `ReplaceHandbook`, `ShowWithInventory`, `CraftableOnly`, `MaxColumns`, `CycleMs`.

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

The zip is written to `%APPDATA%\VintagestoryData\Mods\NeiForVS.zip` (override with `-p:ModOutputDir=<folder>`).
