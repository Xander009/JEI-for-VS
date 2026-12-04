using System.Collections.Generic;

namespace JeiForVS
{
    public enum ItemFilter { All, HasRecipe, CraftableNow }

    /// <summary>Item list order, like JEI's sort options. Game = the order the game registers items in (JEI's creative-menu order).</summary>
    public enum SortOrder { Name, Mod, Id, Type, Game }

    public class JeiConfig
    {
        // H / Shift+H open this mod instead of the vanilla handbook. Off: H keeps the handbook, JEI opens with the inventory.
        // Renamed from ReplaceHandbook so configs saved with its old default (true) fall back to the handbook.
        public bool HandbookOpensJei = false;

        // Open the item list automatically whenever the inventory opens (toggle in game with Ctrl+O).
        public bool ShowWithInventory = true;

        // Item list filter: All items, items that have a recipe, or items you can craft right now from what you carry
        // (plus open containers and nearby storage). Cycled with the filter button in the list.
        public ItemFilter Filter = ItemFilter.All;

        // Item list order: Name (A-Z), Mod (mod name, then A-Z), Id (item code), Type (blocks, then items), Game (registration order).
        // Cycled with the sort button in the list.
        public SortOrder Sort = SortOrder.Name;

        // Upper limit for item list columns; the real count also depends on free screen space.
        public int MaxColumns = 10;

        // How often wildcard ingredients cycle through their variants, in ms. Hold Shift to pause cycling.
        public int CycleMs = 1000;

        // Count items in containers within this many blocks for "craftable now" and missing-ingredient tints. 0 disables.
        // Only counts what the client can see; auto-fill still only pulls from your inventory and containers you have open.
        public int StorageRadius = 20;

        // Hovering an item in the list shows a compact recipe preview after this delay. Hold Shift to preview any slot.
        public bool HoverPreview = true;
        public int HoverPreviewMs = 400;

        // Cheat mode: clicking the list gives items (needs the "give" privilege). Left click: full stack, right click: one.
        public bool CheatMode = false;

        // Bookmarked items (press A over any item), kept across sessions. Stored as item keys, see ItemIndex.KeyOf.
        public List<string> Bookmarks = new();

        // Recently viewed items, newest first.
        public List<string> History = new();
        public int HistorySize = 50;

        // Items hidden from the Items tab (Ctrl+Shift+click an item to hide or unhide it; .jeiunhide shows all again).
        public List<string> Hidden = new();

        // While searching, tint matching items in your inventory and open containers.
        public bool HighlightMatches = true;

        public void Sanitize()
        {
            if (MaxColumns < 3) MaxColumns = 3;
            if (MaxColumns > 20) MaxColumns = 20;
            if (CycleMs < 200) CycleMs = 200;
            if (StorageRadius < 0) StorageRadius = 0;
            if (StorageRadius > 64) StorageRadius = 64;
            if (HoverPreviewMs < 100) HoverPreviewMs = 100;
            if (HistorySize < 0) HistorySize = 0;
            if (!System.Enum.IsDefined(Sort)) Sort = SortOrder.Name;
            if (!System.Enum.IsDefined(Filter)) Filter = ItemFilter.All;
            Bookmarks ??= new();
            History ??= new();
            Hidden ??= new();
            if (History.Count > HistorySize) History.RemoveRange(HistorySize, History.Count - HistorySize);
        }
    }
}
