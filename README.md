# JEI for VS

Item list and recipe viewer for Vintage Story 1.22.7, inspired by [Just Enough Items](https://github.com/mezz/JustEnoughItems). Not affiliated with JEI.

## Use

- The list opens with your inventory. **Ctrl+O** turns that on or off.
- **R** / left click: recipes. **U** / right click: uses. **A**: bookmark. **Ctrl+F**: search.
- Slots marked **+** hold variants (woods, metals, colours): click to show them all.
- **+** / **All** fill the crafting grid. **Plan** lists what a recipe needs and can craft it.
- Search prefixes: `@mod`, `#tooltip`, `$tag`, `&code`, `-exclude`, `a | b`.
- Settings: the **...** button or `.jeiconfig`.

Client-side, works on any server. Installed on the server too, it can also fill the grid from nearby chests.

## For mod authors

```csharp
var jei = capi.ModLoader.GetModSystem<JeiForVS.JeiSystem>();
if (jei != null) jei.Indexed += j =>
{
    j.AddRecipe("Kneading", new[] { doughStack }, breadStack, "Knead on a table");
    j.AddInfo(myStack, "Found in caves below y 80.");
    j.SetCatalyst("Kneading", tableStack);
};
```

## Building

Copy `VintagestoryAPI.dll`, `VSSurvivalMod.dll`, `VSEssentials.dll`, `cairo-sharp.dll`, `Newtonsoft.Json.dll` and `protobuf-net.dll` from a 1.22.7 install into `refs/1.22.7/`, then run `dotnet build -c Release`.

## License

MIT
